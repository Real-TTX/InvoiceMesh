using System.Text;
using System.Text.RegularExpressions;
using InvoiceMesh.Core.Extraction;
using InvoiceMesh.Core.Formats;
using InvoiceMesh.Core.Output;
using InvoiceMesh.Core.Semantics;
using InvoiceMesh.Core.Validation;

namespace InvoiceMesh.Tests.Core;

/// <summary>Tests that measure time run alone, after all of the others: beside them they measure how busy the machine is.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public class SpeedCollection
{
    public const string Name = "Speed";
}

/// <summary>Large and hostile documents are read, checked and written in seconds.</summary>
[Collection(SpeedCollection.Name)]
public class SpeedTests
{
    private static readonly DateOnly Today = new(2026, 12, 1);

    private static async Task<ExtractionResult> ReadAsync(byte[] xml) => await new InvoiceReader(new SpecificationRegistry()).ReadAsync(xml, "rechnung.xml");

    private static async Task<List<Finding>> CheckAsync(byte[] xml) => StructuredValidator.Validate(xml, (await ReadAsync(xml)).Format, Today).Findings;

    [Fact]
    public async Task An_invoice_with_thousands_of_lines_is_checked_in_a_few_seconds()
    {
        var text = Samples.Text("xrechnung/simple-ubl.xml");
        var line = Regex.Match(text, "<cac:InvoiceLine>.*?</cac:InvoiceLine>", RegexOptions.Singleline).Value;
        var many = text.Replace(line, string.Concat(Enumerable.Range(1, 3000).Select(i => line.Replace("Zeitschrift [...]</cbc:ID>", $"{i}</cbc:ID>", StringComparison.Ordinal))), StringComparison.Ordinal);
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var findings = await CheckAsync(Encoding.UTF8.GetBytes(many));

        Assert.Contains(findings, f => f.RuleId == "BR-CO-10");
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), $"{watch.Elapsed.TotalSeconds:0.0} s");
    }

    [Theory]
    [InlineData(300)] // the clock ends it
    [InlineData(1500)] // seen before anything is evaluated
    public async Task An_invoice_with_thousands_of_lines_and_rates_ends_in_time_and_does_not_count_as_valid(int times)
    {
        var text = Encoding.UTF8.GetString(Samples.Bytes("xrechnung-ubl.xml"));
        string Many(string text, string element) => Regex.Replace(text, $"<cac:{element}>.*?</cac:{element}>", m => string.Concat(Enumerable.Repeat(m.Value, times)), RegexOptions.Singleline);
        var xml = Encoding.UTF8.GetBytes(Many(Many(text, "TaxSubtotal"), "InvoiceLine"));
        var format = (await new InvoiceReader(new SpecificationRegistry()).ReadAsync(Samples.Bytes("xrechnung-ubl.xml"), "rechnung.xml")).Format;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var (findings, checks) = StructuredValidator.Validate(xml, format, Today, limit: TimeSpan.FromMilliseconds(200));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), watch.Elapsed.ToString());
        Assert.Contains(findings, f => f is { RuleId: StructuredValidator.TooLarge, Severity: Severity.Error });
        Assert.Contains(checks, c => c is { Scope: CheckScope.En16931, Performed: false });
    }

    [Fact]
    public async Task An_XRechnung_with_thousands_of_lines_is_made_in_a_few_seconds()
    {
        var text = Samples.Text("xrechnung/simple-ubl.xml");
        var from = text.IndexOf("<cac:InvoiceLine>", StringComparison.Ordinal);
        var line = text[from..(text.IndexOf("</cac:InvoiceLine>", StringComparison.Ordinal) + "</cac:InvoiceLine>".Length)];
        var xml = Encoding.UTF8.GetBytes(text.Insert(from, string.Concat(Enumerable.Repeat(line, 3000))));
        var source = new XRechnungSource((await ReadAsync(xml)).Semantic, xml, true);
        var watch = System.Diagnostics.Stopwatch.StartNew();

        // The sums do not fit any more, which is said after all of the rules were applied to all of the lines.
        Assert.Contains(XRechnungMaker.Make(source, InvoiceSyntax.Ubl, Today).Problems, p => p.RuleId == "BR-CO-10");
        Assert.Contains(XRechnungMaker.Make(source, InvoiceSyntax.Cii, Today).Problems, p => p.RuleId == "BR-CO-10");
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), $"{watch.Elapsed.TotalSeconds:0.0} s");
    }

    [Fact]
    public async Task More_lines_than_a_document_can_hold_are_cut_and_that_is_an_error()
    {
        var ubl = Samples.Text("xrechnung-ubl.xml");
        var start = ubl.IndexOf("<cac:InvoiceLine>", StringComparison.Ordinal);
        var end = ubl.IndexOf("</cac:InvoiceLine>", StringComparison.Ordinal) + "</cac:InvoiceLine>".Length;
        var many = ubl[..start] + string.Concat(Enumerable.Repeat(ubl[start..end], InvoiceReader.MaxItems + 1)) + ubl[(ubl.LastIndexOf("</cac:InvoiceLine>", StringComparison.Ordinal) + "</cac:InvoiceLine>".Length)..];

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var result = await ReadAsync(Encoding.UTF8.GetBytes(many));
        // The path of every element was once counted anew among its neighbours: minutes for a file like this.
        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 20);
        Assert.Equal(InvoiceReader.MaxItems, result.Semantic.Items(SemanticCatalog.Lines).Count);
        var error = Assert.Single(result.Messages, m => m.Code == "ITEM-LIMIT");
        Assert.Equal(MessageSeverity.Error, error.Severity);
        Assert.Equal("Übernommen sind nur die ersten 3.000 von 3.001 Positionen. Die übrigen stehen nur im Original.", error.Text);
        Assert.Contains(result.SourceFields, f => f.Path == $"/Invoice/cac:InvoiceLine[{InvoiceReader.MaxItems + 1}]/cac:Item/cbc:Name");
    }

    [Theory]
    [MemberData(nameof(HostileFileTests.SlowTextNames), MemberType = typeof(HostileFileTests))]
    public void A_text_made_to_keep_the_reader_busy_is_read_at_once(string name)
    {
        var text = $"Rechnungsnummer: RE-7001\n\n{HostileFileTests.SlowTexts[name]}\n\nGesamtbetrag   1.190,00 €";
        TextInvoiceExtractor.Extract("Rechnungsnummer: RE-7001\nGesamtbetrag   1.190,00 €"); // what is built once is not counted
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var result = TextInvoiceExtractor.Extract(text);

        // The worst of them takes one to two seconds. The limit is the time such a text gets in the application (DocumentReader.QuickLimit).
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(15), $"{name}: {watch.Elapsed.TotalSeconds:0.0} s");
        Assert.Equal("RE-7001", result.Semantic.Get("BT-1"));
    }
}
