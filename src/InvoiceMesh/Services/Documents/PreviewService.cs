using System.Buffers.Binary;
using System.Text.RegularExpressions;
using InvoiceMesh.Configuration;
using InvoiceMesh.Core;
using InvoiceMesh.Core.Extraction;
using InvoiceMesh.Core.Formats;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services.Processing;
using InvoiceMesh.Storage;

namespace InvoiceMesh.Services.Documents;

/// <summary>A page of a document as an image: its number (from 1) and its size in pixels.</summary>
public sealed record PreviewPage(int Number, int Width, int Height);

/// <summary>The pages a person sees beside the values, and where the lines of the text stand on them.</summary>
/// <param name="IsRendered">The document is XML: the pages show the readable view that InvoiceMesh made of it, not the original itself.</param>
public sealed record Preview(string Version, IReadOnlyList<PreviewPage> Pages, IReadOnlyList<PreviewLine> Lines, bool IsRendered)
{
    public static readonly Preview None = new("", [], [], false);
}

/// <summary>A line of the text with its place.</summary>
public sealed record PreviewLine(TextLineBox Box, string Text);

/// <summary>
/// Shows every document as images of its pages: a PDF and a scan as they are, an XML invoice as the readable view. Browsers on phones cannot show a PDF inside a page, and only on an
/// image can the place of a value be marked. The images are a cache in the data volume (<c>{data}/cache/preview</c>): they can be deleted at any time and are made again.
/// </summary>
public sealed partial class PreviewService(ConfigStore config, FileStoreService files, InvoicePdf pdf, ILogger<PreviewService> logger)
{
    public const int MaxPages = 20;

    private const int Dpi = 130;

    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    private static readonly SemaphoreSlim OneAtATime = new(2);

    [GeneratedRegex(@"^page-0*(\d+)\.(png|jpg)$")]
    private static partial Regex PageFile();

    private sealed record Manifest(List<PreviewPage> Pages, List<PreviewLine> Lines);

    private string FolderOf(long id) => Path.Combine(config.DataDir, "cache", "preview", id.ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>The pages of a document; made now when they are not there yet. Without the program that draws them (Poppler) there are none, and the page falls back to the browser.</summary>
    public async Task<Preview> GetAsync(InvoiceContext ctx, CancellationToken ct = default)
    {
        var doc = ctx.Doc;
        var isXml = doc.FileKind == nameof(FileKind.Xml);
        if (doc.OriginalFile is null || (isXml ? ctx.Extraction is null || ctx.Corrected.Fields.Count == 0 : doc.FileKind is not (nameof(FileKind.Pdf) or nameof(FileKind.Image))))
        {
            return Preview.None;
        }

        // The readable view of an XML invoice changes with every correction; an original never changes.
        var version = isXml ? $"x{ctx.Extraction!.Id}-{(ctx.Corrections.Count == 0 ? 0 : ctx.Corrections[^1].Id)}" : $"o{doc.OriginalFile.Sha256[..12]}";
        var folder = Path.Combine(FolderOf(doc.Id), version);
        if (await ReadAsync(folder, ct) is not { } manifest)
        {
            await OneAtATime.WaitAsync(ct);
            try
            {
                manifest = await ReadAsync(folder, ct) ?? await MakeAsync(ctx, isXml, folder, ct);
            }
            catch (Exception ex) when (ex is IOException or StorageException or OperationCanceledException && !ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "The pages of document {Id} could not be drawn.", doc.Id);
                return Preview.None;
            }
            finally
            {
                OneAtATime.Release();
            }
        }

        return new Preview(version, manifest.Pages, isXml ? manifest.Lines : LinesOf(ctx.Extraction), isXml);
    }

    /// <summary>The image of a page and its type, or null when there is none.</summary>
    public (string Path, string ContentType)? PageFileOf(long id, string version, int number)
    {
        if (version.Length is 0 or > 40 || !version.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
        {
            return null;
        }

        var folder = Path.Combine(FolderOf(id), version);
        var path = Directory.Exists(folder) ? Directory.EnumerateFiles(folder).FirstOrDefault(f => PageFile().Match(Path.GetFileName(f)) is { Success: true } m && m.Groups[1].Value == number.ToString(System.Globalization.CultureInfo.InvariantCulture)) : null;
        return path is null ? null : (path, path.EndsWith(".jpg", StringComparison.Ordinal) ? "image/jpeg" : "image/png");
    }

    private static List<PreviewLine> LinesOf(InvoiceExtraction? extraction)
    {
        if (extraction?.Text is not { Length: > 0 } text)
        {
            return [];
        }

        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        return [.. CoreJson.Deserialize<List<TextLineBox>>(extraction.LayoutJson).Where(b => b.Line >= 1 && b.Line <= lines.Length).Select(b => new PreviewLine(b, lines[b.Line - 1]))];
    }

    private static async Task<Manifest?> ReadAsync(string folder, CancellationToken ct)
    {
        var path = Path.Combine(folder, "pages.json");
        return File.Exists(path) ? CoreJson.Deserialize<Manifest>(await File.ReadAllTextAsync(path, ct)) : null;
    }

    private async Task<Manifest> MakeAsync(InvoiceContext ctx, bool isXml, string folder, CancellationToken ct)
    {
        var parent = Path.GetDirectoryName(folder)!;
        if (Directory.Exists(parent))
        {
            // The views of earlier states of the document are not needed any more.
            Directory.Delete(parent, recursive: true);
        }

        Directory.CreateDirectory(folder);
        var bytes = isXml ? pdf.Invoice(ctx) : await files.ReadAllAsync(ctx.Doc.OriginalFile!, ct);
        var lines = new List<PreviewLine>();
        if (ctx.Doc.FileKind == nameof(FileKind.Image) && ctx.Doc.ContentType is "image/png" or "image/jpeg")
        {
            await File.WriteAllBytesAsync(Path.Combine(folder, ctx.Doc.ContentType == "image/png" ? "page-1.png" : "page-1.jpg"), bytes, ct);
        }
        else
        {
            var source = Path.Combine(folder, "in");
            await File.WriteAllBytesAsync(source, bytes, ct);
            var input = source;
            if (ctx.Doc.FileKind == nameof(FileKind.Image))
            {
                // No browser shows a TIFF: Tesseract writes its pages into a PDF, Poppler draws them.
                var made = await ExternalProgram.RunAsync("tesseract", [source, source, "--psm", "6", "pdf"], folder, Limit, ct);
                input = made.ExitCode == 0 ? source + ".pdf" : source;
            }

            await ExternalProgram.RunAsync("pdftoppm", ["-r", Dpi.ToString(System.Globalization.CultureInfo.InvariantCulture), "-png", "-l", MaxPages.ToString(System.Globalization.CultureInfo.InvariantCulture), input, Path.Combine(folder, "page")], folder, Limit, ct);
            File.Delete(source);
            File.Delete(source + ".pdf");
            if (isXml)
            {
                var content = PdfContent.Read(bytes, MaxPages);
                var text = content.Text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
                lines.AddRange(content.Layout.Select(b => new PreviewLine(b, text[b.Line - 1])));
            }
        }

        var pages = Directory.EnumerateFiles(folder)
            .Select(f => (File: f, Match: PageFile().Match(Path.GetFileName(f)))).Where(f => f.Match.Success)
            .Select(f => (Number: int.Parse(f.Match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture), Size: SizeOf(f.File)))
            .Where(f => f.Size.Width > 0).OrderBy(f => f.Number).Select(f => new PreviewPage(f.Number, f.Size.Width, f.Size.Height)).ToList();
        var manifest = new Manifest(pages, lines);
        if (pages.Count > 0)
        {
            await File.WriteAllTextAsync(Path.Combine(folder, "pages.json"), CoreJson.Serialize(manifest), ct);
        }

        return manifest;
    }

    /// <summary>The size of a PNG or JPEG from its header, without decoding the image.</summary>
    internal static (int Width, int Height) SizeOf(string path)
    {
        using var stream = File.OpenRead(path);
        Span<byte> head = stackalloc byte[24];
        if (stream.ReadAtLeast(head, 24, throwOnEndOfStream: false) < 24)
        {
            return (0, 0);
        }

        if (head[0] == 0x89 && head[1] == (byte)'P')
        {
            return (BinaryPrimitives.ReadInt32BigEndian(head[16..]), BinaryPrimitives.ReadInt32BigEndian(head[20..]));
        }

        if (head[0] != 0xFF || head[1] != 0xD8)
        {
            return (0, 0);
        }

        // JPEG: the segments one after the other until a start of frame (C0 to CF, without the tables C4, C8, CC).
        stream.Position = 2;
        Span<byte> segment = stackalloc byte[4];
        Span<byte> frame = stackalloc byte[5];
        while (stream.ReadAtLeast(segment, 4, throwOnEndOfStream: false) == 4 && segment[0] == 0xFF)
        {
            var length = BinaryPrimitives.ReadUInt16BigEndian(segment[2..]);
            if (segment[1] is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
            {
                return stream.ReadAtLeast(frame, 5, throwOnEndOfStream: false) == 5
                    ? (BinaryPrimitives.ReadUInt16BigEndian(frame[3..]), BinaryPrimitives.ReadUInt16BigEndian(frame[1..]))
                    : (0, 0);
            }

            stream.Position += length - 2;
        }

        return (0, 0);
    }
}
