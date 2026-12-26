using InvoiceMesh.Core.Extraction;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Automation;
using MimeKit;

namespace InvoiceMesh.Tests.Web;

/// <summary>The mail that brings a finished XRechnung back into a mailbox, and the names of folders as people write them.</summary>
public sealed class FilingMailTests
{
    private static readonly string Hash = new('a', 64);

    private static readonly DateTime Now = new(2026, 12, 26, 10, 0, 0, DateTimeKind.Utc);

    private static FiledInvoice Invoice(InvoiceDocument? doc = null, MailFiling? filing = null, string? mailbox = "rechnungen@firma.example", params string[] notes) => new(
        new FinishedInvoice(
            doc ?? new InvoiceDocument { InvoiceNumber = "RE-1", SellerName = "Muster GmbH", GrossTotal = 1190m, Currency = "EUR", TypeCode = "380", InvoiceDate = new DateOnly(2026, 12, 1) }, 7, Hash,
            new FinishedFile("RE-1.xrechnung-ubl.xml", "application/xml", "<a>\n</a>"u8.ToArray()), new FinishedFile("RE-1.original.pdf", "application/pdf", [1, 2, 3]), notes),
        filing ?? new MailFiling { Sender = "buchhaltung@muster.example", Subject = "Ihre Rechnung", SentDate = Now.AddHours(-1) }, mailbox, null, null);

    [Fact]
    public void The_mail_names_the_invoice_and_has_both_files()
    {
        var mail = FilingMail.Of(Invoice(notes: "Automatisch übernommen, noch von niemandem bestätigt."), FilingMail.IdOf(1, Hash), Now);

        Assert.Equal("Rechnung RE-1 · Muster GmbH · 1.190,00 €", mail.Subject);
        Assert.Equal("InvoiceMesh", mail.From.Mailboxes.Single().Name);
        Assert.Equal("rechnungen@firma.example", mail.To.Mailboxes.Single().Address);
        Assert.StartsWith("Die XRechnung ist fertig.\nAutomatisch übernommen, noch von niemandem bestätigt.\n\nRechnungsnummer: RE-1\n", mail.TextBody!.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Contains("Zum Buchen: RE-1.xrechnung-ubl.xml", mail.TextBody, StringComparison.Ordinal);
        Assert.Contains("Zum Ansehen: RE-1.original.pdf", mail.TextBody, StringComparison.Ordinal);
        Assert.Contains("Gekommen mit der E-Mail „Ihre Rechnung“ von buchhaltung@muster.example vom ", mail.TextBody, StringComparison.Ordinal);
        Assert.DoesNotContain("In InvoiceMesh öffnen", mail.TextBody, StringComparison.Ordinal);
        Assert.Equal(["RE-1.xrechnung-ubl.xml", "RE-1.original.pdf"], mail.Attachments.OfType<MimePart>().Select(a => a.FileName));
        Assert.Equal("application/xml", mail.Attachments.First().ContentType.MimeType);
    }

    [Fact]
    public void An_answer_stays_in_the_house_and_no_mail_is_folded_into_another()
    {
        var mail = FilingMail.Of(Invoice(), FilingMail.IdOf(1, Hash), Now);

        Assert.Equal("rechnungen@firma.example", mail.ReplyTo.Mailboxes.Single().Address);
        Assert.Null(mail.InReplyTo);
        Assert.Empty(mail.References);

        // The user name of a mailbox need not be an address.
        var other = FilingMail.Of(Invoice(mailbox: "DOMAIN\\rechnungen"), FilingMail.IdOf(1, Hash), Now);
        Assert.Empty(other.To);
        Assert.Empty(other.ReplyTo);
    }

    [Fact]
    public void The_files_arrive_byte_for_byte()
    {
        using var wire = new MemoryStream();
        var options = FormatOptions.Default.Clone();
        options.NewLineFormat = NewLineFormat.Dos;
        FilingMail.Of(Invoice(), FilingMail.IdOf(1, Hash), Now).WriteTo(options, wire);
        wire.Position = 0;
        var part = MimeMessage.Load(wire).Attachments.OfType<MimePart>().First();
        using var content = new MemoryStream();
        part.Content!.DecodeTo(content);
        Assert.Equal("<a>\n</a>"u8.ToArray(), content.ToArray());
    }

    [Fact]
    public void Without_a_view_the_XRechnung_comes_alone()
    {
        var invoice = Invoice();
        var mail = FilingMail.Of(invoice with { Finished = invoice.Finished with { Readable = null }, Earlier = Now }, FilingMail.IdOf(1, Hash), Now);
        Assert.Equal(["RE-1.xrechnung-ubl.xml"], mail.Attachments.OfType<MimePart>().Select(a => a.FileName));
        Assert.Contains("Eine Ansicht als PDF gibt es nicht. Du findest die Rechnung in InvoiceMesh.", mail.TextBody, StringComparison.Ordinal);
        Assert.Contains("Eine Rechnung mit dieser Nummer kam hier schon am 26.12.2026 an.", mail.TextBody, StringComparison.Ordinal);
        Assert.True(FilingMail.IsOf(mail.MessageId!, Hash));
        Assert.False(FilingMail.IsOf(mail.MessageId!, new string('b', 64)));
    }

    [Fact]
    public void A_changed_invoice_says_what_it_replaces()
    {
        var mail = FilingMail.Of(Invoice(filing: new MailFiling { Sender = "a@b.example", Subject = "x", FiledDate = Now, Number = 1 }), FilingMail.IdOf(2, Hash), Now);
        Assert.StartsWith("Geändert: Rechnung RE-1", mail.Subject, StringComparison.Ordinal);
        Assert.StartsWith("Diese XRechnung ersetzt die E-Mail vom ", mail.TextBody, StringComparison.Ordinal);
    }

    [Fact]
    public void What_does_not_fit_is_left_out_and_said()
    {
        var mail = FilingMail.Of(Invoice(), FilingMail.IdOf(1, Hash), Now, withReadable: false);
        Assert.Single(mail.Attachments);
        Assert.Contains("Das Original ist zu groß für dieses Postfach.", mail.TextBody, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("380", "Rechnung RE-1")]
    [InlineData("381", "Gutschrift RE-1")]
    [InlineData("396", "Gutschrift RE-1")]
    [InlineData("384", "Korrekturrechnung RE-1")]
    [InlineData(null, "Rechnung RE-1")]
    public void The_subject_says_what_it_is(string? type, string expected)
        => Assert.StartsWith(expected, FilingMail.SubjectOf(new InvoiceDocument { InvoiceNumber = "RE-1", TypeCode = type }, false), StringComparison.Ordinal);

    [Fact]
    public void Text_of_strangers_stays_text()
    {
        var mail = FilingMail.Of(Invoice(new InvoiceDocument { InvoiceNumber = "RE\u202E-1\r\nBcc: x@y.example", SellerName = "Böse https://evil.example www.evil.example\nBetrag: 1,00 €", GrossTotal = 5m, Currency = "EUR" }), FilingMail.IdOf(1, Hash), Now);

        Assert.Equal("Rechnung RE-1 Bcc: x@y.example · Böse https: //evil.example www evil.example Betrag: 1,00 € · 5,00 €", mail.Subject);
        Assert.Empty(mail.Bcc);
        Assert.Single(mail.TextBody!.ReplaceLineEndings("\n").Split('\n'), l => l.StartsWith("Betrag:", StringComparison.Ordinal));
        Assert.DoesNotContain("://", mail.TextBody, StringComparison.Ordinal);
    }

    [Fact]
    public void Its_own_mails_are_recognised()
    {
        var id = FilingMail.IdOf(3, Hash);
        Assert.Equal($"invoicemesh.3.{Hash[..32]}@invoicemesh.local", id);
        Assert.True(FilingMail.IsOwn(id));
        Assert.True(FilingMail.IsOwn($"<{id.ToUpperInvariant()}>"));
        Assert.False(FilingMail.IsOwn("abc@muster.example"));
        Assert.False(FilingMail.IsOwn(null));
    }

    // ------------------------------------------------------------------------------------------------ folders

    [Theory]
    [InlineData("Processed", "INBOX", '.', false, "Processed")] // the prefix of the server is left out
    [InlineData("INBOX.Processed", "INBOX", '.', false, "Processed")]
    [InlineData("INBOX/Processed", "INBOX", '.', false, "Processed")]
    [InlineData("/Processed", "INBOX", '.', false, "Processed")]
    [InlineData("INBOX", "INBOX", '.', true, "")]
    [InlineData("/Processed", "", '/', false, "Processed")]
    [InlineData("INBOX/Processed", "", '/', true, "Processed")]
    [InlineData("Posteingang/Processed", "", '/', true, "Processed")]
    [InlineData("\\Rechnungen\\Fertig\\", "", '.', false, "Rechnungen|Fertig")]
    [InlineData("Rechnungen/2026", "", '\0', false, "Rechnungen|2026")]
    [InlineData("a.b", "", '/', false, "a.b")]
    public void A_folder_is_found_the_way_people_write_it(string name, string root, char separator, bool fromInbox, string path)
    {
        var split = Mailbox.Split(name, root, separator);
        Assert.Equal(fromInbox, split.FromInbox);
        Assert.Equal(path, string.Join('|', split.Path));
    }

    [Theory]
    [InlineData("Processed", "/processed/", true)]
    [InlineData("INBOX", "Posteingang", true)]
    [InlineData("inbox", "INBOX", true)]
    [InlineData("Processed", "Verarbeitet", false)]
    [InlineData("", "INBOX", false)]
    public void Two_names_of_one_folder_are_seen(string a, string b, bool same) => Assert.Equal(same, Mailbox.AreSame(a, b));

    // ------------------------------------------------------------------------------------------------ the same invoice twice

    private const string Page = "Muster GmbH, Musterstraße 1, 12345 Musterstadt. Rechnung Nr. RE 2026/08 vom 01.12.2026. Beratung im November, 10 Stunden zu je 100,00 EUR. Zu zahlen: 1.190,00 EUR bis zum 15.12.2026.";

    [Fact]
    public void A_text_is_the_invoice_only_when_number_and_total_stand_in_it()
    {
        Assert.True(HybridCheck.IsTextOf("RE-2026-08", 1190m, Page));
        Assert.True(HybridCheck.IsTextOf("RE-2026-08", -1190m, Page));
        Assert.False(HybridCheck.IsTextOf("RE-2026-09", 1190m, Page));
        Assert.False(HybridCheck.IsTextOf("RE-2026-08", 1191m, Page));
        Assert.False(HybridCheck.IsTextOf(null, 1190m, Page));
        Assert.False(HybridCheck.IsTextOf("RE-2026-08", null, Page));
        Assert.False(HybridCheck.IsTextOf("RE-2026-08", 1190m, "RE-2026-08 1.190,00"));
        Assert.True(HybridCheck.IsSameNumber("RE-2026-08", "re 2026/08"));
        Assert.False(HybridCheck.IsSameNumber(null, null));
        Assert.False(HybridCheck.IsSameNumber("-", "/"));
    }
}
