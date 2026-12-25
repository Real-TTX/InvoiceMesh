using InvoiceMesh.Core.Extraction;
using InvoiceMesh.Core.Formats;
using InvoiceMesh.Core.Semantics;
using InvoiceMesh.Core.Validation;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Documents;
using InvoiceMesh.Tests.Core;

namespace InvoiceMesh.Tests.Documents;

/// <summary>What the page of a document shows of its data.</summary>
public class DocumentReviewTests
{
    private static async Task<SemanticDocument> ReadAsync(string sample) => (await new InvoiceReader(new SpecificationRegistry()).ReadAsync(Samples.Bytes(sample), sample)).Semantic;

    private static DocumentReview Review(SemanticDocument read, IEnumerable<InvoiceCorrection>? corrections = null, IEnumerable<Finding>? findings = null, IReadOnlyList<PreviewLine>? lines = null)
    {
        var list = (corrections ?? []).Select((c, i) => { c.Id = i + 1; c.Scope = CorrectionScope.Source; return c; }).ToList();
        var report = new ValidationReport();
        report.Findings.AddRange(findings ?? []);
        return new DocumentReview(new InvoiceContext { Doc = new InvoiceDocument { Id = 7 }, Extracted = read, Corrected = InvoiceContext.Apply(read, list), Corrections = list, ValidationReport = report }, lines ?? []);
    }

    [Fact]
    public async Task Every_value_of_an_invoice_is_on_the_page()
    {
        var doc = await ReadAsync("xrechnung/comprehensive-ubl.xml");
        var review = Review(doc);

        var shown = review.Sections.SelectMany(s => s.Values).Concat(review.Technical).Select(v => v.Key).ToHashSet();
        Assert.Empty(doc.Fields.Keys.Except(shown));
        Assert.Empty(doc.Groups.Where(g => g.Value.Count > 0).Select(g => g.Key).Except(review.Groups.Where(g => g.Items.Count > 0).Select(g => g.Group)));
        Assert.Contains("Steuervertreter", review.Sections.Select(s => s.Title));
        Assert.Contains("Zahlungsempfänger", review.Sections.Select(s => s.Title));

        // A section has an id made of its icon: no two are the same.
        var icons = review.Sections.Select(s => s.Icon).Concat(review.Groups.Select(g => g.Icon)).ToList();
        Assert.Equal(icons.Count, icons.Distinct().Count());
    }

    [Fact]
    public async Task A_line_says_its_discount_and_an_attachment_its_file()
    {
        var review = Review(await ReadAsync("xrechnung/comprehensive-ubl.xml"));

        var line = review.Groups.Single(g => g.Group == SemanticCatalog.Lines).Items[0];
        Assert.Contains("Nachlässe 40,00 €", line.Detail);
        Assert.Contains("Zuschläge 40,00 €", line.Detail);
        var attachment = review.Groups.Single(g => g.Group == SemanticCatalog.Attachments).Items[0];
        Assert.True(attachment.HasFile);
        Assert.Equal("39 B", attachment.Amount);
        Assert.Equal("DE16 0000 0000 2345 6789 01", review.Groups.Single(g => g.Group == SemanticCatalog.FurtherAccounts).Items[0].Title);
    }

    [Fact]
    public async Task What_every_invoice_needs_is_shown_as_a_gap()
    {
        var doc = await ReadAsync("xrechnung-ubl.xml");
        doc.Set("BT-1", null);
        var review = Review(doc);

        Assert.Equal(ValueState.Missing, review.Sections.Single(s => s.Title == "Rechnung").Values.Single(v => v.Key == "BT-1").State);
        Assert.Contains(review.MissingFields, f => f.Id == "BT-11");
        Assert.DoesNotContain(review.MissingFields, f => f.Id == "BT-1");
    }

    [Fact]
    public async Task A_correction_keeps_what_was_read_and_a_confirmation_is_no_correction()
    {
        var review = Review(await ReadAsync("xrechnung-ubl.xml"), [new InvoiceCorrection { Key = "BT-112", Value = "1300" }, new InvoiceCorrection { Key = "BT-1", Value = "RE-2026-0815" }, new InvoiceCorrection { Key = "BT-10", Value = null }]);

        var gross = review.Value("BT-112");
        Assert.Equal((ValueState.Corrected, "1.300,00 €", "1.243,50 €"), (gross.State, gross.Text, gross.Before));
        Assert.Equal(ValueState.Confirmed, review.Value("BT-1").State);
        Assert.Equal(ValueState.Missing, review.Value("BT-10").State);
        Assert.Contains(review.Sections.SelectMany(s => s.Values), v => v.Key == "BT-10");
    }

    [Fact]
    public async Task A_line_without_values_is_gone_and_the_others_keep_their_numbers()
    {
        var doc = await ReadAsync("xrechnung-ubl.xml");
        var review = Review(doc, doc.Items(SemanticCatalog.Lines)[0].All("BG-25[1]").Select(v => new InvoiceCorrection { Key = v.Key }));

        var line = Assert.Single(review.Groups.Single(g => g.Group == SemanticCatalog.Lines).Items);
        Assert.Equal(2, line.Number);
    }

    [Fact]
    public async Task Tasks_are_said_once_in_plain_words_with_errors_first()
    {
        var review = Review(await ReadAsync("xrechnung-ubl.xml"), findings:
        [
            new Finding("BR-DE-19", Severity.Warning, CheckScope.XRechnung, "Die Prüfziffer stimmt nicht.", "BT-84"),
            new Finding("BR-46", Severity.Error, CheckScope.En16931, "Steuer 1: Der Steuersatz (BT-119) fehlt.", "BG-23[1]/BT-119"),
            new Finding("BR-DE-14", Severity.Error, CheckScope.XRechnung, "Steuer 1: Der Steuersatz (BT-119) fehlt.", "BG-23[1]/BT-119"),
            new Finding("BR-CO-15", Severity.Error, CheckScope.En16931, "Gesamtbetrag mit USt (BT-112) 1300.00 ≠ Netto + Umsatzsteuer = 1243.50.", "BT-112"),
            new Finding("XML-LEFT", Severity.Info, CheckScope.Format, "Nur im Original: ID „1“."),
            new Finding("PLAUS-UNSURE", Severity.Warning, CheckScope.Plausibility, "Unsicher.", "BT-1"),
        ]);

        Assert.Equal(["BG-23[1]/BT-119", "BT-112", "BT-84"], review.Tasks.Select(t => t.Key).OrderBy(k => k, StringComparer.Ordinal));
        Assert.Equal([Severity.Error, Severity.Error, Severity.Warning], review.Tasks.Select(t => t.Severity));
        var gross = review.Tasks.Single(t => t.Key == "BT-112");
        Assert.Equal(("Gesamtbetrag mit USt", "In der Rechnung steht 1.300,00, gerechnet sind es 1.243,50."), (gross.Title, gross.Text));
    }

    [Theory]
    [InlineData("BT-10", CheckScope.XRechnung, "/Invoices/Details?id=7&wert=BT-10")]
    [InlineData("BG-25[2]/BT-131", CheckScope.En16931, "/Invoices/Item?id=7&group=BG-25&n=2")]
    [InlineData("BG-25[2]/BG-27[1]/BT-139", CheckScope.En16931, "/Invoices/Item?id=7&group=BG-25&n=2")]
    [InlineData("BG-25", CheckScope.En16931, "/Invoices/Item?id=7&group=BG-25")]
    [InlineData("invoice.number", CheckScope.Schema, "/Invoices/Data?id=7&feld=invoice.number")]
    [InlineData("/Invoice/cbc:ID", CheckScope.Structure, null)]
    [InlineData(null, CheckScope.Structure, null)]
    public void A_finding_leads_to_the_page_where_it_can_be_put_right(string? location, CheckScope scope, string? href)
        => Assert.Equal(href, DocumentReview.LinkOf(7, new Finding("X", Severity.Error, scope, "Text.", location)));

    [Fact]
    public async Task A_value_is_found_in_the_original_as_it_is_printed()
    {
        PreviewLine Line(int n, string text) => new(new TextLineBox(n, 1, 0, n * 10, 100, 8), text);
        var review = Review(await ReadAsync("xrechnung-ubl.xml"), lines: [Line(1, "Rechnung Nr. RE-2026-0815 vom 01.10.2026"), Line(2, "Zwischensumme 11.243,50"), Line(3, "Gesamt 1.243,50 €")]);

        Assert.Equal(1, Assert.Single(review.Value("BT-1").Marks).Line);
        Assert.Equal(1, Assert.Single(review.Value("BT-2").Marks).Line);
        Assert.Equal(3, Assert.Single(review.Value("BT-112").Marks).Line);
        Assert.Empty(review.Value("BT-3").Marks);
    }
}
