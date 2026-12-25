using InvoiceMesh.Core.Extraction;

namespace InvoiceMesh.Tests.Core;

/// <summary>Which pages are read, how they are named, and how the lines of the pages become one text.</summary>
public class PageTests
{
    [Fact]
    public void Of_a_long_document_the_first_and_the_last_pages_are_read()
    {
        Assert.Equal([1, 2, 3], PageChoice.Of(3, 2, 1));
        Assert.Equal([1, 2, 9, 10], PageChoice.Of(10, 2, 2));
        Assert.Empty(PageChoice.Of(0, 2, 2));
        Assert.Equal([3, 5, 11], PageChoice.Of([3, 5, 7, 9, 11], 2, 1));
    }

    [Theory]
    [InlineData(new[] { 3 }, "Seite 3")]
    [InlineData(new[] { 2, 1 }, "Seiten 1 und 2")]
    [InlineData(new[] { 1, 2, 3, 4 }, "Seiten 1 bis 4")]
    [InlineData(new[] { 1, 2, 3, 7, 9, 10, 11 }, "Seiten 1 bis 3, 7 und 9 bis 11")]
    public void Pages_are_named_the_way_a_person_would(int[] pages, string expected) => Assert.Equal(expected, PageChoice.Name(pages));

    [Fact]
    public void Text_is_stored_without_what_a_database_refuses()
    {
        Assert.Equal("Rechnung 12 €", PageText.Clean("Rech\0nung\t12 €"));
        Assert.Equal("a😀b", PageText.Clean("a😀b\uD83D"));
        Assert.Equal("ab", PageText.Clean("a\uDE00b\u0007"));
        Assert.Equal(PageText.MaxLineLength, PageText.Clean(new string('x', 50_000)).Length);
    }

    [Fact]
    public void Every_line_of_the_joined_text_knows_its_page_and_its_number()
    {
        // Line 1 of page 2 is at the same height as line 1 of page 1 and must not end up beside it.
        var (text, layout) = PageText.Join(
        [
            new PageText(2, [PageLine.Of("Gesamtbetrag", 100, 200, 300, 40, 1000, 2000)]),
            new PageText(1, [PageLine.Of("Rechnung", 100, 200, 300, 40, 1000, 2000), PageLine.Of("Nr. 1", 100, 260, 300, 40, 1000, 2000)]),
        ]);

        var lines = text.Split('\n');
        Assert.Equal(["Rechnung", "Nr. 1", "Gesamtbetrag"], layout.Select(l => lines[l.Line - 1]));
        Assert.Equal([1, 1, 2], layout.Select(l => l.Page));
        Assert.Equal((0.1, 0.1, 0.3, 0.02), (layout[2].X, layout[2].Y, layout[2].Width, layout[2].Height));
    }
}
