using System.IO.Compression;
using System.Text;
using System.Xml;
using InvoiceMesh.Core.Extraction;
using InvoiceMesh.Core.Formats;
using InvoiceMesh.Core.Xml;

namespace InvoiceMesh.Tests.Core;

/// <summary>
/// Files that were made, or damaged, to end the program: loops, nests, and streams that unpack to gigabytes. What fills the stack in a library is caught by the reader process and tested
/// there (<c>DocumentReaderTests</c>); here is what this code itself has to withstand.
/// </summary>
public class HostileFileTests
{
    private static readonly InvoiceReader Reader = new(new SpecificationRegistry());

    [Fact]
    public async Task A_list_of_attachments_that_contains_itself_ends()
    {
        // 417 bytes of this ended the whole application: the library that reads the PDF follows the loop until the stack is full.
        var loop = TestPdf.Document([TestPdf.Invoice], $"/Names<</EmbeddedFiles {TestPdf.FirstOf(1)} 0 R>>", ($"<</Kids[{TestPdf.FirstOf(1)} 0 R]>>", null));
        var result = await Reader.ReadAsync(loop, "x.pdf");
        Assert.Equal("RE-2026-0777", result.Semantic.Get("BT-1"));

        // The same with a detour, and with the attachment beside the loop: it is still found.
        var (a, b, c, d) = (TestPdf.FirstOf(1), TestPdf.FirstOf(1) + 1, TestPdf.FirstOf(1) + 2, TestPdf.FirstOf(1) + 3);
        var detour = TestPdf.Document([TestPdf.Invoice], $"/Names<</EmbeddedFiles {a} 0 R>>", ($"<</Kids[{b} 0 R {c} 0 R]>>", null), ($"<</Kids[{a} 0 R]>>", null),
            ($"<</Names[(factur-x.xml)<</Type/Filespec/F(factur-x.xml)/EF<</F {d} 0 R>>>>]>>", null), ("/Type/EmbeddedFile", Samples.Bytes("facturx-en16931.xml")));
        Assert.Equal("FA-2026-117", (await Reader.ReadAsync(detour, "x.pdf")).Semantic.Get("BT-1"));
    }

    [Fact]
    public async Task An_invoice_that_only_the_associated_files_name_is_found()
    {
        var (file, stream) = (TestPdf.FirstOf(1), TestPdf.FirstOf(1) + 1);
        var pdf = TestPdf.Document([TestPdf.Invoice], $"/AF[{file} 0 R]", ($"<</Type/Filespec/F(factur-x.xml)/AFRelationship/Data/EF<</F {stream} 0 R>>>>", null),
            ("/Type/EmbeddedFile", Samples.Bytes("facturx-en16931.xml")));
        Assert.Equal("FA-2026-117", (await Reader.ReadAsync(pdf, "x.pdf")).Semantic.Get("BT-1"));
    }

    [Fact]
    public async Task Pages_that_contain_themselves_are_no_pages()
    {
        var result = await Reader.ReadAsync(TestPdf.Build("", ("<</Type/Catalog/Pages 2 0 R>>", null), ("<</Type/Pages/Count 1/Kids[2 0 R]>>", null)), "x.pdf");
        Assert.Equal(ExtractionMethod.None, result.Method);
        Assert.Equal("PDF-BROKEN", Assert.Single(result.Messages).Code);
    }

    [Fact]
    public async Task An_attachment_that_unpacks_to_hundreds_of_megabytes_is_left_out()
    {
        using var packed = new MemoryStream();
        using (var zip = new ZLibStream(packed, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            zip.Write("<a>"u8);
            var blanks = Enumerable.Repeat((byte)' ', 1024 * 1024).ToArray();
            for (var i = 0; i < 60; i++)
            {
                zip.Write(blanks);
            }
        }

        var n = TestPdf.FirstOf(1);
        var bomb = TestPdf.Document([TestPdf.Invoice], $"/Names<</EmbeddedFiles<</Names[(factur-x.xml) {n} 0 R]>>>>", ($"<</Type/Filespec/F(factur-x.xml)/EF<</F {n + 1} 0 R>>>>", null), ("/Type/EmbeddedFile/Filter/FlateDecode", packed.ToArray()));
        var result = await Reader.ReadAsync(bomb, "x.pdf");
        Assert.False(result.Format.IsHybrid);
        Assert.Equal("RE-2026-0777", result.Semantic.Get("BT-1"));
    }

    // ------------------------------------------------------------------------------------------------ text

    private static string Many(string text, int times) => string.Concat(Enumerable.Repeat(text, times));

    private static string Rows(int count, Func<int, string> row) => string.Concat(Enumerable.Range(1, count).Select(row));

    private const string Table = "Pos   Bezeichnung   Menge   Einzelpreis   Betrag\n";

    // Each of them took from three seconds to minutes, most of them on a single line.
    public static readonly Dictionary<string, string> SlowTexts = new()
    {
        ["thousands"] = Many("1.000 ", 20_000),
        ["letters and dashes"] = Many("Äa-", 60_000),
        ["letters"] = Many("a", 60_000),
        ["letters and dots"] = Many("a.", 60_000),
        ["digits"] = Many("7", 60_000),
        ["single digits"] = Many("1 ", 60_000),
        ["groups of digits"] = Many("123 ", 20_000),
        ["letters and digits"] = Many("A1", 30_000),
        ["almost a mail address"] = Many("a.b-", 30_000),
        ["almost a telephone number"] = Many("Tel 1/", 20_000),
        ["almost a VAT id"] = "DE" + Many(".1", 30_000),
        ["labels with amounts"] = Many("Netto 1,00 ", 10_000),
        ["cells"] = Many("Aa   ", 20_000),
        ["cells with amounts"] = Many("1,00   ", 20_000),
        ["cells with percentages"] = Many("1,00 %   ", 10_000),
        ["accounts"] = Many("DE39 9999 9999 0012 3456 78 ", 5_000),
        ["rows with numbers"] = Many("1.000   2.000   3.000\n", 20_000),
        ["rows with words"] = Many("Text\n", 50_000),
        ["totals"] = Rows(3_000, i => $"Netto   {i},00\nMwSt.   {i},50\nBrutto   {i * 3},10\n"),
        ["addresses"] = Rows(5_000, i => $"Firma {(char)('A' + i % 26)}{i} GmbH\nWeg {i}\n{10_000 + i} Ort\n\n"),
        ["addresses in one row"] = Rows(10_000, i => $"Firma{i} GmbH, Weg {i}, {10_000 + i} Ort\n"),
        ["heads of tables"] = Many(Table, 5_000),
        ["lines"] = Table + Rows(10_000, i => $"{i}   Ding {i}   2   {i},00   {2 * i},00\n"),
        ["lines between their text"] = Table + Rows(4_000, i => $"       Ding {i}\n{i}             2   {i},00   {2 * i},00\n       Farbe {i}\n"),
        ["subtotals"] = Table + Rows(5_000, i => $"Zwischensumme   {i},07\n"),
        ["many columns"] = Table + Rows(200, i => $"{i}   " + string.Join("   ", Enumerable.Range(3, 60).Select(j => $"{i * j + 1}.0{j % 10}1")) + "\n"),
        ["many columns without a head"] = Rows(500, i => string.Join("   ", Enumerable.Range(3, 90).Select(j => $"{i * j + 1}.0{j % 10}1")) + "\n"),
    };

    public static TheoryData<string> SlowTextNames => [.. SlowTexts.Keys];

    [Theory]
    [MemberData(nameof(SlowTextNames))]
    public void A_text_made_to_keep_the_reader_busy_is_read_at_once(string name)
    {
        var text = $"Rechnungsnummer: RE-7001\n\n{SlowTexts[name]}\n\nGesamtbetrag   1.190,00 €";
        TextInvoiceExtractor.Extract("Rechnungsnummer: RE-7001\nGesamtbetrag   1.190,00 €"); // what is built once is not counted
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var result = TextInvoiceExtractor.Extract(text);

        // The worst of them takes one to two seconds, on a busy machine of the CI five. The limit is the time such a text gets in the application (DocumentReader.QuickLimit).
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(15), $"{name}: {watch.Elapsed.TotalSeconds:0.0} s");
        Assert.Equal("RE-7001", result.Semantic.Get("BT-1"));
    }

    [Theory]
    [InlineData("thousands", "das Ende von Zeile 1,")]
    [InlineData("rows with words", "Zeilen")]
    [InlineData("addresses", "Anschriften")]
    public void What_is_left_out_of_a_text_is_said(string name, string words)
    {
        var message = Assert.Single(TextInvoiceExtractor.Extract(SlowTexts[name]).Messages, m => m.Code == "TEXT-LIMIT");

        Assert.Equal(MessageSeverity.Warning, message.Severity);
        Assert.Contains(words, message.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void An_invoice_of_a_hundred_pages_is_read_without_a_limit()
    {
        var result = TextInvoiceExtractor.Extract("Rechnungsnummer: RE-7001\n\n" + Table + Rows(5_000, i => $"{i}   Ding {i}   2   {i},00   {2 * i},00\n") + "\nNettobetrag   25.005.000,00\n");

        Assert.Equal(5_000, result.Semantic.Items(InvoiceMesh.Core.Semantics.SemanticCatalog.Lines).Count);
        Assert.DoesNotContain(result.Messages, m => m.Code == "TEXT-LIMIT");
    }

    // ------------------------------------------------------------------------------------------------ XML

    [Fact]
    public async Task XML_nested_without_end_is_refused_in_words()
    {
        // 350 kilobytes; the tree of it would be 50 000 calls deep.
        var deep = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("<a>", 50_000)) + string.Concat(Enumerable.Repeat("</a>", 50_000)));
        var result = await Reader.ReadAsync(deep, "x.xml");
        var message = Assert.Single(result.Messages);
        Assert.Equal("XML-MALFORMED", message.Code);
        Assert.Equal("Das XML ist tiefer verschachtelt, als eine Rechnung es sein kann.", message.Text);

        // Inside a PDF it is passed over; the page is read.
        var hybrid = await Reader.ReadAsync(TestPdf.Hybrid(deep, TestPdf.Invoice), "x.pdf");
        Assert.Equal("RE-2026-0777", hybrid.Semantic.Get("BT-1"));
        Assert.Contains(hybrid.Messages, m => m.Code == "PDF-XML-MALFORMED" && m.Severity == MessageSeverity.Warning);
    }

    [Fact]
    public void XML_with_more_elements_than_any_invoice_is_refused()
    {
        var wide = Encoding.UTF8.GetBytes("<a>" + string.Concat(Enumerable.Repeat("<b/>", XmlNames.MaxElements + 1)) + "</a>");
        Assert.Throws<XmlLimitException>(() => XmlNames.Load(wide));
    }

    [Fact]
    public void What_is_wrong_with_an_XML_is_said_in_words()
    {
        static string Why(byte[] bytes) => XmlNames.Explain(Assert.ThrowsAny<XmlException>(() => XmlNames.Load(bytes)));

        Assert.Equal("Das XML ist beschädigt oder unvollständig (Zeile 2). Lass dir die Datei noch einmal schicken.", Why("<a>\n<b></a>"u8.ToArray()));
        Assert.Contains("eine DTD", Why("<!DOCTYPE a><a/>"u8.ToArray()));
        Assert.DoesNotContain("The ", Why([.. "<a>"u8, 0xFF, 0xFE, 0xFD, .. "</a>"u8]));
        Assert.Contains("beschädigt oder unvollständig", Why("<a>"u8.ToArray()));
    }

    [Fact]
    public async Task XML_in_other_character_sets_is_read()
    {
        var ubl = Samples.Text("xrechnung-ubl.xml").Replace("Nordlicht IT GmbH", "Nordlicht Büro GmbH", StringComparison.Ordinal);
        string Declared(string name) => "<?xml version=\"1.0\" encoding=\"" + name + "\"?>" + ubl[(ubl.IndexOf("?>", StringComparison.Ordinal) + 2)..];
        var little = Encoding.Unicode.GetBytes(Declared("UTF-16"));
        var files = new Dictionary<string, byte[]>
        {
            ["utf16 with mark"] = [0xFF, 0xFE, .. little],
            ["utf16 without mark"] = little,
            ["utf16 big"] = [0xFE, 0xFF, .. Encoding.BigEndianUnicode.GetBytes(Declared("UTF-16"))],
            ["windows"] = Encoding.Latin1.GetBytes(Declared("windows-1252")),
        };
        foreach (var (name, bytes) in files)
        {
            var result = await Reader.ReadAsync(bytes, "x.xml");
            Assert.True(result.Format.Kind == FileKind.Xml, name);
            Assert.Equal("Nordlicht Büro GmbH", result.Semantic.Get("BT-27"));
        }
    }

    [Fact]
    public async Task A_picture_inside_an_XML_does_not_blow_up_the_raw_data()
    {
        // An element can carry a whole PDF. The raw data show that it is there, not all of it.
        var ubl = Samples.Text("xrechnung-ubl.xml").Replace("<cbc:DocumentCurrencyCode>", $"<cbc:Note>{new string('A', 3_000_000)}</cbc:Note><cbc:DocumentCurrencyCode>", StringComparison.Ordinal);
        var result = await Reader.ReadAsync(Encoding.UTF8.GetBytes(ubl), "x.xml");
        var note = Assert.Single(result.SourceFields, f => f.Value.StartsWith("AAAA", StringComparison.Ordinal));
        Assert.EndsWith("(gekürzt, 3000000 Zeichen)", note.Value);
    }
}
