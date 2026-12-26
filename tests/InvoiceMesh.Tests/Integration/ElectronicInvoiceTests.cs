using System.Net;
using System.Text;
using InvoiceMesh.Core.Formats;
using InvoiceMesh.Core.Semantics;
using InvoiceMesh.Core.Validation;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.Tests.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace InvoiceMesh.Tests.Integration;

/// <summary>An electronic invoice in the application: what its validation says, what an XRechnung of it carries, and what happens when something cannot be made.</summary>
[Collection(IntegrationCollection.Name)]
public sealed class ElectronicInvoiceTests : IClassFixture<AppFixture>
{
    private readonly AppFixture _app;

    public ElectronicInvoiceTests(AppFixture app) => _app = app;

    private async Task<long> AddAsync(string sample, string number, params (string Old, string New)[] changes)
    {
        await _app.EnsureAdminAsync();
        var text = Samples.Text(sample);
        foreach (var (old, replacement) in changes)
        {
            Assert.Contains(old, text);
            text = text.Replace(old, replacement, StringComparison.Ordinal);
        }

        var id = await _app.WithScopeAsync(async sp => (await sp.GetRequiredService<InvoiceService>().AddAsync(Encoding.UTF8.GetBytes(text + $"<!-- {number} -->"), number + ".xml")).Document.Id);
        await _app.ProcessedAsync(id);
        return id;
    }

    private async Task<InvoiceContext> LoadAsync(long id) => (await _app.WithScopeAsync(sp => sp.GetRequiredService<InvoiceService>().LoadAsync(id)))!;

    private Task CorrectAsync(long id, params (string Key, string? Value)[] values) => _app.WithScopeAsync(async sp =>
    {
        var invoices = sp.GetRequiredService<InvoiceService>();
        await invoices.CorrectAsync((await invoices.LoadAsync(id))!.Doc, CorrectionScope.Source, values.ToDictionary(v => v.Key, v => v.Value), "Test", null);
    });

    private Task<GeneratedFile> XRechnungAsync(long id, InvoiceSyntax syntax) => _app.WithScopeAsync(async sp =>
    {
        var invoices = sp.GetRequiredService<InvoiceService>();
        return await invoices.GenerateXRechnungAsync((await invoices.LoadAsync(id))!.Doc, syntax);
    });

    private Task<byte[]> BytesAsync(GeneratedFile file) => _app.WithScopeAsync(async sp =>
    {
        var stored = await sp.GetRequiredService<ImDbContext>().StoredFile.AsNoTracking().FirstAsync(f => f.Id == file.StoredFileId);
        return await sp.GetRequiredService<Storage.FileStoreService>().ReadAllAsync(stored);
    });

    [DatabaseFact]
    public async Task A_valid_XRechnung_is_handed_on_and_a_corrected_one_is_written_with_the_correction()
    {
        var id = await AddAsync("xrechnung/simple-ubl.xml", "einv-1");
        var ctx = await LoadAsync(id);
        Assert.NotEqual(ValidationStatus.Invalid, ctx.Doc.ValidationStatus);
        var made = Assert.Single(ctx.Files, f => f.Kind == GeneratedKind.XRechnungUbl);
        Assert.Contains("das Original", made.Check);
        Assert.Equal(await _app.WithScopeAsync(sp => sp.GetRequiredService<Storage.FileStoreService>().ReadAllAsync(ctx.Doc.OriginalFile!)), await BytesAsync(made));

        await CorrectAsync(id, ("BT-10", "991-NEU-01"));

        var corrected = Encoding.UTF8.GetString(await BytesAsync(await XRechnungAsync(id, InvoiceSyntax.Ubl)));
        Assert.Contains("991-NEU-01", corrected);
        Assert.Contains("0721-880X", corrected);
    }

    [DatabaseFact]
    public async Task What_a_syntax_cannot_carry_is_said_before_and_such_a_file_is_not_made_on_its_own()
    {
        var id = await AddAsync("xrechnung/sub-lines-ubl.xml", "einv-2");
        var ctx = await LoadAsync(id);
        Assert.True(ctx.Doc.XRechnungReady);
        Assert.Null(ctx.XRechnungLoss(InvoiceSyntax.Ubl));
        Assert.Contains("Unterposition 1", ctx.XRechnungLoss(InvoiceSyntax.Cii));
        Assert.Empty(ctx.XRechnungProblems);

        using var client = _app.NewClient();
        await AppFixture.LoginAsync(client, "admin@example.com", "Start12345");
        Assert.Contains("passt nicht: Unterposition 1", await AppFixture.TextAsync(client, $"/Invoices/Files?id={id}"));
        Assert.Contains("passt nicht: Unterposition 1", await AppFixture.TextAsync(client, $"/Invoices/Validation?id={id}"));

        var file = await XRechnungAsync(id, InvoiceSyntax.Cii);
        Assert.Contains("Nicht enthalten: Unterposition 1, Unterposition 2.", file.Check);
        Assert.Contains("Nicht enthalten: Unterposition 1", await AppFixture.TextAsync(client, $"/Invoices/Files?id={id}&show=g{file.Id}"));

        await Assert.ThrowsAsync<InvoiceException>(() => _app.WithScopeAsync(async sp =>
        {
            var invoices = sp.GetRequiredService<InvoiceService>();
            return await invoices.GenerateXRechnungAsync((await invoices.LoadAsync(id))!.Doc, InvoiceSyntax.Cii, onlyComplete: true);
        }));
    }

    [DatabaseFact]
    public async Task What_cannot_become_an_XRechnung_is_no_failed_document()
    {
        // The amount has three decimals: the reading works, no valid XRechnung can say it.
        var id = await AddAsync("xrechnung/simple-ubl.xml", "einv-3", ("<cbc:PayableAmount currencyID=\"EUR\">336.9</cbc:PayableAmount>", "<cbc:PayableAmount currencyID=\"EUR\">336.901</cbc:PayableAmount>"));
        var ctx = await LoadAsync(id);

        Assert.Equal(ProcessingStatus.Processed, ctx.Doc.ProcessingStatus);
        Assert.False(ctx.Doc.XRechnungReady);
        Assert.Contains(ctx.Files, f => f.Kind == GeneratedKind.Pdf);
        var refused = await Assert.ThrowsAsync<InvoiceException>(() => XRechnungAsync(id, InvoiceSyntax.Ubl));
        Assert.StartsWith("Für eine XRechnung fehlt noch etwas: ", refused.Message);
        Assert.DoesNotContain("BT-", refused.Message);
    }

    [DatabaseFact]
    public async Task A_correction_of_a_broken_file_makes_it_valid()
    {
        var id = await AddAsync("xrechnung/simple-ubl.xml", "einv-4", ("<cbc:TaxExclusiveAmount currencyID=\"EUR\">314.86<", "<cbc:TaxExclusiveAmount currencyID=\"EUR\">314,86<"));
        Assert.Equal(ValidationStatus.Invalid, (await LoadAsync(id)).Doc.ValidationStatus);

        await CorrectAsync(id, ("BT-109", "314.86"));

        var ctx = await LoadAsync(id);
        Assert.NotEqual(ValidationStatus.Invalid, ctx.Doc.ValidationStatus);
        Assert.True(ctx.Doc.XRechnungReady);
        Assert.Contains(ctx.ValidationReport!.Findings, f => f.RuleId == "XSD-ORIGINAL");

        // confirmed as it is now; when the correction is taken back, the error is something to do again
        await _app.WithScopeAsync(async sp =>
        {
            var invoices = sp.GetRequiredService<InvoiceService>();
            await invoices.MarkReviewedAsync((await invoices.LoadAsync(id))!.Doc);
        });
        Assert.False(DocumentViews.IsInReview((await LoadAsync(id)).Doc));
        await _app.WithScopeAsync(async sp =>
        {
            var invoices = sp.GetRequiredService<InvoiceService>();
            await invoices.RevertCorrectionAsync((await invoices.LoadAsync(id))!.Doc, ctx.Corrections.Single(c => c.Key == "BT-109").Id);
        });
        Assert.True(DocumentViews.IsInReview((await LoadAsync(id)).Doc));
    }

    [DatabaseFact]
    public async Task What_was_said_about_a_value_is_settled_once_it_is_corrected_or_its_line_deleted()
    {
        var id = await AddAsync("xrechnung/simple-ubl.xml", "einv-6", ("<cbc:IssueDate>2016-04-04<", "<cbc:IssueDate>4. April<"), ("<cbc:LineExtensionAmount currencyID=\"EUR\">26.07<", "<cbc:LineExtensionAmount currencyID=\"EUR\">26,07<"));
        Assert.Equal([("DATE-FORMAT", "BT-2"), ("NUMBER-FORMAT", "BG-25[2]/BT-131")], Said(await LoadAsync(id)));

        await CorrectAsync(id, ("BT-2", "2016-04-04"));
        var ctx = await LoadAsync(id);
        Assert.Equal([("NUMBER-FORMAT", "BG-25[2]/BT-131")], Said(ctx));

        // the correction is taken back: the value is the one that was read again, and so is what was said about it
        await _app.WithScopeAsync(async sp =>
        {
            var invoices = sp.GetRequiredService<InvoiceService>();
            await invoices.RevertCorrectionAsync((await invoices.LoadAsync(id))!.Doc, ctx.Corrections.Single(c => c.Key == "BT-2").Id);
        });
        Assert.Equal(2, Said(await LoadAsync(id)).Count());

        await CorrectAsync(id, [.. ctx.Extracted.Items(SemanticCatalog.Lines)[1].All("BG-25[2]").Select(v => (v.Key, (string?)null))]);
        Assert.Equal([("DATE-FORMAT", "BT-2")], Said(await LoadAsync(id)));

        static IEnumerable<(string, string?)> Said(InvoiceContext c) => c.ValidationReport!.Findings.Where(f => f.RuleId is "DATE-FORMAT" or "NUMBER-FORMAT").Select(f => (f.RuleId, f.Location));
    }

    [DatabaseFact]
    public async Task A_character_XML_does_not_allow_stops_nothing()
    {
        var id = await AddAsync("xrechnung/simple-ubl.xml", "einv-5");
        await CorrectAsync(id, ("BT-22", "Danke\u0001 für\u000b alles"));

        var ctx = await LoadAsync(id);
        Assert.Equal("Danke für alles", ctx.Corrected.Get("BT-22"));
        Assert.Equal(ProcessingStatus.Processed, ctx.Doc.ProcessingStatus);
        Assert.Contains("Danke für alles", Encoding.UTF8.GetString(await BytesAsync(await XRechnungAsync(id, InvoiceSyntax.Cii))));
    }

    [DatabaseFact]
    public async Task Attached_files_can_be_had_by_whoever_has_the_original()
    {
        var id = await AddAsync("xrechnung/comprehensive-ubl.xml", "einv-6");
        using var client = _app.NewClient();
        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync($"/files/{id}/attachment/1")).StatusCode);
        await AppFixture.LoginAsync(client, "admin@example.com", "Start12345");

        var response = await client.GetAsync($"/files/{id}/attachment/2");
        Assert.Equal("Leistungsnachweis zur Rechnung 1234567\n", await response.Content.ReadAsStringAsync());

        // Never shown in the browser: a stranger made it, whatever it calls itself.
        Assert.Equal("application/octet-stream", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(("attachment", "01_15_Anhang_02.pdf"), (response.Content.Headers.ContentDisposition?.DispositionType, response.Content.Headers.ContentDisposition?.FileNameStar));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/files/{id}/attachment/3")).StatusCode);
        Assert.Contains("01_15_Anhang_01.pdf", await AppFixture.TextAsync(client, $"/Invoices/Files?id={id}"));

        async Task<string> LinkAsync(bool allowOriginal) => await _app.WithScopeAsync(async sp =>
        {
            var doc = await sp.GetRequiredService<ImDbContext>().Invoice.FirstAsync(i => i.Id == id);
            return $"/s/{(await sp.GetRequiredService<ShareService>().CreateAsync(doc, allowOriginal, true, "Rechnung", null, 7, null, null)).Token}";
        });
        using var visitor = _app.NewClient();
        var open = await LinkAsync(true);
        Assert.Contains("01_15_Anhang_01.pdf", await AppFixture.TextAsync(visitor, open));
        Assert.Equal(HttpStatusCode.OK, (await visitor.GetAsync(open + "/file/attachment?fileId=1")).StatusCode);
        var closed = await LinkAsync(false);
        Assert.DoesNotContain("01_15_Anhang_01.pdf", await AppFixture.TextAsync(visitor, closed));
        Assert.Equal(HttpStatusCode.NotFound, (await visitor.GetAsync(closed + "/file/attachment?fileId=1")).StatusCode);
    }

    [DatabaseFact]
    public async Task The_shared_page_says_units_and_discounts_in_words()
    {
        var id = await AddAsync("xrechnung/comprehensive-ubl.xml", "einv-7");
        var token = await _app.WithScopeAsync(async sp =>
            (await sp.GetRequiredService<ShareService>().CreateAsync(await sp.GetRequiredService<ImDbContext>().Invoice.FirstAsync(i => i.Id == id), true, true, "Rechnung", null, 7, null, null)).Token);
        using var visitor = _app.NewClient();

        var text = (await AppFixture.TextAsync(visitor, $"/s/{token}")).Replace('\u00a0', ' ');

        Assert.Contains("30 Stück", text);
        Assert.Contains("158,125 €", text);
        Assert.Contains("darin Nachlass Fixed long term (10 % von 200,00 €): − 20,00 €", text);
        Assert.DoesNotContain("XPP", text);
    }

    [DatabaseFact]
    public async Task What_the_own_schema_does_not_take_is_no_verdict_about_the_invoice()
    {
        // An e-mail address without a top-level domain: the official rules accept it, the type "e-mail" of the target schema does not.
        var id = await AddAsync("xrechnung/simple-ubl.xml", "einv-8", ("<cbc:ElectronicMail>seller@email.de</cbc:ElectronicMail>", "<cbc:ElectronicMail>eva.probe@holzhof</cbc:ElectronicMail>"));
        var ctx = await LoadAsync(id);
        Assert.Contains(ctx.ValidationReport!.Findings, f => f.RuleId == "SCHEMA-TYPE" && f.Severity == Severity.Error);

        Assert.Equal(ValidationStatus.Warnings, ctx.Doc.ValidationStatus);
        Assert.True(ctx.Doc.NeedsReview);
        Assert.Equal(1, ctx.Doc.ErrorCount);
    }

    [DatabaseFact]
    public async Task A_deleted_line_is_in_no_check_and_in_no_output()
    {
        var id = await AddAsync("xrechnung/simple-ubl.xml", "einv-9");
        var ctx = await LoadAsync(id);
        var second = ctx.Extracted.Items(SemanticCatalog.Lines)[1].All("BG-25[2]").Select(v => (v.Key, (string?)null));
        await CorrectAsync(id, [.. second, ("BT-106", "288.79"), ("BT-109", "288.79"), ("BT-110", "20.22"), ("BT-112", "309.01"), ("BT-115", "309.01"), ("BG-23[1]/BT-116", "288.79"), ("BG-23[1]/BT-117", "20.22")]);

        ctx = await LoadAsync(id);
        Assert.DoesNotContain(ctx.ValidationReport!.Findings, f => f.Severity == Severity.Error);
        Assert.DoesNotContain("Porto", Encoding.UTF8.GetString(await BytesAsync(await XRechnungAsync(id, InvoiceSyntax.Ubl))));
    }
}
