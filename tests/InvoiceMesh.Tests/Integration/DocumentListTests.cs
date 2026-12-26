using System.Net;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Documents;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace InvoiceMesh.Tests.Integration;

/// <summary>The list of the documents: its views count what they show, the search finds what a person types, and several documents are handled at once.</summary>
[Collection(IntegrationCollection.Name)]
public sealed class DocumentListTests(AppFixture app) : IClassFixture<AppFixture>
{
    private async Task<HttpClient> SignedInAsync()
    {
        await app.EnsureAdminAsync();
        await app.WithScopeAsync(sp => sp.GetRequiredService<DemoData>().CreateAsync());
        foreach (var id in await app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().Invoice.Where(i => i.ProcessedDate == null).Select(i => i.Id).ToListAsync()))
        {
            await app.ProcessedAsync(id);
        }

        var client = app.NewClient();
        await AppFixture.LoginAsync(client, "admin@example.com", "Start12345");
        return client;
    }

    private Task<InvoiceDocument> DocAsync(string fileName) => app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().Invoice.IgnoreQueryFilters().AsNoTracking().FirstAsync(i => i.FileName == fileName));

    [DatabaseFact]
    public async Task Every_document_is_in_exactly_one_of_the_views()
    {
        using var client = await SignedInAsync();
        await app.WithScopeAsync(async sp =>
        {
            var list = sp.GetRequiredService<DocumentListService>();
            var figures = await sp.GetRequiredService<OverviewService>().FiguresAsync();
            var ids = new List<long>();
            foreach (var view in DocumentListService.Views.Keys.Where(v => v != "todo")) // "todo" is "review" and "failed" together
            {
                ids.AddRange(await list.Documents(view).Select(i => i.Id).ToListAsync());
            }

            Assert.Equal(figures.Documents, ids.Count);
            Assert.Equal(ids.Count, ids.Distinct().Count());
            Assert.Equal(figures.Documents, figures.Review + figures.Failed + figures.Waiting + figures.Done);
            Assert.Equal(figures.Documents, await list.Documents("no such view").CountAsync());
        });

        var failed = await AppFixture.TextAsync(client, "/Invoices?view=failed");
        Assert.Contains("Notizen.docx", failed);
        Assert.DoesNotContain("RE-2026-0815", failed);
    }

    [DatabaseFact]
    public async Task The_search_finds_a_number_a_name_and_an_amount_typed_the_German_way()
    {
        using var client = await SignedInAsync();
        foreach (var typed in new[] { "RE-2026-0816", "nordlicht", "1.234,50", "1234,5 €" })
        {
            var page = await AppFixture.TextAsync(client, "/Invoices?q=" + Uri.EscapeDataString(typed));
            Assert.Contains("RE-2026-0816", page);
            Assert.DoesNotContain("CN-9001", page);
        }

        Assert.Contains("Nichts gefunden", await AppFixture.TextAsync(client, "/Invoices?q=gibt-es-nicht"));
        foreach (var query in new[] { "sort=betrag&dir=asc", "sort=lieferant", "sort=datum&dir=desc", "sort=nummer", "eingang=1", "validierung=ungueltig", "format=UBL", "herkunft=Demo", "xrechnung=ja", "xrechnung=bereit", "xrechnung=nein", "herkunft=nonsense" })
        {
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/Invoices?" + query)).StatusCode);
        }
    }

    [DatabaseFact]
    public async Task The_start_page_says_what_is_to_do_and_why()
    {
        using var client = await SignedInAsync();
        var start = await AppFixture.TextAsync(client, "/");
        Assert.Contains("Zu erledigen", start);
        Assert.Contains("Notizen.docx", start);
        Assert.Contains("Dieses Dateiformat wird nicht unterstützt", start);
        Assert.Contains("Gesamtbetrag mit USt: In der Rechnung steht 1.234,50, gerechnet sind es 1.243,50", start);
    }

    [DatabaseFact]
    public async Task Ticked_documents_are_confirmed_read_again_exported_and_deleted_together()
    {
        using var client = await SignedInAsync();
        await app.WithScopeAsync(async sp =>
        {
            // documents of its own: the other tests of this class look at the samples
            var service = sp.GetRequiredService<InvoiceService>();
            await service.AddAsync(DemoData.TextPdf("Papierladen Probe GmbH\nRechnung Nr. L-77\nRechnungsdatum: 01.12.2026\nGesamtbetrag 119,00 EUR"), "liste-papier.pdf");
            await service.AddAsync([0x50, 0x4B, 0x03, 0x04, 0x14, 0x00], "liste-kaputt.docx");
            await service.AddAsync(System.Text.Encoding.UTF8.GetBytes(System.Text.Encoding.UTF8.GetString(Core.Samples.Bytes("xrechnung-ubl.xml")).Replace("RE-2026-0815", "LISTE-1", StringComparison.Ordinal)), "liste-gut.xml");
        });
        var good = await DocAsync("liste-gut.xml");
        var paper = await DocAsync("liste-papier.pdf");
        var failed = await DocAsync("liste-kaputt.docx");
        await app.ProcessedAsync(good.Id);
        await app.ProcessedAsync(paper.Id);
        await app.ProcessedAsync(failed.Id);

        async Task<HttpResponseMessage> PostAsync(string handler, params long[] ids)
        {
            var fields = new List<KeyValuePair<string, string>> { new("__RequestVerificationToken", await AppFixture.TokenAsync(client, "/Invoices")) };
            fields.AddRange(ids.Select(i => new KeyValuePair<string, string>("ids", i.ToString(System.Globalization.CultureInfo.InvariantCulture))));
            return await client.PostAsync($"/Invoices?handler={handler}&view=review&q=a%26b", new FormUrlEncodedContent(fields));
        }

        // one with errors is confirmed on its own page, where they can be seen, and a file that could not be read not at all; the answer leads back to the same view and search
        var reviewed = await PostAsync("Reviewed", good.Id, paper.Id, failed.Id);
        Assert.Equal(HttpStatusCode.Redirect, reviewed.StatusCode);
        Assert.Equal("/Invoices?view=review&q=a%26b", reviewed.Headers.Location!.ToString());
        Assert.NotNull((await DocAsync(good.FileName)).ReviewedDate);
        Assert.Null((await DocAsync(paper.FileName)).ReviewedDate);
        Assert.Null((await DocAsync(failed.FileName)).ReviewedDate);
        Assert.Contains("1 Beleg bestätigt. 2 nicht:", await AppFixture.TextAsync(client, "/Invoices"), StringComparison.Ordinal);

        Assert.Equal($"/Exports?ids={paper.Id},{failed.Id}", (await PostAsync("Export", paper.Id, failed.Id)).Headers.Location!.ToString());

        await PostAsync("Reprocess", failed.Id);
        await app.ProcessedAsync(failed.Id);
        Assert.Equal(ProcessingStatus.Failed, (await DocAsync(failed.FileName)).ProcessingStatus);

        // the original of a deleted document stays
        await PostAsync("Delete", failed.Id);
        var deleted = await DocAsync(failed.FileName);
        Assert.Equal(UpdateState.Deleted, deleted.UpdateState);
        Assert.True(await app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().StoredFile.AnyAsync(f => f.Id == failed.OriginalFileId)));

        // nothing ticked: nothing happens
        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync("Delete")).StatusCode);
    }

    [DatabaseFact]
    public async Task The_history_names_what_was_changed_by_hand_and_takes_it_back()
    {
        using var client = await SignedInAsync();
        var doc = await DocAsync("RE-2026-0815.xml");
        await app.WithScopeAsync(async sp =>
        {
            var service = sp.GetRequiredService<InvoiceService>();
            var tracked = await sp.GetRequiredService<ImDbContext>().Invoice.FirstAsync(i => i.Id == doc.Id);
            await service.CorrectAsync(tracked, CorrectionScope.Source, new Dictionary<string, string?> { ["BT-9"] = "2026-12-31" }, "Zahlungsziel verlängert", null);
        });

        var page = await AppFixture.TextAsync(client, $"/Invoices/History?id={doc.Id}");
        Assert.Contains("Von Hand geändert", page);
        Assert.Contains("31.12.2026", page);
        Assert.Contains("Zahlungsziel verlängert", page);

        var id = await app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().InvoiceCorrection.Where(c => c.InvoiceId == doc.Id).Select(c => c.Id).FirstAsync());
        await AppFixture.PostFormAsync(client, $"/Invoices/History?id={doc.Id}", new Dictionary<string, string>(), $"/Invoices/History?id={doc.Id}&correctionId={id}&handler=Revert");
        Assert.Contains("zurückgenommen", await AppFixture.TextAsync(client, $"/Invoices/History?id={doc.Id}"));
    }

    [DatabaseFact]
    public async Task An_action_for_everything_that_fits_takes_the_search_and_leaves_the_rest()
    {
        using var client = await SignedInAsync();
        Assert.Contains("2 von", await AppFixture.TextAsync(client, "/Invoices?q=RE-2026-08"), StringComparison.Ordinal);
        await AppFixture.PostFormAsync(client, "/Invoices?q=RE-2026-08", new Dictionary<string, string> { ["All"] = "true", ["ids"] = "0" }, "/Invoices?handler=Delete&q=RE-2026-08");
        Assert.Equal((UpdateState.Deleted, UpdateState.Deleted), ((await DocAsync("RE-2026-0815.xml")).UpdateState, (await DocAsync("RE-2026-0816.xml")).UpdateState));
        Assert.NotEqual(UpdateState.Deleted, (await DocAsync("Notizen.docx")).UpdateState);

        // the message offers the way back
        var page = await AppFixture.TextAsync(client, "/Invoices");
        Assert.Contains("2 Belege sind gelöscht.", page, StringComparison.Ordinal);
        var way = System.Text.RegularExpressions.Regex.Match(page, "/Invoices\\?handler=Undelete&ids=[0-9,]+").Value;
        await AppFixture.PostFormAsync(client, "/Invoices", new Dictionary<string, string>(), way);
        Assert.NotEqual(UpdateState.Deleted, (await DocAsync("RE-2026-0815.xml")).UpdateState);
    }

    [DatabaseFact]
    public async Task Many_files_go_up_in_rounds_and_the_last_one_says_what_came()
    {
        using var client = await SignedInAsync();
        var token = await AppFixture.TokenAsync(client, "/Invoices/Upload");
        async Task<System.Text.Json.JsonElement> RoundAsync(string number, int added, bool last, string missing = "", bool isEmpty = false)
        {
            using var body = new MultipartFormDataContent
            {
                { new ByteArrayContent(isEmpty ? [] : System.Text.Encoding.UTF8.GetBytes(System.Text.Encoding.UTF8.GetString(Core.Samples.Bytes("xrechnung-ubl.xml")).Replace("RE-2026-0815", number, StringComparison.Ordinal))), "Files", number + ".xml" },
                { new StringContent(token), "__RequestVerificationToken" }, { new StringContent($"{added}"), "added" }, { new StringContent("0"), "doubles" }, { new StringContent(missing), "missing" }, { new StringContent(last ? "true" : "false"), "last" },
            };
            using var answer = await client.PostAsync("/Invoices/Upload?handler=Round", body);
            return System.Text.Json.JsonDocument.Parse(await answer.Content.ReadAsStringAsync()).RootElement.Clone();
        }

        var one = await RoundAsync("RUNDE-1", 0, last: false);
        Assert.Equal((1, System.Text.Json.JsonValueKind.Null), (one.GetProperty("added").GetInt32(), one.GetProperty("url").ValueKind));
        var two = await RoundAsync("RUNDE-2", 1, last: true);
        Assert.Equal((2, "/Invoices"), (two.GetProperty("added").GetInt32(), two.GetProperty("url").GetString()));
        Assert.Contains("2 Belege sind da und werden gelesen.", await AppFixture.TextAsync(client, "/Invoices"), StringComparison.Ordinal);

        // What did not come in of any round is named at the end, on the page, not in a message that disappears.
        var three = await RoundAsync("RUNDE-3", 0, last: true, missing: "Bild.gif ging nicht", isEmpty: true);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, three.GetProperty("url").ValueKind);
        var names = three.GetProperty("missing").GetString()!;
        Assert.StartsWith("Bild.gif ging nicht\n", names, StringComparison.Ordinal);
        Assert.Contains("RUNDE-3.xml", names, StringComparison.Ordinal);
        using var report = await client.PostAsync("/Invoices/Upload?handler=Report", new FormUrlEncodedContent([new("added", "4"), new("missing", names), new("__RequestVerificationToken", token)]));
        var text = await AppFixture.TextAsync(report);
        Assert.Contains("4 Belege aufgenommen, 2 nicht.", text, StringComparison.Ordinal);
        Assert.Contains("RUNDE-3.xml", text, StringComparison.Ordinal);
    }
}
