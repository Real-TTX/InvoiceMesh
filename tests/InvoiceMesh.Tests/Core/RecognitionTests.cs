using System.Text;
using InvoiceMesh.Core.Extraction;
using InvoiceMesh.Core.Formats;
using InvoiceMesh.Core.Semantics;
using InvoiceMesh.Core.Xml;

namespace InvoiceMesh.Tests.Core;

/// <summary>How the reader puts a document together from pages with text and pages that are pictures, and what it says about what it could not read. The recognition itself is played.</summary>
public class RecognitionTests
{
    private sealed class PlayedRecognition(params (int Page, string[] Lines)[] pages) : IOcrEngine
    {
        public bool IsAvailable => true;

        /// <summary>The pages that were asked for.</summary>
        public IReadOnlyList<int>? Asked { get; private set; }

        public int PageCount { get; init; } = 1;

        public UnreadableFileException? Failure { get; init; }

        public Task<OcrResult> RecognizeAsync(byte[] bytes, FileKind kind, IReadOnlyList<int>? asked, CancellationToken ct)
        {
            Asked = asked;
            if (Failure is not null)
            {
                throw Failure;
            }

            var read = pages.Select(p => new OcrPage(p.Page, [.. p.Lines.Select((l, i) => new PageLine(l, 0.1, 0.1 + (i * 0.02), 0.5, 0.015))], [.. p.Lines.Select(_ => 90.0)])).ToList();
            var expected = asked ?? [.. Enumerable.Range(1, PageCount)];
            return Task.FromResult(new OcrResult("Test", PageCount, read, [.. expected.Except(read.Select(r => r.Number))]));
        }
    }

    private static Task<ExtractionResult> ReadAsync(byte[] bytes, IOcrEngine? ocr = null, bool recognize = true, string name = "beleg.pdf")
        => new InvoiceReader(new SpecificationRegistry(), ocr).ReadAsync(bytes, name, recognize: recognize);

    private static string[] Terms(int page) => [.. Enumerable.Range(1, 20).Select(i => $"{page}.{i} Diese Bedingung gilt, soweit nichts anderes vereinbart ist.")];

    [Fact]
    public async Task A_scanned_invoice_with_printed_terms_behind_it_is_read_from_the_scan()
    {
        var ocr = new PlayedRecognition((1, TestPdf.Invoice)) { PageCount = 2 };
        var result = await ReadAsync(TestPdf.Document([TestPdf.Picture, Terms(2)]), ocr);

        Assert.Equal([1], ocr.Asked);
        Assert.Equal("RE-2026-0777", result.Semantic.Get("BT-1"));
        Assert.Equal("23.8", result.Semantic.Get("BT-112"));
        Assert.Contains("2.1 Diese Bedingung", result.Text);
        Assert.Equal([1, 2], result.Layout.Select(l => l.Page).Distinct());
    }

    [Fact]
    public async Task A_stamp_with_a_few_letters_does_not_make_a_scan_a_text()
    {
        // The archive printed its number onto the scan: that is all the text the PDF has.
        var bytes = TestPdf.Document([TestPdf.Picture]);
        var stamped = Encoding.Latin1.GetBytes(Encoding.Latin1.GetString(bytes).Replace("/I Do Q", "/I Do Q BT /F 8 Tf 40 20 Td (Archiv 4711) Tj ET", StringComparison.Ordinal));
        var ocr = new PlayedRecognition((1, TestPdf.Invoice));
        var result = await ReadAsync(stamped, ocr);
        Assert.Equal([1], ocr.Asked);
        Assert.Equal(ExtractionMethod.Ocr, result.Method);
        Assert.Equal("RE-2026-0777", result.Semantic.Get("BT-1"));
    }

    [Fact]
    public async Task Of_a_very_long_document_the_end_is_read_too_and_the_gap_is_named()
    {
        var pages = Enumerable.Range(1, 260).Select(n => n == 1 ? TestPdf.Invoice[..5] : n == 260 ? TestPdf.Invoice[5..] : [$"Anlage Blatt {n} ohne weitere Angaben, nur zur Information beigelegt"]).ToList();
        var result = await ReadAsync(TestPdf.Document(pages));

        Assert.Equal("RE-2026-0777", result.Semantic.Get("BT-1"));
        Assert.Equal("23.8", result.Semantic.Get("BT-112"));
        Assert.Equal(260, result.Format.PageCount);
        var warning = Assert.Single(result.Messages, m => m.Code == "PAGES-SKIPPED");
        Assert.Equal(MessageSeverity.Warning, warning.Severity);
        Assert.StartsWith("Seiten 201 bis 210 von 260 wurden nicht gelesen.", warning.Text);
    }

    [Fact]
    public async Task Of_many_scanned_pages_the_first_and_the_last_are_recognised()
    {
        var ocr = new PlayedRecognition([.. Enumerable.Range(1, 30).Concat(Enumerable.Range(36, 10)).Select(n => (n, n == 45 ? TestPdf.Invoice : [$"Blatt {n}"]))]) { PageCount = 45 };
        var result = await ReadAsync(TestPdf.Document([.. Enumerable.Repeat(TestPdf.Picture, 45)]), ocr);

        Assert.Equal([.. Enumerable.Range(1, 30), .. Enumerable.Range(36, 10)], ocr.Asked);
        Assert.Equal("RE-2026-0777", result.Semantic.Get("BT-1"));
        Assert.StartsWith("Seiten 31 bis 35 von 45 wurden nicht gelesen.", Assert.Single(result.Messages, m => m.Code == "PAGES-SKIPPED").Text);
    }

    [Fact]
    public async Task A_page_the_recognition_gave_up_on_is_named()
    {
        var png = new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, 0, 0 };
        var result = await ReadAsync(png, new PlayedRecognition((1, TestPdf.Invoice), (3, ["Ende"])) { PageCount = 3 }, name: "scan.png");
        Assert.StartsWith("Seite 2 von 3 wurde nicht gelesen.", Assert.Single(result.Messages, m => m.Code == "PAGES-SKIPPED").Text);
        Assert.Equal("RE-2026-0777", result.Semantic.Get("BT-1"));
    }

    [Fact]
    public async Task A_scan_can_be_put_off_but_a_text_is_read_at_once()
    {
        var ocr = new PlayedRecognition((1, TestPdf.Invoice));
        var scan = await ReadAsync(TestPdf.Document([TestPdf.Picture]), ocr, recognize: false);
        Assert.True(scan.NeedsRecognition);
        Assert.Null(ocr.Asked);

        var text = await ReadAsync(TestPdf.Document([TestPdf.Invoice]), ocr, recognize: false);
        Assert.False(text.NeedsRecognition);
        Assert.Equal("RE-2026-0777", text.Semantic.Get("BT-1"));
    }

    [Fact]
    public async Task Noise_is_not_taken_for_an_invoice()
    {
        // What the recognition makes of a page upside down: words, but neither a number nor a date nor a total.
        var result = await ReadAsync(TestPdf.Document([TestPdf.Picture]), new PlayedRecognition((1, ["|“ [NTI ez", "GmbH Hqwb uapıaN", "ıqau2ay"])));
        Assert.Empty(result.Semantic.Fields);
        var message = Assert.Single(result.Messages, m => m.Severity == MessageSeverity.Error);
        Assert.Equal("OCR-UNREADABLE", message.Code);
        Assert.Contains("GmbH", result.Text); // what was recognised can still be looked at
    }

    [Fact]
    public async Task Without_the_program_the_pages_with_text_are_still_read()
    {
        var result = await ReadAsync(TestPdf.Document([TestPdf.Invoice, TestPdf.Picture]));
        Assert.Equal("RE-2026-0777", result.Semantic.Get("BT-1"));
        var warning = Assert.Single(result.Messages, m => m.Code == "OCR-UNAVAILABLE");
        Assert.Equal(MessageSeverity.Warning, warning.Severity);
        Assert.StartsWith("Seite 2 ist ein Bild und wurde nicht gelesen.", warning.Text);

        var scan = await ReadAsync(TestPdf.Document([TestPdf.Picture]));
        Assert.Equal(ExtractionMethod.None, scan.Method);
        Assert.Contains(scan.Messages, m => m.Code == "OCR-UNAVAILABLE" && m.Severity == MessageSeverity.Error);
    }

    [Fact]
    public async Task A_password_and_damage_are_two_different_things()
    {
        var locked = TestPdf.Build("/Encrypt 5 0 R/ID[<00><00>]", ("<</Type/Catalog/Pages 2 0 R>>", null), ("<</Type/Pages/Count 1/Kids[3 0 R]>>", null),
            ("<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]/Contents 4 0 R>>", null), ("", "BT ET"u8.ToArray()),
            ($"<</Filter/Standard/V 1/R 2/Length 40/P -4/O<{new string('4', 64)}>/U<{new string('5', 64)}>>>", null));
        var ocr = new PlayedRecognition((1, TestPdf.Invoice));
        var result = await ReadAsync(locked, ocr);
        Assert.Contains("mit einem Passwort geschützt", Assert.Single(result.Messages).Text);
        Assert.Null(ocr.Asked);

        // A damaged file gets a last try with the program that draws the pages; when that cannot open it either, the message says so in words.
        var cut = TestPdf.Document([TestPdf.Invoice])[..500];
        var repaired = await ReadAsync(cut, ocr);
        Assert.Equal("RE-2026-0777", repaired.Semantic.Get("BT-1"));
        Assert.Contains(repaired.Messages, m => m.Code == "PDF-DAMAGED" && m.Severity == MessageSeverity.Warning);

        var lost = await ReadAsync(cut, new PlayedRecognition { Failure = new UnreadableFileException("Das PDF ist kaputt.", "Couldn't find trailer dictionary", isDamaged: true) });
        Assert.Equal(ExtractionMethod.None, lost.Method);
        var error = Assert.Single(lost.Messages);
        Assert.Equal("Das PDF ist beschädigt oder unvollständig. Lade es noch einmal hoch.", error.Text);
        Assert.Contains("trailer", error.Detail);
    }

    [Fact]
    public async Task A_few_bytes_before_the_head_of_a_PDF_do_no_harm()
    {
        var result = await ReadAsync([.. "\r\nContent-Type: application/pdf\r\n\r\n"u8, .. TestPdf.Document([TestPdf.Invoice])]);
        Assert.Equal(FileKind.Pdf, result.Format.Kind);
        Assert.Equal("RE-2026-0777", result.Semantic.Get("BT-1"));

        // An XML that mentions it stays an XML.
        Assert.Equal(FileKind.Xml, InvoiceReader.Sniff("<x>%PDF-1.4</x>"u8, out _, out _));
    }

    [Fact]
    public async Task ZUGFeRD_1_is_read_from_its_pages()
    {
        var xml = Encoding.UTF8.GetBytes($"<rsm:CrossIndustryDocument xmlns:rsm=\"{XmlNames.ZugferdV1Rsm}\"><rsm:HeaderExchangedDocument><ID>ANDERS-1</ID></rsm:HeaderExchangedDocument></rsm:CrossIndustryDocument>");
        var result = await ReadAsync(TestPdf.Hybrid(xml, TestPdf.Invoice, "ZUGFeRD-invoice.xml"));

        Assert.Equal(InvoiceSyntax.CiiZugferdV1, result.Format.Syntax);
        Assert.Equal("RE-2026-0777", result.Semantic.Get("BT-1"));
        Assert.Equal(ExtractionMethod.PdfText, result.Method);
        Assert.Contains(result.SourceFields, f => f.Value == "ANDERS-1");
        Assert.Equal(xml, result.EmbeddedXml);
        Assert.Contains("aus den Seiten des PDFs", Assert.Single(result.Messages, m => m.Code == "ZUGFERD-V1").Text);
    }

    [Fact]
    public async Task A_hybrid_invoice_whose_two_halves_differ_is_reported()
    {
        // The XML says FA-2026-117 over 233.35, the page something else: a person would pay what is on the page.
        var xml = Samples.Bytes("facturx-en16931.xml");
        var different = await ReadAsync(TestPdf.Hybrid(xml, [.. TestPdf.Invoice, .. Terms(1)]));
        Assert.Equal("FA-2026-117", different.Semantic.Get("BT-1"));
        var warnings = different.Messages.Where(m => m.Code == HybridCheck.Code).Select(m => m.Text).ToList();
        Assert.Equal(2, warnings.Count);
        Assert.Contains("„FA-2026-117“", warnings[0]);
        Assert.Contains("233,35", warnings[1]);

        var same = await ReadAsync(TestPdf.Hybrid(xml, ["Facture N° FA 2026-117", "Total TTC  233,35 EUR", .. Terms(1)]));
        Assert.Equal(["BT-1", "BT-112"], different.Messages.Where(m => m.Code == HybridCheck.Code).Select(m => m.Key).Order());
        Assert.DoesNotContain(same.Messages, m => m.Code == HybridCheck.Code);
        Assert.Equal("factur-x.xml", same.Format.EmbeddedFileName);
    }

    [Theory]
    [InlineData("1.234.567,89", "1234567.89", true)]
    [InlineData("CHF 1'234'567.89", "1234567.89", true)]
    [InlineData("1 234 567,89 €", "1234567.89", true)]
    [InlineData("Summe 2.500 EUR", "2500", true)]
    [InlineData("Summe 25,00 EUR", "2500", false)]
    [InlineData("Kundennummer 1234567890", "1234567.89", false)]
    public void An_amount_is_found_however_it_is_grouped(string text, string amount, bool found)
    {
        var xml = new SemanticDocument();
        xml.Set("BT-112", amount);
        Assert.Equal(!found, HybridCheck.Compare(xml, text + " " + string.Join(' ', Terms(1)).Replace("1.", "", StringComparison.Ordinal)).Any());
    }

    [Fact]
    public async Task More_lines_than_a_document_can_hold_are_cut_and_that_is_an_error()
    {
        var ubl = Samples.Text("xrechnung-ubl.xml");
        var start = ubl.IndexOf("<cac:InvoiceLine>", StringComparison.Ordinal);
        var end = ubl.IndexOf("</cac:InvoiceLine>", StringComparison.Ordinal) + "</cac:InvoiceLine>".Length;
        var many = ubl[..start] + string.Concat(Enumerable.Repeat(ubl[start..end], InvoiceReader.MaxItems + 1)) + ubl[(ubl.LastIndexOf("</cac:InvoiceLine>", StringComparison.Ordinal) + "</cac:InvoiceLine>".Length)..];

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var result = await ReadAsync(Encoding.UTF8.GetBytes(many), name: "viele.xml");
        // The path of every element was once counted anew among its neighbours: minutes for a file like this.
        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 20);
        Assert.Equal(InvoiceReader.MaxItems, result.Semantic.Items(SemanticCatalog.Lines).Count);
        var error = Assert.Single(result.Messages, m => m.Code == "ITEM-LIMIT");
        Assert.Equal(MessageSeverity.Error, error.Severity);
        Assert.Equal("Übernommen sind nur die ersten 3.000 von 3.001 Positionen. Die übrigen stehen nur im Original.", error.Text);
        Assert.Contains(result.SourceFields, f => f.Path == $"/Invoice/cac:InvoiceLine[{InvoiceReader.MaxItems + 1}]/cac:Item/cbc:Name");
    }
}
