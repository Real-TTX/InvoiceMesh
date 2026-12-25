using System.Text;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;

namespace InvoiceMesh.Core.Extraction;

/// <summary>What a PDF holds for InvoiceMesh: its attachments (the XML of a hybrid invoice) and its text in lines, in reading order.</summary>
public sealed record PdfContent(int PageCount, IReadOnlyList<(string Name, byte[] Bytes)> Attachments, string Text, int Letters, IReadOnlyList<TextLineBox> Layout)
{
    /// <summary>
    /// Whether the pages carry text. A scan has (almost) none; a page with a stamp or a footer printed onto a scan may have a few letters,
    /// so the line is drawn at an average of 40 letters per page.
    /// </summary>
    public bool HasTextLayer => Letters >= 40 * Math.Max(1, PageCount);

    /// <summary>The file names of hybrid invoices, in the order they are looked for.</summary>
    public static readonly string[] InvoiceAttachmentNames = ["factur-x.xml", "xrechnung.xml", "zugferd-invoice.xml", "ZUGFeRD-invoice.xml"];

    public static PdfContent Read(byte[] bytes, int maxPages = 20)
    {
        using var pdf = PdfDocument.Open(bytes);
        var attachments = new List<(string, byte[])>();
        if (pdf.Advanced.TryGetEmbeddedFiles(out var files))
        {
            attachments.AddRange(files.Select(f => (f.Name, f.Bytes.ToArray())));
        }

        var sb = new StringBuilder();
        var letters = 0;
        var number = 0;
        var layout = new List<TextLineBox>();
        foreach (var page in pdf.GetPages().Take(maxPages))
        {
            var words = page.GetWords().ToList();
            letters += words.Sum(w => w.Text.Count(char.IsLetterOrDigit));
            foreach (var line in Lines(words, page.Height))
            {
                // An empty line where the page has empty space: it ends a block. It counts, since the values name the line they come from.
                if (line.AfterGap)
                {
                    sb.AppendLine();
                    number++;
                }

                sb.AppendLine(line.Text);
                number++;
                var row = line.Words.Select(i => words[i]).ToList();
                var left = row.Min(w => w.BoundingBox.Left);
                var top = row.Max(w => w.BoundingBox.Top);
                layout.Add(TextLineBox.Of(number, page.Number, left, page.Height - top, row.Max(w => w.BoundingBox.Right) - left, top - row.Min(w => w.BoundingBox.Bottom), page.Width, page.Height));
            }

            sb.AppendLine();
            number++;
        }

        return new PdfContent(pdf.NumberOfPages, attachments, sb.ToString(), letters, layout);
    }

    /// <summary>The words of a page as lines, with their columns kept apart. Text that runs up or down the edge of the page comes last, so that it does not tear the lines apart.</summary>
    private static IEnumerable<PlacedLine> Lines(List<Word> words, double height)
    {
        var level = Enumerable.Range(0, words.Count).Where(i => words[i].TextOrientation == TextOrientation.Horizontal).ToList();
        foreach (var line in TextLines.Build([.. level.Select(i => Place(words[i], height))]))
        {
            yield return line with { Words = [.. line.Words.Select(i => level[i])] };
        }

        foreach (var i in Enumerable.Range(0, words.Count).Except(level))
        {
            yield return new PlacedLine(words[i].Text, [i], false);
        }
    }

    /// <summary>The place of a word by the advance of its letters, not by their ink: so a space is as wide as the font makes it, whatever letters stand beside it.</summary>
    private static PlacedWord Place(Word word, double height)
    {
        var (first, last) = (word.Letters[0], word.Letters[^1]);
        var size = first.PointSize > 1 ? first.PointSize : Math.Max(1, word.BoundingBox.Height / 0.7);
        return new PlacedWord(word.Text, first.StartBaseLine.X, Math.Max(last.EndBaseLine.X, last.StartBaseLine.X), height - first.StartBaseLine.Y, size);
    }
}
