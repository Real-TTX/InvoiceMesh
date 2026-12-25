using InvoiceMesh.Services.Processing;

namespace InvoiceMesh.Tests.Web;

public class OcrTests
{
    private static string Word(int block, int left, int top, string text, double conf = 95)
        => $"5\t1\t{block}\t1\t1\t1\t{left}\t{top}\t40\t20\t{conf.ToString(System.Globalization.CultureInfo.InvariantCulture)}\t{text}";

    [Fact]
    public void A_label_and_its_amount_in_another_block_end_up_on_one_line()
    {
        // Tesseract reads the column of the amounts as a block of its own (block 2): the line is rebuilt by the position on the page.
        var tsv = string.Join('\n',
            "level\tpage_num\tblock_num\tpar_num\tline_num\tword_num\tleft\ttop\twidth\theight\tconf\ttext",
            Word(1, 10, 100, "Subtotal"),
            Word(1, 10, 140, "Total"),
            Word(1, 60, 141, "Due"),
            Word(2, 600, 102, "2,000.00"),
            Word(2, 600, 139, "2,000.00", 60),
            "4\t1\t2\t1\t1\t0\t0\t0\t0\t0\t-1\t");

        var read = TesseractOcr.ReadTsv(tsv);
        var lines = read.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        Assert.Equal(["Subtotal   2,000.00", "Total Due   2,000.00"], lines);
        Assert.Equal(5, read.Confidences.Count);
    }

    [Fact]
    public void Pages_of_one_file_are_read_one_after_the_other_and_every_line_knows_its_place()
    {
        // A TIFF with two pages: line 1 of page 2 is at the same height as line 1 of page 1 and must not end up beside it.
        var tsv = string.Join('\n',
            "level\tpage_num\tblock_num\tpar_num\tline_num\tword_num\tleft\ttop\twidth\theight\tconf\ttext",
            "1\t1\t0\t0\t0\t0\t0\t0\t1000\t2000\t-1\t",
            "5\t1\t1\t1\t1\t1\t100\t200\t300\t40\t95\tRechnung",
            "1\t2\t0\t0\t0\t0\t0\t0\t1000\t2000\t-1\t",
            "5\t2\t1\t1\t1\t1\t100\t200\t300\t40\t95\tGesamtbetrag");

        var read = TesseractOcr.ReadTsv(tsv);

        Assert.Equal(["Rechnung", "Gesamtbetrag"], read.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        Assert.Equal([1, 2], read.Layout.Select(l => l.Page));
        Assert.All(read.Layout, l => Assert.Equal((0.1, 0.1, 0.3, 0.02), (l.X, l.Y, l.Width, l.Height)));
    }
}
