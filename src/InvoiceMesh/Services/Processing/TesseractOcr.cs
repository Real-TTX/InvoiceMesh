using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using InvoiceMesh.Core.Extraction;
using InvoiceMesh.Core.Formats;
using InvoiceMesh.Core.Imaging;

namespace InvoiceMesh.Services.Processing;

/// <summary>
/// Text recognition with Tesseract (installed in the image with several languages). Every page is drawn with 300 dpi, turned upright and straightened, and recognised on its own: one
/// page that takes too long costs that page, not the document. The mean confidence of the words comes from Tesseract's TSV output.
/// </summary>
/// <param name="languages">The languages as Tesseract names them, joined by +; asked for anew every time, because an administrator can change them.</param>
public sealed partial class TesseractOcr(Func<string> languages) : IOcrEngine
{
    /// <summary>The longer side of a page for the recognition: A4 with 300 dpi has 3508 pixels.</summary>
    private const int LongSide = 4200;

    private const int Dpi = 300;

    /// <summary>What one page may take, and what the document may: after that the pages that are read have to be enough.</summary>
    private static readonly TimeSpan PageLimit = TimeSpan.FromMinutes(2);

    public static readonly TimeSpan DocumentLimit = TimeSpan.FromMinutes(10);

    private static readonly Lazy<string?> Version = new(() => ExternalProgram.RunAsync("tesseract", ["--version"], null, TimeSpan.FromSeconds(10)).GetAwaiter().GetResult() is { ExitCode: 0 } r
        ? (r.Output + r.Error).Split('\n').FirstOrDefault()?.Trim()
        : null);

    public bool IsAvailable => Version.Value is not null;

    public string? EngineVersion => Version.Value;

    [GeneratedRegex(@"^Rotate:\s*(\d+)", RegexOptions.Multiline)]
    private static partial Regex RotateRegex();

    [GeneratedRegex(@"^Orientation confidence:\s*([\d.]+)", RegexOptions.Multiline)]
    private static partial Regex OrientationConfidenceRegex();

    public async Task<OcrResult> RecognizeAsync(byte[] bytes, FileKind kind, IReadOnlyList<int>? pages, CancellationToken ct)
    {
        var engine = $"{Version.Value ?? "Tesseract"} ({Languages})";
        if (kind != FileKind.Pdf)
        {
            var images = PictureFile.Pages(bytes);
            return await RecognizeAsync(engine, images.Count, pages, page => Task.FromResult((PictureFile.Read(bytes, images[page - 1], LongSide, color: false), 0)), ct);
        }

        using var folder = new TempFolder("im-ocr-");
        var file = Path.Combine(folder.Path, "in.pdf");
        await File.WriteAllBytesAsync(file, bytes, ct);
        var pdf = await Poppler.OpenAsync(file, ct);
        return await RecognizeAsync(engine, pdf.PageCount, pages, page => pdf.DrawAsync(page, LongSide, Dpi, color: false, ct), ct);
    }

    /// <summary>Reads the pages one after the other: the first, the last, then the others from the front, so that a time limit costs the least important ones.</summary>
    private async Task<OcrResult> RecognizeAsync(string engine, int count, IReadOnlyList<int>? pages, Func<int, Task<(Raster Page, int Dpi)>> draw, CancellationToken ct)
    {
        var chosen = (pages ?? PageChoice.Of(count, InvoiceReader.FirstScans, InvoiceReader.LastScans)).Where(p => p >= 1 && p <= count).Distinct().ToList();
        var watch = Stopwatch.StartNew();
        var read = new List<OcrPage>();
        var unread = new List<int>();
        Exception? failure = null;
        foreach (var page in chosen.Take(1).Concat(chosen.Skip(1).TakeLast(1)).Concat(chosen.Skip(1).SkipLast(1)))
        {
            var left = DocumentLimit - watch.Elapsed;
            if (left < TimeSpan.FromSeconds(5))
            {
                unread.Add(page);
                failure ??= new TimeoutException($"The document took longer than {DocumentLimit.TotalMinutes:0} minutes.");
                continue;
            }

            try
            {
                var (raster, dpi) = await draw(page);
                read.Add(await RecognizePageAsync(raster, page, dpi, left < PageLimit ? left : PageLimit, ct));
            }
            catch (Exception ex) when (ex is UnreadableFileException or TimeoutException or InvalidDataException or ProgramException)
            {
                // The other pages may be readable; the number of this one is named in the messages.
                unread.Add(page);
                failure ??= ex;
            }
        }

        return (read.Count, failure) switch
        {
            (0, UnreadableFileException unreadable) => throw unreadable,
            (0, TimeoutException) => throw new UnreadableFileException("Die Texterkennung hat zu lange gedauert. Scanne den Beleg mit 300 dpi in Graustufen und lade ihn noch einmal hoch.", failure.Message),
            (0, not null) => throw new UnreadableFileException("Die Texterkennung konnte diese Datei nicht lesen.", failure.Message),
            _ => new OcrResult(engine, count, [.. read.OrderBy(p => p.Number)], unread),
        };
    }

    // ------------------------------------------------------------------------------------------------------------ one page

    /// <summary>
    /// Recognises a page. It is straightened first. Whether it stands upright shows in the result: words that Tesseract is sure of. When there are none the page may lie on its side or
    /// upside down, so its orientation is asked for and the page is read again, at last in every direction. The clearest reading counts.
    /// </summary>
    private async Task<OcrPage> RecognizePageAsync(Raster page, int number, int dpi, TimeSpan limit, CancellationToken ct)
    {
        var tilt = Tilt.Measure(page);
        if (tilt.IsBlank)
        {
            return new OcrPage(number, [], []);
        }

        var watch = Stopwatch.StartNew();
        TimeSpan Left() => limit - watch.Elapsed is var left && left > TimeSpan.FromSeconds(1) ? left : throw new TimeoutException($"The page took longer than {limit.TotalSeconds:0} seconds.");
        OcrPage? best = null;
        var tried = new HashSet<int>();
        async Task TryAsync(int turn)
        {
            if (!tried.Add(turn))
            {
                return;
            }

            var result = ReadTsv(await RunAsync(page.Straighten(turn, tilt.Degrees), dpi, ["--psm", "4", "tsv"], Languages, Left(), ct), number);
            if (best is null || Clarity(result) > Clarity(best) * 1.1)
            {
                best = result with { Correction = turn == 0 && tilt.Degrees == 0 ? null : new PageCorrection(number, turn, tilt.Degrees) };
            }
        }

        try
        {
            if (!tilt.IsSideways)
            {
                await TryAsync(0);
            }

            if (best is null || !IsClear(best))
            {
                foreach (var turn in await OrientationsAsync(page.Straighten(0, tilt.Degrees), tilt.IsSideways, Left(), ct))
                {
                    await TryAsync(turn);
                    if (IsClear(best!))
                    {
                        break;
                    }
                }
            }
        }
        catch (TimeoutException) when (best is not null)
        {
            // An unclear reading is better than none.
        }

        return best!;
    }

    /// <summary>How much of a page was read: the letters of the words Tesseract was sure of, weighted by how sure it was.</summary>
    private static double Clarity(OcrPage page) => page.Confidences.Sum(c => c < 50 ? 0 : (c - 50) / 50);

    /// <summary>A page that stands upright: most of its words are sure. A page upside down gives many words as well, but doubtful ones.</summary>
    private static bool IsClear(OcrPage page) => page.Confidences.Count >= 3 && page.Confidences.Order().ElementAt(page.Confidences.Count / 2) >= 75;

    /// <summary>The directions in which the page is worth a try, the likeliest first: what Tesseract's detection of the orientation says, then the others.</summary>
    private static async Task<List<int>> OrientationsAsync(Raster page, bool sideways, TimeSpan limit, CancellationToken ct)
    {
        List<int> order = sideways ? [90, 270, 0, 180] : [0, 180, 90, 270];
        string osd;
        try
        {
            osd = await RunAsync(page.Shrink(2600), 0, ["--psm", "0"], "osd", limit, ct);
        }
        catch (ProgramException)
        {
            return order; // "Too few characters": the detection needs some lines of text
        }

        if (int.TryParse(RotateRegex().Match(osd).Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var turn) && turn % 90 == 0)
        {
            var sure = double.TryParse(OrientationConfidenceRegex().Match(osd).Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var confidence) && confidence >= 5;
            order.Remove(turn);
            order.Insert(0, turn);
            if (sure)
            {
                return [turn];
            }
        }

        return order;
    }

    private static async Task<string> RunAsync(Raster page, int dpi, string[] arguments, string languages, TimeSpan limit, CancellationToken ct)
    {
        string[] resolution = dpi > 0 ? ["--dpi", $"{dpi}"] : [];
        // One column with text of any size (--psm 4): the lines are put together from the places of the words (ReadTsv), so the order of the blocks does not matter. The default (3)
        // looks for columns and, on a page that was scanned a little askew, leaves out the one with the amounts without a word. TSV gives the words with their places and confidences.
        var result = await ExternalProgram.RunAsync("tesseract", ["stdin", "stdout", "-l", languages, .. resolution, .. arguments], null, limit, ct, page.WritePnm);
        return result.ExitCode == 0 ? result.Output : throw new ProgramException($"tesseract ended with {result.ExitCode}: {result.Error.Trim()}");
    }

    private sealed class ProgramException(string message) : Exception(message);

    private string Languages => Sanitize(languages());

    // ------------------------------------------------------------------------------------------------------------ words to lines

    private sealed record OcrWord(int Left, int Top, int Width, int Height, string Text);

    /// <summary>
    /// Rebuilds the lines from Tesseract's TSV by the position of the words on the page, not by its blocks: Tesseract reads the column of the amounts as a
    /// block of its own, which would separate "Total" from its amount. Words of a page whose vertical middles are close form a line, left to right; the columns and the
    /// empty space between the blocks are kept as in the text of a PDF (<see cref="TextLines"/>).
    /// </summary>
    /// <param name="number">The number of the page in the document. (Every page is recognised on its own, so the output always describes one.)</param>
    internal static OcrPage ReadTsv(string tsv, int number = 1)
    {
        var (width, height) = (0, 0);
        var words = new List<OcrWord>();
        var confidences = new List<double>();
        foreach (var row in tsv.Split('\n').Skip(1))
        {
            var c = row.TrimEnd('\r').Split('\t');
            if (c.Length < 10 || !int.TryParse(c[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
            {
                continue;
            }

            int I(int i) => int.Parse(c[i], CultureInfo.InvariantCulture);
            if (c[0] == "1")
            {
                (width, height) = (I(8), I(9));
            }
            else if (c[0] == "5" && c.Length >= 12 && !string.IsNullOrWhiteSpace(c[11]))
            {
                words.Add(new OcrWord(I(6), I(7), I(8), I(9), c[11]));
                if (double.TryParse(c[10], NumberStyles.Float, CultureInfo.InvariantCulture, out var confidence) && confidence >= 0)
                {
                    confidences.Add(confidence);
                }
            }
        }

        var typical = words.Count == 0 ? 10 : words.Select(w => w.Height).Order().ElementAt(words.Count / 2);
        var lines = new List<PageLine>();
        var rows = Rows(words, typical);

        // The boxes are those of the ink: a word with a "g" reaches deeper than one without. So all words of a row stand on one line, and the size of the type comes from the usual word.
        var placed = rows.SelectMany(r => r.Select(w => (Word: w, Base: r.Average(x => x.Top + (x.Height / 2.0))))).ToList();
        foreach (var line in TextLines.Build([.. placed.Select(p => new PlacedWord(p.Word.Text, p.Word.Left, p.Word.Left + p.Word.Width, p.Base, typical / 0.7))]))
        {
            var row = line.Words.Select(i => placed[i].Word).ToList();
            var left = row.Min(w => w.Left);
            var top = row.Min(w => w.Top);
            lines.Add(PageLine.Of(line.Text, left, top, row.Max(w => w.Left + w.Width) - left, row.Max(w => w.Top + w.Height) - top, width, height, line.AfterGap));
        }

        return new OcrPage(number, lines, confidences);
    }

    /// <summary>The words of a page in rows from the top down, each from left to right.</summary>
    private static List<List<OcrWord>> Rows(List<OcrWord> words, int typicalHeight)
    {
        var rows = new List<List<OcrWord>>();
        foreach (var w in words.OrderBy(w => w.Top + w.Height / 2.0))
        {
            var middle = w.Top + w.Height / 2.0;
            var row = rows.LastOrDefault();
            if (row is not null && Math.Abs(row.Average(x => x.Top + x.Height / 2.0) - middle) <= typicalHeight * 0.6)
            {
                row.Add(w);
            }
            else
            {
                rows.Add([w]);
            }
        }

        return [.. rows.Select(r => r.OrderBy(w => w.Left).ToList())];
    }

    private static string Sanitize(string languages)
    {
        var parts = languages.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(p => p.All(ch => char.IsAsciiLetterLower(ch) || ch == '_')).ToList();
        return parts.Count == 0 ? "eng" : string.Join('+', parts);
    }
}
