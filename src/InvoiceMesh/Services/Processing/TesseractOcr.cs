using System.Globalization;
using System.Text;
using InvoiceMesh.Configuration;
using InvoiceMesh.Core.Extraction;
using InvoiceMesh.Core.Formats;

namespace InvoiceMesh.Services.Processing;

/// <summary>
/// Text recognition with Tesseract (installed in the image with the languages of <see cref="ProcessingConfig.OcrLanguages"/>). A scanned PDF is first turned
/// into images of 300 dpi with <c>pdftoppm</c> (Poppler). The mean confidence of the words comes from Tesseract's TSV output. Both programs run without a
/// shell, with a time limit, in a folder of their own that is removed afterwards.
/// </summary>
public sealed class TesseractOcr(ConfigStore config, ILogger<TesseractOcr> logger) : IOcrEngine
{
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(3);

    private static readonly Lazy<string?> Version = new(() => ExternalProgram.RunAsync("tesseract", ["--version"], null, TimeSpan.FromSeconds(10)).GetAwaiter().GetResult() is { ExitCode: 0 } r
        ? (r.Output + r.Error).Split('\n').FirstOrDefault()?.Trim()
        : null);

    public bool IsAvailable => Version.Value is not null;

    public string? EngineVersion => Version.Value;

    public async Task<OcrResult> RecognizeAsync(byte[] bytes, FileKind kind, CancellationToken ct)
    {
        var folder = Path.Combine(Path.GetTempPath(), "im-ocr-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var images = new List<string>();
            if (kind == FileKind.Pdf)
            {
                var pdf = Path.Combine(folder, "in.pdf");
                await File.WriteAllBytesAsync(pdf, bytes, ct);
                var render = await ExternalProgram.RunAsync("pdftoppm", ["-r", "300", "-gray", "-png", "-l", "10", pdf, Path.Combine(folder, "page")], folder, Limit, ct);
                if (render.ExitCode != 0)
                {
                    throw new InvalidOperationException("Das PDF konnte nicht in Bilder umgewandelt werden: " + render.Error.Trim());
                }

                images.AddRange(Directory.GetFiles(folder, "page*.png").Order(StringComparer.Ordinal));
            }
            else
            {
                var image = Path.Combine(folder, "in.img");
                await File.WriteAllBytesAsync(image, bytes, ct);
                images.Add(image);
            }

            var languages = Sanitize(config.Current.Processing.OcrLanguages);
            var text = new StringBuilder();
            var confidences = new List<double>();
            var layout = new List<TextLineBox>();
            var number = 0;
            var page = 1;
            foreach (var image in images)
            {
                // --psm 6 would force one block; the default (3) finds the columns of an invoice better. TSV gives words with confidences.
                var tsv = await ExternalProgram.RunAsync("tesseract", [image, "stdout", "-l", languages, "--psm", "3", "tsv"], folder, Limit, ct);
                if (tsv.ExitCode != 0)
                {
                    throw new InvalidOperationException("Tesseract ist fehlgeschlagen: " + tsv.Error.Trim());
                }

                var read = ReadTsv(tsv.Output, page, number);
                text.Append(read.Text);
                number += read.Lines;
                page += Math.Max(1, read.Pages);
                confidences.AddRange(read.Confidences);
                layout.AddRange(read.Layout);
            }

            var mean = confidences.Count == 0 ? (double?)null : Math.Round(confidences.Average(), 1);
            return new OcrResult(text.ToString(), mean, $"{Version.Value ?? "Tesseract"} ({languages})", layout);
        }
        finally
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (IOException ex)
            {
                logger.LogWarning(ex, "The OCR folder {Folder} could not be removed.", folder);
            }
        }
    }

    private sealed record OcrWord(int Left, int Top, int Width, int Height, string Text);

    /// <summary>What Tesseract's TSV says: the text in lines, the confidences of the words, where each line stands, and the number of pages (a TIFF can have several).</summary>
    internal sealed record TsvText(string Text, List<double> Confidences, List<TextLineBox> Layout, int Pages, int Lines);

    /// <summary>
    /// Rebuilds the lines from Tesseract's TSV by the position of the words on the page, not by its blocks: Tesseract reads the column of the amounts as a
    /// block of its own, which would separate "Total" from its amount. Words of a page whose vertical middles are close form a line, left to right; a wide gap
    /// becomes three spaces, as in the text of a PDF. An empty line stands after every page.
    /// </summary>
    /// <param name="firstPage">The number of the first page in this output (a PDF is recognised page by page).</param>
    /// <param name="linesBefore">How many lines the text has already: the layout counts on from there.</param>
    internal static TsvText ReadTsv(string tsv, int firstPage = 1, int linesBefore = 0)
    {
        var pages = new SortedDictionary<int, (double Width, double Height, List<OcrWord> Words)>();
        var confidences = new List<double>();
        foreach (var row in tsv.Split('\n').Skip(1))
        {
            var c = row.TrimEnd('\r').Split('\t');
            if (c.Length < 10 || !int.TryParse(c[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
            {
                continue;
            }

            int I(int i) => int.Parse(c[i], CultureInfo.InvariantCulture);
            var page = pages.GetValueOrDefault(number, (0, 0, []));
            if (c[0] == "1")
            {
                pages[number] = (I(8), I(9), page.Words);
            }
            else if (c[0] == "5" && c.Length >= 12 && !string.IsNullOrWhiteSpace(c[11]))
            {
                page.Words.Add(new OcrWord(I(6), I(7), I(8), I(9), c[11]));
                pages[number] = page;
                if (double.TryParse(c[10], NumberStyles.Float, CultureInfo.InvariantCulture, out var confidence) && confidence >= 0)
                {
                    confidences.Add(confidence);
                }
            }
        }

        var sb = new StringBuilder();
        var layout = new List<TextLineBox>();
        var lines = linesBefore;
        var index = firstPage;
        foreach (var (width, height, words) in pages.Values)
        {
            var typical = words.Count == 0 ? 10 : words.Select(w => w.Height).Order().ElementAt(words.Count / 2);
            foreach (var row in Rows(words, typical))
            {
                sb.AppendLine(Join(row, typical));
                var left = row.Min(w => w.Left);
                var top = row.Min(w => w.Top);
                layout.Add(TextLineBox.Of(++lines, index, left, top, row.Max(w => w.Left + w.Width) - left, row.Max(w => w.Top + w.Height) - top, width, height));
            }

            sb.AppendLine();
            lines++;
            index++;
        }

        return new TsvText(sb.ToString(), confidences, layout, pages.Count, lines - linesBefore);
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

    private static string Join(List<OcrWord> row, int typicalHeight)
    {
        var sb = new StringBuilder();
        OcrWord? previous = null;
        foreach (var w in row)
        {
            if (previous is not null)
            {
                sb.Append(w.Left - (previous.Left + previous.Width) > typicalHeight * 1.5 ? "   " : " ");
            }

            sb.Append(w.Text);
            previous = w;
        }

        return sb.ToString();
    }

    private static string Sanitize(string languages)
    {
        var parts = languages.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(p => p.All(ch => char.IsAsciiLetterLower(ch) || ch == '_')).ToList();
        return parts.Count == 0 ? "eng" : string.Join('+', parts);
    }
}
