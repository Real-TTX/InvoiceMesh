using System.Globalization;
using System.Text.RegularExpressions;
using InvoiceMesh.Core.Extraction;
using InvoiceMesh.Core.Imaging;

namespace InvoiceMesh.Services.Processing;

/// <summary>
/// Draws the pages of a PDF with the programs of Poppler (<c>pdfinfo</c>, <c>pdftoppm</c>), one at a time and straight into memory. The size of the picture is given, not the resolution:
/// a page that claims to be ten metres wide costs no more than any other.
/// </summary>
internal sealed partial class Poppler(string file)
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    /// <summary>The sizes of the pages in points (1/72 inch), as they are shown.</summary>
    private readonly Dictionary<int, (double Width, double Height)> _sizes = [];

    public int PageCount { get; private set; }

    [GeneratedRegex(@"^Pages:\s+(\d+)", RegexOptions.Multiline)]
    private static partial Regex PagesRegex();

    [GeneratedRegex(@"^Page\s+(\d+)?\s*size:\s+([\d.]+) x ([\d.]+)", RegexOptions.Multiline)]
    private static partial Regex SizeRegex();

    /// <summary>Opens the PDF. Throws when Poppler cannot read it either.</summary>
    public static async Task<Poppler> OpenAsync(string file, CancellationToken ct)
    {
        var poppler = new Poppler(file);
        var info = await RunInfoAsync(["-f", "1", "-l", "5000", file], ct);
        poppler.PageCount = int.TryParse(PagesRegex().Match(info).Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var count) ? count : 0;
        foreach (Match m in SizeRegex().Matches(info))
        {
            var number = m.Groups[1].Success ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : 1;
            poppler._sizes[number] = (double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture));
        }

        return poppler.PageCount > 0 ? poppler : throw new UnreadableFileException("Das PDF hat keine lesbaren Seiten.");
    }

    private static async Task<string> RunInfoAsync(string[] arguments, CancellationToken ct)
    {
        var info = await ExternalProgram.RunAsync("pdfinfo", arguments, null, Limit, ct);
        return !info.Installed ? throw NotInstalled()
            : info.Error.Contains("password", StringComparison.OrdinalIgnoreCase) ? throw new UnreadableFileException("Das PDF ist mit einem Passwort geschützt. Lade es ohne Passwort noch einmal hoch.", info.Error.Trim())
            : info.ExitCode != 0 ? throw new UnreadableFileException("Das PDF ist beschädigt oder unvollständig. Lade es noch einmal hoch.", info.Error.Trim(), isDamaged: true)
            : info.Output;
    }

    private static UnreadableFileException NotInstalled() => new("Das Programm, das die Seiten eines PDFs zeichnet, ist auf diesem System nicht installiert.", "poppler-utils is not installed.");

    /// <summary>
    /// Draws one page. With <paramref name="dpi"/> the page gets that resolution as long as its longer side stays within <paramref name="longSide"/>; without, it is drawn at that size.
    /// </summary>
    /// <returns>The page, and its resolution.</returns>
    public async Task<(Raster Page, int Dpi)> DrawAsync(int page, int longSide, int? dpi, bool color, CancellationToken ct)
    {
        var points = _sizes.TryGetValue(page, out var size) ? Math.Max(size.Width, size.Height) : 842;
        var wanted = dpi is { } d ? Math.Min(longSide, points / 72 * d) : longSide;
        var pixels = (int)Math.Clamp(Math.Round(wanted), 50, longSide);
        List<string> arguments = ["-f", $"{page}", "-l", $"{page}", "-cropbox", "-scale-to", $"{pixels}"];
        if (!color)
        {
            arguments.Add("-gray");
        }

        Raster? raster = null;
        var made = await ExternalProgram.RunAsync("pdftoppm", [.. arguments, file], null, Limit, async (stream, token) =>
        {
            // Read whole before it is parsed: the stream of a pipe comes in small pieces, and only an asynchronous read ends with the time limit.
            using var buffer = new MemoryStream(pixels * pixels);
            await stream.CopyToAsync(buffer, token);
            if (buffer.Length > 0)
            {
                buffer.Position = 0;
                raster = Raster.ReadPnm(buffer);
            }
        }, null, ct);
        return !made.Installed ? throw NotInstalled()
            : raster is null ? throw new UnreadableFileException($"Die Seite {page} des PDFs lässt sich nicht zeichnen.", made.Error.Trim(), isDamaged: true)
            : (raster, Math.Max(70, (int)Math.Round(pixels / points * 72)));
    }
}
