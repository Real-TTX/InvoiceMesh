using System.Text;
using InvoiceMesh.Core.Extraction;
using InvoiceMesh.Core.Formats;
using InvoiceMesh.Core.Output;
using InvoiceMesh.Core.Semantics;
using InvoiceMesh.Core.Validation;
using InvoiceMesh.Core.Xml;

namespace InvoiceMesh.Tests.Core;

/// <summary>An XRechnung is officially valid or it is not made, and what it cannot carry is named.</summary>
public class XRechnungTests
{
    private static readonly DateOnly Today = new(2026, 12, 1);

    private static async Task<ExtractionResult> ReadAsync(byte[] xml) => await new InvoiceReader(new SpecificationRegistry()).ReadAsync(xml, "rechnung.xml");

    private static async Task<XRechnungResult> MakeAsync(string sample, InvoiceSyntax? syntax, bool isCorrected = true, Action<SemanticDocument>? change = null)
    {
        var xml = Samples.Bytes(sample);
        var doc = (await ReadAsync(xml)).Semantic;
        change?.Invoke(doc);
        return XRechnungMaker.Make(new XRechnungSource(doc, xml, isCorrected), syntax, Today);
    }

    /// <summary>The CI hands these files to the validator of the KoSIT (the official check of an XRechnung) after the tests.</summary>
    private static async Task ForOfficialCheckAsync(string name, byte[] xml)
    {
        if (Environment.GetEnvironmentVariable("INVOICEMESH_XRECHNUNG_OUT") is { Length: > 0 } folder)
        {
            Directory.CreateDirectory(folder);
            await File.WriteAllBytesAsync(Path.Combine(folder, name + ".xml"), xml);
        }
    }

    [Theory]
    [InlineData("xrechnung-ubl", InvoiceSyntax.Ubl)]
    [InlineData("xrechnung-ubl", InvoiceSyntax.Cii)]
    [InlineData("xrechnung/simple-ubl", InvoiceSyntax.Ubl)]
    [InlineData("xrechnung/simple-ubl", InvoiceSyntax.Cii)]
    [InlineData("xrechnung/simple-cii", InvoiceSyntax.Ubl)]
    [InlineData("xrechnung/simple-cii", InvoiceSyntax.Cii)]
    [InlineData("xrechnung/comprehensive-ubl", InvoiceSyntax.Ubl)]
    [InlineData("xrechnung/comprehensive-cii", InvoiceSyntax.Ubl)]
    [InlineData("xrechnung/comprehensive-cii", InvoiceSyntax.Cii)]
    [InlineData("xrechnung/reverse-charge-ubl", InvoiceSyntax.Cii)]
    [InlineData("xrechnung/clean-vehicles-ubl", InvoiceSyntax.Cii)]
    [InlineData("xrechnung/sub-lines-ubl", InvoiceSyntax.Ubl)]
    [InlineData("xrechnung/third-party-payments-ubl", InvoiceSyntax.Ubl)]
    public async Task Everything_the_invoice_says_is_in_the_XRechnung(string sample, InvoiceSyntax syntax)
    {
        var source = (await ReadAsync(Samples.Bytes(sample + ".xml"))).Semantic;

        var made = await MakeAsync(sample + ".xml", syntax);

        Assert.True(made.Xml is not null, string.Join(Environment.NewLine, made.Problems.Select(p => $"{p.RuleId} {p.Message}")));
        await ForOfficialCheckAsync($"{sample.Replace('/', '-')}-to-{syntax.ToString().ToLowerInvariant()}", made.Xml);
        Assert.False(made.IsOriginal);
        Assert.DoesNotContain(made.Lost, l => l.Key is not null);

        var back = await ReadAsync(made.Xml);
        Assert.Equal((syntax, "XRechnung"), (back.Format.Syntax, back.Format.Standard));
        foreach (var (key, value) in source.All().Where(v => v.Key != "BT-24"))
        {
            Assert.Equal((key, Normal(key, value.Value)), (key, Normal(key, back.Semantic.Lookup(key)?.Value)));
        }
    }

    /// <summary>"336.9" and "336.90" are the same amount.</summary>
    private static string? Normal(string key, string? value)
        => SemanticCatalog.Field(key[(key.LastIndexOf('/') + 1)..])?.Type is SemanticType.Amount or SemanticType.UnitPrice or SemanticType.Quantity or SemanticType.Percent && SemanticDocument.ParseDecimal(value) is { } number
            ? SemanticDocument.Format(number)
            : value;

    [Fact]
    public async Task What_CII_has_no_place_for_is_named()
    {
        var twoInvoices = await MakeAsync("xrechnung/comprehensive-ubl.xml", InvoiceSyntax.Cii);
        Assert.NotNull(twoInvoices.Xml);
        Assert.Equal(["Vorausgegangene Rechnung 2"], XRechnungLosses.Names(twoInvoices.Lost));

        var subLines = await MakeAsync("xrechnung/sub-lines-ubl.xml", InvoiceSyntax.Cii);
        Assert.Equal(["Unterposition 1", "Unterposition 2"], XRechnungLosses.Names(subLines.Lost));

        var payments = await MakeAsync("xrechnung/third-party-payments-ubl.xml", InvoiceSyntax.Cii);
        Assert.Contains(XRechnungLosses.Names(payments.Lost), n => n.StartsWith("Zahlung für Dritte", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("xrechnung/comprehensive-ubl.xml")]
    [InlineData("xrechnung/sub-lines-ubl.xml")]
    [InlineData("xrechnung/simple-cii.xml")]
    public async Task What_would_be_left_out_is_known_without_the_check(string sample)
    {
        var xml = Samples.Bytes(sample);
        var source = new XRechnungSource((await ReadAsync(xml)).Semantic, xml);

        foreach (var syntax in new[] { InvoiceSyntax.Ubl, InvoiceSyntax.Cii })
        {
            Assert.Equal(XRechnungMaker.Make(source, syntax, Today).Lost, XRechnungMaker.LostIn(source, syntax));
        }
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
    public async Task What_only_the_original_says_is_named()
    {
        // "Handelsregister" has no term in EN 16931: the reader has no place for it, so the XRechnung cannot have it.
        var text = Samples.Text("xrechnung/simple-ubl.xml").Replace("<cbc:IssueDate>2016-04-04</cbc:IssueDate>", "<cbc:IssueDate>2016-04-04</cbc:IssueDate><cbc:IssueTime>12:30:00</cbc:IssueTime>", StringComparison.Ordinal);
        var xml = Encoding.UTF8.GetBytes(text);
        var read = await ReadAsync(xml);
        Assert.Contains(read.Messages, m => m.Code == XmlInvoiceReader.LeftCode && m.Text.Contains("12:30:00", StringComparison.Ordinal));

        var made = XRechnungMaker.Make(new XRechnungSource(read.Semantic, xml, true), null, Today);

        Assert.Equal(["IssueTime „12:30:00“"], XRechnungLosses.Names(made.Lost));
    }

    [Theory]
    [InlineData("xrechnung/simple-ubl.xml", InvoiceSyntax.Ubl)]
    [InlineData("xrechnung/simple-cii.xml", InvoiceSyntax.Cii)]
    [InlineData("xrechnung/sub-lines-ubl.xml", InvoiceSyntax.Ubl)]
    [InlineData("xrechnung/clean-vehicles-ubl.xml", InvoiceSyntax.Ubl)]
    public async Task A_valid_XRechnung_is_handed_on_as_it_came(string sample, InvoiceSyntax syntax)
    {
        var made = await MakeAsync(sample, null, isCorrected: false);
        Assert.True(made.IsOriginal);
        Assert.Equal(syntax, made.Syntax);
        Assert.Equal(Samples.Bytes(sample), made.Xml);

        // In the other syntax, or with a correction, it is written.
        Assert.False((await MakeAsync(sample, syntax == InvoiceSyntax.Ubl ? InvoiceSyntax.Cii : InvoiceSyntax.Ubl, isCorrected: false)).IsOriginal);
        Assert.False((await MakeAsync(sample, null)).IsOriginal);
    }

    [Theory]
    [InlineData("BT-10", "BR-DE-15")]
    [InlineData("BT-41", "BR-DE-5")]
    [InlineData("BT-84", "BR-61")]
    [InlineData("BT-5", "BR-05")]
    [InlineData("BT-1", "BR-02")]
    [InlineData("BG-25[1]/BT-130", "BR-23")]
    public async Task What_is_missing_is_named_and_no_file_is_made(string key, string rule)
    {
        var made = await MakeAsync("xrechnung/simple-ubl.xml", null, change: d => d.Put(key, null, Confidence.High, null));

        Assert.Null(made.Xml);
        Assert.Contains(made.Problems, p => p.RuleId == rule);
        Assert.DoesNotContain(made.Problems, p => p.Scope == CheckScope.Structure);
    }

    [Fact]
    public void A_paper_invoice_says_what_an_XRechnung_needs()
    {
        var made = XRechnungMaker.Make(new XRechnungSource(TextInvoiceExtractor.Extract(Samples.Text("paper-de.txt")).Semantic), null, Today);

        Assert.Null(made.Xml);
        Assert.Contains(made.Problems, f => f.RuleId == "BR-DE-15" && f.Location == "BT-10");
        Assert.Contains(made.Problems, f => f.RuleId == "BR-DE-1");
        Assert.Contains(made.Problems, f => f.RuleId == "BR-09");
    }

    [Fact]
    public async Task A_credit_note_with_minus_amounts_waits_for_a_person()
    {
        // In an XRechnung a credit note with a minus says that the customer has to pay. The rules have nothing against it, so it was made without a word.
        var doc = (await ReadAsync(Samples.Bytes("xrechnung/simple-ubl.xml"))).Semantic;
        foreach (var (key, value) in doc.All().Where(v => v.Key.Split('/')[^1] is "BT-106" or "BT-109" or "BT-110" or "BT-112" or "BT-115" or "BT-116" or "BT-117" or "BT-129" or "BT-131").ToList())
        {
            doc.Put(key, "-" + value.Value, Confidence.Medium, "Text");
        }

        doc.Set("BT-3", "381");
        var made = XRechnungMaker.Make(new XRechnungSource(doc), null, Today);
        Assert.Null(made.Xml);
        var problem = Assert.Single(made.Problems);
        Assert.Equal(("PLAUS-CREDIT", Severity.Error, "BT-3"), (problem.RuleId, problem.Severity, problem.Location));

        // Whoever says that it is a correction gets it, with the amounts as they are printed.
        doc.Set("BT-3", "384");
        var corrected = XRechnungMaker.Make(new XRechnungSource(doc), null, Today);
        Assert.True(corrected.Xml is not null, string.Join(Environment.NewLine, corrected.Problems.Select(p => $"{p.RuleId} {p.Message}")));
        Assert.Equal("-336.9", Normal("BT-112", (await ReadAsync(corrected.Xml)).Semantic.Get("BT-112")));
    }

    [Fact]
    public async Task An_amount_is_never_rounded_to_make_it_fit()
    {
        var made = await MakeAsync("xrechnung/simple-ubl.xml", null, change: d => d.Set("BT-109", "314.8551"));
        Assert.Null(made.Xml);
        Assert.Contains(made.Problems, p => p.RuleId == "BR-DEC-12");
    }

    [Fact]
    public async Task A_credit_note_is_written_as_UBL_CreditNote()
    {
        var source = (await ReadAsync(Samples.Bytes("peppol-creditnote.xml"))).Semantic;
        source.Set("BT-10", "991-12345-67");
        var xml = Encoding.UTF8.GetString(XRechnungWriter.Write(source, InvoiceSyntax.Ubl));
        Assert.Contains("<CreditNote", xml, StringComparison.Ordinal);
        Assert.Contains("<cac:CreditNoteLine>", xml, StringComparison.Ordinal);
        Assert.Contains("<cbc:CreditedQuantity unitCode=\"C62\">4</cbc:CreditedQuantity>", xml, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Attached_files_go_over_unchanged()
    {
        foreach (var syntax in new[] { InvoiceSyntax.Ubl, InvoiceSyntax.Cii })
        {
            var made = await MakeAsync("xrechnung/comprehensive-ubl.xml", syntax);
            var back = await ReadAsync(made.Xml!);
            var attachment = back.Semantic.Items(SemanticCatalog.Attachments)[0];
            Assert.Equal(("01_15_Anhang_01.pdf", "application/pdf"), (attachment.Get("BT-125"), attachment.Get("BT-125-mime")));
            Assert.Equal("Leistungsnachweis zur Rechnung 1234567\n", Encoding.UTF8.GetString(XmlInvoiceReader.AttachedFile(XmlNames.Load(made.Xml!).Root!, attachment.Origin)!));
        }
    }

    [Fact]
    public async Task A_character_that_XML_does_not_allow_breaks_nothing()
    {
        var made = await MakeAsync("xrechnung/simple-ubl.xml", null, change: d => d.Put("BG-25[1]/BT-153", "Zeitschrift\u000b Inland", Confidence.High, null));
        Assert.Contains("Zeitschrift Inland", Encoding.UTF8.GetString(made.Xml!), StringComparison.Ordinal);
    }
}
