using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using InvoiceMesh.Configuration;
using InvoiceMesh.Core.Extraction;
using InvoiceMesh.Core.Formats;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Processing;
using InvoiceMesh.Tests.Core;
using Microsoft.Extensions.Logging.Abstractions;

namespace InvoiceMesh.Tests.Web;

/// <summary>
/// PDFs and pictures are taken apart by a process of their own. Whatever they do to it, the application gets an answer in words, and in time. (These tests start that process for real; when
/// it did not protect them, the test run itself would end.)
/// </summary>
public sealed class DocumentReaderTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "im-reader-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly DocumentReader _reader;

    public DocumentReaderTests()
    {
        QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community; // the scans of the tests are drawn with it
        _reader = Create();
    }

    private DocumentReader Create(double quickSeconds = 45, double fullSeconds = 120)
    {
        var config = new ConfigStore(_folder);
        return new DocumentReader(config, new SpecificationProvider(config), NullLogger<DocumentReader>.Instance) { QuickLimit = TimeSpan.FromSeconds(quickSeconds), FullLimit = TimeSpan.FromSeconds(fullSeconds) };
    }

    public void Dispose()
    {
        _reader.Dispose();
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public async Task A_PDF_is_read_there_and_an_XML_here()
    {
        var pdf = await _reader.ReadAsync(TestPdf.Document([TestPdf.Invoice]), "rechnung.pdf");
        Assert.Equal("RE-2026-0777", pdf.Semantic.Get("BT-1"));
        Assert.Equal(ExtractionMethod.PdfText, pdf.Method);
        Assert.Equal(1, _reader.Jobs);

        // the second one finds the process of the first still running
        var hybrid = await _reader.ReadAsync(TestPdf.Hybrid(Samples.Bytes("facturx-en16931.xml"), TestPdf.Invoice), "hybrid.pdf");
        Assert.Equal("FA-2026-117", hybrid.Semantic.Get("BT-1"));
        Assert.Equal(Samples.Bytes("facturx-en16931.xml"), hybrid.EmbeddedXml);
        Assert.Equal(2, _reader.Jobs);

        Assert.Equal("RE-2026-0815", (await _reader.ReadAsync(Samples.Bytes("xrechnung-ubl.xml"), "x.xml")).Semantic.Get("BT-1"));
        Assert.Equal(2, _reader.Jobs);
    }

    public static TheoryData<string, byte[]> Hostile()
    {
        var page = ("<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]/Resources<</Font<</F 5 0 R>>/XObject<</A 6 0 R>>>>/Contents 4 0 R>>", (byte[]?)null);
        (string, byte[]?) pages = ("<</Type/Pages/Count 1/Kids[3 0 R]>>", null), font = ("<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>", null), root = ("<</Type/Catalog/Pages 2 0 R>>", null);
        var invoice = TestPdf.Content(TestPdf.Invoice);
        var nested = Encoding.ASCII.GetBytes(new string('[', 100_000));
        return new TheoryData<string, byte[]>
        {
            { "arrays nested 100 000 deep", TestPdf.Build("", ($"<</Type/Catalog/Pages 2 0 R/X {new string('[', 100_000)}{new string(']', 100_000)}>>", null), pages, page, ("", invoice), font) },
            { "a drawing nested 100 000 deep", TestPdf.Build("", root, pages, page, ("", [.. nested, .. invoice]), font) },
            { "a form that draws itself", TestPdf.Build("", root, pages, page, ("", [.. invoice, .. " /A Do"u8]), font, ("/Type/XObject/Subtype/Form/BBox[0 0 9 9]/Resources<</XObject<</A 6 0 R>>>>", "/A Do /A Do"u8.ToArray())) },
            { "a list of attachments that contains itself", TestPdf.Document([TestPdf.Invoice], $"/Names<</EmbeddedFiles {TestPdf.FirstOf(1)} 0 R>>", ($"<</Kids[{TestPdf.FirstOf(1)} 0 R]>>", null)) },
            { "pages that contain themselves", TestPdf.Build("", root, ("<</Type/Pages/Count 1/Kids[2 0 R]>>", null)) },
            { "half a file", TestPdf.Document([TestPdf.Invoice])[..400] },
            { "nothing but the head", "%PDF-1.7\n"u8.ToArray() },
            { "a broken picture", [0xFF, 0xD8, 0xFF, 0xE0, 0, 16, 1, 2, 3] },
            { "a TIFF that leads nowhere", [.. "II*\0"u8, 200, 0, 0, 0, 1, 2, 3] },
        };
    }

    [Theory]
    [MemberData(nameof(Hostile))]
    public async Task No_file_ends_the_application(string what, byte[] file)
    {
        var watch = Stopwatch.StartNew();
        var result = await _reader.ReadAsync(file, what);
        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 60);
        if (result.Method == ExtractionMethod.None)
        {
            var error = Assert.Single(result.Messages, m => m.Severity == MessageSeverity.Error);
            Assert.EndsWith(".", error.Text);
            Assert.DoesNotContain("Exception", error.Text);
        }
        else if (result.Semantic.Fields.Count > 0)
        {
            Assert.Equal("RE-2026-0777", result.Semantic.Get("BT-1"));
        }

        // and the next file is read as if nothing had been
        Assert.Equal("RE-2026-0777", (await _reader.ReadAsync(TestPdf.Document([TestPdf.Invoice]), "x.pdf")).Semantic.Get("BT-1"));
    }

    /// <summary>54 kilobytes that become sixteen million letters.</summary>
    private static byte[] TooManyLetters()
    {
        using var packed = new MemoryStream();
        using (var zip = new ZLibStream(packed, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            zip.Write("BT /F 1 Tf 40 800 Td "u8);
            var text = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat($"({new string('a', 40)}) Tj ", 1000)));
            for (var i = 0; i < 400; i++)
            {
                zip.Write(text);
            }

            zip.Write(" ET"u8);
        }

        return TestPdf.Build("", ("<</Type/Catalog/Pages 2 0 R>>", null), ("<</Type/Pages/Count 1/Kids[3 0 R]>>", null), ("<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]/Resources<</Font<</F 5 0 R>>>>/Contents 4 0 R>>", null),
            ("/Filter/FlateDecode", packed.ToArray()), ("<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>", null));
    }

    [Fact]
    public async Task A_file_that_needs_more_memory_than_there_is_costs_only_the_process_that_reads_it()
    {
        var result = await _reader.ReadAsync(TooManyLetters(), "bombe.pdf");
        Assert.Equal(ExtractionMethod.None, result.Method);
        var error = Assert.Single(result.Messages);
        Assert.Equal("FILE-UNREADABLE", error.Code);
        Assert.StartsWith("Diese Datei lässt sich nicht lesen", error.Text);
        Assert.Contains("exit code", error.Detail);
    }

    [Fact]
    public async Task What_takes_too_long_waits_with_the_scans_and_then_ends_with_a_reason()
    {
        using var reader = Create(quickSeconds: 0.05, fullSeconds: 0.05);
        var bytes = TooManyLetters();
        Assert.True((await reader.ReadAsync(bytes, "x.pdf", recognize: false)).NeedsRecognition);

        var result = await reader.ReadAsync(bytes, "x.pdf");
        Assert.False(result.NeedsRecognition);
        Assert.StartsWith("Das Lesen der Datei hat zu lange gedauert.", Assert.Single(result.Messages, m => m.Severity == MessageSeverity.Error).Text);
    }

    [Fact]
    public async Task A_picture_is_drawn_the_way_it_was_straightened()
    {
        var scan = DemoData.Scan("Rechnung RE-1\nGesamtbetrag 12,00 EUR");
        using var folder = new TempFolder("im-test-");
        var (pages, count) = (await _reader.DrawAsync(folder, scan, new DrawJob(3, 1, 1000, [new PageCorrection(1, 90, 0)])))!.Value;
        var page = Assert.Single(pages);
        Assert.Equal((1, 1, 1000), (count, page.Number, page.Width));
        Assert.InRange(page.Height, 700, 715); // A4, lying
        Assert.True(File.Exists(Path.Combine(folder.Path, page.File)));

        using var none = new TempFolder("im-test-");
        Assert.Null(await _reader.DrawAsync(none, [0xFF, 0xD8, 0xFF, 0xE0, 0, 16, 1, 2, 3], new DrawJob(3, 1, 1000, [])));
    }

    // ------------------------------------------------------------------------------------------------ with the programs of the image

    /// <summary>A test that needs Tesseract and Poppler, which the image and the build have; elsewhere it is skipped (and says so).</summary>
    private sealed class RecognitionFactAttribute : FactAttribute
    {
        public RecognitionFactAttribute()
        {
            if (!new TesseractOcr(() => "deu+eng").IsAvailable)
            {
                Skip = "Tesseract is not installed.";
            }
        }
    }

    private static byte[] Turned(byte[] picture, int turn, double tilt)
        => PictureFile.Encode(PictureFile.Read(picture, 0, 4000, color: true).Straighten(turn, tilt)).Bytes;

    [RecognitionFact]
    public async Task Scans_that_lie_on_their_side_upside_down_or_askew_are_read()
    {
        var scan = DemoData.Scan(Samples.Text("paper-de.txt"));
        var straight = await _reader.ReadAsync(scan, "gerade.png");
        var number = straight.Semantic.Get("BT-1");
        Assert.NotNull(number);
        Assert.Equal("154.7", straight.Semantic.Get("BT-112"));
        Assert.Empty(straight.Format.Straightened ?? []);

        foreach (var (turn, tilt) in new[] { (90, 0.0), (180, 0.0), (270, 0.0), (0, 2.5), (0, -1.5), (90, 3.0) })
        {
            var result = await _reader.ReadAsync(Turned(scan, turn, tilt), $"{turn}-{tilt}.png");
            Assert.Equal(number, result.Semantic.Get("BT-1"));
            // The column of the amounts is what a wrong division of the page loses.
            Assert.Equal("154.7", result.Semantic.Get("BT-112"));
            Assert.Contains("45,00 €", result.Text, StringComparison.Ordinal);
            var correction = Assert.Single(result.Format.Straightened!);
            Assert.Equal((360 - turn) % 360, correction.Turn);
            Assert.InRange(correction.Tilt, -tilt - 0.4, -tilt + 0.4);
        }
    }

    [RecognitionFact]
    public async Task The_pages_of_a_PDF_are_drawn_read_and_mixed()
    {
        var both = await _reader.ReadAsync(TestPdf.Document([TestPdf.Invoice, TestPdf.Picture]), "gemischt.pdf");
        Assert.Equal("RE-2026-0777", both.Semantic.Get("BT-1"));
        Assert.Contains(both.Format.Evidence, e => e.StartsWith("Seite 2: ein Bild ohne Text", StringComparison.Ordinal));

        using var folder = new TempFolder("im-test-");
        var drawn = (await _reader.DrawAsync(folder, TestPdf.Document([.. Enumerable.Repeat(TestPdf.Invoice, 12)]), new DrawJob(3, 2, 800, [])))!.Value;
        Assert.Equal(12, drawn.PageCount);
        Assert.Equal([1, 2, 3, 11, 12], drawn.Pages.Select(p => p.Number));
        Assert.All(drawn.Pages, p => Assert.Equal(800, p.Height));
    }
}
