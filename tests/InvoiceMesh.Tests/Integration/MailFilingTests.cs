using System.Net;
using System.Security.Cryptography;
using System.Text;
using InvoiceMesh.Configuration;
using InvoiceMesh.Core;
using InvoiceMesh.Core.Semantics;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Automation;
using InvoiceMesh.Storage;
using InvoiceMesh.UiKit;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MimeKit;

namespace InvoiceMesh.Tests.Integration;

/// <summary>
/// A test that needs a mail server whose folders lie below the inbox and whose mailboxes hold no more than 20 MB (Dovecot with <c>tests/mail/dovecot.conf</c>, the CI starts one):
/// <c>INVOICEMESH_TEST_DOVECOT</c> is <c>host;imap=14143</c>.
/// </summary>
public sealed class DovecotFactAttribute : FactAttribute
{
    public const string Variable = "INVOICEMESH_TEST_DOVECOT";

    public DovecotFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Variable)) || !AppFixture.Available)
        {
            Skip = $"{Variable} or {AppFixture.Variable} is not set: no mail server or no database.";
        }
    }

    public static (string Host, int Imap) Server
        => Environment.GetEnvironmentVariable(Variable)!.Split(';') is [var host, var imap, ..] ? (host, int.Parse(imap.Split('=')[1], System.Globalization.CultureInfo.InvariantCulture)) : throw new InvalidOperationException(Variable);
}

/// <summary>The finished XRechnung of an invoice that came by mail goes back into the mailbox, against real mail servers.</summary>
[Collection(IntegrationCollection.Name)]
public sealed class MailFilingTests(AppFixture app) : IClassFixture<AppFixture>
{
    private const string Folder = "Processed";

    /// <summary>A mailbox of its own for every test.</summary>
    private sealed record Box(string Host, int Port, string Address, long Id);

    private static byte[] Sample(string number) => Encoding.UTF8.GetBytes(Core.Samples.Text("xrechnung-ubl.xml").Replace("RE-2026-0815", number, StringComparison.Ordinal));

    /// <summary>A valid invoice that is no XRechnung yet: it does not say who at the customer it is for.</summary>
    private static byte[] Incomplete(string number)
        => Encoding.UTF8.GetBytes(Core.Samples.Text("facturx-en16931.xml").Replace("FA-2026-117", number, StringComparison.Ordinal));

    private async Task<Box> BoxAsync(string? file = Folder, string? done = "Verarbeitet", bool dovecot = false)
    {
        await app.EnsureAdminAsync();
        await ForgetOthersAsync();
        var (host, port) = dovecot ? DovecotFactAttribute.Server : (ImapFactAttribute.Settings!.Value.Host, ImapFactAttribute.Settings!.Value.Imap);
        var address = $"ablage-{Guid.NewGuid():N}"[..20] + "@example.test";
        var id = await app.WithScopeAsync(async sp =>
        {
            var source = new IntakeSource
            {
                Name = "Rechnungen", Kind = IntakeKind.Mailbox, Host = host, Port = port, Security = MailSecurity.None, UserName = address, MailFolder = "INBOX", DoneFolder = done, FileFolder = file, IsEnabled = false,
                PasswordProtected = sp.GetRequiredService<SecretProtector>().Protect("egal"),
            };
            await sp.GetRequiredService<IntakeService>().SaveAsync(source);
            return source.Id;
        });
        await LeaveToTestAsync(id);
        return new Box(host, port, address, id);
    }

    /// <summary>The scheduler of the application looks after the mailboxes as well, whenever it is its time. It keeps away from this one, so that a test sees what it did itself.</summary>
    private Task LeaveToTestAsync(long source) => app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().IntakeSource.Where(s => s.Id == source && s.FilingOk).ExecuteUpdateAsync(s => s.SetProperty(x => x.FilingNextDate, DateTime.UtcNow.AddDays(1))));

    /// <summary>Does what the scheduler does when the next try of this mailbox is due.</summary>
    private async Task RunDueAsync(Box box)
    {
        await app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().IntakeSource.Where(s => s.Id == box.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.FilingNextDate, (DateTime?)null)));
        await app.WithScopeAsync(sp => sp.GetRequiredService<MailFilingService>().RunDueAsync());
    }

    /// <summary>
    /// The mailboxes of the tests before are none of the installation any more: what they are left with does not show here. Neither does what they entered for the supplier of the sample.
    /// </summary>
    private Task ForgetOthersAsync() => app.WithScopeAsync(async sp =>
    {
        await sp.GetRequiredService<ImDbContext>().IntakeSource.ExecuteDeleteAsync();
        await sp.GetRequiredService<ImDbContext>().Supplier.ExecuteDeleteAsync();
    });

    // ------------------------------------------------------------------------------------------------ the mailbox

    private static async Task<T> InMailboxAsync<T>(Box box, Func<ImapClient, Task<T>> action)
    {
        using var client = new ImapClient();
        await client.ConnectAsync(box.Host, box.Port, SecureSocketOptions.None);
        await client.AuthenticateAsync(box.Address, "egal");
        var result = await action(client);
        await client.DisconnectAsync(true);
        return result;
    }

    /// <summary>An unread mail of a supplier with these files.</summary>
    private static Task PostAsync(Box box, string subject, params (string Name, byte[] Bytes)[] files) => InMailboxAsync(box, async client =>
    {
        var body = new BodyBuilder { TextBody = "Anbei die Rechnung." };
        foreach (var (name, bytes) in files)
        {
            body.Attachments.Add(name, bytes);
        }

        var message = new MimeMessage { Subject = subject, Body = body.ToMessageBody() };
        message.From.Add(MailboxAddress.Parse("lieferant@example.test"));
        message.To.Add(MailboxAddress.Parse(box.Address));
        await client.Inbox.AppendAsync(new AppendRequest(message, MessageFlags.None));
        return 0;
    });

    /// <summary>The mails of a folder in the order they came, with their flags; none when the folder is not there.</summary>
    private static Task<List<(MimeMessage Message, MessageFlags Flags)>> MailsAsync(Box box, string folder = Folder) => InMailboxAsync(box, async client =>
    {
        if (await Mailbox.FindAsync(client, folder, default) is not { } there)
        {
            return [];
        }

        await there.OpenAsync(FolderAccess.ReadOnly);
        var mails = new List<(MimeMessage, MessageFlags)>();
        foreach (var mail in await there.FetchAsync(0, -1, MessageSummaryItems.UniqueId | MessageSummaryItems.Flags))
        {
            mails.Add((await there.GetMessageAsync(mail.UniqueId), mail.Flags ?? MessageFlags.None));
        }

        return mails;
    });

    private static byte[] BytesOf(MimeMessage message, int attachment)
    {
        using var buffer = new MemoryStream();
        ((MimePart)message.Attachments.ElementAt(attachment)).Content!.DecodeTo(buffer);
        return buffer.ToArray();
    }

    // ------------------------------------------------------------------------------------------------ the application

    /// <summary>Fetches the unread mails and reads what they bring.</summary>
    private async Task<List<InvoiceDocument>> FetchAsync(Box box)
    {
        var outcome = await app.WithScopeAsync(async sp =>
        {
            var intake = sp.GetRequiredService<IntakeService>();
            return await intake.RunAsync((await intake.FindAsync(box.Id))!, manual: true);
        });
        var documents = new List<InvoiceDocument>();
        foreach (var added in outcome.Added)
        {
            documents.Add((await app.ProcessedAsync(added.Document.Id)).Document);
        }

        return documents;
    }

    /// <summary>Puts into the mailbox what is finished. The scheduler of the application may be at it right now: then it is waited for.</summary>
    private async Task FileAsync(Box box, bool settle = true)
    {
        if (settle)
        {
            await SettleAsync();
        }

        for (var i = 0; i < 2; i++)
        {
            await app.WithScopeAsync(async sp => await sp.GetRequiredService<MailFilingService>().RunAsync((await sp.GetRequiredService<IntakeService>().FindAsync(box.Id))!));
            await LeaveToTestAsync(box.Id);
            await Task.Delay(i == 0 ? 300 : 0);
        }
    }

    /// <summary>Everything a person did so far was some time ago.</summary>
    private Task SettleAsync() => app.WithScopeAsync(async sp =>
    {
        var db = sp.GetRequiredService<ImDbContext>();
        var before = MailFilingService.Settle + TimeSpan.FromMinutes(1);
        var limit = DateTime.UtcNow - MailFilingService.Settle;
        await db.Invoice.Where(i => i.ReviewedDate > limit).ExecuteUpdateAsync(s => s.SetProperty(i => i.ReviewedDate, i => i.ReviewedDate - before));
        await db.InvoiceCorrection.Where(c => c.CreateDate > limit).ExecuteUpdateAsync(s => s.SetProperty(c => c.CreateDate, c => c.CreateDate - before));
        await db.MailFiling.Where(f => f.FiledDate > limit).ExecuteUpdateAsync(s => s.SetProperty(f => f.FiledDate, f => f.FiledDate - before));
    });

    private Task<IntakeSource> SourceAsync(Box box) => app.WithScopeAsync(async sp => (await sp.GetRequiredService<IntakeService>().FindAsync(box.Id))!);

    private Task<MailFiling> RowAsync(long invoice) => app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().MailFiling.IgnoreQueryFilters().AsNoTracking().SingleAsync(f => f.InvoiceId == invoice));

    private Task<List<string>> HistoryAsync(long invoice) => app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().InvoiceEvent.Where(e => e.InvoiceId == invoice && e.Kind == MailFilingService.Filed).OrderBy(e => e.Id).Select(e => e.Message!).ToListAsync());

    private Task<T> OnDocumentAsync<T>(long id, Func<InvoiceService, InvoiceDocument, Task<T>> action) => app.WithScopeAsync(async sp =>
    {
        var invoices = sp.GetRequiredService<InvoiceService>();
        return await action(invoices, (await invoices.LoadAsync(id))!.Doc);
    });

    private Task CorrectAsync(long id, params (string Key, string? Value)[] values) => OnDocumentAsync(id, async (invoices, doc) =>
    {
        await invoices.CorrectAsync(doc, CorrectionScope.Source, values.ToDictionary(v => v.Key, v => v.Value), null, null);
        return 0;
    });

    private Task DeleteAsync(long id) => OnDocumentAsync(id, async (invoices, doc) =>
    {
        await invoices.DeleteAsync(doc);
        return 0;
    });

    private Task ConfirmAsync(long id) => OnDocumentAsync(id, async (invoices, doc) =>
    {
        await invoices.MarkReviewedAsync(doc);
        return 0;
    });

    private Task<SystemCheck?> CheckAsync() => app.WithScopeAsync(async sp => (await sp.GetRequiredService<AutomationStatus>().ChecksAsync()).FirstOrDefault(c => c.Id == "filing"));

    private Task<FilingOverview> OverviewAsync(Box box) => app.WithScopeAsync(sp => sp.GetRequiredService<MailFilingOverview>().OfAsync(box.Id));

    private Task<int> IncompleteAsync(Box box)
        => app.WithScopeAsync(sp => MailFilings.Incomplete(sp.GetRequiredService<ImDbContext>()).CountAsync(i => sp.GetRequiredService<ImDbContext>().MailFiling.Any(f => f.InvoiceId == i.Id && f.IntakeSourceId == box.Id)));

    private async Task<HttpClient> AdminAsync()
    {
        await app.EnsureAdminAsync();
        var admin = app.NewClient();
        await AppFixture.LoginAsync(admin, "admin@example.com", "Start12345");
        return admin;
    }

    // ------------------------------------------------------------------------------------------------ what goes there

    [ImapFact]
    public async Task A_finished_XRechnung_comes_back_into_the_mailbox_once()
    {
        var box = await BoxAsync();
        await PostAsync(box, "Ihre Rechnung", ("rechnung.xml", Sample("RE-ABL-1")));
        var doc = Assert.Single(await FetchAsync(box));
        await FileAsync(box);

        var (mail, flags) = Assert.Single(await MailsAsync(box));
        Assert.Equal(MessageFlags.None, flags & MessageFlags.Seen); // it is new to whoever books it
        Assert.StartsWith("Rechnung RE-ABL-1 · Nordlicht IT GmbH · ", mail.Subject, StringComparison.Ordinal);
        Assert.Contains("Gekommen mit der E-Mail „Ihre Rechnung“ von lieferant@example.test", mail.TextBody, StringComparison.Ordinal);
        Assert.Equal(2, mail.Attachments.Count());
        var row = await RowAsync(doc.Id);
        Assert.Equal(row.FileHash, Convert.ToHexStringLower(SHA256.HashData(BytesOf(mail, 0))));
        Assert.StartsWith("%PDF", Encoding.ASCII.GetString(BytesOf(mail, 1)[..4]), StringComparison.Ordinal);
        Assert.Equal($"Ordner „Processed“, {box.Address}.", Assert.Single(await HistoryAsync(doc.Id)));
        Assert.Single(await MailsAsync(box, "Verarbeitet"));

        // nothing comes twice, whatever is done with the mail
        await FileAsync(box);
        Assert.Single(await MailsAsync(box));
        await InMailboxAsync(box, async client =>
        {
            var folder = (await Mailbox.FindAsync(client, Folder, default))!;
            await folder.OpenAsync(FolderAccess.ReadWrite);
            await folder.MoveToAsync(0, client.Inbox);
            return 0;
        });
        Assert.Empty(await FetchAsync(box));
        await FileAsync(box);
        Assert.Empty(await MailsAsync(box));
        Assert.Single(await MailsAsync(box, "INBOX"));

        var overview = await OverviewAsync(box);
        Assert.Equal((0, "RE-ABL-1 · Nordlicht IT GmbH"), (overview.Waiting, Assert.Single(overview.Filed).Name));
    }

    [ImapFact]
    public async Task A_mail_that_came_before_the_filing_was_switched_on_stays_out_of_it()
    {
        var box = await BoxAsync(file: null);
        await PostAsync(box, "Alt", ("alt.xml", Sample("RE-ABL-2")));
        await FetchAsync(box);
        await app.WithScopeAsync(async sp =>
        {
            var intake = sp.GetRequiredService<IntakeService>();
            var source = (await sp.GetRequiredService<ImDbContext>().IntakeSource.FirstAsync(s => s.Id == box.Id));
            source.FileFolder = Folder;
            await intake.SaveAsync(source);
        });
        await PostAsync(box, "Neu", ("neu.xml", Sample("RE-ABL-3")));
        await FetchAsync(box);
        await FileAsync(box);
        Assert.StartsWith("Rechnung RE-ABL-3", Assert.Single(await MailsAsync(box)).Message.Subject, StringComparison.Ordinal);
    }

    [ImapFact]
    public async Task A_change_goes_there_as_a_changed_one_when_whoever_makes_it_is_through()
    {
        var box = await BoxAsync();
        await PostAsync(box, "Rechnung", ("rechnung.xml", Sample("RE-ABL-4")));
        var doc = Assert.Single(await FetchAsync(box));
        await FileAsync(box);

        await CorrectAsync(doc.Id, ("BT-10", "991-NEU-01"));
        await FileAsync(box, settle: false);
        Assert.Single(await MailsAsync(box)); // somebody is still at it
        await FileAsync(box);
        var mails = await MailsAsync(box);
        Assert.Equal(2, mails.Count);
        Assert.StartsWith("Geändert: Rechnung RE-ABL-4", mails[1].Message.Subject, StringComparison.Ordinal);
        Assert.Contains("991-NEU-01", Encoding.UTF8.GetString(BytesOf(mails[1].Message, 0)), StringComparison.Ordinal);
        Assert.StartsWith("Diese XRechnung ersetzt die E-Mail vom ", mails[1].Message.TextBody, StringComparison.Ordinal);

        // changed back: that is another change, although the file is the first one again
        await CorrectAsync(doc.Id, ("BT-10", "04011000-12345-67"));
        await FileAsync(box);
        Assert.Equal(3, (await MailsAsync(box)).Count);
        Assert.Equal(3, (await HistoryAsync(doc.Id)).Count);

        // read again, and nothing of it changed
        await OnDocumentAsync(doc.Id, async (invoices, one) =>
        {
            await invoices.ReprocessAsync(one);
            return 0;
        });
        await app.ProcessedAsync(doc.Id);
        await FileAsync(box);
        Assert.Equal(3, (await MailsAsync(box)).Count);
        Assert.Equal(0, (await OverviewAsync(box)).Waiting);
    }

    [ImapFact]
    public async Task What_waits_when_the_filing_is_switched_off_does_not_come_later()
    {
        var box = await BoxAsync();
        await PostAsync(box, "Eins", ("eins.xml", Sample("RE-ABL-20")));
        var first = Assert.Single(await FetchAsync(box));
        await FileAsync(box);
        await PostAsync(box, "Zwei", ("zwei.xml", Sample("RE-ABL-21")));
        Assert.Single(await FetchAsync(box));

        using var admin = await AdminAsync();
        var url = $"/Admin/Intake/Edit?id={box.Id}";
        await AppFixture.PostFormAsync(admin, url, Form(box, files: false));
        Assert.Contains("1 XRechnung kommt nicht mehr ins Postfach.", await AppFixture.TextAsync(admin, "/Admin/Intake"), StringComparison.Ordinal);
        await AppFixture.PostFormAsync(admin, url, Form(box));
        await FileAsync(box);
        Assert.Single(await MailsAsync(box));

        // what lies there already is still kept up to date
        await CorrectAsync(first.Id, ("BT-10", "991-NEU-04"));
        await FileAsync(box);
        Assert.StartsWith("Geändert: Rechnung RE-ABL-20", (await MailsAsync(box))[^1].Message.Subject, StringComparison.Ordinal);
    }

    [ImapFact]
    public async Task Switched_off_forgets_those_that_would_have_gone_there_with_another_one_too()
    {
        var box = await BoxAsync();
        var xml = Incomplete("FA-ABL-30");
        await PostAsync(box, "Zweimal", ("a.xml", xml), ("b.xml", [.. xml, (byte)'\n']));
        var documents = await FetchAsync(box);
        await FileAsync(box);
        Assert.Equal(documents[0].Id, (await RowAsync(documents[1].Id)).CoveredById);
        await app.WithScopeAsync(async sp =>
        {
            var intake = sp.GetRequiredService<IntakeService>();
            var source = (await intake.FindAsync(box.Id))!;
            source.FileFolder = null;
            await intake.SaveAsync(source);
        });
        Assert.Equal(0, await app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().MailFiling.IgnoreQueryFilters().CountAsync(f => f.IntakeSourceId == box.Id)));
    }

    [ImapFact]
    public async Task What_nothing_could_be_read_of_is_still_said_after_a_person_confirmed_it()
    {
        var box = await BoxAsync();
        await PostAsync(box, "Bestellung", ("bestellung.xml", "<?xml version=\"1.0\"?><ORDER><ITEM>Schrauben</ITEM></ORDER>"u8.ToArray()));
        var doc = Assert.Single(await FetchAsync(box));
        Assert.Equal(1, (await OverviewAsync(box)).Waiting);
        await ConfirmAsync(doc.Id);
        Assert.Equal(1, await IncompleteAsync(box));
        Assert.Equal("Nichts gelesen: ergänzen oder löschen.", Assert.Single((await OverviewAsync(box)).Next).Text);
        using var admin = await AdminAsync();
        Assert.Contains($"/Invoices/Details?id={doc.Id}&amp;wert=neu", await admin.GetStringAsync($"/Invoices/Details?id={doc.Id}"), StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------------ the same invoice twice

    [ImapFact]
    public async Task The_XML_and_the_PDF_of_one_mail_are_one_invoice()
    {
        var box = await BoxAsync();
        var (made, _) = await app.CreateDocumentAsync("ABL-5");
        var pdf = await PdfOfAsync(made.Id);
        await PostAsync(box, "Beides", ("rechnung.pdf", pdf), ("rechnung.xml", Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(Sample("RE-ABL-5")) + "\n")), ("andere.xml", Sample("RE-ABL-6")));
        var documents = await FetchAsync(box);
        Assert.Equal(3, documents.Count);
        await FileAsync(box);

        var mails = (await MailsAsync(box)).Select(m => m.Message).OrderBy(m => m.Subject).ToList();
        Assert.Equal(2, mails.Count);
        Assert.StartsWith("Rechnung RE-ABL-5", mails[0].Subject, StringComparison.Ordinal);
        Assert.Equal(pdf, BytesOf(mails[0], 1)); // the PDF of the supplier, not a view of the data
        Assert.EndsWith(".original.pdf", ((MimePart)mails[0].Attachments.Last()).FileName, StringComparison.Ordinal);
        Assert.EndsWith(".ansicht.pdf", ((MimePart)mails[1].Attachments.Last()).FileName, StringComparison.Ordinal);
        var paper = documents.Single(d => d.FileName == "rechnung.pdf");
        var data = documents.Single(d => d.FileName == "rechnung.xml");
        Assert.Equal(data.Id, (await RowAsync(paper.Id)).CoveredById);
        Assert.Equal("Zusammen mit einem anderen Beleg aus derselben E-Mail.", Assert.Single(await HistoryAsync(paper.Id)));
        Assert.Equal(0, (await OverviewAsync(box)).Waiting);

        // it lies there, so the PDF does not follow when the document is deleted
        await DeleteAsync(data.Id);
        await ConfirmAsync(paper.Id);
        await FileAsync(box);
        Assert.Equal(2, (await MailsAsync(box)).Count);
        using var admin = await AdminAsync();
        Assert.Contains("Im Postfach liegt die XRechnung des gelöschten Belegs.", await AppFixture.TextAsync(admin, $"/Invoices/Details?id={paper.Id}"), StringComparison.Ordinal);
    }

    [ImapFact]
    public async Task When_the_one_that_covers_it_is_deleted_before_the_other_takes_its_place()
    {
        var box = await BoxAsync();
        var (made, _) = await app.CreateDocumentAsync("ABL-7");
        await PostAsync(box, "Beides", ("rechnung.pdf", await PdfOfAsync(made.Id)), ("rechnung.xml", Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(Sample("RE-ABL-7")) + "\n")));
        var documents = await FetchAsync(box);
        var paper = documents.Single(d => d.FileName == "rechnung.pdf");
        await DeleteAsync(documents.Single(d => d.FileName == "rechnung.xml").Id);
        await FileAsync(box);
        Assert.Null((await RowAsync(paper.Id)).CoveredById);
        Assert.Equal(1, (await OverviewAsync(box)).Waiting);
        Assert.Empty(await MailsAsync(box));
    }

    [ImapFact]
    public async Task Two_that_are_one_invoice_stay_one_when_a_person_corrects_it()
    {
        var box = await BoxAsync();
        var xml = Sample("RE-ABL-24");
        await PostAsync(box, "Zweimal", ("a.xml", xml), ("b.xml", [.. xml, (byte)'\n']));
        var documents = await FetchAsync(box);
        var (first, other) = (documents[0].Id, documents[1].Id);
        await FileAsync(box);
        Assert.Single(await MailsAsync(box));
        Assert.Equal(first, (await RowAsync(other)).CoveredById);

        // The number of the one that lies there is corrected: the other one still has the old one, and is no invoice of its own all the same.
        await CorrectAsync(first, ("BT-1", "RE-ABL-24-NEU"));
        await FileAsync(box);
        var mails = await MailsAsync(box);
        Assert.Equal(2, mails.Count);
        Assert.StartsWith("Geändert: Rechnung RE-ABL-24-NEU", mails[1].Message.Subject, StringComparison.Ordinal);

        // a correction of the other one goes nowhere, and its page says so
        await CorrectAsync(other, ("BT-10", "991-NEU-05"));
        await FileAsync(box);
        Assert.Equal(2, (await MailsAsync(box)).Count);
        using var admin = await AdminAsync();
        Assert.Contains("Ins Postfach kommt der andere Beleg aus derselben E-Mail.", await AppFixture.TextAsync(admin, $"/Invoices/Details?id={other}"), StringComparison.Ordinal);

        // until the first one is deleted: then it takes its place
        await DeleteAsync(first);
        await FileAsync(box);
        mails = await MailsAsync(box);
        Assert.Equal(3, mails.Count);
        Assert.StartsWith("Geändert: Rechnung RE-ABL-24 ·", mails[2].Message.Subject, StringComparison.Ordinal);
        Assert.Contains("Diese XRechnung ersetzt die E-Mail vom", mails[2].Message.TextBody, StringComparison.Ordinal);
        await FileAsync(box);
        Assert.Equal(3, (await MailsAsync(box)).Count);
        Assert.Equal(0, (await OverviewAsync(box)).Waiting);
    }

    [ImapFact]
    public async Task One_that_was_corrected_before_takes_the_place_of_a_deleted_one_with_all_the_others()
    {
        var box = await BoxAsync();
        var (made, _) = await app.CreateDocumentAsync("ABL-27");
        var xml = Sample("RE-ABL-27");
        await PostAsync(box, "Dreimal", ("a.xml", xml), ("b.xml", [.. xml, (byte)'\n']), ("c.pdf", await PdfOfAsync(made.Id)));
        var documents = await FetchAsync(box);
        long Id(string name) => documents.Single(d => d.FileName == name).Id;
        await CorrectAsync(Id("b.xml"), ("BT-10", "991-NEU-06"));
        await FileAsync(box);
        Assert.Single(await MailsAsync(box));
        Assert.Equal((Id("a.xml"), Id("a.xml")), ((await RowAsync(Id("b.xml"))).CoveredById!.Value, (await RowAsync(Id("c.pdf"))).CoveredById!.Value));

        await DeleteAsync(Id("a.xml"));
        await FileAsync(box);
        var mails = await MailsAsync(box);
        Assert.Equal(2, mails.Count);
        Assert.StartsWith("Geändert: ", mails[1].Message.Subject, StringComparison.Ordinal);
        Assert.Contains("991-NEU-06", Encoding.UTF8.GetString(BytesOf(mails[1].Message, 0)), StringComparison.Ordinal);
        Assert.Equal(Id("b.xml"), (await RowAsync(Id("c.pdf"))).CoveredById);
        Assert.Equal(0, (await OverviewAsync(box)).Waiting);
    }

    [ImapFact]
    public async Task Another_number_makes_the_second_of_two_equal_ones_an_invoice_of_its_own()
    {
        var box = await BoxAsync();
        var xml = Sample("RE-ABL-28");
        await PostAsync(box, "Zweimal", ("a.xml", xml), ("b.xml", [.. xml, (byte)'\n']));
        var documents = await FetchAsync(box);
        await FileAsync(box);
        Assert.Single(await MailsAsync(box));
        await CorrectAsync(documents[1].Id, ("BT-1", "RE-ABL-28-B"));
        await FileAsync(box);
        var mails = await MailsAsync(box);
        Assert.Equal(2, mails.Count);
        Assert.StartsWith("Rechnung RE-ABL-28-B", mails[1].Message.Subject, StringComparison.Ordinal);

        // It was a mistake. The mail with that number lies there, so the right one follows it.
        await CorrectAsync(documents[1].Id, ("BT-1", "RE-ABL-28"));
        await FileAsync(box);
        mails = await MailsAsync(box);
        Assert.Equal(3, mails.Count);
        Assert.StartsWith("Geändert: Rechnung RE-ABL-28 ·", mails[2].Message.Subject, StringComparison.Ordinal);
        Assert.Contains("Diese XRechnung ersetzt die E-Mail vom", mails[2].Message.TextBody, StringComparison.Ordinal);
    }

    [ImapFact]
    public async Task Another_number_of_the_one_that_goes_there_does_not_make_two_of_them()
    {
        var box = await BoxAsync();
        var xml = Sample("RE-ABL-31");
        await PostAsync(box, "Zweimal", ("a.xml", xml), ("b.xml", [.. xml, (byte)'\n']));
        var documents = await FetchAsync(box);
        await CorrectAsync(documents[0].Id, ("BT-1", "RE-ABL-31-NEU"));
        await FileAsync(box);
        Assert.StartsWith("Rechnung RE-ABL-31-NEU", Assert.Single(await MailsAsync(box)).Message.Subject, StringComparison.Ordinal);
        Assert.Equal(documents[0].Id, (await RowAsync(documents[1].Id)).CoveredById);
    }

    [ImapFact]
    public async Task A_number_that_was_read_wrongly_counts_no_more_when_the_printed_one_is_entered()
    {
        var box = await BoxAsync();
        var (made, _) = await app.CreateDocumentAsync("ABL-29");
        await PostAsync(box, "Beides", ("schluss.pdf", await PdfOfAsync(made.Id)), ("rechnung.xml", Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(Sample("RE-ABL-29")) + "\n")));
        var documents = await FetchAsync(box);
        var (paper, data) = (documents.Single(d => d.FileName == "schluss.pdf").Id, documents.Single(d => d.FileName == "rechnung.xml").Id);

        // a final invoice that names the other one: the reader took that number for its own
        await app.WithScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<ImDbContext>();
            var doc = await db.Invoice.SingleAsync(i => i.Id == paper);
            var extraction = await db.InvoiceExtraction.SingleAsync(e => e.Id == doc.CurrentExtractionId);
            var read = CoreJson.Deserialize<SemanticDocument>(extraction.SemanticJson);
            read.Fields["BT-1"] = new SemanticValue("RE-ABL-29", Confidence.Medium);
            (extraction.SemanticJson, doc.InvoiceNumber) = (CoreJson.Serialize(read), "RE-ABL-29");
            extraction.Text += "\nSchlussrechnung SR-29";
            await db.SaveChangesAsync();
        });
        await FileAsync(box);
        Assert.Equal(data, (await RowAsync(paper)).CoveredById);

        // One that is not printed there is a wish of the person, and the paper stays the one of the XML.
        await CorrectAsync(paper, ("BT-1", "INTERN-4711"));
        await FileAsync(box);
        Assert.Equal(data, (await RowAsync(paper)).CoveredById);
        await CorrectAsync(paper, ("BT-1", "SR-29"));
        await FileAsync(box);
        Assert.Null((await RowAsync(paper)).CoveredById);
        Assert.Equal(1, (await OverviewAsync(box)).Waiting);
    }

    [ImapFact]
    public async Task A_number_that_a_person_confirmed_makes_it_another_invoice()
    {
        var box = await BoxAsync();
        var (made, _) = await app.CreateDocumentAsync("ABL-25");
        await PostAsync(box, "Beides", ("scan.pdf", await PdfOfAsync(made.Id)), ("rechnung.xml", Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(Sample("RE-ABL-25")) + "\n")));
        var documents = await FetchAsync(box);
        var (paper, data) = (documents.Single(d => d.FileName == "scan.pdf").Id, documents.Single(d => d.FileName == "rechnung.xml").Id);

        // A bad scan of a final invoice: its own number is in doubt, and it names the number and the total of the other one.
        await app.WithScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<ImDbContext>();
            var doc = await db.Invoice.SingleAsync(i => i.Id == paper);
            var extraction = await db.InvoiceExtraction.SingleAsync(e => e.Id == doc.CurrentExtractionId);
            var read = CoreJson.Deserialize<SemanticDocument>(extraction.SemanticJson);
            read.Fields["BT-1"] = new SemanticValue("SR-7", Confidence.Low);
            (extraction.SemanticJson, doc.InvoiceNumber) = (CoreJson.Serialize(read), "SR-7");
            await db.SaveChangesAsync();
        });
        await FileAsync(box);
        Assert.Equal(data, (await RowAsync(paper)).CoveredById);
        await ConfirmAsync(paper);
        await FileAsync(box);
        Assert.Null((await RowAsync(paper)).CoveredById);
        Assert.Single(await MailsAsync(box));
        Assert.Equal(1, await IncompleteAsync(box));
    }

    [ImapFact]
    public async Task What_was_only_tried_out_and_removed_comes_when_it_is_sent_again()
    {
        var box = await BoxAsync();
        await PostAsync(box, "Probe", ("rechnung.xml", Sample("RE-ABL-26")));
        await DeleteAsync(Assert.Single(await FetchAsync(box)).Id); // deleted before it was put there: nothing comes
        await FileAsync(box);
        Assert.Empty(await MailsAsync(box));
        await PostAsync(box, "Noch eine Probe", ("rechnung.xml", Sample("RE-ABL-26")));
        var tried = Assert.Single(await FetchAsync(box)).Id;
        await FileAsync(box);
        Assert.Single(await MailsAsync(box));

        // only the document is removed: the mail still lies there and counts
        await DeleteAsync(tried);
        await PostAsync(box, "Zum dritten", ("rechnung.xml", Sample("RE-ABL-26")));
        var third = Assert.Single(await FetchAsync(box)).Id;
        await FileAsync(box);
        Assert.Single(await MailsAsync(box));
        Assert.Equal("Dieselbe XRechnung kam schon früher ins Postfach.", Assert.Single(await HistoryAsync(third)));

        // both are removed
        await DeleteAsync(third);
        await InMailboxAsync(box, async client =>
        {
            var folder = (await Mailbox.FindAsync(client, Folder, default))!;
            await folder.OpenAsync(FolderAccess.ReadWrite);
            await folder.AddFlagsAsync(0, MessageFlags.Deleted, true);
            await folder.ExpungeAsync();
            return 0;
        });
        await PostAsync(box, "Jetzt wirklich", ("rechnung.xml", Sample("RE-ABL-26")));
        Assert.Single(await FetchAsync(box));
        await FileAsync(box);
        Assert.Contains("Eine Rechnung mit dieser Nummer kam hier schon am ", Assert.Single(await MailsAsync(box)).Message.TextBody, StringComparison.Ordinal);
    }

    private Task<byte[]> PdfOfAsync(long invoice) => app.WithScopeAsync(async sp =>
    {
        var invoices = sp.GetRequiredService<InvoiceService>();
        var file = await invoices.GeneratePdfAsync((await invoices.LoadAsync(invoice))!.Doc);
        return await sp.GetRequiredService<FileStoreService>().ReadAllAsync(await sp.GetRequiredService<ImDbContext>().StoredFile.FirstAsync(f => f.Id == file.StoredFileId));
    });

    [ImapFact]
    public async Task The_same_file_again_waits_for_a_person_and_does_not_lie_there_twice()
    {
        var box = await BoxAsync();
        await PostAsync(box, "Einmal", ("rechnung.xml", Sample("RE-ABL-8")));
        await FetchAsync(box);
        await FileAsync(box);
        await PostAsync(box, "Noch einmal", ("rechnung.xml", Sample("RE-ABL-8")));
        var second = Assert.Single(await FetchAsync(box));
        await FileAsync(box);
        Assert.Single(await MailsAsync(box));
        Assert.Equal("Datei gibt es schon: bestätigen oder löschen.", Assert.Single((await OverviewAsync(box)).Next).Text);

        // it is said to lie there since the mail that does
        await ConfirmAsync(second.Id);
        await FileAsync(box);
        Assert.Equal(Assert.Single(await MailsAsync(box)).Message.Date.UtcDateTime, (await RowAsync(second.Id)).FiledDate);
        Assert.Equal(0, (await OverviewAsync(box)).Waiting);
    }

    // ------------------------------------------------------------------------------------------------ what waits for a person

    [ImapFact]
    public async Task What_an_XRechnung_still_needs_is_said_where_people_look()
    {
        var box = await BoxAsync();
        await PostAsync(box, "Factur-X", ("factur-x.xml", Incomplete("FX-ABL-9")));
        var doc = Assert.Single(await FetchAsync(box));
        Assert.False(doc.XRechnungReady);
        await ConfirmAsync(doc.Id);
        await FileAsync(box);
        Assert.Empty(await MailsAsync(box));
        Assert.Equal(1, await IncompleteAsync(box));

        using var admin = await AdminAsync();
        Assert.Contains("fehlt noch etwas, bevor", await AppFixture.TextAsync(admin, "/"), StringComparison.Ordinal);
        Assert.Contains("FX-ABL-9", await AppFixture.TextAsync(admin, "/Invoices?xrechnung=postfach"), StringComparison.Ordinal);
        Assert.Contains("FX-ABL-9", await AppFixture.TextAsync(admin, "/Invoices?xrechnung=angaben"), StringComparison.Ordinal);
        var page = await AppFixture.TextAsync(admin, $"/Admin/Intake/Edit?id={box.Id}");
        Assert.Contains("1 Beleg wartet noch", page, StringComparison.Ordinal);
        Assert.Contains("Für die XRechnung fehlen noch Angaben.", page, StringComparison.Ordinal);
        Assert.Contains($"/Invoices/XRechnung?id={doc.Id}", page, StringComparison.Ordinal);
        Assert.Contains("trennen? Die Belege bleiben. 1 XRechnung kommt dann nicht mehr ins Postfach.", page, StringComparison.Ordinal);
        var details = await AppFixture.TextAsync(admin, $"/Invoices/Details?id={doc.Id}");
        Assert.Contains("Es fehlen noch Angaben, bevor die XRechnung ins Postfach kommt.", details, StringComparison.Ordinal);
        Assert.DoesNotContain("die E-Mail im Postfach bleibt", details, StringComparison.Ordinal);

        // what was missing is entered: now it goes there by itself
        await CorrectAsync(doc.Id, [.. Missing]);
        await ConfirmAsync(doc.Id);
        await FileAsync(box);
        Assert.StartsWith("Rechnung FX-ABL-9", Assert.Single(await MailsAsync(box)).Message.Subject, StringComparison.Ordinal);
        Assert.Equal(0, await IncompleteAsync(box));
        details = await AppFixture.TextAsync(admin, $"/Invoices/Details?id={doc.Id}");
        Assert.Contains("die E-Mail im Postfach bleibt", details, StringComparison.Ordinal);
        Assert.DoesNotContain("Es fehlen noch Angaben", details, StringComparison.Ordinal);
        Assert.Contains("Ins Postfach gelegt", await AppFixture.TextAsync(admin, $"/Invoices/History?id={doc.Id}"), StringComparison.Ordinal);
    }

    [ImapFact]
    public async Task What_was_entered_once_is_there_on_the_next_mail_of_the_supplier()
    {
        static byte[] Of(string number) => Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(Incomplete(number)).Replace("Torréfaction Lumière SARL", "Rösterei Ablage SARL", StringComparison.Ordinal).Replace("FR32123456789", "FR40303265045", StringComparison.Ordinal));
        var box = await BoxAsync();
        await PostAsync(box, "Rechnung", ("rechnung.xml", Of("FX-ABL-20")));
        var first = Assert.Single(await FetchAsync(box));
        await CorrectAsync(first.Id, [.. Missing]);
        await FileAsync(box);

        await PostAsync(box, "Noch eine Rechnung", ("rechnung.xml", Of("FX-ABL-21")));
        Assert.True(Assert.Single(await FetchAsync(box)).XRechnungReady);
        await FileAsync(box);
        var mails = await MailsAsync(box);
        Assert.Equal(2, mails.Count);
        Assert.StartsWith("Rechnung FX-ABL-21", mails[1].Message.Subject, StringComparison.Ordinal);
        var xml = Encoding.UTF8.GetString(BytesOf(mails[1].Message, 0));
        Assert.Contains("eingang@kunde.example", xml, StringComparison.Ordinal);
        Assert.Contains("SERVICE-ACHATS", xml, StringComparison.Ordinal); // what this invoice says itself counts, whatever a person made of it on another one
    }

    /// <summary>What an XRechnung needs and the sample of Factur-X does not say.</summary>
    private static readonly (string Key, string? Value)[] Missing = [("BT-10", "04011000-12345-67"), ("BT-34", "rechnung@lieferant.example"), ("BT-34-scheme", "EM"), ("BT-49", "eingang@kunde.example"), ("BT-49-scheme", "EM"), ("BT-41", "Jana Petersen"), ("BT-42", "040 123456"), ("BT-43", "jana@lieferant.example")];

    // ------------------------------------------------------------------------------------------------ what goes wrong

    [ImapFact]
    public async Task A_run_that_was_cut_off_does_not_put_a_mail_there_twice()
    {
        var box = await BoxAsync();
        await PostAsync(box, "Rechnung", ("rechnung.xml", Sample("RE-ABL-10")));
        var doc = Assert.Single(await FetchAsync(box));
        await FileAsync(box);
        var hash = (await RowAsync(doc.Id)).FileHash;

        // as it is when the program ends after the mailbox took the mail and before that was written down
        Task ForgetAsync(int number) => app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().MailFiling.Where(f => f.InvoiceId == doc.Id).ExecuteUpdateAsync(s => s
            .SetProperty(f => f.Number, number).SetProperty(f => f.PendingHash, f => f.FileHash).SetProperty(f => f.FileHash, (string?)null).SetProperty(f => f.GeneratedFileId, (long?)null).SetProperty(f => f.FiledDate, (DateTime?)null)));
        await ForgetAsync(0);
        await FileAsync(box);
        Assert.Single(await MailsAsync(box));
        var row = await RowAsync(doc.Id);
        Assert.Equal((1, hash, null), (row.Number, row.FileHash, row.PendingHash));

        // the same, and the invoice is changed before the next run
        await ForgetAsync(0);
        await CorrectAsync(doc.Id, ("BT-10", "991-NEU-02"));
        await FileAsync(box);
        var mails = await MailsAsync(box);
        Assert.Equal(2, mails.Count);
        Assert.StartsWith("Geändert: ", mails[1].Message.Subject, StringComparison.Ordinal);
    }

    [ImapFact]
    public async Task The_folder_is_none_the_intake_works_with()
    {
        var box = await BoxAsync(file: "Posteingang");
        var check = await app.WithScopeAsync(async sp => await sp.GetRequiredService<IntakeService>().CheckAsync(await SourceAsync(box)));
        Assert.Equal((false, Mailbox.IsReadFrom), check);
        await PostAsync(box, "Rechnung", ("rechnung.xml", Sample("RE-ABL-11")));
        await FetchAsync(box);
        await FileAsync(box);
        Assert.Empty(await MailsAsync(box, "INBOX"));

        var source = await SourceAsync(box);
        Assert.Equal((false, Mailbox.IsReadFrom), (source.FilingOk, source.FilingStatus));
        Assert.NotNull(source.FilingNextDate);
        var said = (await CheckAsync())!;
        Assert.Equal(CheckLevel.Error, said.Level);
        Assert.Equal($"„Rechnungen“: {Mailbox.IsReadFrom}", said.Text);
        using var admin = await AdminAsync();
        Assert.Contains($"{Mailbox.IsReadFrom} Nächster Versuch um ", await AppFixture.TextAsync(admin, $"/Admin/Intake/Edit?id={box.Id}"), StringComparison.Ordinal);
        Assert.Contains("Rechnungen", await AppFixture.TextAsync(admin, "/Admin/Intake?status=ablage"), StringComparison.Ordinal);

        // switched off: nothing is wrong any more
        var off = await AppFixture.PostFormAsync(admin, $"/Admin/Intake/Edit?id={box.Id}", Form(box, files: false));
        Assert.Equal(HttpStatusCode.Redirect, off.StatusCode);
        Assert.Null((await SourceAsync(box)).FileFolder);
        Assert.True((await SourceAsync(box)).FilingOk);
    }

    [ImapFact]
    public async Task A_storage_that_is_away_is_no_try_of_the_document()
    {
        var box = await BoxAsync();
        await PostAsync(box, "Rechnung", ("rechnung.xml", Sample("RE-ABL-12")));
        var doc = Assert.Single(await FetchAsync(box));
        await app.WaitForQueueAsync();
        var files = Path.Combine(app.DataDir, "files");
        Directory.Move(files, files + "-weg");
        await File.WriteAllTextAsync(files, "kein Ordner");
        try
        {
            await FileAsync(box);
        }
        finally
        {
            File.Delete(files);
            Directory.Move(files + "-weg", files);
        }

        var row = await RowAsync(doc.Id);
        Assert.Equal((0, null, null), (row.Attempts, row.Message, row.FiledDate));
        Assert.True((await SourceAsync(box)).FilingOk);
        await FileAsync(box);
        Assert.Single(await MailsAsync(box));
    }

    /// <summary>Documents that came out of the mailbox of a server the tests play themselves.</summary>
    private async Task<(Box Box, List<InvoiceDocument> Documents)> StubbornAsync(StubbornMailServer server, params string[] numbers)
    {
        await app.EnsureAdminAsync();
        await ForgetOthersAsync();
        var id = await app.WithScopeAsync(async sp =>
        {
            var source = new IntakeSource
            {
                Name = "Stur", Kind = IntakeKind.Mailbox, Host = "127.0.0.1", Port = server.Port, Security = MailSecurity.None, UserName = "stur@example.test", FileFolder = Folder, IsEnabled = false,
                PasswordProtected = sp.GetRequiredService<SecretProtector>().Protect("egal"),
            };
            await sp.GetRequiredService<IntakeService>().SaveAsync(source);
            return source.Id;
        });
        await LeaveToTestAsync(id);
        var documents = new List<InvoiceDocument>();
        foreach (var number in numbers)
        {
            documents.Add(await CameAsync(id, number));
        }

        return (new Box("127.0.0.1", server.Port, "stur@example.test", id), documents);
    }

    /// <summary>A document as it comes out of a mail of its own.</summary>
    private async Task<InvoiceDocument> CameAsync(long source, string number)
    {
        var filing = new MailFiling { IntakeSourceId = source, MailId = -Random.Shared.Next(1, int.MaxValue), Subject = "Rechnung", Sender = "lieferant@example.test" };
        var added = await app.WithScopeAsync(async sp => (await sp.GetRequiredService<InvoiceService>().AddAsync(Sample(number), number + ".xml", InvoiceSource.Mail, null, default, filing)).Document.Id);
        return (await app.ProcessedAsync(added)).Document;
    }

    [DatabaseFact]
    public async Task One_mail_that_is_refused_does_not_hold_up_the_others()
    {
        await using var server = new StubbornMailServer { Answer = mail => mail.Contains("RE-STUR-1", StringComparison.Ordinal) ? "NO Virus found, see https://evil.example" : "OK" };
        var (box, documents) = await StubbornAsync(server, "RE-STUR-1", "RE-STUR-2", "RE-STUR-3");
        await FileAsync(box);

        Assert.Equal(2, server.Taken.Count);
        Assert.Equal(3, server.Offered); // the refused one is not offered again at once
        var row = await RowAsync(documents[0].Id);
        Assert.Equal((1, "Das Postfach nimmt die E-Mail nicht an: „Virus found, see https: //evil.example“"), (row.Attempts, row.Message));
        Assert.InRange(row.NextTryDate!.Value, DateTime.UtcNow.AddMinutes(4), DateTime.UtcNow.AddMinutes(6));
        Assert.True((await SourceAsync(box)).FilingOk);
        Assert.StartsWith(row.Message + " Nächster Versuch um ", Assert.Single((await OverviewAsync(box)).Next).Text, StringComparison.Ordinal);
        Assert.Equal(0, await IncompleteAsync(box)); // nobody has to do anything at the document

        // from the third try on the state of the system says it
        await app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().MailFiling.Where(f => f.Id == row.Id).ExecuteUpdateAsync(s => s.SetProperty(f => f.Attempts, 3)));
        var said = await CheckAsync();
        Assert.Equal((CheckLevel.Warning, "1 XRechnung kommt nicht ins Postfach."), (said!.Level, said.Text));

        // saving the settings tries it again at once
        await app.WithScopeAsync(async sp => await sp.GetRequiredService<IntakeService>().SaveAsync(await sp.GetRequiredService<ImDbContext>().IntakeSource.FirstAsync(s => s.Id == box.Id)));
        server.Answer = _ => "OK";
        await FileAsync(box);
        Assert.Equal(3, server.Taken.Count);
        Assert.Equal(0, (await RowAsync(documents[0].Id)).Attempts);
    }

    [DatabaseFact]
    public async Task One_document_whose_file_cannot_be_read_does_not_hold_up_the_others()
    {
        await using var server = new StubbornMailServer();
        var (box, documents) = await StubbornAsync(server, "RE-STUR-10", "RE-STUR-11");
        await app.WaitForQueueAsync();
        var (file, key) = await XRechnungOfAsync(documents[0].Id);
        var path = Path.Combine(app.DataDir, "files", key.Split(':')[1]);
        await using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            await FileAsync(box);
        }

        Assert.Contains("RE-STUR-11", Assert.Single(server.Taken), StringComparison.Ordinal);
        var row = await RowAsync(documents[0].Id);
        Assert.Equal((1, "Eine Datei des Belegs fehlt im Speicher oder ist nicht lesbar."), (row.Attempts, row.Message));
        Assert.True((await SourceAsync(box)).FilingOk);

        // half a file is none
        var whole = await File.ReadAllBytesAsync(path);
        await File.WriteAllBytesAsync(path, whole[..(whole.Length / 2)]);
        await TryAgainAsync(row);
        await FileAsync(box);
        row = await RowAsync(documents[0].Id);
        Assert.Equal((1, "Eine Datei des Belegs fehlt im Speicher oder ist nicht lesbar."), (row.Attempts, row.Message));
        await File.WriteAllBytesAsync(path, whole);

        // Nor does one that lies on a NAS nobody uses any more hold up another one, and it is said.
        await MoveToAsync("smb:" + key.Split(':')[1]);
        await CameAsync(box.Id, "RE-STUR-16");
        await TryAgainAsync(row);
        await FileAsync(box);
        Assert.Equal(2, server.Taken.Count);
        row = await RowAsync(documents[0].Id);
        Assert.Equal((1, "Eine Datei des Belegs liegt noch in einem Speicher, der nicht mehr erreichbar ist."), (row.Attempts, row.Message));

        await MoveToAsync(key);
        await TryAgainAsync(row);
        await FileAsync(box);
        Assert.Equal(3, server.Taken.Count);

        Task MoveToAsync(string to) => app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().StoredFile.Where(f => f.Id == file).ExecuteUpdateAsync(s => s.SetProperty(f => f.StorageKey, to)));
        Task TryAgainAsync(MailFiling of) => app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().MailFiling.Where(f => f.Id == of.Id).ExecuteUpdateAsync(s => s.SetProperty(f => f.Attempts, 0).SetProperty(f => f.NextTryDate, (DateTime?)null)));
    }

    private Task<(long Id, string Key)> XRechnungOfAsync(long invoice) => app.WithScopeAsync(async sp =>
    {
        var file = (await GeneratedFiles.CurrentXRechnung(sp.GetRequiredService<ImDbContext>()).Include(f => f.StoredFile).FirstAsync(f => f.InvoiceId == invoice)).StoredFile!;
        return (file.Id, file.StorageKey);
    });

    [DatabaseFact]
    public async Task An_invoice_no_PDF_view_can_be_made_of_comes_without_one()
    {
        await using var server = new StubbornMailServer();
        var (box, _) = await StubbornAsync(server);
        var filing = new MailFiling { IntakeSourceId = box.Id, MailId = -2, Subject = "Rechnung", Sender = "lieferant@example.test" };
        var name = string.Concat(Enumerable.Repeat("Nordlicht IT Gesellschaft für lange Namen ", 250));
        var bytes = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(Sample("RE-STUR-12")).Replace("Nordlicht IT GmbH", name.Trim(), StringComparison.Ordinal));
        var id = await app.WithScopeAsync(async sp => (await sp.GetRequiredService<InvoiceService>().AddAsync(bytes, "lang.xml", InvoiceSource.Mail, null, default, filing)).Document.Id);
        Assert.True(DocumentViews.IsDone((await app.ProcessedAsync(id)).Document));
        await FileAsync(box);
        var mail = MimeMessage.Load(new MemoryStream(Encoding.UTF8.GetBytes(Assert.Single(server.Taken))));
        Assert.Contains("Eine Ansicht als PDF gibt es nicht.", mail.TextBody, StringComparison.Ordinal);
        Assert.Single(mail.Attachments);
    }

    [DatabaseFact]
    public async Task A_mail_that_was_taken_although_the_connection_broke_does_not_come_twice()
    {
        await using var server = new StubbornMailServer { Answer = mail => mail.Contains("RE-STUR-13", StringComparison.Ordinal) ? "" : "OK" };
        var (box, documents) = await StubbornAsync(server, "RE-STUR-13", "RE-STUR-14");
        await FileAsync(box);
        Assert.Equal((2, 2), (server.Taken.Count, server.Offered));
        Assert.NotNull((await RowAsync(documents[0].Id)).FiledDate);
        Assert.True((await SourceAsync(box)).FilingOk);
    }

    [DatabaseFact]
    public async Task Only_the_mails_that_were_asked_for_are_fetched()
    {
        await using var server = new StubbornMailServer();
        var (box, _) = await StubbornAsync(server);
        var mail = new MimeMessage { Subject = "Rechnung" };
        mail.From.Add(MailboxAddress.Parse("lieferant@example.test"));
        var body = new BodyBuilder { TextBody = "Anbei." };
        body.Attachments.Add("rechnung.xml", Sample("RE-STUR-15"));
        mail.Body = body.ToMessageBody();
        using (var text = new MemoryStream())
        {
            await mail.WriteToAsync(text);
            server.Inbox.Add(Encoding.UTF8.GetString(text.ToArray()));
        }

        await FetchAsync(box);
        var items = await app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().IntakeItem.Where(i => i.IntakeSourceId == box.Id).ToListAsync());
        Assert.Equal(("Rechnung", IntakeState.Taken), (Assert.Single(items).Name, items[0].State));
    }

    [DatabaseFact]
    public async Task A_mailbox_that_refuses_everything_is_asked_twice_and_named()
    {
        await using var server = new StubbornMailServer { Answer = _ => "NO not today" };
        var (box, documents) = await StubbornAsync(server, "RE-STUR-4", "RE-STUR-5", "RE-STUR-6", "RE-STUR-7");
        await RunDueAsync(box);

        Assert.Equal(2, server.Offered);
        var source = await SourceAsync(box);
        Assert.Equal((false, "Das Postfach nimmt die E-Mail nicht an: „not today“", 1), (source.FilingOk, source.FilingStatus, source.FilingAttempts));
        await app.WithScopeAsync(sp => sp.GetRequiredService<MailFilingService>().RunDueAsync());
        Assert.Equal(2, server.Offered);

        // the page names the next try of an invoice, and when nobody wants one there any more nothing is wrong
        foreach (var doc in documents.Skip(2))
        {
            await DeleteAsync(doc.Id);
        }

        await RunDueAsync(box);
        source = await SourceAsync(box);
        Assert.False(source.FilingOk);
        Assert.InRange((await OverviewAsync(box)).NextTry!.Value, DateTime.UtcNow.AddMinutes(4), DateTime.UtcNow.AddMinutes(6));
        Assert.Equal(2, server.Offered);

        // One more that is refused alone does not make it a mailbox that works.
        await CameAsync(box.Id, "RE-STUR-18");
        await app.WithScopeAsync(sp => sp.GetRequiredService<MailFilingService>().RunDueAsync());
        Assert.Equal(3, server.Offered);
        Assert.False((await SourceAsync(box)).FilingOk);

        // Another one does not wait for them: they may be what the mailbox does not like.
        server.Answer = mail => mail.Contains("RE-STUR-17", StringComparison.Ordinal) ? "OK" : "NO not today";
        await CameAsync(box.Id, "RE-STUR-17");
        await app.WithScopeAsync(sp => sp.GetRequiredService<MailFilingService>().RunDueAsync());
        Assert.Contains("RE-STUR-17", Assert.Single(server.Taken), StringComparison.Ordinal);
        Assert.True((await SourceAsync(box)).FilingOk);
        await DeleteAsync(documents[0].Id);
        await DeleteAsync(documents[1].Id);
        await RunDueAsync(box);
        Assert.True((await SourceAsync(box)).FilingOk);
    }

    [DatabaseFact]
    public async Task A_mail_that_breaks_the_connection_comes_last_the_next_time()
    {
        await using var server = new StubbornMailServer { Answer = mail => mail.Contains("RE-STUR-8", StringComparison.Ordinal) ? null : "OK" };
        var (box, documents) = await StubbornAsync(server, "RE-STUR-8", "RE-STUR-9");
        await RunDueAsync(box);
        Assert.False((await SourceAsync(box)).FilingOk);
        Assert.Equal(1, (await RowAsync(documents[0].Id)).Attempts);
        Assert.Equal(0, (await RowAsync(documents[1].Id)).Attempts);

        await FileAsync(box);
        Assert.Contains("RE-STUR-9", Assert.Single(server.Taken), StringComparison.Ordinal);
        Assert.True((await SourceAsync(box)).FilingOk);
    }

    [DatabaseFact]
    public async Task An_XRechnung_that_would_leave_something_out_is_made_by_a_person()
    {
        await using var server = new StubbornMailServer();
        var config = app.Services.GetRequiredService<ConfigStore>();
        config.Update(c => c.Processing.XRechnungSyntax = XRechnungSyntaxChoice.Cii);
        try
        {
            var (box, _) = await StubbornAsync(server);
            var filing = new MailFiling { IntakeSourceId = box.Id, MailId = -1, Subject = "Rechnung", Sender = "lieferant@example.test" };
            var id = await app.WithScopeAsync(async sp => (await sp.GetRequiredService<InvoiceService>().AddAsync(Core.Samples.Bytes("xrechnung/sub-lines-ubl.xml"), "unterpositionen.xml", InvoiceSource.Mail, null, default, filing)).Document.Id);
            var doc = (await app.ProcessedAsync(id)).Document;
            if (!DocumentViews.IsDone(doc))
            {
                await ConfirmAsync(id);
            }

            // The mailbox did not take it at first. The original is an XRechnung in the other syntax and counts as one; without it the XRechnung has to be made.
            await app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().MailFiling.Where(f => f.InvoiceId == id)
                .ExecuteUpdateAsync(s => s.SetProperty(f => f.Attempts, 1).SetProperty(f => f.Message, "Nein").SetProperty(f => f.NextTryDate, DateTime.UtcNow.AddMinutes(-1))));
            await CorrectAsync(id, ("BT-10", "991-NEU-03"));
            await FileAsync(box);
            Assert.Empty(server.Taken);
            Assert.Equal(1, await IncompleteAsync(box));
            Assert.Equal("Die XRechnung wäre nicht vollständig: selbst erstellen.", Assert.Single((await OverviewAsync(box)).Next).Text);

            await OnDocumentAsync(id, (invoices, one) => invoices.GenerateXRechnungAsync(one, null));
            await FileAsync(box);
            var mail = MimeMessage.Load(new MemoryStream(Encoding.UTF8.GetBytes(Assert.Single(server.Taken))));
            Assert.Contains("Nicht enthalten: Unterposition 1", mail.TextBody, StringComparison.Ordinal);
            Assert.Equal(0, await IncompleteAsync(box));
        }
        finally
        {
            config.Update(c => c.Processing.XRechnungSyntax = XRechnungSyntaxChoice.Auto);
        }
    }

    [ImapFact]
    public async Task After_a_backup_was_restored_what_lies_there_already_is_found()
    {
        var box = await BoxAsync(done: null);
        await PostAsync(box, "Vor zehn Tagen", ("rechnung.xml", Sample("RE-ABL-22")));
        var doc = Assert.Single(await FetchAsync(box));
        await FileAsync(box);

        // The mail was put there ten days ago; InvoiceMesh knows nothing of it, and its original is unread again.
        await InMailboxAsync(box, async client =>
        {
            var folder = (await Mailbox.FindAsync(client, Folder, default))!;
            await folder.OpenAsync(FolderAccess.ReadWrite);
            var mail = await folder.GetMessageAsync(0);
            await folder.AppendAsync(new AppendRequest(mail, MessageFlags.Seen, DateTimeOffset.UtcNow.AddDays(-10)));
            await folder.AddFlagsAsync(0, MessageFlags.Deleted, true);
            await folder.ExpungeAsync();
            await client.Inbox.OpenAsync(FolderAccess.ReadWrite);
            var original = await client.Inbox.GetMessageAsync(0);
            original.Date = DateTimeOffset.UtcNow.AddDays(-10);
            await client.Inbox.AppendAsync(new AppendRequest(original, MessageFlags.None));
            return 0;
        });
        await app.WithScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<ImDbContext>();
            await db.MailFiling.ExecuteDeleteAsync();
            await db.IntakeItem.ExecuteDeleteAsync();
        });
        await DeleteAsync(doc.Id);
        var again = Assert.Single(await FetchAsync(box));
        await ConfirmAsync(again.Id);
        await FileAsync(box);
        Assert.Single(await MailsAsync(box));
        Assert.NotNull((await RowAsync(again.Id)).FiledDate);
    }

    [ImapFact]
    public async Task What_somebody_redirects_here_from_another_mailbox_is_an_invoice_like_any_other()
    {
        var box = await BoxAsync();
        await PostAsync(box, "Rechnung", ("rechnung.xml", Sample("RE-ABL-23")));
        await FetchAsync(box);
        await FileAsync(box);
        var filed = Assert.Single(await MailsAsync(box)).Message;
        filed.To.Clear();
        filed.To.Add(MailboxAddress.Parse("rechnungen@schwesterfirma.example"));
        await InMailboxAsync(box, async client =>
        {
            await client.Inbox.AppendAsync(new AppendRequest(filed, MessageFlags.None));
            return 0;
        });
        Assert.Equal(2, (await FetchAsync(box)).Count); // the XML and its PDF view
    }

    // ------------------------------------------------------------------------------------------------ the settings

    private static Dictionary<string, string> Form(Box box, bool files = true, string folder = Folder, string done = "Verarbeitet") => new()
    {
        ["Input.Name"] = "Rechnungen", ["Input.IsEnabled"] = "false", ["Input.IntervalMinutes"] = "15", ["Input.UserName"] = box.Address, ["Input.Password"] = "egal", ["Input.Host"] = box.Host,
        ["Input.Port"] = box.Port.ToString(System.Globalization.CultureInfo.InvariantCulture), ["Input.Security"] = "None", ["Input.MailFolder"] = "", ["Input.Done"] = "move", ["Input.DoneFolder"] = done,
        ["Input.Files"] = files ? "true" : "false", ["Input.FileFolder"] = folder,
    };

    [ImapFact]
    public async Task The_folder_is_set_beside_the_mailbox()
    {
        var box = await BoxAsync(file: null);
        using var admin = await AdminAsync();
        var url = $"/Admin/Intake/Edit?id={box.Id}";
        var page = await AppFixture.TextAsync(admin, url);
        Assert.Contains("Ordner für fertige XRechnungen", page, StringComparison.Ordinal);
        Assert.Contains("Gilt für E-Mails, die ab jetzt abgeholt werden.", page, StringComparison.Ordinal);

        async Task<string> RefusedAsync(string folder, string done = "Verarbeitet")
        {
            var answer = await AppFixture.PostFormAsync(admin, url, Form(box, folder: folder, done: done));
            Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
            Assert.Null((await SourceAsync(box)).FileFolder);
            return await AppFixture.TextAsync(answer);
        }

        Assert.Contains("Gib den Namen des Ordners ein.", await RefusedAsync(""), StringComparison.Ordinal);
        Assert.Contains(Mailbox.IsReadFrom, await RefusedAsync("inbox"), StringComparison.Ordinal);
        Assert.Contains(Mailbox.IsForDone, await RefusedAsync("/processed", "Processed"), StringComparison.Ordinal);

        var saved = await AppFixture.PostFormAsync(admin, url, Form(box));
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        Assert.Equal(Folder, (await SourceAsync(box)).FileFolder);
        page = await AppFixture.TextAsync(admin, url);
        Assert.Contains("Abgeholt wird nichts mehr, fertige XRechnungen kommen weiter ins Postfach.", page, StringComparison.Ordinal);
        Assert.Contains("Noch nichts.", page, StringComparison.Ordinal);

        var tested = await AppFixture.PostFormAsync(admin, url, Form(box), url + "&handler=Test");
        Assert.Contains("Der Ordner „Processed“ wird mit der ersten XRechnung angelegt.", await AppFixture.TextAsync(tested), StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------------ a server with folders below the inbox and little room

    [DovecotFact]
    public async Task The_folder_is_found_and_made_where_the_server_has_its_folders()
    {
        var box = await BoxAsync("/Rechnungen/Fertig", "Verarbeitet", dovecot: true);
        await PostAsync(box, "Rechnung", ("rechnung.xml", Sample("RE-ABL-13")));
        Assert.Single(await FetchAsync(box));
        await FileAsync(box);
        Assert.Single(await MailsAsync(box, "INBOX.Rechnungen.Fertig"));
        Assert.Single(await MailsAsync(box, "Verarbeitet"));
        Assert.Equal(["INBOX.Rechnungen", "INBOX.Rechnungen.Fertig", "INBOX.Verarbeitet"], await InMailboxAsync(box, async client =>
            (await client.GetFoldersAsync(client.PersonalNamespaces[0], StatusItems.None, true)).Select(f => f.FullName).Where(n => n != "INBOX").Order(StringComparer.Ordinal).ToList()));
        var check = await app.WithScopeAsync(async sp => await sp.GetRequiredService<IntakeService>().CheckAsync(await SourceAsync(box)));
        Assert.Equal((true, "Verbunden, keine ungelesene E-Mail. Der Ordner „INBOX/Rechnungen/Fertig“ ist da."), check);
    }

    [DovecotFact]
    public async Task A_mailbox_that_is_full_is_named_and_gets_everything_when_there_is_room()
    {
        var box = await BoxAsync(dovecot: true);
        await PostAsync(box, "Eins", ("eins.xml", Sample("RE-ABL-14")));
        await PostAsync(box, "Zwei", ("zwei.xml", Sample("RE-ABL-15")));
        await FetchAsync(box);
        await InMailboxAsync(box, async client =>
        {
            // First the big ones, then as many small ones as there is room for.
            foreach (var size in new[] { 9_000_000, 3_000_000, 1_000_000, 300_000, 100_000, 30_000, 10_000, 3_000 })
            {
                try
                {
                    for (var i = 0; i < 40; i++)
                    {
                        var message = new MimeMessage { Subject = "Ballast", Body = new MimePart("application", "octet-stream") { Content = new MimeContent(new MemoryStream(new byte[size * 7 / 10])), ContentTransferEncoding = ContentEncoding.Base64 } };
                        await client.Inbox.AppendAsync(new AppendRequest(message, MessageFlags.Seen));
                    }
                }
                catch (ImapCommandException)
                {
                    // full for this size
                }
            }

            return 0;
        });
        await FileAsync(box);

        var source = await SourceAsync(box);
        Assert.Equal((false, "Das Postfach ist voll."), (source.FilingOk, source.FilingStatus));
        Assert.Equal(2, (await OverviewAsync(box)).Waiting);
        var before = source.FilingAttempts;
        await app.WithScopeAsync(sp => sp.GetRequiredService<MailFilingService>().RunDueAsync());
        Assert.Equal(before, (await SourceAsync(box)).FilingAttempts); // it is not asked again at once

        await InMailboxAsync(box, async client =>
        {
            await client.Inbox.OpenAsync(FolderAccess.ReadWrite);
            await client.Inbox.AddFlagsAsync(await client.Inbox.SearchAsync(MailKit.Search.SearchQuery.SubjectContains("Ballast")), MessageFlags.Deleted, true);
            await client.Inbox.ExpungeAsync();
            return 0;
        });
        await FileAsync(box);
        Assert.Equal(2, (await MailsAsync(box)).Count);
        Assert.True((await SourceAsync(box)).FilingOk);
    }
}
