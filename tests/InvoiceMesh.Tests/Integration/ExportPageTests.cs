using System.Net;
using System.Text;
using InvoiceMesh.Core.Output;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace InvoiceMesh.Tests.Integration;

/// <summary>Exporting by hand: choose documents and a profile, see the first rows, download; and a profile made on its page.</summary>
[Collection(IntegrationCollection.Name)]
public sealed class ExportPageTests : IClassFixture<AppFixture>
{
    private readonly AppFixture _app;

    public ExportPageTests(AppFixture app) => _app = app;

    private async Task<HttpClient> AdminAsync()
    {
        await _app.EnsureAdminAsync();
        var client = _app.NewClient();
        await AppFixture.LoginAsync(client, "admin@example.com", "Start12345");
        return client;
    }

    private Task<ExportProfile> ProfileAsync(string name) => _app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().ExportProfile.AsNoTracking().FirstAsync(e => e.Name == name));

    private Task CorrectAsync(long id, string key, string value) => _app.WithScopeAsync(async sp =>
    {
        var invoices = sp.GetRequiredService<InvoiceService>();
        await invoices.CorrectAsync((await invoices.LoadAsync(id))!.Doc, CorrectionScope.Source, new Dictionary<string, string?> { [key] = value }, null, null);
    });

    [DatabaseFact]
    public async Task The_chosen_documents_are_shown_and_downloaded()
    {
        using var admin = await AdminAsync();
        var (one, _) = await _app.CreateDocumentAsync("AUSWAHL-1");
        await _app.CreateDocumentAsync("AUSWAHL-2");
        var profile = await ProfileAsync("CSV je Rechnung");

        var page = await AppFixture.TextAsync(admin, $"/Exports?ids={one.Id}&profile={profile.Id}");
        Assert.Contains("Ausgewählte (1)", page, StringComparison.Ordinal);
        Assert.Contains("RE-AUSWAHL-1", page, StringComparison.Ordinal);
        Assert.DoesNotContain("RE-AUSWAHL-2", page, StringComparison.Ordinal);

        var file = await AppFixture.PostFormAsync(admin, "/Exports", new Dictionary<string, string> { ["ids"] = $"{one.Id}", ["profile"] = $"{profile.Id}", ["scope"] = "Selected" }, "/Exports?handler=Download");
        Assert.Equal("text/csv", file.Content.Headers.ContentType?.MediaType);
        var text = await file.Content.ReadAsStringAsync();
        Assert.Contains("RE-AUSWAHL-1", text, StringComparison.Ordinal);
        Assert.DoesNotContain("RE-AUSWAHL-2", text, StringComparison.Ordinal);

        // the ones ticked by hand do not move the mark of "new since the last export"
        Assert.Null((await ProfileAsync("CSV je Rechnung")).LastExportDate);
        var old = await admin.GetAsync($"/Exports/Run?id={profile.Id}");
        Assert.Equal("/Exports", AppFixture.LocationPath(old));
    }

    [DatabaseFact]
    public async Task New_and_changed_since_the_last_export_and_a_period()
    {
        using var admin = await AdminAsync();
        await _app.WaitForQueueAsync();
        var (first, _) = await _app.CreateDocumentAsync("SEIT-1");
        var id = await _app.WithScopeAsync(async sp =>
        {
            var exports = sp.GetRequiredService<ExportService>();
            var profile = await exports.SaveAsync(null, "Seit", null, (await ProfileAsync("CSV je Rechnung")).TargetSchemaId, new ExportOptions { Format = ExportFormat.Csv, Columns = ["invoice.number", "seller.name"] });
            await exports.DownloadAsync((await exports.FindAsync(profile.Id))!, new ExportChoice(ExportScope.All, []));
            return profile.Id;
        });

        Task<List<long>> SelectAsync(ExportChoice choice) => _app.WithScopeAsync(async sp =>
        {
            var exports = sp.GetRequiredService<ExportService>();
            return await exports.SelectAsync(choice, (await exports.FindAsync(id))!);
        });

        Assert.Empty(await SelectAsync(new ExportChoice(ExportScope.New, [])));
        var (second, _) = await _app.CreateDocumentAsync("SEIT-2");
        Assert.Equal([second.Id], await SelectAsync(new ExportChoice(ExportScope.New, [])));
        await CorrectAsync(first.Id, "BT-27", "Neu GmbH");
        Assert.Equal(new[] { first.Id, second.Id }.Order(), (await SelectAsync(new ExportChoice(ExportScope.New, []))).Order());

        // the sample is of 1 October 2026
        var october = new ExportChoice(ExportScope.Period, [], new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 1));
        Assert.Contains(first.Id, await SelectAsync(october));
        Assert.DoesNotContain(first.Id, await SelectAsync(october with { From = new DateOnly(2026, 10, 2), To = new DateOnly(2026, 10, 31) }));
        Assert.DoesNotContain(first.Id, await SelectAsync(october with { ByReceipt = true }));
    }

    [DatabaseFact]
    public async Task A_profile_with_a_tab_and_an_order_of_its_own_is_saved_from_its_page()
    {
        using var admin = await AdminAsync();
        var (doc, _) = await _app.CreateDocumentAsync("TAB-1");
        var schema = (await ProfileAsync("CSV je Rechnung")).TargetSchemaId;
        IEnumerable<KeyValuePair<string, string>> Fields(string token, params string[] columns) =>
        [
            new("__RequestVerificationToken", token), new("Input.Name", "Mit Tabulator"), new("Input.TargetSchemaId", $"{schema}"), new("Input.Format", "Csv"), new("Input.Rows", "invoice"),
            new("Input.Delimiter", "tab"), new("Input.Decimals", "comma"), new("Input.Dates", "German"), new("Input.Encoding", "Windows1252"), new("Input.Labels", "false"), new("Input.ExcelSafe", "true"),
            .. columns.Select(c => new KeyValuePair<string, string>("Input.Columns", c)),
        ];

        // nothing ticked is said, not saved as "everything"
        var none = await admin.PostAsync("/Exports/Edit", new FormUrlEncodedContent(Fields(await AppFixture.TokenAsync(admin, "/Exports/Edit"))));
        Assert.Contains("Wähle mindestens ein Feld.", await AppFixture.TextAsync(none), StringComparison.Ordinal);

        var saved = await admin.PostAsync("/Exports/Edit", new FormUrlEncodedContent(Fields(await AppFixture.TokenAsync(admin, "/Exports/Edit"), "invoice.issueDate", "invoice.number", "seller.name")));
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        var profile = await ProfileAsync("Mit Tabulator");
        Assert.Equal("\t", ExportService.Options(profile).CsvDelimiter);

        // opened and saved again it is still a tabulator
        var page = await AppFixture.TextAsync(admin, $"/Exports/Edit?id={profile.Id}");
        Assert.Matches("name=\"Input.Delimiter\"[^>]*value=\"tab\"|value=\"tab\"[^>]*name=\"Input.Delimiter\"", page);

        var bytes = await _app.WithScopeAsync(async sp => (await sp.GetRequiredService<ExportService>().RunAsync(profile, [doc.Id])).Bytes);
        var lines = CodePagesEncodingProvider.Instance.GetEncoding(1252)!.GetString(bytes).Split("\r\n");
        Assert.Equal("id\tinvoice.issueDate\tinvoice.number\tseller.name", lines[0]);
        Assert.StartsWith($"{doc.Id}\t01.10.2026\tRE-TAB-1\t", lines[1], StringComparison.Ordinal);

        // a profile a plan uses stays
        await _app.WithScopeAsync(sp => sp.GetRequiredService<InvoiceMesh.Services.Automation.ExportPlanService>().SaveAsync(new ExportPlan { Name = "Braucht es", ExportProfileId = profile.Id, IsEnabled = false }));
        await AppFixture.PostFormAsync(admin, $"/Exports/Edit?id={profile.Id}", new Dictionary<string, string>(), $"/Exports/Edit?id={profile.Id}&handler=Delete");
        Assert.Contains("wird noch von „Braucht es“ benutzt", await AppFixture.TextAsync(admin, $"/Exports/Edit?id={profile.Id}"), StringComparison.Ordinal);
        Assert.NotNull(await ProfileAsync("Mit Tabulator"));
    }

    [DatabaseFact]
    public async Task The_readable_PDF_follows_a_correction()
    {
        await _app.EnsureAdminAsync();
        var (doc, _) = await _app.CreateDocumentAsync("PDF-NEU");
        await _app.WithScopeAsync(async sp =>
        {
            var invoices = sp.GetRequiredService<InvoiceService>();
            await invoices.GeneratePdfAsync((await invoices.LoadAsync(doc.Id))!.Doc);
        });
        await CorrectAsync(doc.Id, "BT-27", "Berichtigt GmbH");
        var current = await _app.WithScopeAsync(async sp =>
        {
            var ctx = (await sp.GetRequiredService<InvoiceService>().LoadAsync(doc.Id))!;
            return ShareService.Offered(ctx).Any(f => f.Kind == GeneratedKind.Pdf);
        });
        Assert.True(current, "The PDF view of the corrected data was not made.");
    }
}
