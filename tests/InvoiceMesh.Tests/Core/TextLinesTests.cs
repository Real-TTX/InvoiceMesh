using InvoiceMesh.Core.Extraction;

namespace InvoiceMesh.Tests.Core;

/// <summary>Words with their places become lines that keep the columns of the page.</summary>
public class TextLinesTests
{
    private const double Size = 10;

    /// <summary>A word of a proportional font: half its size for each letter.</summary>
    private static PlacedWord Word(string text, double left, double line) => new(text, left, left + text.Length * Size / 2, line, Size);

    [Fact]
    public void What_stands_below_each_other_begins_at_the_same_character()
    {
        var lines = TextLines.Build([Word("Menge", 0, 10), Word("Preis", 100, 10), Word("2", 0, 24), Word("1.400,00", 100, 24)]);

        Assert.Equal(2, lines.Count);
        Assert.Equal(lines[0].Text.IndexOf("Preis", StringComparison.Ordinal), lines[1].Text.IndexOf("1.400,00", StringComparison.Ordinal));
    }

    [Fact]
    public void Words_of_a_sentence_keep_one_space_and_a_column_has_at_least_two()
    {
        var line = Assert.Single(TextLines.Build([Word("Bitte", 0, 10), Word("zahlen", 28, 10), Word("Seite", 70, 10)]));

        Assert.Equal("Bitte zahlen", line.Text[..12]);
        Assert.StartsWith("  ", line.Text[12..], StringComparison.Ordinal);
    }

    [Fact]
    public void A_word_miles_beside_the_page_makes_no_line_without_end()
    {
        var lines = TextLines.Build([Word("Menge", 0, 10), Word("Preis", 1e15, 10), Word("2", -1e15, 24), Word("weiter", double.MaxValue / 4, 24)]);

        Assert.Equal(2, lines.Count);
        Assert.All(lines, l => Assert.InRange(l.Text.Length, 1, 2 * PageText.MaxLineLength));
    }

    [Fact]
    public void The_order_of_the_words_in_the_file_does_not_matter()
    {
        PlacedWord[] words = [Word("Kiel", 30, 10.4), Word("Rechnung", 0, 40), Word("24103", 0, 10)];
        var lines = TextLines.Build(words);

        Assert.Equal(["24103 Kiel", "Rechnung"], lines.Select(l => l.Text));
        Assert.Equal([2, 0], lines[0].Words);
    }

    [Fact]
    public void Empty_space_above_a_line_starts_a_new_block()
    {
        var lines = TextLines.Build([Word("Absender", 0, 10), Word("Straße", 0, 22), Word("Empfänger", 0, 60)]);

        Assert.Equal([false, false, true], lines.Select(l => l.AfterGap));
    }
}
