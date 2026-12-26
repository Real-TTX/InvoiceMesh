using System.Net;
using System.Text;
using InvoiceMesh.Core.Mapping;
using InvoiceMesh.Core.Schemas;
using InvoiceMesh.Core.Validation;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace InvoiceMesh.Tests.Integration;

/// <summary>The way of a document through the application: upload, processing, outputs, corrections, schema and mapping changes, exports.</summary>
[Collection(IntegrationCollection.Name)]
public sealed class PipelineTests : IClassFixture<AppFixture>
{
    private readonly AppFixture _app;

    public PipelineTests(AppFixture app) => _app = app;

    [DatabaseFact]
    public async Task An_upload_through_the_page_is_stored_unchanged_processed_and_gets_its_outputs()
    {
        await _app.EnsureAdminAsync();
        using var client = _app.NewClient();
        await AppFixture.LoginAsync(client, "admin@example.com", "Start12345");

        var bytes = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(Core.Samples.Bytes("facturx-en16931.xml")).Replace("FA-2026-117", "FA-UPLOAD-1", StringComparison.Ordinal));
        var token = await AppFixture.TokenAsync(client, "/Invoices/Upload");
        using var form = new MultipartFormDataContent
        {
            { new StringContent(token), "__RequestVerificationToken" },
            { new ByteArrayContent(bytes), "Files", "rechnung.pdf" },
        };
        var response = await client.PostAsync("/Invoices/Upload", form);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var id = long.Parse(AppFixture.LocationQuery(response, "id"));

        var (doc, original) = await _app.ProcessedAsync(id);
        Assert.Equal(ProcessingStatus.Processed, doc.ProcessingStatus);
        Assert.Equal("FA-UPLOAD-1", doc.InvoiceNumber);
        Assert.Equal("CII", doc.FormatCode);
        Assert.Equal("rechnung.pdf", doc.FileName);

        // the original is byte for byte what came
        var stored = await _app.WithScopeAsync(sp => sp.GetRequiredService<Storage.FileStoreService>().ReadAllAsync(original));
        Assert.Equal(bytes, stored);

        // the readable PDF (the original is XML); no XRechnung: the Factur-X lacks what XRechnung asks for (the contact of the seller), and nothing is made up
        var files = await _app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().GeneratedFile.AsNoTracking().Where(f => f.InvoiceId == id).ToListAsync());
        Assert.Contains(files, f => f.Kind == GeneratedKind.Pdf);
        Assert.False(doc.XRechnungReady);
        Assert.DoesNotContain(files, f => f.Kind is GeneratedKind.XRechnungCii or GeneratedKind.XRechnungUbl);
    }

    [DatabaseFact]
    public async Task A_correction_is_laid_over_the_extraction_and_can_be_taken_back()
    {
        await _app.EnsureAdminAsync();
        var (doc, _) = await _app.CreateDocumentAsync("Korrektur");
        Assert.True(doc.XRechnungReady);
        var made = await _app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().GeneratedFile.AsNoTracking().Where(f => f.InvoiceId == doc.Id).ToListAsync());
        Assert.Contains(made, f => f.Kind == GeneratedKind.XRechnungUbl && f.Check!.Contains("das Original", StringComparison.Ordinal));

        // the Leitweg-ID is cleared: no XRechnung any more, the extraction keeps its value
        await _app.WithScopeAsync(async sp =>
        {
            var invoices = sp.GetRequiredService<InvoiceService>();
            var ctx = await invoices.LoadAsync(doc.Id);
            await invoices.CorrectAsync(ctx!.Doc, CorrectionScope.Source, new Dictionary<string, string?> { ["BT-10"] = "", ["BT-1"] = "RE-KORRIGIERT" }, "Test", null);
        });

        var ctx = await _app.WithScopeAsync(sp => sp.GetRequiredService<InvoiceService>().LoadAsync(doc.Id));
        Assert.Equal("04011000-12345-67", ctx!.Extracted.Get("BT-10"));
        Assert.Null(ctx.Corrected.Get("BT-10"));
        Assert.Equal("RE-KORRIGIERT", ctx.Doc.InvoiceNumber);
        Assert.Equal("RE-KORRIGIERT", InvoiceService.FieldText(ctx.Data, "invoice.number"));
        Assert.False(ctx.Doc.XRechnungReady);
        Assert.Contains(ctx.XRechnungMissing, f => f.RuleId == "BR-DE-15");
        Assert.Equal(2, ctx.Revision!.Number);

        // taken back: the value of the extraction counts again
        var correction = ctx.Corrections.First(c => c.Key == "BT-10");
        await _app.WithScopeAsync(async sp =>
        {
            var invoices = sp.GetRequiredService<InvoiceService>();
            await invoices.RevertCorrectionAsync((await invoices.LoadAsync(doc.Id))!.Doc, correction.Id);
        });
        ctx = await _app.WithScopeAsync(sp => sp.GetRequiredService<InvoiceService>().LoadAsync(doc.Id));
        Assert.Equal("04011000-12345-67", ctx!.Corrected.Get("BT-10"));
        Assert.True(ctx.Doc.XRechnungReady);

        // a value of the target schema only
        await _app.WithScopeAsync(async sp =>
        {
            var invoices = sp.GetRequiredService<InvoiceService>();
            var c = await invoices.LoadAsync(doc.Id);
            await invoices.CorrectAsync(c!.Doc, CorrectionScope.Target, new Dictionary<string, string?> { ["invoice.note"] = "Kostenstelle 4711" }, null, c.Report!.TargetSchemaId);
        });
        ctx = await _app.WithScopeAsync(sp => sp.GetRequiredService<InvoiceService>().LoadAsync(doc.Id));
        Assert.Equal("Kostenstelle 4711", InvoiceService.FieldText(ctx!.Data, "invoice.note"));
        Assert.Contains(ctx.Report!.Fields, f => f.Target == "invoice.note" && f.Status == FieldStatus.Manual);
    }

    [DatabaseFact]
    public async Task An_export_runs_over_the_documents_in_the_chosen_format()
    {
        await _app.EnsureAdminAsync();
        var (doc, _) = await _app.CreateDocumentAsync("Export");
        var result = await _app.WithScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<ImDbContext>();
            var profile = await db.ExportProfile.FirstAsync(e => e.Name == "CSV je Position");
            return await sp.GetRequiredService<ExportService>().RunAsync(profile, [doc.Id]);
        });

        var csv = Encoding.UTF8.GetString(result.Bytes);
        Assert.Equal(1, result.Count);
        Assert.Contains("RE-Export", csv);
        Assert.Contains("Fachbuch", csv);
        Assert.EndsWith(".csv", result.FileName);
    }

    [DatabaseFact]
    public async Task A_broken_file_is_kept_and_reported_in_words()
    {
        await _app.EnsureAdminAsync();
        var id = await _app.WithScopeAsync(async sp => (await sp.GetRequiredService<InvoiceService>().AddAsync("<Invoice><cbc:ID>"u8.ToArray(), "kaputt.xml")).Document.Id);
        var (doc, _) = await _app.ProcessedAsync(id);
        Assert.Equal(ProcessingStatus.Failed, doc.ProcessingStatus);
        Assert.Contains("beschädigt oder unvollständig", doc.ProcessingError);
        Assert.Equal(ValidationStatus.Invalid, doc.ValidationStatus);
    }

    [DatabaseFact]
    public async Task An_xml_that_is_no_invoice_says_that_and_not_what_an_invoice_would_need()
    {
        await _app.EnsureAdminAsync();
        var id = await _app.WithScopeAsync(async sp => (await sp.GetRequiredService<InvoiceService>().AddAsync("<catalog><book id=\"1\"><title>Mesh</title></book></catalog>"u8.ToArray(), "buch.xml")).Document.Id);
        var (doc, _) = await _app.ProcessedAsync(id);
        Assert.Equal((ProcessingStatus.Processed, ValidationStatus.Invalid, 1, false), (doc.ProcessingStatus, doc.ValidationStatus, doc.ErrorCount, doc.XRechnungReady));

        // Somebody who writes in a value has an invoice in mind, and is told what else it needs.
        doc = await _app.WithScopeAsync(async sp =>
        {
            var service = sp.GetRequiredService<InvoiceService>();
            await service.CorrectAsync(await sp.GetRequiredService<ImDbContext>().Invoice.FirstAsync(i => i.Id == id), CorrectionScope.Source, new Dictionary<string, string?> { ["BT-1"] = "R-1" }, null, null);
            return await sp.GetRequiredService<ImDbContext>().Invoice.AsNoTracking().FirstAsync(i => i.Id == id);
        });
        Assert.True(doc.ErrorCount > 1);
    }
}
