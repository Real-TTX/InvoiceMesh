using System.Net;
using InvoiceMesh.Core.Semantics;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace InvoiceMesh.Tests.Integration;

/// <summary>The page of a document: values are typed the German way, confirmed by section, lines are changed and removed on their own page, and the extraction stays as it was.</summary>
[Collection(IntegrationCollection.Name)]
public sealed class DocumentPageTests(AppFixture app) : IClassFixture<AppFixture>
{
    private const string Paper = "Papierladen Probe GmbH\nLindenallee 7\n80331 München\nRechnungsempfänger\nHansen & Söhne KG\nAm Markt 3\n24103 Kiel\nRechnungsnummer: L-77\nRechnungsdatum: 01.12.2026\n"
        + "Pos   Bezeichnung   Menge   Einzelpreis   Betrag\n1   Kopierpapier   10 Stk   4,50 €   45,00 €\n2   Ordner   2 Stk   27,50 €   55,00 €\nNettobetrag   100,00 €\nzzgl. 19 % MwSt.   19,00 €\nGesamtbetrag   119,00 €";

    private async Task<(HttpClient Client, long Id)> PaperAsync(string paper = Paper)
    {
        await app.EnsureAdminAsync();
        var id = await app.WithScopeAsync(async sp => (await sp.GetRequiredService<InvoiceService>().AddAsync(DemoData.TextPdf(paper), $"papier-{Guid.NewGuid():N}.pdf")).Document.Id);
        await app.ProcessedAsync(id);
        var client = app.NewClient();
        await AppFixture.LoginAsync(client, "admin@example.com", "Start12345");
        return (client, id);
    }

    private Task<InvoiceContext> LoadAsync(long id) => app.WithScopeAsync(async sp => (await sp.GetRequiredService<InvoiceService>().LoadAsync(id))!);

    private static Task<HttpResponseMessage> PostAsync(HttpClient client, long id, string handler, Dictionary<string, string> fields)
        => AppFixture.PostFormAsync(client, $"/Invoices/Details?id={id}&wert=BT-9", fields, $"/Invoices/Details?id={id}&handler={handler}");

    [DatabaseFact]
    public async Task A_value_is_typed_the_German_way_and_a_wrong_form_is_refused()
    {
        var (client, id) = await PaperAsync();
        using var _ = client;
        var page = await AppFixture.TextAsync(client, $"/Invoices/Details?id={id}&wert=BT-112");
        Assert.Contains("L-77", page);

        await PostAsync(client, id, "Value", new() { ["key"] = "BT-112", ["value"] = "1.190,00" });
        await PostAsync(client, id, "Value", new() { ["key"] = "BT-9", ["value"] = "31.12.2026", ["reason"] = "laut Telefonat" });
        var changed = await LoadAsync(id);
        Assert.Equal("1190", changed.Corrected.Get("BT-112"));
        Assert.Equal("2026-12-31", changed.Corrected.Get("BT-9"));
        Assert.NotEqual("1190", changed.Extracted.Get("BT-112"));

        // letters are no amount: the value stays, and the page says what is expected
        var refused = await PostAsync(client, id, "Value", new() { ["key"] = "BT-112", ["value"] = "etwa hundert" });
        var text = refused.StatusCode == HttpStatusCode.Redirect ? await AppFixture.TextAsync(client, refused.Headers.Location!.ToString()) : await AppFixture.TextAsync(refused);
        Assert.Contains("Das ist keine Zahl", text);
        Assert.Equal("1190", (await LoadAsync(id)).Corrected.Get("BT-112"));

        // taken back: what was read counts again
        var correction = (await LoadAsync(id)).Corrections.First(c => c.Key == "BT-112").Id;
        await PostAsync(client, id, "Revert", new() { ["correctionId"] = correction.ToString(System.Globalization.CultureInfo.InvariantCulture) });
        Assert.Equal(changed.Extracted.Get("BT-112"), (await LoadAsync(id)).Corrected.Get("BT-112"));
    }

    [DatabaseFact]
    public async Task Changes_at_the_same_moment_wait_for_each_other_and_none_is_lost()
    {
        var (client, id) = await PaperAsync();
        using var _ = client;
        var fields = new Dictionary<string, string> { ["BT-9"] = "31.12.2026", ["BT-10"] = "Leitweg-1", ["BT-13"] = "B-1", ["BT-19"] = "4711" };
        var answers = await Task.WhenAll(fields.Select(f => PostAsync(client, id, "Value", new() { ["key"] = f.Key, ["value"] = f.Value })));
        Assert.All(answers, a => Assert.Equal(HttpStatusCode.Redirect, a.StatusCode));

        var after = await LoadAsync(id);
        Assert.Equal("2026-12-31", after.Corrected.Get("BT-9"));
        Assert.Equal(["Leitweg-1", "B-1", "4711"], new[] { "BT-10", "BT-13", "BT-19" }.Select(k => after.Corrected.Get(k)));
        Assert.Equal(new DateOnly(2026, 12, 31), after.Doc.DueDate);
        var numbers = await app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().InvoiceRevision.Where(r => r.InvoiceId == id).OrderBy(r => r.Number).Select(r => r.Number).ToListAsync());
        Assert.Equal(Enumerable.Range(1, 5), numbers);
    }

    [DatabaseFact]
    public async Task Confirming_a_value_makes_it_certain_and_changes_nothing()
    {
        var (client, id) = await PaperAsync();
        using var _ = client;
        var before = await LoadAsync(id);
        var key = before.Corrected.Fields.First(f => f.Value.Confidence != Confidence.High).Key;

        await PostAsync(client, id, "Confirm", new() { ["key"] = key });
        var after = await LoadAsync(id);
        Assert.Equal(before.Corrected.Get(key), after.Corrected.Get(key));
        Assert.Equal(Confidence.High, after.Corrected.Lookup(key)!.Confidence);
        Assert.Contains("Werte bestätigt", await AppFixture.TextAsync(client, $"/Invoices/History?id={id}"));
    }

    [DatabaseFact]
    public async Task The_page_and_its_validation_count_the_same_unsure_values()
    {
        // Net and VAT do not give the total: nobody can say which of them is wrong.
        var (client, id) = await PaperAsync(Paper.Replace("Nettobetrag   100,00", "Nettobetrag   120,00", StringComparison.Ordinal));
        using var _ = client;
        var pattern = new System.Text.RegularExpressions.Regex(@"(\d+) Werte sind\s+unsicher");
        var page = pattern.Match(await AppFixture.TextAsync(client, $"/Invoices/Details?id={id}"));
        var validation = pattern.Match(await AppFixture.TextAsync(client, $"/Invoices/Validation?id={id}"));
        Assert.True(page.Success);
        Assert.Equal(page.Groups[1].Value, validation.Groups[1].Value);
    }

    [DatabaseFact]
    public async Task A_line_has_a_page_of_its_own_and_a_deleted_one_is_gone_from_the_outputs()
    {
        var (client, id) = await PaperAsync();
        using var _ = client;
        var before = await LoadAsync(id);
        Assert.Equal(2, before.Effective.Items(SemanticCatalog.Lines).Count);
        var url = $"/Invoices/Item?id={id}&group={SemanticCatalog.Lines}&n=1";
        Assert.Contains("Kopierpapier", await AppFixture.TextAsync(client, url));

        var deleted = await AppFixture.PostFormAsync(client, url, new Dictionary<string, string>(), url + "&handler=Delete");
        Assert.Equal(HttpStatusCode.Redirect, deleted.StatusCode);
        var after = await LoadAsync(id);
        Assert.Equal("Ordner", after.Effective.Items(SemanticCatalog.Lines).Single().Get("BT-153"));
        Assert.Equal(2, after.Extracted.Items(SemanticCatalog.Lines).Count);
        Assert.DoesNotContain("Kopierpapier", after.NormalizedJson());
    }

    [DatabaseFact]
    public async Task Where_a_line_of_the_text_stands_is_kept_for_the_marks()
    {
        var (client, id) = await PaperAsync();
        using var _ = client;
        var layout = await app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().InvoiceExtraction.Where(e => e.InvoiceId == id).Select(e => e.LayoutJson).FirstAsync());
        Assert.Contains("\"page\"", layout, StringComparison.OrdinalIgnoreCase);

        // somebody who is not signed in sees neither the page nor its image
        using var stranger = app.NewClient();
        Assert.Equal(HttpStatusCode.Redirect, (await stranger.GetAsync($"/Invoices/Details?id={id}")).StatusCode);
        Assert.NotEqual(HttpStatusCode.OK, (await stranger.GetAsync($"/files/{id}/page/o000000000000/1")).StatusCode);
    }
}
