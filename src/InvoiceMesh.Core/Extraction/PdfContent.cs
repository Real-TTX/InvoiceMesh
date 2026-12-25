using System.Text;
using System.Text.Json.Serialization;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Exceptions;

namespace InvoiceMesh.Core.Extraction;

/// <summary>A page of a PDF: its lines, and whether it is a picture that has to go through the text recognition.</summary>
public sealed record PdfPageContent(int Number, int Letters, bool IsScan, IReadOnlyList<PageLine> Lines);

/// <summary>
/// What a PDF holds for InvoiceMesh: its attachments (the XML of a hybrid invoice) and its text in lines, in reading order, page by page. Of a very long document only the first and the last
/// pages are read: <see cref="Pages"/> says which.
/// </summary>
public sealed record PdfContent(int PageCount, IReadOnlyList<PdfAttachment> Attachments, IReadOnlyList<PdfPageContent> Pages)
{
    /// <summary>How many pages of a long document are read, from the front and from the end.</summary>
    public const int FirstPages = 200;

    public const int LastPages = 50;

    /// <summary>A page with fewer letters than this carries no text worth reading: a stamp or a footer printed onto a scan has a few.</summary>
    private const int FewLetters = 40;

    /// <summary>The text of the pages, each followed by an empty line.</summary>
    [JsonIgnore]
    public string Text => Joined.Text;

    /// <summary>Where the lines of <see cref="Text"/> stand.</summary>
    [JsonIgnore]
    public IReadOnlyList<TextLineBox> Layout => Joined.Layout;

    [JsonIgnore]
    public int Letters => Pages.Sum(p => p.Letters);

    /// <summary>Whether the document is one with text: its pages carry text, at least as many as are pictures.</summary>
    [JsonIgnore]
    public bool HasTextLayer => Pages.Count(p => !p.IsScan && p.Letters >= FewLetters) is > 0 and var text && text >= Pages.Count(p => p.IsScan);

    private (string Text, List<TextLineBox> Layout) Joined => _joined ??= PageText.Join(Pages.Select(p => new PageText(p.Number, p.Lines)));

    private (string Text, List<TextLineBox> Layout)? _joined;

    /// <summary>The file names of hybrid invoices, in the order they are looked for.</summary>
    public static readonly string[] InvoiceAttachmentNames = ["factur-x.xml", "xrechnung.xml", "zugferd-invoice.xml", "ZUGFeRD-invoice.xml"];

    /// <summary>
    /// Takes a PDF apart. A page that cannot be read counts as a picture: Poppler, which draws the pages for the text recognition, gets along with more.
    /// </summary>
    /// <exception cref="UnreadableFileException">The file is protected by a password or damaged.</exception>
    public static PdfContent Read(byte[] bytes)
    {
        PdfDocument pdf;
        try
        {
            pdf = PdfDocument.Open(bytes);
        }
        catch (PdfDocumentEncryptedException ex)
        {
            throw new UnreadableFileException("Das PDF ist mit einem Passwort geschützt. Lade es ohne Passwort noch einmal hoch.", ex.Message);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw Damaged(ex);
        }

        using (pdf)
        {
            List<PdfAttachment> attachments;
            try
            {
                attachments = PdfAttachments.Read(pdf);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                attachments = []; // damaged attachments do not keep the pages from being read
            }

            int count;
            try
            {
                count = pdf.NumberOfPages;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                throw Damaged(ex);
            }

            if (count == 0)
            {
                throw new UnreadableFileException("Das PDF hat keine Seiten.");
            }

            var pages = PageChoice.Of(count, FirstPages, LastPages).Select(n => ReadPage(pdf, n)).ToList();
            if (pages.All(p => !p.IsScan && p.Letters < FewLetters))
            {
                // Neither text nor a picture worth the name: whatever is drawn there, the text recognition looks at it.
                pages = [.. pages.Select(p => p with { IsScan = true })];
            }

            return new PdfContent(count, attachments, pages);
        }
    }

    private static UnreadableFileException Damaged(Exception ex) => new("Das PDF ist beschädigt oder unvollständig. Lade es noch einmal hoch.", ex.Message, isDamaged: true);

    private static PdfPageContent ReadPage(PdfDocument pdf, int number)
    {
        try
        {
            var page = pdf.GetPage(number);
            var words = page.GetWords().ToList();
            var letters = words.Sum(w => w.Text.Count(char.IsLetterOrDigit));
            var lines = new List<PageLine>();
            foreach (var line in Lines(words, page.Height))
            {
                var row = line.Words.Select(i => words[i]).ToList();
                var left = row.Min(w => w.BoundingBox.Left);
                var top = row.Max(w => w.BoundingBox.Top);
                lines.Add(PageLine.Of(line.Text, left, page.Height - top, row.Max(w => w.BoundingBox.Right) - left, top - row.Min(w => w.BoundingBox.Bottom), page.Width, page.Height, line.AfterGap));
            }

            return new PdfPageContent(number, letters, IsPicture(page, letters), lines);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return new PdfPageContent(number, 0, IsScan: true, []);
        }
    }

    /// <summary>
    /// Whether a page has to go through the text recognition: a picture covers much of it and there is little text, or there are no letters at all but something is drawn (some programs
    /// draw the letters as curves). A scan with a stamp of the archive on it is still a scan. An empty page is neither.
    /// </summary>
    private static bool IsPicture(Page page, int letters)
    {
        if (letters >= 250)
        {
            return false;
        }

        var area = page.Width * page.Height;
        var pictures = area <= 0 ? 0 : page.GetImages().Sum(i => Math.Abs(i.BoundingBox.Width * i.BoundingBox.Height)) / area;
        return pictures >= 0.6 || (letters < FewLetters && (pictures >= 0.2 || page.Paths.Count >= 100));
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
