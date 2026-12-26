using System.Net;
using System.Text.RegularExpressions;
using InvoiceMesh.Core.Semantics;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace InvoiceMesh.Tests.Integration;

/// <summary>Forms of a document: only what a person changed is written, two people do not overwrite each other, and what was done can be taken back in one go.</summary>
[Collection(IntegrationCollection.Name)]
public sealed partial class DocumentEditTests(AppFixture app) : IClassFixture<AppFixture>
{
    private const string Paper = "Papierladen Probe GmbH\nLindenallee 7\n80331 München\nRechnungsempfänger\nHansen & Söhne KG\nAm Markt 3\n24103 Kiel\nRechnungsnummer: E-{0}\nRechnungsdatum: 01.12.2026\n"
        + "Pos   Bezeichnung   Menge   Einzelpreis   Betrag\n1   Kopierpapier   10 Stk   4,50 €   45,00 €\n2   Ordner   2 Stk   27,50 €   55,00 €\n3   Locher   1 Stk   20,00 €   20,00 €\n"
        + "Nettobetrag   120,00 €\nzzgl. 19 % MwSt.   22,80 €\nGesamtbetrag   142,80 €\nUSt-IdNr.: DE 811 907 980";

    private static int _number = 100;

    [GeneratedRegex("name=\"opened\" value=\"([^\"]+)\"")]
    private static partial Regex Opened { get; }

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex Token { get; }

    [GeneratedRegex("<input[^>]*name=\"keys\" value=\"([^\"]+)\"")]
    private static partial Regex Keys { get; }

    private async Task<(HttpClient Client, long Id)> PaperAsync()
    {
        await app.EnsureAdminAsync();
        var paper = Paper.Replace("{0}", $"{Interlocked.Increment(ref _number)}", StringComparison.Ordinal);
        var id = await app.WithScopeAsync(async sp => (await sp.GetRequiredService<InvoiceService>().AddAsync(DemoData.TextPdf(paper), $"formular-{Guid.NewGuid():N}.pdf")).Document.Id);
        await app.ProcessedAsync(id);
        var client = app.NewClient();
        await AppFixture.LoginAsync(client, "admin@example.com", "Start12345");
        return (client, id);
    }

    private Task<InvoiceContext> LoadAsync(long id) => app.WithScopeAsync(async sp => (await sp.GetRequiredService<InvoiceService>().LoadAsync(id))!);

    private static string Item(long id, int? n) => $"/Invoices/Item?id={id}&group=BG-25" + (n is null ? "" : $"&n={n}");

    /// <summary>A form as a browser holds it: opened now, sent later.</summary>
    private sealed record Form(HttpClient Client, string Url, string Html, Dictionary<string, string> Fields)
    {
        public async Task<HttpResponseMessage> SendAsync(string? handler = null, params (string Name, string Value)[] typed)
        {
            var body = new Dictionary<string, string>(Fields);
            foreach (var (name, value) in typed)
            {
                body[name] = value;
            }

            return await Client.PostAsync(Url + (handler is null ? "" : "&handler=" + handler), new FormUrlEncodedContent(body));
        }
    }

    private static async Task<Form> OpenAsync(HttpClient client, string url, params string[] hidden)
    {
        var html = await client.GetStringAsync(url);
        var fields = new Dictionary<string, string> { ["__RequestVerificationToken"] = WebUtility.HtmlDecode(Token.Match(html).Groups[1].Value), ["opened"] = Opened.Match(html).Groups[1].Value };
        foreach (var name in hidden)
        {
            fields[name] = Regex.Match(html, $"name=\"{name}\" value=\"([^\"]+)\"").Groups[1].Value;
        }

        return new Form(client, url, WebUtility.HtmlDecode(html), fields);
    }

    [DatabaseFact]
    public async Task Two_people_at_one_line_keep_what_the_other_one_changed()
    {
        var (client, id) = await PaperAsync();
        using var _ = client;
        var mine = await OpenAsync(client, Item(id, 1), "AddsNew");
        var theirs = await OpenAsync(client, Item(id, 1), "AddsNew");
        await theirs.SendAsync(null, ("BT-153", "Kopierpapier A4"), ("BT-129", "10"));
        Assert.Equal(HttpStatusCode.Redirect, (await mine.SendAsync(null, ("BT-153", "Kopierpapier"), ("BT-129", "12"))).StatusCode);

        var line = (await LoadAsync(id)).Corrected.Items(SemanticCatalog.Lines)[0];
        Assert.Equal(("Kopierpapier A4", "12"), (line.Get("BT-153"), line.Get("BT-129")));

        // the same value: nothing is saved, and the page says what is there now and shows what was typed
        var stale = await mine.SendAsync(null, ("BT-153", "Druckerpapier"), ("BT-127", "Notiz"));
        Assert.Equal(HttpStatusCode.OK, stale.StatusCode);
        var page = await AppFixture.TextAsync(stale);
        Assert.Contains("value=\"Druckerpapier\"", page, StringComparison.Ordinal);
        Assert.Contains("Kopierpapier A4", page, StringComparison.Ordinal);
        line = (await LoadAsync(id)).Corrected.Items(SemanticCatalog.Lines)[0];
        Assert.Equal(("Kopierpapier A4", null), (line.Get("BT-153"), line.Get("BT-127")));
    }

    [DatabaseFact]
    public async Task Two_people_who_add_a_line_get_two_lines()
    {
        var (client, id) = await PaperAsync();
        using var _ = client;
        var one = await OpenAsync(client, Item(id, null), "AddsNew");
        var two = await OpenAsync(client, Item(id, null), "AddsNew");
        await one.SendAsync(null, ("BT-153", "Stifte"));
        await two.SendAsync(null, ("BT-153", "Mappen"));
        var lines = (await LoadAsync(id)).Corrected.Items(SemanticCatalog.Lines);
        Assert.Equal(["Kopierpapier", "Ordner", "Locher", "Stifte", "Mappen"], lines.Select(l => l.Get("BT-153")));
    }

    [DatabaseFact]
    public async Task A_line_without_a_value_is_not_added()
    {
        var (client, id) = await PaperAsync();
        using var _ = client;
        var form = await OpenAsync(client, Item(id, null), "AddsNew");
        var answer = await form.SendAsync(null, ("BT-126", "4"), ("BT-153", ""));
        Assert.Contains("Gib mindestens einen Wert ein.", await AppFixture.TextAsync(answer), StringComparison.Ordinal);
        Assert.Equal(3, (await LoadAsync(id)).Corrected.Items(SemanticCatalog.Lines).Count);
    }

    [DatabaseFact]
    public async Task Saving_without_a_change_changes_nothing()
    {
        var (client, id) = await PaperAsync();
        using var _ = client;
        await app.WithScopeAsync(async sp =>
        {
            var invoices = sp.GetRequiredService<InvoiceService>();
            await invoices.CorrectAsync((await invoices.LoadAsync(id))!.Doc, CorrectionScope.Source, new Dictionary<string, string?> { ["BT-22"] = "Erste Zeile\nZweite Zeile", ["BG-25[1]/BT-146"] = "4.123456" }, null, null);
        });
        var before = await LoadAsync(id);

        // a browser sends line breaks as CR LF, and a price with every decimal the field shows
        var note = await OpenAsync(client, $"/Invoices/Details?id={id}&wert=BT-22");
        Assert.Equal(HttpStatusCode.Redirect, (await note.SendAsync("Value", ("key", "BT-22"), ("value", "Erste Zeile\r\nZweite Zeile"))).StatusCode);
        var line = await OpenAsync(client, Item(id, 1), "AddsNew");
        Assert.Contains("value=\"4,123456\"", line.Html, StringComparison.Ordinal);
        await line.SendAsync(null, ("BT-153", "Kopierpapier"), ("BT-129", "10"), ("BT-146", "4,123456"), ("BT-131", "45,00"));

        // the only thing that is new: the person looked at the line, so what was read with doubt counts
        var after = await LoadAsync(id);
        Assert.Equal("Erste Zeile\nZweite Zeile", after.Corrected.Get("BT-22"));
        Assert.DoesNotContain(after.Corrections.Skip(before.Corrections.Count), c => c.Value != c.PreviousValue);
    }

    [DatabaseFact]
    public async Task A_deleted_line_is_one_entry_of_the_history_and_comes_back_with_one_click()
    {
        var (client, id) = await PaperAsync();
        using var _ = client;
        await AppFixture.PostFormAsync(client, Item(id, 2), new Dictionary<string, string>(), Item(id, 2) + "&handler=Delete");
        Assert.Contains("Position 2 ist gelöscht.", await AppFixture.TextAsync(client, $"/Invoices/Details?id={id}"), StringComparison.Ordinal);

        // the way from line to line leaves it out, and its page leads back to the document
        var first = await OpenAsync(client, Item(id, 1), "AddsNew");
        var next = await first.SendAsync("Next", ("BT-153", "Kopierpapier"));
        Assert.Equal("3", AppFixture.LocationQuery(next, "n"));
        Assert.Equal("/Invoices/Details", AppFixture.LocationPath(await client.GetAsync(Item(id, 2))));

        var history = await AppFixture.TextAsync(client, $"/Invoices/History?id={id}");
        Assert.Single(Regex.Matches(history, "handler=Undo"));
        Assert.DoesNotContain("handler=Revert", history, StringComparison.Ordinal);
        var action = Regex.Match(history, "done=([0-9a-f-]{36})", RegexOptions.IgnoreCase).Groups[1].Value;
        await AppFixture.PostFormAsync(client, $"/Invoices/History?id={id}", new Dictionary<string, string>(), $"/Invoices/History?id={id}&handler=Undo&done={action}");

        var lines = (await LoadAsync(id)).Corrected.Items(SemanticCatalog.Lines);
        Assert.Equal(["Kopierpapier", "Ordner", "Locher"], lines.Select(l => l.Get("BT-153")));
        Assert.DoesNotContain("handler=Undo", await AppFixture.TextAsync(client, $"/Invoices/History?id={id}"), StringComparison.Ordinal);
    }

    [DatabaseFact]
    public async Task A_field_that_shows_a_value_of_the_document_corrects_the_document()
    {
        var (client, id) = await PaperAsync();
        using var _ = client;
        var form = await OpenAsync(client, $"/Invoices/Data?id={id}&feld=invoice.number");
        Assert.DoesNotContain("Gilt nur für deine Felder und Exporte.", form.Html, StringComparison.Ordinal);
        await form.SendAsync("Field", ("feld", "invoice.number"), ("value", "NEU-1"));
        var after = await LoadAsync(id);
        Assert.Equal(("NEU-1", "NEU-1"), (after.Corrected.Get("BT-1"), after.Doc.InvoiceNumber));
        Assert.DoesNotContain(after.Corrections, c => c.Scope == CorrectionScope.Target);

        // a value set by hand for the fields alone does not outlive a later correction of the document
        await app.WithScopeAsync(async sp =>
        {
            var invoices = sp.GetRequiredService<InvoiceService>();
            var ctx = (await invoices.LoadAsync(id))!;
            await invoices.CorrectAsync(ctx.Doc, CorrectionScope.Target, new Dictionary<string, string?> { ["invoice.number"] = "NUR-FELD" }, null, ctx.Report!.TargetSchemaId);
        });
        Assert.Contains("NUR-FELD", (await LoadAsync(id)).NormalizedJson(), StringComparison.Ordinal);
        var value = await OpenAsync(client, $"/Invoices/Details?id={id}&wert=BT-1");
        await value.SendAsync("Value", ("key", "BT-1"), ("value", "NEU-2"));
        var last = await LoadAsync(id);
        Assert.Contains("NEU-2", last.NormalizedJson(), StringComparison.Ordinal);
        Assert.DoesNotContain("NUR-FELD", last.NormalizedJson(), StringComparison.Ordinal);
    }

    [DatabaseFact]
    public async Task A_field_of_a_line_reaches_its_line_when_another_one_is_deleted_meanwhile()
    {
        var (client, id) = await PaperAsync();
        using var _ = client;
        var ordner = await OpenAsync(client, $"/Invoices/Data?id={id}&feld=lines[2].name", "place");
        var kopierpapier = await OpenAsync(client, $"/Invoices/Data?id={id}&feld=lines[1].name", "place");
        Assert.Equal(("BG-25[2]", "BG-25[1]"), (ordner.Fields["place"], kopierpapier.Fields["place"]));
        await AppFixture.PostFormAsync(client, Item(id, 1), new Dictionary<string, string>(), Item(id, 1) + "&handler=Delete");

        // what was the second entry is the first one now, and what was the first is gone
        await ordner.SendAsync("Field", ("feld", "lines[2].name"), ("value", "Ordner blau"));
        await kopierpapier.SendAsync("Field", ("feld", "lines[1].name"), ("value", "Papier"));
        Assert.Contains("Diesen Eintrag gibt es nicht mehr.", await AppFixture.TextAsync(client, $"/Invoices/Data?id={id}"), StringComparison.Ordinal);
        Assert.Equal([null, "Ordner blau", "Locher"], (await LoadAsync(id)).Corrected.Items(SemanticCatalog.Lines).Select(l => l.Get("BT-153")));
    }

    [DatabaseFact]
    public async Task A_wrong_form_comes_back_with_what_was_typed()
    {
        var (client, id) = await PaperAsync();
        using var _ = client;
        var value = await OpenAsync(client, $"/Invoices/Details?id={id}&wert=BT-112");
        var page = await AppFixture.TextAsync(await value.SendAsync("Value", ("key", "BT-112"), ("value", "etwa hundert"), ("reason", "geschätzt")));
        Assert.Contains("value=\"etwa hundert\"", page, StringComparison.Ordinal);
        Assert.Contains("value=\"geschätzt\"", page, StringComparison.Ordinal);
        Assert.Contains("Das ist keine Zahl", page, StringComparison.Ordinal);

        var field = await OpenAsync(client, $"/Invoices/Data?id={id}&feld=totals.grossTotal");
        page = await AppFixture.TextAsync(await field.SendAsync("Field", ("feld", "totals.grossTotal"), ("value", "158.125")));
        Assert.Contains("value=\"158.125\"", page, StringComparison.Ordinal);
        Assert.Equal(142.80m, (await LoadAsync(id)).Corrected.Decimal("BT-112"));
    }

    [DatabaseFact]
    public async Task What_an_XRechnung_needs_is_one_form()
    {
        var (client, id) = await PaperAsync();
        using var _ = client;
        Assert.Contains($"/Invoices/XRechnung?id={id}", await AppFixture.TextAsync(client, $"/Invoices/Details?id={id}"), StringComparison.Ordinal);
        var form = await OpenAsync(client, $"/Invoices/XRechnung?id={id}");
        var keys = Keys.Matches(form.Html).Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(keys.Count, keys.Distinct().Count());
        Assert.InRange(keys.Count, 5, 20);

        var typed = new Dictionary<string, string>
        {
            ["BT-10"] = "K-1", ["BT-34"] = "a@example.com", ["BT-34-scheme"] = "EM", ["BT-49"] = "b@example.com", ["BT-49-scheme"] = "EM", ["BT-40"] = "DE", ["BT-55"] = "DE", ["BT-41"] = "Anna Probe",
            ["BT-42"] = "+49 89 1", ["BT-43"] = "a@example.com", ["BT-81"] = "30", ["BT-23"] = "urn:fdc:peppol.eu:2017:poacc:billing:01:1.0", ["BT-9"] = "31.12.2026", ["BT-20"] = "14 Tage", ["BT-84"] = "DE02120300000000202051",
            ["BT-130"] = "H87", ["BT-151"] = "S", ["BT-152"] = "19", ["BT-118"] = "S", ["BT-119"] = "19", ["BT-116"] = "120", ["BT-117"] = "22,80", ["BT-106"] = "120", ["BT-109"] = "120", ["BT-110"] = "22,80", ["BT-115"] = "142,80",
        };
        var body = form.Fields.Select(f => (f.Key, f.Value)).Concat(keys.Select(k => ("keys", k))).Concat(keys.Select(k => k.Split(' ')[0]).Select(k => ("v:" + k, typed.GetValueOrDefault(k[(k.LastIndexOf('/') + 1)..], "")))).ToList();
        var answer = await client.PostAsync(form.Url, new FormUrlEncodedContent(body.Select(b => KeyValuePair.Create(b.Item1, b.Item2))));
        Assert.True(answer.StatusCode == HttpStatusCode.Redirect, answer.StatusCode == HttpStatusCode.OK ? await AppFixture.TextAsync(answer) : answer.StatusCode.ToString());
        var after = await LoadAsync(id);
        Assert.True(after.Doc.XRechnungReady, string.Join(" | ", after.XRechnungProblems.Select(p => $"{p.Location}: {p.Message}")));
        Assert.Equal("/Invoices/Files", AppFixture.LocationPath(answer));
    }

    [DatabaseFact]
    public async Task A_confirmed_document_says_who_it_was_and_can_be_opened_again()
    {
        var (client, id) = await PaperAsync();
        using var _ = client;
        var url = $"/Invoices/Details?id={id}";
        await AppFixture.PostFormAsync(client, url, new Dictionary<string, string>(), url + "&handler=Reviewed");
        Assert.NotNull((await LoadAsync(id)).Doc.ReviewedDate);
        Assert.Contains("Bestätigt von", await AppFixture.TextAsync(client, url), StringComparison.Ordinal);
        await AppFixture.PostFormAsync(client, url, new Dictionary<string, string>(), url + "&handler=TakeBack");
        Assert.Null((await LoadAsync(id)).Doc.ReviewedDate);
    }

    [DatabaseFact]
    public async Task A_deleted_document_has_a_page_and_comes_back()
    {
        var (client, id) = await PaperAsync();
        using var _ = client;
        var url = $"/Invoices/Details?id={id}";
        await AppFixture.PostFormAsync(client, url, new Dictionary<string, string>(), url + "&handler=Delete");
        Assert.Contains($"handler=Undelete&ids={id}", await AppFixture.TextAsync(client, "/Invoices"), StringComparison.Ordinal);
        Assert.Contains($"/Invoices/Deleted?id={id}", await AppFixture.TextAsync(client, "/Invoices?view=deleted"), StringComparison.Ordinal);
        Assert.Equal("/Invoices/Deleted", AppFixture.LocationPath(await client.GetAsync(url)));
        Assert.Contains("Dieser Beleg ist gelöscht", await AppFixture.TextAsync(client, $"/Invoices/Deleted?id={id}"), StringComparison.Ordinal);

        await AppFixture.PostFormAsync(client, "/Invoices?view=deleted", new Dictionary<string, string> { ["ids"] = $"{id}" }, "/Invoices?handler=Restore&view=deleted");
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(url)).StatusCode);
        await AppFixture.PostFormAsync(client, url, new Dictionary<string, string>(), url + "&handler=Delete");
        await AppFixture.PostFormAsync(client, "/Invoices", new Dictionary<string, string>(), $"/Invoices?handler=Undelete&ids={id}");
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(url)).StatusCode);
    }
}
