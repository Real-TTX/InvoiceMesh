using System.Text;

namespace InvoiceMesh.Core.Extraction;

/// <summary>A word with its place on a page, from the text layer of a PDF or from text recognition.</summary>
/// <param name="Left">Where it begins, with the empty space of its first letter, in any unit.</param>
/// <param name="Baseline">The line its letters stand on, counted from the top of the page.</param>
/// <param name="Size">The size of its type.</param>
public readonly record struct PlacedWord(string Text, double Left, double Right, double Baseline, double Size);

/// <summary>A line of a page as text.</summary>
/// <param name="Words">The index of each of its words in the list it was built from.</param>
/// <param name="AfterGap">There is empty space above it: a new paragraph or block begins.</param>
public sealed record PlacedLine(string Text, IReadOnlyList<int> Words, bool AfterGap);

/// <summary>
/// Turns the words of a page into lines that keep their columns: what stands below each other on the paper begins at the same character. A person reads the text like the
/// page, and <see cref="TextInvoiceExtractor"/> can tell which column of a table a number belongs to and where a block of an address ends.
/// </summary>
public static class TextLines
{
    // A space of a proportional font is about a quarter of its size, that of a typewriter font 0.6; what is wider separates columns.
    private const double WideGap = 0.9;

    private const double ParagraphGap = 1.8;

    /// <summary>How many rows above a word are looked at for the one it stands in; words that are raised or lowered a little lie between two rows.</summary>
    private const int RowsBack = 12;

    public static List<PlacedLine> Build(IReadOnlyList<PlacedWord> words)
    {
        var rows = new List<List<int>>();
        foreach (var index in Enumerable.Range(0, words.Count).OrderBy(i => words[i].Baseline).ThenBy(i => words[i].Left))
        {
            // The words come from the top down, so the row of a word is one of the last ones, or it is a new one.
            var word = words[index];
            List<int>? row = null;
            for (var i = rows.Count - 1; i >= Math.Max(0, rows.Count - RowsBack) && row is null; i--)
            {
                row = Math.Abs(words[rows[i][0]].Baseline - word.Baseline) <= Math.Max(1, 0.25 * Math.Min(word.Size, words[rows[i][0]].Size)) ? rows[i] : null;
            }

            if (row is null)
            {
                rows.Add([index]);
            }
            else
            {
                row.Add(index);
            }
        }

        var cells = rows.Select(r => Cells(words, [.. r.OrderBy(i => words[i].Left)])).ToList();
        var left = words.Count == 0 ? 0 : words.Min(w => w.Left);
        var unit = Unit(words, cells);
        var lines = new List<PlacedLine>();
        for (var i = 0; i < rows.Count; i++)
        {
            var sb = new StringBuilder();
            foreach (var cell in cells[i])
            {
                if (sb.Length > PageText.MaxLineLength)
                {
                    break; // the line is cut there anyway
                }

                // A word can be placed miles beside the page; the line does not get longer than one can be.
                var column = (int)Math.Min(Math.Round((cell.Left - left) / unit), PageText.MaxLineLength);
                sb.Append(' ', Math.Max(sb.Length == 0 ? 0 : 2, column - sb.Length));
                sb.Append(cell.Text);
            }

            var gap = i > 0 && words[rows[i][0]].Baseline - words[rows[i - 1][0]].Baseline > ParagraphGap * Math.Max(rows[i].Max(w => words[w].Size), rows[i - 1].Max(w => words[w].Size));
            lines.Add(new PlacedLine(sb.ToString(), rows[i], gap));
        }

        return lines;
    }

    private sealed record Cell(string Text, double Left);

    /// <summary>The words of a row between wide gaps.</summary>
    private static List<Cell> Cells(IReadOnlyList<PlacedWord> words, List<int> row)
    {
        var cells = new List<Cell>();
        var sb = new StringBuilder();
        var start = 0.0;
        for (var i = 0; i < row.Count; i++)
        {
            var word = words[row[i]];
            var gap = i == 0 ? 0 : word.Left - words[row[i - 1]].Right;
            if (i == 0 || gap > WideGap * Math.Min(word.Size, words[row[i - 1]].Size))
            {
                if (sb.Length > 0)
                {
                    cells.Add(new Cell(sb.ToString(), start));
                    sb.Clear();
                }

                start = word.Left;
            }
            else
            {
                sb.Append(' ');
            }

            sb.Append(word.Text);
        }

        if (sb.Length > 0)
        {
            cells.Add(new Cell(sb.ToString(), start));
        }

        return cells;
    }

    /// <summary>
    /// The width that stands for one character: as wide as it can be without a long text pushing the next column out of its place, so that the lines do not become longer
    /// than they have to be.
    /// </summary>
    private static double Unit(IReadOnlyList<PlacedWord> words, List<List<Cell>> rows)
    {
        if (words.Count == 0)
        {
            return 1;
        }

        var size = words.Select(w => w.Size).Order().ElementAt(words.Count / 2);
        var unit = 0.6 * size;
        foreach (var row in rows)
        {
            for (var i = 1; i < row.Count; i++)
            {
                unit = Math.Min(unit, (row[i].Left - row[i - 1].Left) / (row[i - 1].Text.Length + 2));
            }
        }

        return Math.Max(unit, 0.36 * size);
    }
}
