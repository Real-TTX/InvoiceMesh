using System.Net;
using System.Text.RegularExpressions;
using InvoiceMesh.Core.Semantics;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Documents;
using InvoiceMesh.Services.Suppliers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace InvoiceMesh.Tests.Integration;

/// <summary>What a person entered for one invoice of a supplier is there by itself on the next one, and only where it certainly belongs.</summary>
[Collection(IntegrationCollection.Name)]
public sealed partial class SupplierMemoryTests(AppFixture app) : IClassFixture<AppFixture>
{
    private static int _number = 100;

    [GeneratedRegex("<input([^>]*)>|<textarea[^>]*name=\"([^\"]+)\"[^>]*>([^<]*)</textarea>")]
    private static partial Regex Inputs { get; }

    /// <summary>A supplier of its own for every test, so that none completes the documents of another one.</summary>
    private sealed record Sender(string Name, string VatId, string Account = "DE75 5121 0800 1245 1261 99", string Buyer = "Hansen & Söhne KG", string BuyerStreet = "Am Markt 3", string BuyerLabel = "Rechnungsempfänger\n", string Place = "80331 München", string Unit = " Stk", string Note = "", bool HasAddress = true)
    {
        private static readonly string[] Names = "Ahorn Birke Coden Distel Efeu Farn Ginster Hasel Iris Jasmin Kiefer Linde Mohn Nelke Olive Primel Quitte Rose Salbei Tanne Ulme Veilchen Weide Zeder Akazie Buche Dahlie Erle Fichte Goldregen Hopfen Kastanie Lavendel Melisse Narzisse Pappel Raps Schlehe Tulpe Wacholder Zypresse Arnika Borretsch Calla Eibe Lupine Malve Minze Mistel Robinie Sanddorn Thymian Vergissmeinnicht Zitrone Enzian Hibiskus".Split(' ');

        private static int _next;

        public static Sender New()
        {
            var n = Interlocked.Increment(ref _next);
            return new Sender($"Papierladen {Names[n - 1]} GmbH", VatOf(30_000_000 + (n * 37)));
        }

        /// <summary>Another company of the same group: its number, address and account.</summary>
        public Sender Sister => this with { Name = Name.Replace("Papierladen", "Großhandel Südwind").Replace("GmbH", "AG") };

        /// <summary>A VAT id with its check digit, of nobody.</summary>
        private static string VatOf(int number)
        {
            var (digits, product) = ($"{number}", 10);
            foreach (var d in digits)
            {
                var sum = (d - '0' + product) % 10;
                product = 2 * (sum == 0 ? 10 : sum) % 11;
            }

            digits += (11 - product) % 10;
            return $"DE {digits[..3]} {digits[3..6]} {digits[6..]}";
        }

        public string Paper(string number) => $"{(Name.Length == 0 ? "" : $"{Name}\n")}{(HasAddress ? $"Lindenallee 7\n{Place}\n" : "")}{BuyerLabel}{Buyer}\n{BuyerStreet}\n24103 Kiel\nRechnungsnummer: {number}\nRechnungsdatum: 01.12.2026\nZahlbar bis: 31.12.2026\n"
            + $"Pos   Bezeichnung   Menge   Einzelpreis   Betrag\n1   Kopierpapier   10{Unit}   4,50 €   45,00 €\n2   Ordner   2{Unit}   27,50 €   55,00 €\n3   Locher   1{Unit}   20,00 €   20,00 €\n"
            + $"Nettobetrag   120,00 €\nzzgl. 19 % MwSt.   22,80 €\nGesamtbetrag   142,80 €\nIBAN: {Account}\n{(VatId.Length == 0 ? "" : $"USt-IdNr.: {VatId}")}{Note}";
    }

    private static readonly Dictionary<string, string> Answers = new()
    {
        ["BT-10"] = "K-1", ["BT-34"] = "rechnung@papier.example", ["BT-34-scheme"] = "EM", ["BT-49"] = "eingang@hansen.example", ["BT-49-scheme"] = "EM", ["BT-55"] = "DE", ["BT-41"] = "Anna Probe", ["BT-42"] = "+49 89 1", ["BT-43"] = "anna@papier.example",
    };

    private async Task<HttpClient> SignInAsync()
    {
        await app.EnsureAdminAsync();
        var client = app.NewClient();
        await AppFixture.LoginAsync(client, "admin@example.com", "Start12345");
        return client;
    }

    private async Task<long> AddAsync(Sender sender)
    {
        var number = $"M-{Interlocked.Increment(ref _number)}";
        var id = await app.WithScopeAsync(async sp => (await sp.GetRequiredService<InvoiceService>().AddAsync(DemoData.TextPdf(sender.Paper(number)), $"{number}.pdf")).Document.Id);
        await app.ProcessedAsync(id);
        return id;
    }

    private Task<InvoiceContext> LoadAsync(long id) => app.WithScopeAsync(async sp => (await sp.GetRequiredService<InvoiceService>().LoadAsync(id))!);

    private static List<InvoiceCorrection> FilledIn(InvoiceContext ctx) => [.. ctx.ActiveCorrections(CorrectionScope.Source).Where(c => c.FilledFor is not null)];

    /// <summary>What the form proposes, by term.</summary>
    private Task<Dictionary<string, string?>> ProposalsAsync(long id) => app.WithScopeAsync(async sp =>
    {
        var invoices = sp.GetRequiredService<InvoiceService>();
        var form = await invoices.XRechnungFormAsync((await invoices.LoadAsync(id))!);
        return form.Gaps.Values.ToDictionary(g => g.Keys[0], g => g.Proposal);
    });

    /// <summary>Sends the form of a page as a browser does: every field as it stands there, with what the person typed into it.</summary>
    private static Task<HttpResponseMessage> SubmitAsync(HttpClient client, string url, string html, Func<string, string?> typed)
    {
        var main = html.IndexOf("mat-main", StringComparison.Ordinal);
        var form = html[html.IndexOf("<form", main, StringComparison.Ordinal)..];
        List<KeyValuePair<string, string>> body = [];
        foreach (Match m in Inputs.Matches(form[..form.IndexOf("</form>", StringComparison.Ordinal)]))
        {
            var tag = m.Groups[1].Value;
            var name = m.Groups[2].Success ? m.Groups[2].Value : Regex.Match(tag, "name=\"([^\"]+)\"").Groups[1].Value;
            var value = m.Groups[2].Success ? m.Groups[3].Value : Regex.Match(tag, "value=\"([^\"]*)\"").Groups[1].Value;
            var isOff = tag.Contains("type=\"checkbox\"", StringComparison.Ordinal) && (typed(name) is { } t ? t != "true" : !tag.Contains(" checked", StringComparison.Ordinal));
            if (name.Length > 0 && !isOff)
            {
                body.Add(new(WebUtility.HtmlDecode(name), tag.Contains("type=\"hidden\"", StringComparison.Ordinal) || tag.Contains("type=\"checkbox\"", StringComparison.Ordinal) ? WebUtility.HtmlDecode(value) : typed(name) ?? WebUtility.HtmlDecode(value)));
            }
        }

        return client.PostAsync(url, new FormUrlEncodedContent(body));
    }

    private static async Task<HttpResponseMessage> FillFormAsync(HttpClient client, long id, Dictionary<string, string>? answers = null)
    {
        var url = $"/Invoices/XRechnung?id={id}";
        return await SubmitAsync(client, url, await client.GetStringAsync(url), name => (answers ?? Answers).GetValueOrDefault(SupplierTerms.TermOf(name.Replace("v:", ""))));
    }

    /// <summary>Changes fields on the page of a supplier, by the end of their names.</summary>
    private static async Task<HttpResponseMessage> ChangeSupplierAsync(HttpClient client, long id, Dictionary<string, string> values)
    {
        var url = $"/Suppliers/Edit?id={id}";
        return await SubmitAsync(client, url, await client.GetStringAsync(url), name => values.FirstOrDefault(v => name.EndsWith(v.Key, StringComparison.Ordinal)).Value);
    }

    private async Task<InvoiceContext> FilledByHandAsync(HttpClient client, Sender sender, Dictionary<string, string>? answers = null)
    {
        var id = await AddAsync(sender);
        await FillFormAsync(client, id, answers);
        if (!sender.HasAddress)
        {
            await FillFormAsync(client, id, answers); // without any address the form asks for its parts once there is a street
        }

        var ctx = await LoadAsync(id);
        Assert.True(ctx.Doc.XRechnungReady, string.Join(" | ", ctx.XRechnungProblems.Select(p => $"{p.Location}: {p.Message}")));
        return ctx;
    }

    private Task<Supplier> SupplierAsync(Sender sender)
        => app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().Supplier.AsNoTracking().Include(s => s.Values).SingleAsync(s => s.Name == sender.Name));

    private Task EditAsync(long id, params (string Key, string? Value)[] values) => app.WithScopeAsync(async sp =>
    {
        var invoices = sp.GetRequiredService<InvoiceService>();
        return await invoices.EditAsync((await invoices.LoadAsync(id))!.Doc, new DocumentEdit(CorrectionScope.Source, values.ToDictionary(v => v.Key, v => v.Value)));
    });

    [DatabaseFact]
    public async Task The_next_invoice_of_a_supplier_is_complete_by_itself()
    {
        using var client = await SignInAsync();
        var sender = Sender.New();
        var first = await FilledByHandAsync(client, sender);
        Assert.Empty(FilledIn(first));
        Assert.Contains($"Gemerkt für die nächste Rechnung von {sender.Name}.", await AppFixture.TextAsync(client, $"/Invoices/Files?id={first.Doc.Id}"), StringComparison.Ordinal);

        var second = await LoadAsync(await AddAsync(sender));
        Assert.True(second.Doc.XRechnungReady);
        var filled = FilledIn(second);
        Assert.All(Answers, a => Assert.Equal(a.Value, second.Corrected.Get(a.Key)));
        Assert.All(filled, c => Assert.Equal(InvoiceService.ByItself, c.UserName));
        Assert.Single(filled.Select(c => c.ActionId).Distinct());
        Assert.Contains(filled, c => c.Key == "BT-34" && c.Reason == SupplierMemory.Reason);
        Assert.Equal(first.Corrected.All().Select(v => (v.Key, v.Value.Value)).Where(v => v.Key != "BT-1").Order(), second.Corrected.All().Select(v => (v.Key, v.Value.Value)).Where(v => v.Key != "BT-1").Order());

        var page = await AppFixture.TextAsync(client, $"/Invoices/Details?id={second.Doc.Id}");
        Assert.Contains($"{filled.Count} Angaben ergänzt,", page, StringComparison.Ordinal);
        Assert.Contains("ergänzt</span>", page, StringComparison.Ordinal);
        Assert.Contains("Ergänzt, wie zuletzt bei diesem Lieferanten.", await AppFixture.TextAsync(client, $"/Invoices/Details?id={second.Doc.Id}&wert=BT-34"), StringComparison.Ordinal);
        var history = await AppFixture.TextAsync(client, $"/Invoices/History?id={second.Doc.Id}");
        Assert.Contains($"{filled.Count} Angaben ergänzt", history, StringComparison.Ordinal);
        Assert.Contains($"{filled.Count} Angaben für die XRechnung, die auf der Rechnung fehlen.", history, StringComparison.Ordinal);

        // nothing of it is learned from the program itself, and a second reading comes to the same
        await app.WithScopeAsync(async sp => await sp.GetRequiredService<InvoiceService>().ReprocessAsync(await sp.GetRequiredService<ImDbContext>().Invoice.FirstAsync(i => i.Id == second.Doc.Id)));
        await app.ProcessedAsync(second.Doc.Id);
        var again = await LoadAsync(second.Doc.Id);
        Assert.True(again.Doc.XRechnungReady);
        Assert.Equal(second.Corrections.Count, again.Corrections.Count);
        Assert.All((await SupplierAsync(sender)).Values, v => Assert.Equal(first.Doc.Id, v.InvoiceId));
    }

    [DatabaseFact]
    public async Task Only_what_the_invoice_does_not_say_is_remembered()
    {
        using var client = await SignInAsync();
        var sender = Sender.New();
        var first = await FilledByHandAsync(client, sender);
        await EditAsync(first.Doc.Id, ("BT-27", "Anders GmbH"), ("BT-1", "M-1"), ("BT-9", "2027-01-15"), ("BT-89", "Mandat 7"));
        var supplier = await app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().Supplier.AsNoTracking().Include(s => s.Values).SingleAsync(s => s.VatId == sender.VatId.Replace(" ", "")));
        Assert.Equal(Answers.Keys.Order(), supplier.Values.Select(v => v.Term).Order());
        Assert.Equal(["BT-10", "BT-49", "BT-49-scheme", "BT-55"], supplier.Values.Where(v => v.BuyerKey is not null).Select(v => v.Term).Order());
    }

    [DatabaseFact]
    public async Task Another_buyer_gets_nothing_that_belongs_to_the_first_one()
    {
        using var client = await SignInAsync();
        var sender = Sender.New();
        await FilledByHandAsync(client, sender);
        foreach (var other in new[] { sender with { Buyer = "Petersen OHG" }, sender with { BuyerStreet = "Am Markt 5" } })
        {
            var ctx = await LoadAsync(await AddAsync(other));
            Assert.False(ctx.Doc.XRechnungReady);
            Assert.Empty(FilledIn(ctx));
            var proposals = await ProposalsAsync(ctx.Doc.Id);
            Assert.Equal((Answers["BT-34"], null, null), (proposals["BT-34"], proposals["BT-49"], proposals["BT-10"]));
        }
    }

    [DatabaseFact]
    public async Task Another_supplier_of_the_same_name_is_another_one()
    {
        using var client = await SignInAsync();
        var sender = Sender.New();
        await FilledByHandAsync(client, sender);
        var ctx = await LoadAsync(await AddAsync(sender with { VatId = "DE 999 999 999" }));
        Assert.Empty(FilledIn(ctx));
        Assert.Null((await ProposalsAsync(ctx.Doc.Id))["BT-34"]);
    }

    [DatabaseFact]
    public async Task A_routing_id_is_only_proposed()
    {
        using var client = await SignInAsync();
        var sender = Sender.New();
        await FilledByHandAsync(client, sender, new(Answers) { ["BT-10"] = "04011000-1234512345-06" });
        var ctx = await LoadAsync(await AddAsync(sender));
        Assert.Empty(FilledIn(ctx));
        Assert.Equal("04011000-1234512345-06", (await ProposalsAsync(ctx.Doc.Id))["BT-10"]);
        await FillFormAsync(client, ctx.Doc.Id, []);
        Assert.True((await LoadAsync(ctx.Doc.Id)).Doc.XRechnungReady); // the form is right as it opens
    }

    [DatabaseFact]
    public async Task Who_takes_it_back_has_the_invoice_as_it_was_read()
    {
        using var client = await SignInAsync();
        var sender = Sender.New();
        await FilledByHandAsync(client, sender);
        var id = await AddAsync(sender);
        var url = $"/Invoices/Details?id={id}";
        await AppFixture.PostFormAsync(client, url, new Dictionary<string, string>(), url + "&handler=TakeBackCompletion");
        var ctx = await LoadAsync(id);
        Assert.False(ctx.Doc.XRechnungReady);
        Assert.Empty(ctx.ActiveCorrections(CorrectionScope.Source));

        // it stays away, whatever happens to the document
        await EditAsync(id, ("BT-9", "2026-12-30"));
        await app.WithScopeAsync(sp => sp.GetRequiredService<InvoiceService>().CompleteAsync(id));
        ctx = await LoadAsync(id);
        Assert.Empty(FilledIn(ctx));
        await EditAsync(id, ("BT-41", "Bernd Beispiel"));
        await app.WithScopeAsync(async sp =>
        {
            var invoices = sp.GetRequiredService<InvoiceService>();
            var now = (await invoices.LoadAsync(id))!;
            await invoices.RevertCorrectionAsync(now.Doc, now.ActiveCorrections(CorrectionScope.Source).Single(c => c.Key == "BT-41").Id);
        });
        Assert.Empty(FilledIn(await LoadAsync(id)));
        Assert.DoesNotContain("Angaben ergänzt,", await AppFixture.TextAsync(client, url), StringComparison.Ordinal);

        await FillFormAsync(client, id, []);
        Assert.True((await LoadAsync(id)).Doc.XRechnungReady);
    }

    [DatabaseFact]
    public async Task What_was_filled_in_follows_the_document()
    {
        using var client = await SignInAsync();
        var sender = Sender.New();
        await FilledByHandAsync(client, sender);
        var id = await AddAsync(sender);
        var count = FilledIn(await LoadAsync(id)).Count;

        // a value of a person instead of one of them: the others stay
        await EditAsync(id, ("BT-41", "Bernd Beispiel"));
        var ctx = await LoadAsync(id);
        Assert.True(ctx.Doc.XRechnungReady);
        Assert.Equal((count - 1, "Bernd Beispiel"), (FilledIn(ctx).Count, ctx.Corrected.Get("BT-41")));

        // totals that contradict each other: no XRechnung, so nothing is filled in
        await EditAsync(id, ("BT-112", "150"));
        ctx = await LoadAsync(id);
        Assert.False(ctx.Doc.XRechnungReady);
        Assert.Empty(FilledIn(ctx));

        await EditAsync(id, ("BT-112", "142.80"));
        ctx = await LoadAsync(id);
        Assert.True(ctx.Doc.XRechnungReady);
        Assert.Equal(count - 1, FilledIn(ctx).Count);

        // another buyer, as a person corrects it: what belonged to the first one goes
        await EditAsync(id, ("BT-44", "Petersen OHG"));
        ctx = await LoadAsync(id);
        Assert.False(ctx.Doc.XRechnungReady);
        Assert.Null(ctx.Corrected.Get("BT-49"));
    }

    [DatabaseFact]
    public async Task An_account_nobody_has_seen_yet_needs_a_person()
    {
        using var client = await SignInAsync();
        var sender = Sender.New();
        await FilledByHandAsync(client, sender);
        var moved = sender with { Account = "DE02 1203 0000 0000 2020 51" };
        var id = await AddAsync(moved);
        Assert.Empty(FilledIn(await LoadAsync(id)));
        Assert.Contains("Neues Konto: DE02 1203 0000 0000 2020 51.", await AppFixture.TextAsync(client, $"/Invoices/XRechnung?id={id}"), StringComparison.Ordinal);
        await FillFormAsync(client, id, []);
        Assert.True((await LoadAsync(id)).Doc.XRechnungReady);

        Assert.True((await LoadAsync(await AddAsync(moved))).Doc.XRechnungReady);
        Assert.True((await LoadAsync(await AddAsync(sender))).Doc.XRechnungReady);
    }

    [DatabaseFact]
    public async Task The_invoices_that_wait_already_are_completed_too()
    {
        using var client = await SignInAsync();
        var sender = Sender.New();
        long[] waiting = [await AddAsync(sender), await AddAsync(sender)];
        await FilledByHandAsync(client, sender);
        await UntilAsync(async () => (await LoadAsync(waiting[0])).Doc.XRechnungReady && (await LoadAsync(waiting[1])).Doc.XRechnungReady);
        await UntilAsync(async () => !(await SupplierAsync(sender)).IsPending);
        Assert.Contains((await app.WithScopeAsync(sp => sp.GetRequiredService<DocumentHistoryService>().OfAsync(waiting[0]))).Events, e => e is { Kind: InvoiceService.Completed, UserName: InvoiceService.ByItself });
    }

    [DatabaseFact]
    public async Task A_slip_of_the_pen_is_put_right_once()
    {
        using var client = await SignInAsync();
        var sender = Sender.New();
        var first = await FilledByHandAsync(client, sender, new(Answers) { ["BT-41"] = "Ana Prohbe" });
        var other = await AddAsync(sender);
        Assert.Equal("Ana Prohbe", (await LoadAsync(other)).Corrected.Get("BT-41"));

        await EditAsync(first.Doc.Id, ("BT-41", "Anna Probe"));
        await UntilAsync(async () => (await LoadAsync(other)).Corrected.Get("BT-41") == "Anna Probe");
        Assert.True((await LoadAsync(other)).Doc.XRechnungReady);
        Assert.True((await SupplierAsync(sender)).Values.Single(v => v.Term == "BT-41").IsCertain);

        // taken back altogether: nobody has it any more
        await app.WithScopeAsync(async sp =>
        {
            var invoices = sp.GetRequiredService<InvoiceService>();
            var ctx = (await invoices.LoadAsync(first.Doc.Id))!;
            await invoices.RevertCorrectionAsync(ctx.Doc, ctx.ActiveCorrections(CorrectionScope.Source).Single(c => c.Key == "BT-41").Id);
        });
        Assert.DoesNotContain((await SupplierAsync(sender)).Values, v => v.Term == "BT-41");
        await UntilAsync(async () => !(await LoadAsync(other)).Doc.XRechnungReady);
        Assert.Empty(FilledIn(await LoadAsync(other)));
    }

    [DatabaseFact]
    public async Task Another_value_that_is_taken_back_was_none()
    {
        using var client = await SignInAsync();
        var sender = Sender.New();
        await FilledByHandAsync(client, sender);
        var id = await AddAsync(sender);
        var action = await app.WithScopeAsync(async sp =>
        {
            var invoices = sp.GetRequiredService<InvoiceService>();
            return (await invoices.EditAsync((await invoices.LoadAsync(id))!.Doc, new DocumentEdit(CorrectionScope.Source, new Dictionary<string, string?> { ["BT-41"] = "Bernd Beispiel" }))).Action!.Value;
        });
        await app.WithScopeAsync(async sp =>
        {
            var invoices = sp.GetRequiredService<InvoiceService>();
            return await invoices.UndoAsync((await invoices.LoadAsync(id))!.Doc, action);
        });
        var ctx = await LoadAsync(id);
        Assert.True(ctx.Doc.XRechnungReady);
        Assert.Contains(FilledIn(ctx), c => c.Key == "BT-41" && c.Value == Answers["BT-41"]);
        Assert.Equal((Answers["BT-41"], true), (await SupplierAsync(sender)).Values.Where(v => v.Term == "BT-41").Select(v => (v.Value, v.IsCertain)).Single());
        var history = await AppFixture.TextAsync(client, $"/Invoices/History?id={id}");
        Assert.Contains($"{FilledIn(ctx).Count} Angaben ergänzt", history, StringComparison.Ordinal);
        Assert.DoesNotContain(SupplierMemory.Reason, history, StringComparison.Ordinal); // it is one of those that were filled in, not a change of its own
    }

    [DatabaseFact]
    public async Task A_doubtful_reading_waits_for_a_person()
    {
        using var client = await SignInAsync();
        var sender = Sender.New();
        await FilledByHandAsync(client, sender);
        var id = await AddAsync(sender with { BuyerLabel = "\n" });
        var ctx = await LoadAsync(id);
        Assert.Contains(ctx.Corrected.Unsure(), v => v.Key == "BT-44");
        Assert.Empty(FilledIn(ctx));

        // whoever confirms the document goes on with the next one: the rest comes by itself
        await AppFixture.PostFormAsync(client, $"/Invoices/Details?id={id}", new Dictionary<string, string>(), $"/Invoices/Details?id={id}&handler=Reviewed");
        await UntilAsync(async () => (await LoadAsync(id)).Doc.XRechnungReady);
        ctx = await LoadAsync(id);
        Assert.NotNull(ctx.Doc.ReviewedDate);
        Assert.NotEmpty(FilledIn(ctx));
    }

    [DatabaseFact]
    public async Task Another_value_than_last_time_is_proposed_until_it_was_the_same_twice()
    {
        using var client = await SignInAsync();
        var sender = Sender.New();
        await FilledByHandAsync(client, sender);
        var id = await AddAsync(sender);
        await EditAsync(id, ("BT-41", "Bernd Beispiel"));
        var next = await AddAsync(sender);
        Assert.Empty(FilledIn(await LoadAsync(next)));
        Assert.Equal("Bernd Beispiel", (await ProposalsAsync(next))["BT-41"]);
        await FillFormAsync(client, next, []);
        Assert.Equal("Bernd Beispiel", FilledIn(await LoadAsync(await AddAsync(sender))).Single(c => c.Key == "BT-41").Value);
    }

    [DatabaseFact]
    public async Task A_supplier_has_a_page_to_change_and_to_forget_it()
    {
        using var client = await SignInAsync();
        var sender = Sender.New();
        await FilledByHandAsync(client, sender);
        var supplier = await SupplierAsync(sender);
        var url = $"/Suppliers/Edit?id={supplier.Id}";
        Assert.Contains(sender.Name, await AppFixture.TextAsync(client, "/Suppliers"), StringComparison.Ordinal);
        Assert.Contains($"href=\"{url}\"", await AppFixture.TextAsync(client, "/Suppliers?q=" + sender.VatId.Replace(" ", "")), StringComparison.Ordinal);
        var page = await AppFixture.TextAsync(client, url);
        Assert.Contains("Käufer Hansen & Söhne KG", page, StringComparison.Ordinal);
        var before = await LoadAsync(await AddAsync(sender));
        await ChangeSupplierAsync(client, supplier.Id, new() { [":BT-34"] = "neu@papier.example", [":BT-41"] = "Clara Neu" });
        var filled = await LoadAsync(await AddAsync(sender));
        Assert.Equal(("Clara Neu", "neu@papier.example"), (filled.Corrected.Get("BT-41"), filled.Corrected.Get("BT-34")));
        Assert.All((await SupplierAsync(sender)).Values.Where(v => v.Term.StartsWith("BT-34", StringComparison.Ordinal)), v => Assert.Null(v.InvoiceId)); // the kind belongs to the address

        // an empty field is forgotten, and without the switch it is only proposed
        await ChangeSupplierAsync(client, supplier.Id, new() { ["FillsIn"] = "false", [":BT-41"] = "" });
        Assert.DoesNotContain((await SupplierAsync(sender)).Values, v => v.Term == "BT-41");
        var id = await AddAsync(sender);
        Assert.Empty(FilledIn(await LoadAsync(id)));
        Assert.Equal("neu@papier.example", (await ProposalsAsync(id))["BT-34"]);
        await UntilAsync(async () => !(await SupplierAsync(sender)).IsPending);
        Assert.Equal(Answers["BT-41"], (await LoadAsync(before.Doc.Id)).Corrected.Get("BT-41"));

        await AppFixture.PostFormAsync(client, url, new Dictionary<string, string>(), url + "&handler=Delete");
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(url)).StatusCode);
        Assert.Null((await ProposalsAsync(id))["BT-34"]);

        // a finished document keeps what it has, also when something else in it changes
        await EditAsync(filled.Doc.Id, ("BT-9", "2027-01-15"));
        filled = await LoadAsync(filled.Doc.Id);
        Assert.True(filled.Doc.XRechnungReady);
        Assert.Equal("Clara Neu", filled.Corrected.Get("BT-41"));
    }

    [DatabaseFact]
    public async Task What_follows_from_the_invoice_is_not_remembered_and_takes_the_place_of_what_was()
    {
        using var client = await SignInAsync();
        var sender = Sender.New();
        var first = await FilledByHandAsync(client, sender, new(Answers) { ["BT-34"] = "ana@papier.example" });
        var other = await AddAsync(sender);
        Assert.Equal("ana@papier.example", (await LoadAsync(other)).Corrected.Get("BT-34"));

        // the slip was in the address, which is the one of the contact
        await EditAsync(first.Doc.Id, ("BT-34", Answers["BT-43"]));
        await UntilAsync(async () => (await LoadAsync(other)).Corrected.Get("BT-34") == Answers["BT-43"]);
        Assert.True((await LoadAsync(other)).Doc.XRechnungReady);
        Assert.DoesNotContain((await SupplierAsync(sender)).Values, v => v.Term.StartsWith("BT-34", StringComparison.Ordinal));

        // the same answer at another document says nothing new when there was nothing to correct
        await EditAsync(other, ("BT-34", Answers["BT-43"]));
        Assert.DoesNotContain((await SupplierAsync(sender)).Values, v => v.Term.StartsWith("BT-34", StringComparison.Ordinal));
    }

    [DatabaseFact]
    public async Task The_kind_of_an_address_stays_with_that_address()
    {
        using var client = await SignInAsync();
        var sender = Sender.New();
        await FilledByHandAsync(client, sender, new(Answers) { ["BT-34"] = "4012345000009", ["BT-34-scheme"] = "0088" });
        var id = await AddAsync(sender);
        Assert.Equal("0088", (await LoadAsync(id)).Corrected.Get("BT-34-scheme"));

        await EditAsync(id, ("BT-34", "neu@papier.example"));
        var ctx = await LoadAsync(id);
        Assert.True(ctx.Doc.XRechnungReady);
        Assert.NotEqual("0088", ctx.Corrected.Get("BT-34-scheme"));
        var next = await ProposalsAsync(await AddAsync(sender));
        Assert.Equal("neu@papier.example", next["BT-34"]);
        Assert.NotEqual("0088", next.GetValueOrDefault("BT-34-scheme"));

        // taken back: the address before counts again, with its kind
        await app.WithScopeAsync(async sp =>
        {
            var invoices = sp.GetRequiredService<InvoiceService>();
            var now = (await invoices.LoadAsync(id))!;
            await invoices.RevertCorrectionAsync(now.Doc, now.ActiveCorrections(CorrectionScope.Source).Single(c => c.Key == "BT-34").Id);
        });
        Assert.Equal([("4012345000009", true), ("0088", true)], (await SupplierAsync(sender)).Values.Where(v => v.Term.StartsWith("BT-34", StringComparison.Ordinal)).OrderBy(v => v.Term.Length).Select(v => (v.Value!, v.IsCertain)));
        ctx = await LoadAsync(id);
        Assert.Equal(("4012345000009", "0088"), (ctx.Corrected.Get("BT-34"), ctx.Corrected.Get("BT-34-scheme")));
    }

    [DatabaseFact]
    public async Task Another_answer_than_the_one_that_follows_from_the_invoice_waits_for_a_person()
    {
        using var client = await SignInAsync();
        var sender = Sender.New();
        await FilledByHandAsync(client, sender);
        var done = await LoadAsync(await AddAsync(sender));
        Assert.Equal("58", done.Corrected.Get("BT-81"));
        await EditAsync((await LoadAsync(await AddAsync(sender))).Doc.Id, ("BT-81", "68"));

        // somebody paid online although an account is printed: that may be so again
        var id = await AddAsync(sender);
        Assert.Empty(FilledIn(await LoadAsync(id)));
        Assert.Equal("68", (await ProposalsAsync(id))["BT-81"]);

        // a finished one keeps what followed from it
        await EditAsync(done.Doc.Id, ("BT-9", "2027-01-15"));
        done = await LoadAsync(done.Doc.Id);
        Assert.Equal((true, "58"), (done.Doc.XRechnungReady, done.Corrected.Get("BT-81")));
    }

    [DatabaseFact]
    public async Task Two_companies_with_one_tax_number_do_not_share_a_contact()
    {
        using var client = await SignInAsync();
        var sender = Sender.New();
        long[] waiting = [await AddAsync(sender with { Name = sender.Name.ToUpperInvariant() + " & Co. KG" }), await AddAsync(sender with { Name = "Handelshaus Nordwind AG" })];
        await FilledByHandAsync(client, sender);
        await UntilAsync(async () => (await LoadAsync(waiting[0])).Doc.XRechnungReady);
        await UntilAsync(async () => !(await SupplierAsync(sender)).IsPending);
        Assert.Empty(FilledIn(await LoadAsync(waiting[1])));
        Assert.Equal(Answers["BT-34"], (await ProposalsAsync(waiting[1]))["BT-34"]);
    }

    [DatabaseFact]
    public async Task A_unit_is_remembered_when_all_lines_have_the_same()
    {
        using var client = await SignInAsync();
        var sender = Sender.New() with { Unit = "" };
        var first = await FilledByHandAsync(client, sender, new(Answers) { ["BT-130"] = "C62" });
        var second = await LoadAsync(await AddAsync(sender));
        Assert.True(second.Doc.XRechnungReady);
        Assert.Equal(["C62", "C62", "C62"], second.Corrected.Items("BG-25").Select(l => l.Get("BT-130")));
        Assert.All(new DocumentReview(second, []).Groups.Single(g => g.Group == "BG-25").Items, i => Assert.Equal(ValueState.FilledIn, i.State));
        Assert.Contains("Ergänzt, wie zuletzt bei diesem Lieferanten.", await AppFixture.TextAsync(client, $"/Invoices/Item?id={second.Doc.Id}&group=BG-25&n=2"), StringComparison.Ordinal);

        // one line is something else: that is about this invoice, and the others say nothing new
        await EditAsync(first.Doc.Id, ("BG-25[2]/BT-130", "HUR"));
        Assert.Equal("C62", (await SupplierAsync(sender)).Values.Single(v => v.Term == "BT-130").Value);
        await UntilAsync(async () => !(await SupplierAsync(sender)).IsPending);
        Assert.True((await LoadAsync(second.Doc.Id)).Doc.XRechnungReady);

        // all of them: the ones that took it over follow, but hours are never filled in
        await EditAsync(first.Doc.Id, ("BG-25[1]/BT-130", "HUR"), ("BG-25[3]/BT-130", "HUR"));
        Assert.Equal("HUR", (await SupplierAsync(sender)).Values.Single(v => v.Term == "BT-130").Value);
        await UntilAsync(async () => FilledIn(await LoadAsync(second.Doc.Id)).Count == 0);
    }

    [DatabaseFact]
    public async Task The_number_of_an_order_is_no_reference_for_the_next_invoice()
    {
        using var client = await SignInAsync();
        var sender = Sender.New();
        var id = await AddAsync(sender);
        await FillFormAsync(client, id, new(Answers) { ["BT-10"] = (await LoadAsync(id)).Corrected.Get("BT-1")! });
        Assert.True((await LoadAsync(id)).Doc.XRechnungReady);
        Assert.DoesNotContain((await SupplierAsync(sender)).Values, v => v.Term == "BT-10");
        Assert.Null((await ProposalsAsync(await AddAsync(sender)))["BT-10"]);
    }

    [DatabaseFact]
    public async Task A_second_account_on_the_pages_needs_a_person_too()
    {
        using var client = await SignInAsync();
        var sender = Sender.New();
        await FilledByHandAsync(client, sender);
        var id = await AddAsync(sender with { Note = "\nBitte neue Bankverbindung beachten: IBAN DE02 1203 0000 0000 2020 51" });
        Assert.Empty(FilledIn(await LoadAsync(id)));
        Assert.Contains("Neues Konto: DE02 1203 0000 0000 2020 51.", await AppFixture.TextAsync(client, $"/Invoices/XRechnung?id={id}"), StringComparison.Ordinal);
    }

    [DatabaseFact]
    public async Task A_supplier_that_is_only_known_with_what_was_typed_still_gets_the_warning()
    {
        using var client = await SignInAsync();
        var sender = Sender.New();
        await FilledByHandAsync(client, sender);
        var id = await AddAsync(sender with { VatId = "", Place = "10115 Berlin", Account = "DE02 1203 0000 0000 2020 51" });
        var url = $"/Invoices/XRechnung?id={id}";
        var html = await client.GetStringAsync(url);
        Assert.DoesNotContain("Neues Konto", html, StringComparison.Ordinal);
        string? Typed(string name) => new Dictionary<string, string>(Answers) { ["BT-31"] = sender.VatId.Replace(" ", "") }.GetValueOrDefault(name.Replace("v:", ""));

        // nothing is saved before the person was told, and nothing typed is lost
        var held = await SubmitAsync(client, url, html, Typed);
        Assert.Equal(HttpStatusCode.OK, held.StatusCode);
        html = await held.Content.ReadAsStringAsync();
        Assert.Contains("Neues Konto: DE02 1203 0000 0000 2020 51.", WebUtility.HtmlDecode(html), StringComparison.Ordinal);
        Assert.Contains("dann speichere noch einmal.", html, StringComparison.Ordinal);
        Assert.Contains(Answers["BT-41"], html, StringComparison.Ordinal);
        Assert.Empty((await LoadAsync(id)).Corrections);
        Assert.DoesNotContain("DE02120300000000202051", (await SupplierAsync(sender)).Accounts!, StringComparison.Ordinal);

        await SubmitAsync(client, url, html, _ => null);
        Assert.True((await LoadAsync(id)).Doc.XRechnungReady);
        Assert.Contains("DE02120300000000202051", (await SupplierAsync(sender)).Accounts!, StringComparison.Ordinal);
    }

    [DatabaseFact]
    public async Task The_page_of_a_supplier_saves_only_what_was_changed_there()
    {
        using var client = await SignInAsync();
        var sender = Sender.New();
        var first = await FilledByHandAsync(client, sender);
        var supplier = await SupplierAsync(sender);
        var url = $"/Suppliers/Edit?id={supplier.Id}";
        var opened = await client.GetStringAsync(url);

        // meanwhile somebody puts a value right at the invoice
        await EditAsync(first.Doc.Id, ("BT-41", "Anna Probst"));
        Assert.Equal(HttpStatusCode.Redirect, (await SubmitAsync(client, url, opened, name => name == "v:BT-42" ? "+49 89 77" : null)).StatusCode);
        var values = (await SupplierAsync(sender)).Values.Where(v => v.BuyerKey is null).ToDictionary(v => v.Term, v => (v.Value, v.InvoiceId));
        Assert.Equal((("Anna Probst", first.Doc.Id), ("+49 89 77", null)), (values["BT-41"], values["BT-42"]));

        // the same value in both places: said, not overwritten; saving once more is a decision
        var answer = await SubmitAsync(client, url, opened, name => name == "v:BT-41" ? "Bernd Beispiel" : null);
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        var html = await answer.Content.ReadAsStringAsync();
        Assert.Contains("Inzwischen steht hier „Anna Probst“.", WebUtility.HtmlDecode(html), StringComparison.Ordinal);
        Assert.Equal("Anna Probst", (await SupplierAsync(sender)).Values.Single(v => v.Term == "BT-41").Value);
        Assert.Equal(HttpStatusCode.Redirect, (await SubmitAsync(client, url, html, _ => null)).StatusCode);
        Assert.Equal("Bernd Beispiel", (await SupplierAsync(sender)).Values.Single(v => v.Term == "BT-41").Value);

        // a proposal is still one after somebody saved the page
        await EditAsync(await AddAsync(sender), ("BT-43", "bernd@papier.example"));
        await ChangeSupplierAsync(client, supplier.Id, new() { [":BT-42"] = "+49 89 78" });
        Assert.False((await SupplierAsync(sender)).Values.Single(v => v.Term == "BT-43").IsCertain);

        // a number is no address without its kind
        foreach (var kind in new[] { "", "EM" })
        {
            answer = await ChangeSupplierAsync(client, supplier.Id, new() { [":BT-34"] = "4012345000009", [":BT-34-scheme"] = kind });
            Assert.Contains("Wähle die Art der Adresse.", await AppFixture.TextAsync(answer), StringComparison.Ordinal);
        }

        Assert.Equal(Answers["BT-34"], (await SupplierAsync(sender)).Values.Single(v => v.Term == "BT-34").Value);
    }

    [DatabaseFact]
    public async Task An_account_that_is_switched_off_is_new_again()
    {
        using var client = await SignInAsync();
        var sender = Sender.New();
        await FilledByHandAsync(client, sender);
        var supplier = await SupplierAsync(sender);
        Assert.Contains("DE75 5121 0800 1245 1261 99", await AppFixture.TextAsync(client, $"/Suppliers/Edit?id={supplier.Id}"), StringComparison.Ordinal);
        await ChangeSupplierAsync(client, supplier.Id, new() { ["a:DE75512108001245126199"] = "false" });
        Assert.Equal("", (await SupplierAsync(sender)).Accounts);
        Assert.Empty(FilledIn(await LoadAsync(await AddAsync(sender))));
    }

    [DatabaseFact]
    public async Task A_completed_invoice_is_no_news_for_an_export_and_says_what_was_added()
    {
        using var client = await SignInAsync();
        var sender = Sender.New();
        var waiting = await AddAsync(sender);
        var exported = DateTime.UtcNow;
        await FilledByHandAsync(client, sender);
        await UntilAsync(async () => (await LoadAsync(waiting)).Doc.XRechnungReady);
        Task<List<long>> NewAsync() => app.WithScopeAsync(sp => sp.GetRequiredService<ExportService>().SelectAsync(new ExportChoice(ExportScope.New, []), new ExportProfile { Name = "Probe", LastExportDate = exported }));
        Assert.DoesNotContain(waiting, await NewAsync());
        var finished = await app.WithScopeAsync(sp => sp.GetRequiredService<InvoiceService>().FinishAsync(waiting, null, DateTime.UtcNow.AddMinutes(1)));
        Assert.Contains(finished!.Notes, n => n.StartsWith("InvoiceMesh hat ergänzt, was auf der Rechnung fehlt: ", StringComparison.Ordinal) && n.Contains(SemanticCatalog.LabelOfKey("BT-41"), StringComparison.Ordinal));
        Assert.Contains("ergänzt</span>", await AppFixture.TextAsync(client, $"/Invoices/Data?id={waiting}") + await AppFixture.TextAsync(client, $"/Invoices/Details?id={waiting}"), StringComparison.Ordinal);

        await EditAsync(waiting, ("BT-41", "Bernd Beispiel"));
        Assert.Contains(waiting, await NewAsync());
    }

    [DatabaseFact]
    public async Task What_a_restart_left_undone_is_found_again()
    {
        using var client = await SignInAsync();
        var sender = Sender.New();
        await FilledByHandAsync(client, sender);
        var supplier = await SupplierAsync(sender);
        await UntilAsync(async () => !(await SupplierAsync(sender)).IsPending);
        Task SetAsync(bool fillsIn, bool isPending) => app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().Supplier.Where(s => s.Id == supplier.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.FillsIn, fillsIn).SetProperty(x => x.IsPending, isPending)));
        Task LookAsync(bool isStart) => app.Services.GetServices<IHostedService>().OfType<CompletionWorker>().Single().QueuePendingAsync(isStart, CancellationToken.None);

        await SetAsync(false, false);
        long[] waiting = [await AddAsync(sender), await AddAsync(sender with { BuyerLabel = "\n" })];
        await SetAsync(true, true);
        await LookAsync(isStart: false);
        await UntilAsync(async () => (await LoadAsync(waiting[0])).Doc.XRechnungReady);
        await UntilAsync(async () => !(await SupplierAsync(sender)).IsPending);
        Assert.False((await LoadAsync(waiting[1])).Doc.XRechnungReady);

        // confirmed, and the program ended before the worker came to it
        await app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().Invoice.Where(i => i.Id == waiting[1]).ExecuteUpdateAsync(i => i.SetProperty(x => x.ReviewedDate, DateTime.UtcNow)));
        await LookAsync(isStart: true);
        await UntilAsync(async () => (await LoadAsync(waiting[1])).Doc.XRechnungReady);
    }

    [DatabaseFact]
    public async Task An_address_in_another_place_is_only_a_proposal()
    {
        using var client = await SignInAsync();
        var sender = Sender.New();
        long[] ids = [await AddAsync(sender), await AddAsync(sender)];
        async Task<Supplier> LearnAsync(long id, string postCode, params (string Key, string Value)[] typed)
        {
            var read = new SemanticDocument();
            read.Set("BT-27", "Umzug & Partner GmbH");
            read.Set("BT-31", "DE811907980");
            read.Set("BT-38", postCode);
            var now = read.Clone();
            Array.ForEach(typed, t => now.Set(t.Key, t.Value));
            await app.WithScopeAsync(sp => sp.GetRequiredService<SupplierService>().LearnAsync(new SupplierLesson(id, now, read, null, [.. typed.Select(t => t.Key)], SawAccount: true)));
            return await app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().Supplier.AsNoTracking().Include(s => s.Values).SingleAsync(s => s.VatId == "DE811907980"));
        }

        Assert.All((await LearnAsync(ids[0], "80331", ("BT-35", "Lindenallee 7"), ("BT-41", "Anna Probe"))).Values, v => Assert.True(v.IsCertain));
        var moved = await LearnAsync(ids[1], "10115", ("BT-42", "+49 30 1"));
        Assert.Equal(["BT-35"], moved.Values.Where(v => !v.IsCertain).Select(v => v.Term));
        var page = await AppFixture.TextAsync(client, $"/Suppliers/Edit?id={moved.Id}");
        Assert.Contains("Wird nur vorgeschlagen.", page, StringComparison.Ordinal);
        Assert.DoesNotContain("Vorher war es", page, StringComparison.Ordinal);
    }

    [DatabaseFact]
    public async Task A_proposal_that_was_emptied_stays_away()
    {
        using var client = await SignInAsync();
        var sender = Sender.New();
        await FilledByHandAsync(client, sender, new(Answers) { ["BT-10"] = "04011000-1234512345-06" });
        var id = await AddAsync(sender); // the routing id is only proposed, so the form has everything in it
        await FillFormAsync(client, id, new() { ["BT-41"] = "" });
        var ctx = await LoadAsync(id);
        Assert.Equal((false, null, "04011000-1234512345-06"), (ctx.Doc.XRechnungReady, ctx.Corrected.Get("BT-41"), ctx.Corrected.Get("BT-10")));
        Assert.Empty(FilledIn(ctx));
        await app.WithScopeAsync(sp => sp.GetRequiredService<InvoiceService>().CompleteAsync(id));
        Assert.Null((await LoadAsync(id)).Corrected.Get("BT-41"));
        Assert.Contains($"Vorschlag nicht übernommen: {SemanticCatalog.LabelOfKey("BT-41")}.", await AppFixture.TextAsync(client, $"/Invoices/History?id={id}"), StringComparison.Ordinal);

        // the form still proposes it, and whoever leaves it there takes it
        await FillFormAsync(client, id, []);
        ctx = await LoadAsync(id);
        Assert.Equal((true, Answers["BT-41"]), (ctx.Doc.XRechnungReady, ctx.Corrected.Get("BT-41")));
    }

    [DatabaseFact]
    public async Task What_was_typed_is_not_lost_when_the_invoice_was_completed_meanwhile()
    {
        using var client = await SignInAsync();
        var sender = Sender.New();
        var id = await AddAsync(sender);
        var url = $"/Invoices/XRechnung?id={id}";
        var opened = await client.GetStringAsync(url);
        await FilledByHandAsync(client, sender);
        await UntilAsync(async () => (await LoadAsync(id)).Doc.XRechnungReady);

        var answer = await SubmitAsync(client, url, opened, name => name == "v:BT-41" ? "Bernd Beispiel" : Answers.GetValueOrDefault(name.Replace("v:", "")));
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        var html = await answer.Content.ReadAsStringAsync();
        Assert.Contains("name=\"v:BT-41\"", html, StringComparison.Ordinal);
        Assert.Contains("Bernd Beispiel", html, StringComparison.Ordinal);
        Assert.Contains($"„{Answers["BT-41"]}“", WebUtility.HtmlDecode(html), StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"v:BT-42\"", html, StringComparison.Ordinal); // both say the same
        Assert.DoesNotContain("Das fehlt noch", html, StringComparison.Ordinal);
        Assert.Equal(Answers["BT-41"], (await LoadAsync(id)).Corrected.Get("BT-41"));

        // saving once more is a decision, also to empty it
        Assert.Equal(HttpStatusCode.Redirect, (await SubmitAsync(client, url, html, name => name == "v:BT-41" ? "" : null)).StatusCode);
        var ctx = await LoadAsync(id);
        Assert.Equal((false, null), (ctx.Doc.XRechnungReady, ctx.Corrected.Get("BT-41")));
    }

    [DatabaseFact]
    public async Task Two_companies_with_one_tax_number_have_an_entry_each()
    {
        using var client = await SignInAsync();
        var sender = Sender.New();
        await FilledByHandAsync(client, sender);
        var sister = sender.Sister;
        var other = new Dictionary<string, string>(Answers) { ["BT-34"] = "post@suedwind.example", ["BT-41"] = "Selma Süd", ["BT-43"] = "selma@suedwind.example" };
        await FilledByHandAsync(client, sister, other);
        Assert.Equal((Answers["BT-41"], other["BT-41"]), ((await SupplierAsync(sender)).Values.Single(v => v.Term == "BT-41").Value, (await SupplierAsync(sister)).Values.Single(v => v.Term == "BT-41").Value));

        var (one, two) = (await LoadAsync(await AddAsync(sender)), await LoadAsync(await AddAsync(sister)));
        Assert.Equal((true, true), (one.Doc.XRechnungReady, two.Doc.XRechnungReady));
        Assert.Equal((Answers["BT-34"], other["BT-34"]), (one.Corrected.Get("BT-34"), two.Corrected.Get("BT-34")));
    }

    [DatabaseFact]
    public async Task What_belongs_to_the_buyer_moves_with_the_buyer()
    {
        using var client = await SignInAsync();
        var sender = Sender.New();
        var first = await FilledByHandAsync(client, sender);
        var taken = await AddAsync(sender);
        Assert.True((await LoadAsync(taken)).Doc.XRechnungReady);

        // the name was read wrongly there: the reference is one of the other company
        await EditAsync(first.Doc.Id, ("BT-44", "Petersen OHG"));
        Assert.True((await LoadAsync(first.Doc.Id)).Doc.XRechnungReady);
        await UntilAsync(async () => !(await LoadAsync(taken)).Doc.XRechnungReady);
        Assert.Empty(FilledIn(await LoadAsync(taken)));
        Assert.Null((await ProposalsAsync(taken))["BT-10"]);
        Assert.Single((await SupplierAsync(sender)).Values.Where(v => v.BuyerKey is not null).Select(v => v.BuyerKey).Distinct());
        var next = await LoadAsync(await AddAsync(sender with { Buyer = "Petersen OHG" }));
        Assert.Equal((true, Answers["BT-10"]), (next.Doc.XRechnungReady, next.Corrected.Get("BT-10")));
    }

    [DatabaseFact]
    public async Task The_kind_of_an_address_goes_when_the_address_is_put_right()
    {
        using var client = await SignInAsync();
        var sender = Sender.New();
        var first = await FilledByHandAsync(client, sender, new(Answers) { ["BT-34"] = "4012345000009", ["BT-34-scheme"] = "0088" });
        var taken = await AddAsync(sender);
        Assert.Equal("0088", (await LoadAsync(taken)).Corrected.Get("BT-34-scheme"));

        await EditAsync(first.Doc.Id, ("BT-34", "neu@papier.example"));
        first = await LoadAsync(first.Doc.Id);
        Assert.Equal((true, null), (first.Doc.XRechnungReady, first.Corrected.Get("BT-34-scheme")));
        await UntilAsync(async () => (await LoadAsync(taken)).Corrected.Get("BT-34") == "neu@papier.example");
        Assert.NotEqual("0088", (await LoadAsync(taken)).Corrected.Get("BT-34-scheme"));
        Assert.True((await LoadAsync(taken)).Doc.XRechnungReady);
    }

    [DatabaseFact]
    public async Task A_number_that_was_put_right_is_still_the_same_supplier()
    {
        using var client = await SignInAsync();
        var sender = Sender.New();
        var paper = sender with { VatId = "" };
        var first = await FilledByHandAsync(client, paper, new(Answers) { ["BT-31"] = Sender.New().VatId.Replace(" ", "") });
        await EditAsync(await AddAsync(paper), ("BT-42", "+49 89 2")); // a second document has taught it something too

        var right = sender.VatId.Replace(" ", "");
        await EditAsync(first.Doc.Id, ("BT-31", right));
        Assert.Equal((right, right), (await SupplierAsync(sender) is var s ? (s.VatId, s.Values.Single(v => v.Term == "BT-31").Value) : default));

        // taken back: there is no number any more
        await app.WithScopeAsync(async sp =>
        {
            var invoices = sp.GetRequiredService<InvoiceService>();
            var ctx = (await invoices.LoadAsync(first.Doc.Id))!;
            await invoices.RevertCorrectionAsync(ctx.Doc, ctx.ActiveCorrections(CorrectionScope.Source).Single(c => c.Key == "BT-31").Id);
        });
        Assert.Null((await SupplierAsync(sender)).VatId);
    }

    [DatabaseFact]
    public async Task A_value_that_was_taken_back_does_not_come_again()
    {
        using var client = await SignInAsync();
        var sender = Sender.New();
        await FilledByHandAsync(client, sender);
        var supplier = await SupplierAsync(sender);
        await ChangeSupplierAsync(client, supplier.Id, new() { ["FillsIn"] = "false" });
        var id = await AddAsync(sender);
        await FillFormAsync(client, id, []);
        Assert.True((await LoadAsync(id)).Doc.XRechnungReady);
        await ChangeSupplierAsync(client, supplier.Id, new() { ["FillsIn"] = "true" });
        await app.WithScopeAsync(async sp =>
        {
            var invoices = sp.GetRequiredService<InvoiceService>();
            var ctx = (await invoices.LoadAsync(id))!;
            await invoices.RevertCorrectionAsync(ctx.Doc, ctx.ActiveCorrections(CorrectionScope.Source).Single(c => c.Key == "BT-41").Id);
        });
        Assert.Null((await LoadAsync(id)).Corrected.Get("BT-41"));
        Assert.Equal(Answers["BT-41"], (await SupplierAsync(sender)).Values.Single(v => v.Term == "BT-41").Value);
    }

    [DatabaseFact]
    public async Task Of_three_different_values_none_is_certain()
    {
        using var client = await SignInAsync();
        var sender = Sender.New();
        long[] ids = [await AddAsync(sender), await AddAsync(sender), await AddAsync(sender)];
        async Task<SupplierValue?> LearnAsync(long id, string? contact)
        {
            var read = new SemanticDocument();
            read.Set("BT-27", "Dreimal & Söhne GmbH");
            read.Set("BT-31", "DE136695976");
            var now = read.Clone();
            if (contact is not null)
            {
                now.Set("BT-41", contact);
            }

            await app.WithScopeAsync(sp => sp.GetRequiredService<SupplierService>().LearnAsync(new SupplierLesson(id, now, read, null, ["BT-41"], SawAccount: false)));
            return (await app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().Supplier.AsNoTracking().Include(s => s.Values).SingleAsync(s => s.VatId == "DE136695976"))).Values.SingleOrDefault();
        }

        Assert.True((await LearnAsync(ids[0], "Anna"))!.IsCertain);
        Assert.Equal(("Bernd", false, "Anna"), await LearnAsync(ids[1], "Bernd") is { } second ? (second.Value, second.IsCertain, second.PreviousValue) : default);
        Assert.Equal(("Clara", false, null), await LearnAsync(ids[2], "Clara") is { } third ? (third.Value, third.IsCertain, third.PreviousValue) : default);
        Assert.Null(await LearnAsync(ids[2], null)); // nobody knows which of the others it was

        await LearnAsync(ids[0], "Anna");
        await LearnAsync(ids[1], "Bernd");
        Assert.Equal(("Bernd", true, ids[2]), await LearnAsync(ids[2], "Bernd") is { } twice ? (twice.Value, twice.IsCertain, twice.InvoiceId) : default);
    }

    [DatabaseFact]
    public async Task Without_a_name_nothing_is_filled_in_when_two_companies_fit()
    {
        using var client = await SignInAsync();
        var sender = Sender.New();
        var sister = sender.Sister;
        await FilledByHandAsync(client, sender);
        await FilledByHandAsync(client, sister, new(Answers) { ["BT-34"] = "post@suedwind.example", ["BT-41"] = "Selma Süd" });

        // the name is only a picture
        var id = await AddAsync(sender);
        await EditAsync(id, ("BT-27", null));
        var ctx = await LoadAsync(id);
        Assert.Equal((false, null), (ctx.Doc.XRechnungReady, ctx.Corrected.Get("BT-27")));
        Assert.Empty(FilledIn(ctx));
        Assert.NotNull((await ProposalsAsync(id))["BT-41"]);

        // and nobody can say whose contact it is
        await EditAsync(id, ("BT-41", "Clara Neu"));
        Assert.DoesNotContain((await SupplierAsync(sender)).Values.Concat((await SupplierAsync(sister)).Values), v => v.Value == "Clara Neu" || v.PreviousValue == "Clara Neu");

        await EditAsync(id, ("BT-27", sender.Name));
        ctx = await LoadAsync(id);
        Assert.Equal((true, Answers["BT-34"], "Clara Neu"), (ctx.Doc.XRechnungReady, ctx.Corrected.Get("BT-34"), ctx.Corrected.Get("BT-41")));
    }

    [DatabaseFact]
    public async Task An_address_on_the_page_of_a_supplier_takes_no_kind_of_another_one()
    {
        using var client = await SignInAsync();
        var sender = Sender.New();
        await FilledByHandAsync(client, sender, new(Answers) { ["BT-34"] = "4012345000009", ["BT-34-scheme"] = "0088" });
        var supplier = await SupplierAsync(sender);
        Assert.Equal(HttpStatusCode.Redirect, (await ChangeSupplierAsync(client, supplier.Id, new() { ["BT-34"] = "neu@papier.example" })).StatusCode);
        Assert.Equal(["neu@papier.example"], (await SupplierAsync(sender)).Values.Where(v => v.Term.StartsWith("BT-34", StringComparison.Ordinal)).Select(v => v.Value));
        var next = await LoadAsync(await AddAsync(sender));
        Assert.Equal((true, "neu@papier.example"), (next.Doc.XRechnungReady, next.Corrected.Get("BT-34")));
        Assert.NotEqual("0088", next.Corrected.Get("BT-34-scheme"));

        // a number does not say what it is
        var refused = await ChangeSupplierAsync(client, supplier.Id, new() { ["BT-34"] = "4012345000009" });
        Assert.Contains("Wähle die Art der Adresse.", WebUtility.HtmlDecode(await refused.Content.ReadAsStringAsync()), StringComparison.Ordinal);
    }

    [DatabaseFact]
    public async Task The_form_does_not_take_the_proposed_kind_for_another_address()
    {
        using var client = await SignInAsync();
        var sender = Sender.New();
        await FilledByHandAsync(client, sender, new(Answers) { ["BT-34"] = "4012345000009", ["BT-34-scheme"] = "0088" });
        await ChangeSupplierAsync(client, (await SupplierAsync(sender)).Id, new() { ["FillsIn"] = "false" });
        var id = await AddAsync(sender);
        var refused = await FillFormAsync(client, id, new() { ["BT-34"] = "neu@papier.example" });
        Assert.Contains("Wähle die Art der Adresse.", WebUtility.HtmlDecode(await refused.Content.ReadAsStringAsync()), StringComparison.Ordinal);
        Assert.Empty((await LoadAsync(id)).Corrections);

        await FillFormAsync(client, id, new() { ["BT-34"] = "neu@papier.example", ["BT-34-scheme"] = "EM" });
        var ctx = await LoadAsync(id);
        Assert.Equal((true, "EM"), (ctx.Doc.XRechnungReady, ctx.Corrected.Get("BT-34-scheme")));
    }

    [DatabaseFact]
    public async Task A_new_account_is_named_also_after_a_single_value_was_entered()
    {
        using var client = await SignInAsync();
        var sender = Sender.New();
        await FilledByHandAsync(client, sender);
        var other = sender.Sister with { Account = "DE02 1203 0000 0000 2020 51" };
        var id = await AddAsync(other);
        await EditAsync(id, ("BT-41", "Selma Süd"));
        Assert.Equal("Selma Süd", (await SupplierAsync(other)).Values.Single().Value);
        Assert.Contains("Neues Konto: DE02 1203 0000 0000 2020 51.", await AppFixture.TextAsync(client, $"/Invoices/XRechnung?id={id}"), StringComparison.Ordinal);

        // whoever saves the form was told
        await FillFormAsync(client, id);
        Assert.True((await LoadAsync(id)).Doc.XRechnungReady);
        Assert.True((await LoadAsync(await AddAsync(other))).Doc.XRechnungReady);
    }

    [DatabaseFact]
    public async Task What_was_filled_in_goes_when_the_name_is_put_right()
    {
        using var client = await SignInAsync();
        var sender = Sender.New();
        await FilledByHandAsync(client, sender);
        var (wrong, same) = (await AddAsync(sender), await AddAsync(sender));
        await EditAsync(wrong, ("BT-27", sender.Sister.Name));
        var ctx = await LoadAsync(wrong);
        Assert.Equal((false, null), (ctx.Doc.XRechnungReady, ctx.Corrected.Get("BT-41")));
        Assert.Empty(FilledIn(ctx));

        await EditAsync(same, ("BT-27", sender.Name + " & Co. KG"));
        ctx = await LoadAsync(same);
        Assert.Equal((true, Answers["BT-41"]), (ctx.Doc.XRechnungReady, ctx.Corrected.Get("BT-41")));
    }

    [DatabaseFact]
    public async Task What_was_entered_moves_with_the_supplier()
    {
        using var client = await SignInAsync();
        var sender = Sender.New();
        var first = await FilledByHandAsync(client, sender);
        var taken = await AddAsync(sender);
        Assert.True((await LoadAsync(taken)).Doc.XRechnungReady);

        // the name of the group stands on the invoice of its sister as well
        var sister = sender.Sister;
        await EditAsync(first.Doc.Id, ("BT-27", sister.Name));
        Assert.True((await LoadAsync(first.Doc.Id)).Doc.XRechnungReady);
        await UntilAsync(async () => !(await LoadAsync(taken)).Doc.XRechnungReady);
        Assert.Empty(FilledIn(await LoadAsync(taken)));
        Assert.Equal(Answers["BT-41"], (await LoadAsync(await AddAsync(sister))).Corrected.Get("BT-41"));
    }

    [DatabaseFact]
    public async Task An_address_that_moves_to_another_buyer_brings_no_kind_to_the_one_that_is_known()
    {
        using var client = await SignInAsync();
        var sender = Sender.New();
        var first = await FilledByHandAsync(client, sender, new(Answers) { ["BT-49"] = "4012345000009", ["BT-49-scheme"] = "0088" });
        await FilledByHandAsync(client, sender with { Buyer = "Petersen OHG" }, new(Answers) { ["BT-49"] = "eingang@petersen.example", ["BT-49-scheme"] = "" });
        await EditAsync(first.Doc.Id, ("BT-44", "Petersen OHG"));
        Assert.Equal([("BT-49", "eingang@petersen.example")], (await SupplierAsync(sender)).Values.Where(v => v.Term.StartsWith("BT-49", StringComparison.Ordinal)).Select(v => (v.Term, v.Value!)));
    }

    [DatabaseFact]
    public async Task The_kind_of_an_address_comes_back_with_the_address()
    {
        var xml = (await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Samples", "xrechnung-ubl.xml"))).Replace("<cbc:EndpointID schemeID=\"EM\">rechnung@nordlicht-it.de<", "<cbc:EndpointID schemeID=\"0088\">4012345000009<", StringComparison.Ordinal);
        var id = await app.WithScopeAsync(async sp => (await sp.GetRequiredService<InvoiceService>().AddAsync(System.Text.Encoding.UTF8.GetBytes(xml), "nummer.xml")).Document.Id);
        await app.ProcessedAsync(id);
        Assert.Equal(("4012345000009", "0088"), await AddressAsync());
        await EditAsync(id, ("BT-34", "neu@papier.example"));
        Assert.Equal(("neu@papier.example", null), await AddressAsync());
        await EditAsync(id, ("BT-34", "neuer@papier.example"));
        await app.WithScopeAsync(async sp =>
        {
            var invoices = sp.GetRequiredService<InvoiceService>();
            var ctx = (await invoices.LoadAsync(id))!;
            await invoices.RevertCorrectionAsync(ctx.Doc, ctx.ActiveCorrections(CorrectionScope.Source).Single(c => c.Key == "BT-34").Id);
        });
        Assert.Equal(("4012345000009", "0088"), await AddressAsync());
        Assert.True((await LoadAsync(id)).Doc.XRechnungReady);

        // a kind that was entered for the new address before it stays
        await EditAsync(id, ("BT-34", "neu@papier.example"));
        await EditAsync(id, ("BT-34-scheme", "0204"));
        await EditAsync(id, ("BT-34", "04011000-12345-03"));
        Assert.Equal(("04011000-12345-03", "0204"), await AddressAsync());

        async Task<(string?, string?)> AddressAsync() => await LoadAsync(id) is { } ctx ? (ctx.Corrected.Get("BT-34"), ctx.Corrected.Get("BT-34-scheme")) : default;
    }

    [DatabaseFact]
    public async Task An_empty_field_is_not_refused_when_there_is_a_proposal_for_it_since()
    {
        using var client = await SignInAsync();
        var sender = Sender.New();
        var id = await AddAsync(sender with { Account = "DE02 1203 0000 0000 2020 51" });
        var url = $"/Invoices/XRechnung?id={id}";
        var opened = await client.GetStringAsync(url);
        await FilledByHandAsync(client, sender);
        await UntilAsync(async () => !(await SupplierAsync(sender)).IsPending);

        var held = await SubmitAsync(client, url, opened, name => name == "v:BT-42" ? "" : Answers.GetValueOrDefault(name.Replace("v:", "")));
        var html = await held.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, held.StatusCode);
        Assert.Contains("Neues Konto: DE02 1203 0000 0000 2020 51.", WebUtility.HtmlDecode(html), StringComparison.Ordinal);
        Assert.Contains("name=\"v:BT-42\"", html, StringComparison.Ordinal);
        await SubmitAsync(client, url, html, _ => null);
        var ctx = await LoadAsync(id);
        Assert.Equal((true, Answers["BT-42"]), (ctx.Doc.XRechnungReady, ctx.Corrected.Get("BT-42")));
        Assert.DoesNotContain("Vorschlag nicht übernommen", await AppFixture.TextAsync(client, $"/Invoices/History?id={id}"), StringComparison.Ordinal);
    }

    /// <summary>The usual letterhead: the name is a picture, street and city are text.</summary>
    [DatabaseFact]
    public async Task A_name_that_is_only_in_the_logo_is_entered_once()
    {
        using var client = await SignInAsync();
        var sender = Sender.New();
        var logo = sender with { Name = "" };
        var id = await AddAsync(logo);
        var read = await LoadAsync(id);
        Assert.Equal((false, null, "Lindenallee 7", "80331", sender.Buyer), (read.Doc.XRechnungReady, read.Doc.SellerName, read.Extracted.Get("BT-35"), read.Extracted.Get("BT-38"), read.Extracted.Get("BT-44")));
        var asked = await ProposalsAsync(id);
        Assert.Equal((true, null), (asked.TryGetValue("BT-27", out var proposal), proposal));
        Assert.DoesNotContain("BT-35", asked.Keys);

        var first = await FilledByHandAsync(client, logo, new(Answers) { ["BT-27"] = sender.Name });
        Assert.Equal((sender.Name, "Lindenallee 7"), (first.Doc.SellerName, first.Corrected.Get("BT-35")));

        var second = await LoadAsync(await AddAsync(logo));
        Assert.Equal((true, sender.Name), (second.Doc.XRechnungReady, second.Doc.SellerName));
        Assert.Contains(FilledIn(second), c => c.Key == "BT-27" && c.Reason == SupplierMemory.Reason);
        await UntilAsync(async () => (await LoadAsync(id)).Doc.XRechnungReady);
    }

    [DatabaseFact]
    public async Task An_invoice_without_a_name_follows_the_one_it_was_completed_from()
    {
        using var client = await SignInAsync();
        var sender = Sender.New();
        var nameless = sender with { Name = "", HasAddress = false };
        var first = await FilledByHandAsync(client, nameless, new(Answers) { ["BT-27"] = sender.Name, ["BT-35"] = "Lindenallee 7", ["BT-37"] = "München", ["BT-38"] = "80331", ["BT-40"] = "DE" });
        Assert.False(first.Extracted.Has("BT-27"));
        var taken = await AddAsync(nameless);
        Assert.Equal((true, sender.Name), ((await LoadAsync(taken)).Doc.XRechnungReady, (await LoadAsync(taken)).Corrected.Get("BT-27")));

        // there is only one company: it has another name than was entered
        await EditAsync(first.Doc.Id, ("BT-27", sender.Sister.Name));
        await UntilAsync(async () => (await LoadAsync(taken)).Corrected.Get("BT-27") == sender.Sister.Name);
        Assert.True((await LoadAsync(taken)).Doc.XRechnungReady);
    }

    [DatabaseFact]
    public async Task An_invoice_without_a_name_loses_what_belongs_to_the_other_company()
    {
        using var client = await SignInAsync();
        var sender = Sender.New();
        var nameless = sender with { Name = "", HasAddress = false };
        await EditAsync(await AddAsync(nameless), ("BT-27", sender.Name));
        var first = await FilledByHandAsync(client, nameless, new(Answers) { ["BT-27"] = sender.Name, ["BT-35"] = "Lindenallee 7", ["BT-37"] = "München", ["BT-38"] = "80331", ["BT-40"] = "DE" });
        var taken = await AddAsync(nameless);
        Assert.Equal((true, sender.Name), ((await LoadAsync(taken)).Doc.XRechnungReady, (await LoadAsync(taken)).Corrected.Get("BT-27")));

        await EditAsync(first.Doc.Id, ("BT-27", sender.Sister.Name));
        Assert.Equal(Answers["BT-41"], (await SupplierAsync(sender.Sister)).Values.Single(v => v.Term == "BT-41").Value);
        await UntilAsync(async () => !(await LoadAsync(taken)).Doc.XRechnungReady);
        Assert.Empty(FilledIn(await LoadAsync(taken)));
    }

    [DatabaseFact]
    public async Task A_kind_that_was_entered_for_another_address_goes_with_it()
    {
        using var client = await SignInAsync();
        var sender = Sender.New();
        await FilledByHandAsync(client, sender);
        var (reverted, undone) = (await AddAsync(sender), await AddAsync(sender));
        foreach (var id in new[] { reverted, undone })
        {
            await EditAsync(id, ("BT-34", "04011000-12345-03"));
            await EditAsync(id, ("BT-34-scheme", "0204"));
            Assert.Equal((true, "0204"), ((await LoadAsync(id)).Doc.XRechnungReady, (await LoadAsync(id)).Corrected.Get("BT-34-scheme")));
            await app.WithScopeAsync(async sp =>
            {
                var invoices = sp.GetRequiredService<InvoiceService>();
                var ctx = (await invoices.LoadAsync(id))!;
                var address = ctx.ActiveCorrections(CorrectionScope.Source).Single(c => c.Key == "BT-34");
                await (id == reverted ? invoices.RevertCorrectionAsync(ctx.Doc, address.Id) : invoices.UndoAsync(ctx.Doc, address.ActionId!.Value));
            });
            var now = await LoadAsync(id);
            Assert.Equal((true, Answers["BT-34"]), (now.Doc.XRechnungReady, now.Corrected.Get("BT-34")));
            Assert.NotEqual("0204", now.Corrected.Get("BT-34-scheme"));
        }

        // emptied first, then another one
        await EditAsync(undone, ("BT-34", "04011000-12345-03"), ("BT-34-scheme", "0204"));
        await EditAsync(undone, ("BT-34", null));
        await EditAsync(undone, ("BT-34", "neu@papier.example"));
        Assert.Null((await LoadAsync(undone)).Corrected.Get("BT-34-scheme"));
    }

    private Task RevertAsync(long id, string key) => app.WithScopeAsync(async sp =>
    {
        var invoices = sp.GetRequiredService<InvoiceService>();
        var ctx = (await invoices.LoadAsync(id))!;
        await invoices.RevertCorrectionAsync(ctx.Doc, ctx.ActiveCorrections(CorrectionScope.Source).Single(c => c.Key == key).Id);
    });

    [DatabaseFact]
    public async Task The_kind_of_the_address_that_counts_again_is_the_one_it_had()
    {
        using var client = await SignInAsync();
        foreach (var isKindFirst in new[] { true, false })
        {
            var sender = Sender.New();
            await FilledByHandAsync(client, sender, new(Answers) { ["BT-34"] = "4012345000009", ["BT-34-scheme"] = "0088" });
            var id = await AddAsync(sender);
            foreach (var isKind in new[] { isKindFirst, !isKindFirst })
            {
                await EditAsync(id, isKind ? ("BT-34-scheme", "0204") : ("BT-34", "04011000-12345-03"));
            }

            await RevertAsync(id, "BT-34");
            var ctx = await LoadAsync(id);

            // put right at the address that was filled in, it is the kind of that one; entered for the other address it goes with it
            Assert.Equal((true, "4012345000009", isKindFirst ? "0204" : "0088"), (ctx.Doc.XRechnungReady, ctx.Corrected.Get("BT-34"), ctx.Corrected.Get("BT-34-scheme")));
            Assert.Equal(!isKindFirst, (await AppFixture.TextAsync(client, $"/Invoices/History?id={id}")).Contains("„0204“ auch nicht.", StringComparison.Ordinal));
        }
    }

    [DatabaseFact]
    public async Task A_number_never_gets_the_kind_of_the_mail_address_before()
    {
        using var client = await SignInAsync();
        var sender = Sender.New();
        await FilledByHandAsync(client, sender);
        var id = await AddAsync(sender);
        await EditAsync(id, ("BT-34", "04011000-12345-03"));
        await EditAsync(id, ("BT-34-scheme", "0204"));
        Assert.True((await LoadAsync(id)).Doc.XRechnungReady);
        await RevertAsync(id, "BT-34-scheme");
        var ctx = await LoadAsync(id);
        Assert.Equal((false, null), (ctx.Doc.XRechnungReady, ctx.Corrected.Get("BT-34-scheme")));
        Assert.Null((await ProposalsAsync(id))["BT-34-scheme"]);
    }

    /// <summary>An invoice of a group of companies as the memory sees it.</summary>
    private static SemanticDocument Read(params (string Key, string Value)[] values)
    {
        var doc = new SemanticDocument();
        foreach (var (key, value) in values)
        {
            doc.Set(key, value);
        }

        return doc;
    }

    /// <summary>Teaches the memory what a person entered at an invoice: all of it, with those keys changed just now.</summary>
    private Task TeachAsync(long id, SemanticDocument read, string[] keys, params (string Key, string? Value)[] byHand)
    {
        var now = read.Clone();
        foreach (var (key, value) in byHand)
        {
            now.Put(key, value, Confidence.High, null);
        }

        return app.WithScopeAsync(sp => sp.GetRequiredService<SupplierService>().LearnAsync(new SupplierLesson(id, now, read, null, keys, SawAccount: false) { ByHand = [.. byHand.Where(b => b.Value is not null).Select(b => b.Key)] }));
    }

    private Task<SupplierMatch?> MatchAsync(SemanticDocument read) => app.WithScopeAsync(sp => sp.GetRequiredService<SupplierService>().FindAsync(InvoiceParties.Of(read, read, null)));

    [DatabaseFact]
    public async Task Two_entries_with_one_name_are_one_company()
    {
        var sender = Sender.New();
        long[] ids = [await AddAsync(sender), await AddAsync(sender), await AddAsync(sender), await AddAsync(sender)];
        const string name = "Doppelt & Söhne GmbH", vat = "DE811569869", tax = "181/815/08155";
        var onlyTax = Read(("BT-27", name), ("BT-32", tax), ("BT-38", "10115"));
        await TeachAsync(ids[0], onlyTax, ["BT-41"], ("BT-41", "Anna"));
        await TeachAsync(ids[1], Read(("BT-27", name), ("BT-31", vat), ("BT-38", "20095")), ["BT-41"], ("BT-41", "Bernd"));
        await TeachAsync(ids[2], Read(("BT-27", name), ("BT-31", vat), ("BT-32", tax), ("BT-38", "20095")), ["BT-42"], ("BT-42", "+49 40 1"));
        var match = await MatchAsync(onlyTax);
        Assert.Equal((true, "Anna"), (match!.IsCertain, match.Supplier.Values.Single(v => v.Term == "BT-41").Value));
        await TeachAsync(ids[3], onlyTax, ["BT-43"], ("BT-43", "anna@doppelt.example"));
        Assert.Contains((await MatchAsync(onlyTax))!.Supplier.Values, v => v.Term == "BT-43");
    }

    [DatabaseFact]
    public async Task A_company_that_is_known_by_less_is_in_question_too()
    {
        var sender = Sender.New();
        long[] ids = [await AddAsync(sender), await AddAsync(sender)];
        const string vat = "DE129273398", tax = "201/123/45678", place = "50667";
        await TeachAsync(ids[0], Read(("BT-27", "Rheinwerk Handel GmbH"), ("BT-31", vat), ("BT-32", tax), ("BT-38", place)), ["BT-41"], ("BT-41", "Anna"));
        await TeachAsync(ids[1], Read(("BT-27", "Domblick Technik AG"), ("BT-32", tax), ("BT-38", place)), ["BT-41"], ("BT-41", "Bernd"));
        Assert.False((await MatchAsync(Read(("BT-31", vat), ("BT-32", tax), ("BT-38", place))))!.IsCertain);
        var named = await MatchAsync(Read(("BT-27", "Domblick Technik AG"), ("BT-31", vat), ("BT-32", tax), ("BT-38", place)));
        Assert.Equal((true, "Bernd"), (named!.IsCertain, named.Supplier.Values.Single().Value));
    }

    [DatabaseFact]
    public async Task Where_nobody_can_say_whose_it_is_a_slip_is_put_right_and_the_rest_waits_for_the_name()
    {
        var sender = Sender.New();
        long[] ids = [await AddAsync(sender), await AddAsync(sender), await AddAsync(sender), await AddAsync(sender)];
        const string vat = "DE143593636", place = "20095";
        var nameless = Read(("BT-31", vat), ("BT-38", place));
        var (one, two) = (Read(("BT-27", "Elbkontor Papier GmbH"), ("BT-31", vat), ("BT-38", place)), Read(("BT-27", "Hafenblick Logistik AG"), ("BT-31", vat), ("BT-38", place)));
        await TeachAsync(ids[0], nameless, ["BT-41", "BT-42"], ("BT-41", "Ana"), ("BT-42", "+49 40 1"));
        await TeachAsync(ids[1], one, ["BT-43"], ("BT-43", "post@elbkontor.example"));
        await TeachAsync(ids[2], two, ["BT-41"], ("BT-41", "Hein"));
        async Task<string> KnownAsync(SemanticDocument read) => string.Join(' ', (await MatchAsync(read))!.Supplier.Values.OrderBy(v => v.Term).Select(v => v.Value));
        Assert.Equal(("Ana +49 40 1 post@elbkontor.example", "Hein"), (await KnownAsync(one), await KnownAsync(two)));

        await TeachAsync(ids[0], nameless, ["BT-41"], ("BT-41", "Anna"), ("BT-42", "+49 40 1"));
        await TeachAsync(ids[0], nameless, ["BT-42"], ("BT-41", "Anna"), ("BT-42", null));
        Assert.Equal(("Anna post@elbkontor.example", "Hein"), (await KnownAsync(one), await KnownAsync(two)));

        // something new is of nobody until the name is there
        await TeachAsync(ids[3], nameless, ["BT-42"], ("BT-42", "+49 40 2"));
        Assert.Equal(("Anna post@elbkontor.example", "Hein"), (await KnownAsync(one), await KnownAsync(two)));
        await TeachAsync(ids[3], nameless, ["BT-27"], ("BT-42", "+49 40 2"), ("BT-27", "Hafenblick Logistik AG"));
        Assert.Equal(("Anna post@elbkontor.example", "Hafenblick Logistik AG Hein +49 40 2"), (await KnownAsync(one), await KnownAsync(two)));
    }

    private static async Task UntilAsync(Func<Task<bool>> condition)
    {
        for (var i = 0; !await condition(); i++)
        {
            Assert.True(i < 100, "It did not happen in time.");
            await Task.Delay(200);
        }
    }
}
