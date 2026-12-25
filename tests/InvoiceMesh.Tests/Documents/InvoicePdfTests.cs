using System.Text;
using System.Text.RegularExpressions;
using InvoiceMesh.Core.Extraction;
using InvoiceMesh.Core.Formats;
using InvoiceMesh.Core.Semantics;
using InvoiceMesh.Core.Validation;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Documents;
using InvoiceMesh.Tests.Core;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace InvoiceMesh.Tests.Documents;

/// <summary>The readable view of an invoice has everything the invoice says.</summary>
public partial class InvoicePdfTests
{
    static InvoicePdfTests() => QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;

    /// <summary>What a machine needs and no person reads: schemes, formats, the process and the profile.</summary>
    private static readonly string[] Technical = ["BT-23", "BT-24", "BT-125-mime"];

    private static async Task<InvoiceContext> ReadAsync(string sample)
    {
        var read = await new InvoiceReader(new SpecificationRegistry()).ReadAsync(Samples.Bytes(sample), sample);
        var (findings, checks) = StructuredValidator.Validate(Samples.Bytes(sample), read.Format, new DateOnly(2026, 12, 1));
        var report = new ValidationReport();
        report.Findings.AddRange(findings);
        report.Checks.AddRange(checks);
        return new InvoiceContext
        {
            Doc = new InvoiceDocument { Id = 1, FileName = "rechnung.xml", ProcessingStatus = ProcessingStatus.Processed },
            Format = read.Format,
            Extracted = read.Semantic,
            Corrected = read.Semantic,
            ValidationReport = report,
            Validation = new InvoiceValidation { Status = report.Status },
        };
    }

    /// <summary>The pages as text without any space: a value may be broken over two rows.</summary>
    private static List<string> Pages(byte[] pdf)
    {
        using var document = PdfDocument.Open(pdf);
        return [.. document.GetPages().Select(p => Plain(ContentOrderTextExtractor.GetText(p)))];
    }

    private static string Plain(string text) => Spaces().Replace(text.Normalize(NormalizationForm.FormKC), "");

    [GeneratedRegex(@"\s")]
    private static partial Regex Spaces();

    [Theory]
    [InlineData("xrechnung/comprehensive-ubl.xml")]
    [InlineData("xrechnung/comprehensive-cii.xml")]
    [InlineData("xrechnung/sub-lines-ubl.xml")]
    [InlineData("xrechnung/third-party-payments-ubl.xml")]
    [InlineData("xrechnung/reverse-charge-ubl.xml")]
    [InlineData("xrechnung/clean-vehicles-ubl.xml")]
    [InlineData("xrechnung-ubl.xml")]
    [InlineData("facturx-en16931.xml")]
    [InlineData("peppol-creditnote.xml")]
    public async Task Every_value_is_in_the_view(string sample)
    {
        var context = await ReadAsync(sample);
        var pages = Pages(new InvoicePdf().Invoice(context));
        var text = string.Concat(pages);
        var currency = context.Extracted.Get("BT-5");

        var absent = new List<string>();
        foreach (var (key, value) in context.Extracted.All())
        {
            var id = key[(key.LastIndexOf('/') + 1)..];
            if (Technical.Contains(id) || id.EndsWith("-scheme", StringComparison.Ordinal) || id.EndsWith("-version", StringComparison.Ordinal) || IsSaidOtherwise(context.Extracted, key, id, value.Value!))
            {
                continue;
            }

            var number = SemanticDocument.ParseDecimal(value.Value);
            string[] shown = SemanticCatalog.Field(id)?.Type switch
            {
                SemanticType.Code => [CodeNames.Of(id, value.Value) ?? value.Value!, value.Value!],
                SemanticType.Amount when id is "BT-111" => [ValueText.Of(id, value.Value, context.Extracted.Get("BT-6"))],
                _ when id == SemanticCatalog.AttachmentSize => [Fmt.FileSize((long)number!)],
                _ => [ValueText.Of(id, value.Value, currency)],
            };
            if (!shown.Any(s => text.Contains(Plain(s), StringComparison.OrdinalIgnoreCase)))
            {
                absent.Add($"{key} = {shown[0]}");
            }
        }

        Assert.True(absent.Count == 0, string.Join(Environment.NewLine, absent) + Environment.NewLine + text);
        Assert.Contains($"Seite1von{pages.Count}", pages[0]);
    }

    /// <summary>
    /// What the view says in another way or has no reason to say: a zero, the euro (it is a sign), a price for one piece, the discount beside the gross price, the normal VAT category, the rate and
    /// category of an allowance (the VAT breakdown has them), and the code of a reason that is written out.
    /// </summary>
    private static bool IsSaidOtherwise(SemanticDocument d, string key, string id, string value)
    {
        bool Has(string other) => d.Lookup(key[..key.LastIndexOf(id, StringComparison.Ordinal)] + other) is not null;
        return SemanticDocument.ParseDecimal(value) == 0 || id switch
        {
            "BT-5" => value == "EUR",
            "BT-149" => value == "1",
            "BT-147" => Has("BT-148"),
            "BT-118" or "BT-151" => value == "S",
            "BT-150" or "BT-95" or "BT-96" or "BT-102" or "BT-103" => true,
            "BT-98" => Has("BT-97"),
            "BT-105" => Has("BT-104"),
            "BT-121" => Has("BT-120"),
            "BT-140" => Has("BT-139"),
            "BT-145" => Has("BT-144"),
            _ => false,
        };
    }

    [Fact]
    public async Task The_total_is_made_of_the_rows_above_it()
    {
        var text = string.Concat(Pages(new InvoicePdf().Invoice(await ReadAsync("xrechnung/comprehensive-ubl.xml"))));

        Assert.Contains(Plain("darin Nachlass Fixed long term (10 % von 200,00 €): − 20,00 €"), text);
        Assert.Contains(Plain("Nachlass Fixed long term (10 % von 100,00 €)"), text);
        Assert.Contains(Plain("USt: Steuerbefreit auf 0,00 €"), text);
        Assert.Contains(Plain("Umsatzsteuer in GBP"), text);
        Assert.Contains(Plain("Konto 2"), text);
        Assert.Contains(Plain("Die Dateien stecken in der Originaldatei."), text);
        Assert.Contains(Plain("Sie ist nicht das Original."), text);
    }

    [Fact]
    public async Task A_long_invoice_repeats_its_head_and_counts_its_pages()
    {
        var context = await ReadAsync("xrechnung/simple-ubl.xml");
        for (var i = 3; i <= 80; i++)
        {
            context.Extracted.Put($"BG-25[{i}]/BT-126", $"{i}", Confidence.High, null);
            context.Extracted.Put($"BG-25[{i}]/BT-153", $"Artikel Nummer {i}.", Confidence.High, null);
        }

        var pages = Pages(new InvoicePdf().Invoice(context));

        Assert.InRange(pages.Count, 3, 6);
        Assert.All(pages.Skip(1), p => Assert.Contains("Rechnung123456XX", p));
        Assert.All(pages.Take(3), p => Assert.Contains("BezeichnungMengeEinzelpreis", p));
        Assert.All(Enumerable.Range(3, 78), i => Assert.Single(pages, p => p.Contains($"ArtikelNummer{i}.", StringComparison.Ordinal)));
        Assert.Contains($"Seite{pages.Count}von{pages.Count}", pages[^1]);
    }

    [Fact]
    public async Task The_report_says_the_state_in_German_and_names_the_rules()
    {
        var context = await ReadAsync("xrechnung/simple-ubl.xml");
        context.XRechnungMissing.Add(new Finding(InvoiceService.LostRule(InvoiceSyntax.Cii), Severity.Info, CheckScope.XRechnung, "In die XRechnung (CII) passt nicht: Unterposition 1."));

        var text = string.Concat(Pages(new InvoicePdf().ValidationReport(context)));

        Assert.Contains("Verarbeitet", text);
        Assert.DoesNotContain("Processed", text);
        Assert.Contains(Plain("BR-DE-14 bis BR-DE-22"), text);
        Assert.Contains(Plain("Was nicht in eine XRechnung passt"), text);
        Assert.DoesNotContain(Plain("Was für eine XRechnung fehlt"), text);
    }
}
