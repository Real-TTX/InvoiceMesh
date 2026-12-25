using System.Text;

namespace InvoiceMesh.Core.Extraction;

/// <summary>A line of a page and its box, as shares of the page (0 to 1, from the top left).</summary>
/// <param name="AfterGap">There is empty space above it: a new paragraph or block begins, and an empty line stands before it in the text.</param>
public sealed record PageLine(string Text, double X, double Y, double Width, double Height, bool AfterGap = false)
{
    /// <summary>A line in the coordinates of a page of the given size. Its text is made safe to store: no control characters, no halves of a character, no endless lines.</summary>
    public static PageLine Of(string text, double left, double top, double width, double height, double pageWidth, double pageHeight, bool afterGap = false)
    {
        var box = TextLineBox.Of(0, 0, left, top, width, height, pageWidth, pageHeight);
        return new PageLine(PageText.Clean(text), box.X, box.Y, box.Width, box.Height, afterGap);
    }
}

/// <summary>The lines of one page, whether they came from the text of a PDF or from the text recognition.</summary>
public sealed record PageText(int Number, IReadOnlyList<PageLine> Lines)
{
    /// <summary>A line of an invoice is never this long; a damaged or hostile file can have one that is.</summary>
    public const int MaxLineLength = 1000;

    /// <summary>The pages in one text, each followed by an empty line, and where every line of it stands.</summary>
    public static (string Text, List<TextLineBox> Layout) Join(IEnumerable<PageText> pages)
    {
        var text = new StringBuilder();
        var layout = new List<TextLineBox>();
        var number = 0;
        foreach (var page in pages.OrderBy(p => p.Number))
        {
            foreach (var line in page.Lines)
            {
                if (line.AfterGap)
                {
                    text.Append('\n');
                    number++;
                }

                text.Append(line.Text).Append('\n');
                layout.Add(new TextLineBox(++number, page.Number, line.X, line.Y, line.Width, line.Height));
            }

            text.Append('\n');
            number++;
        }

        return (text.ToString(), layout);
    }

    /// <summary>
    /// The text without what a database refuses: control characters (a PDF font can map a letter to the character 0) and single halves of a character. Longer lines are cut.
    /// </summary>
    public static string Clean(string text)
    {
        if (text.Length > MaxLineLength)
        {
            text = text[..MaxLineLength];
        }

        if (!text.Any(c => char.IsControl(c) || char.IsSurrogate(c)))
        {
            return text;
        }

        var sb = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                sb.Append(text[i]).Append(text[++i]);
            }
            else if (text[i] == '\t')
            {
                sb.Append(' ');
            }
            else if (!char.IsControl(text[i]) && !char.IsSurrogate(text[i]))
            {
                sb.Append(text[i]);
            }
        }

        return sb.ToString();
    }
}

/// <summary>
/// Which pages of a long document are read: the first ones and the last ones, because the head of an invoice stands at the front and its totals at the end. The rest is named in a warning.
/// </summary>
public static class PageChoice
{
    /// <summary>The pages of a document of <paramref name="count"/> pages: all of them, or the first and the last ones.</summary>
    public static List<int> Of(int count, int first, int last) => Of([.. Enumerable.Range(1, Math.Max(0, count))], first, last);

    public static List<int> Of(IReadOnlyList<int> pages, int first, int last) => pages.Count <= first + last ? [.. pages] : [.. pages.Take(first), .. pages.TakeLast(last)];

    /// <summary>The numbers in words: "1", "1 und 2", "1 bis 15 und 56 bis 60".</summary>
    public static string Describe(IEnumerable<int> pages)
    {
        var ranges = new List<(int From, int To)>();
        foreach (var page in pages.Distinct().Order())
        {
            if (ranges.Count > 0 && ranges[^1].To == page - 1)
            {
                ranges[^1] = (ranges[^1].From, page);
            }
            else
            {
                ranges.Add((page, page));
            }
        }

        var words = ranges.SelectMany(r => (r.To - r.From) switch { 0 => (string[])[$"{r.From}"], 1 => [$"{r.From}", $"{r.To}"], _ => [$"{r.From} bis {r.To}"] }).ToList();
        return words.Count <= 1 ? string.Concat(words) : string.Join(", ", words.Take(words.Count - 1)) + " und " + words[^1];
    }

    /// <summary>"Seite 3" or "Seiten 3 bis 5", for the start of a sentence.</summary>
    public static string Name(IReadOnlyCollection<int> pages) => (pages.Count == 1 ? "Seite " : "Seiten ") + Describe(pages);
}
