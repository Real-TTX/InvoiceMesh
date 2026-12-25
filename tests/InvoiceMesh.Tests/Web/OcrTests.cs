using InvoiceMesh.Core.Extraction;
using InvoiceMesh.Services.Processing;

namespace InvoiceMesh.Tests.Web;

public class OcrTests
{
    private const string Head = "level\tpage_num\tblock_num\tpar_num\tline_num\tword_num\tleft\ttop\twidth\theight\tconf\ttext";

    private static string Word(int block, int left, int top, string text, double conf = 95)
        => $"5\t1\t{block}\t1\t1\t1\t{left}\t{top}\t40\t20\t{conf.ToString(System.Globalization.CultureInfo.InvariantCulture)}\t{text}";

    [Fact]
    public void A_label_and_its_amount_in_another_block_end_up_on_one_line()
    {
        // Tesseract reads the column of the amounts as a block of its own (block 2): the line is rebuilt by the position on the page.
        var tsv = string.Join('\n', Head,
            Word(1, 10, 100, "Subtotal"),
            Word(1, 10, 140, "Total"),
            Word(1, 60, 141, "Due"),
            Word(2, 600, 102, "2,000.00"),
            Word(2, 600, 139, "2,000.00", 60),
            "4\t1\t2\t1\t1\t0\t0\t0\t0\t0\t-1\t");

        var read = TesseractOcr.ReadTsv(tsv);

        Assert.Equal(["Subtotal   2,000.00", "Total Due   2,000.00"], read.Lines.Select(l => System.Text.RegularExpressions.Regex.Replace(l.Text, " {2,}", "   ")));

        // what stands below each other on the paper begins at the same character: the reader of the text finds the columns by that
        Assert.Single(read.Lines.Select(l => l.Text.IndexOf("2,000.00", StringComparison.Ordinal)).Distinct());
        Assert.Equal(5, read.Confidences.Count);
    }

    [Fact]
    public void Empty_space_between_two_blocks_ends_a_block_and_letters_that_reach_deeper_tear_no_line_apart()
    {
        // "g" and "p" make the box of a word deeper; the third row stands far below the second
        var tsv = string.Join('\n', Head,
            "1\t1\t0\t0\t0\t0\t0\t0\t1000\t2000\t-1\t",
            "5\t1\t1\t1\t1\t1\t100\t100\t120\t28\t95\tKopierpapier",
            "5\t1\t1\t1\t1\t2\t230\t100\t40\t20\t95\tA4",
            "5\t1\t1\t1\t2\t1\t100\t136\t120\t20\t95\tOrdner",
            "5\t1\t1\t1\t3\t1\t100\t260\t120\t20\t95\tNettobetrag");

        var page = TesseractOcr.ReadTsv(tsv);

        Assert.Equal(["Kopierpapier A4", "Ordner", "Nettobetrag"], page.Lines.Select(l => l.Text));
        Assert.Equal([false, false, true], page.Lines.Select(l => l.AfterGap));
        var (text, layout) = PageText.Join([new PageText(1, page.Lines)]);
        Assert.Equal("Kopierpapier A4\nOrdner\n\nNettobetrag\n\n", text);
        Assert.Equal([1, 2, 4], layout.Select(l => l.Line));
    }

    [Fact]
    public void Every_line_knows_its_place_as_a_share_of_the_page()
    {
        var tsv = string.Join('\n', Head,
            "1\t1\t0\t0\t0\t0\t0\t0\t1000\t2000\t-1\t",
            "5\t1\t1\t1\t1\t1\t100\t200\t300\t40\t95\tRechnung");

        var read = TesseractOcr.ReadTsv(tsv, number: 3);

        var line = Assert.Single(read.Lines);
        Assert.Equal(3, read.Number);
        Assert.Equal((0.1, 0.1, 0.3, 0.02), (line.X, line.Y, line.Width, line.Height));
    }
}
