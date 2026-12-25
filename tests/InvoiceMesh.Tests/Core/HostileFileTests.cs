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
