using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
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
/// <param name="PageCount">How many pages the document has. Of a very long one only the first and the last are drawn, so there can be fewer <paramref name="Pages"/>.</param>
public sealed record Preview(string Version, IReadOnlyList<PreviewPage> Pages, IReadOnlyList<PreviewLine> Lines, bool IsRendered, int PageCount = 0)
{
    public static readonly Preview None = new("", [], [], false);
}

/// <summary>A line of the text with its place.</summary>
public sealed record PreviewLine(TextLineBox Box, string Text);

/// <summary>
/// Shows every document as images of its pages: a PDF and a scan as they are, an XML invoice as the readable view. Browsers on phones cannot show a PDF inside a page, and only on an
/// image can the place of a value be marked. A scan that was straightened for the text recognition is shown the same way, so that the marks lie on its lines. The images are made when somebody
/// opens the document, by the reader process, and kept in the <see cref="PreviewCache"/>.
/// </summary>
public sealed partial class PreviewService(FileStoreService files, InvoicePdf pdf, DocumentReader reader, PreviewCache cache, ILogger<PreviewService> logger)
{
    /// <summary>Of a long document only the first and the last pages are drawn, as many as a person would leaf through.</summary>
    public const int FirstPages = 20;

    public const int LastPages = 10;

    /// <summary>The longer side of a page: A4 with 130 dpi.</summary>
    private const int LongSide = 1520;

    /// <summary>Goes up when the pages are drawn in another way, so that the old ones are not used any more.</summary>
    private const string Drawing = "2";

    /// <summary>Drawing costs memory: one document at a time, whoever asks.</summary>
    private static readonly SemaphoreSlim OneAtATime = new(1);

    /// <summary>One lock for each document: who opens it while its pages are being drawn waits for them and does not draw them again.</summary>
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Locks = new();

    [GeneratedRegex(@"^page-(\d+)\.(png|jpg)$")]
    private static partial Regex PageFile();

    /// <summary>Documents whose pages could not be drawn, and when to try again: a damaged file would otherwise cost a minute every time somebody opens it.</summary>
    private static readonly ConcurrentDictionary<string, DateTime> Failed = new();

    private sealed record Manifest(List<PreviewPage> Pages, List<PreviewLine> Lines, int PageCount = 0);

    /// <summary>The pages of a document; made now when they are not there yet. Without the program that draws them (Poppler) there are none, and the page falls back to the browser.</summary>
    public async Task<Preview> GetAsync(InvoiceContext ctx, CancellationToken ct = default)
    {
        var doc = ctx.Doc;
        var isXml = doc.FileKind == nameof(FileKind.Xml);
        if (doc.OriginalFile is null || (isXml ? ctx.Extraction is null || ctx.Corrected.Fields.Count == 0 : doc.FileKind is not (nameof(FileKind.Pdf) or nameof(FileKind.Image))))
        {
            return Preview.None;
        }

        var straightened = ctx.Format?.Straightened ?? [];
        // The hash of the original is in it because the numbers may be used again after a backup was restored.
        var version = $"{(isXml ? 'x' : 'o')}{Drawing}-{doc.OriginalFile.Sha256[..12]}" + (isXml ? $"-{ctx.Extraction!.Id}-{(ctx.Corrections.Count == 0 ? 0 : ctx.Corrections[^1].Id)}" : Mark(straightened));
        var folder = cache.FolderOf(doc.Id, version);
        var manifest = await ReadAsync(folder, ct);
        if (manifest is null && (!Failed.TryGetValue(folder, out var until) || until < DateTime.UtcNow))
        {
            var gate = Locks.GetOrAdd(folder, _ => new SemaphoreSlim(1));
            await gate.WaitAsync(ct);
            try
            {
                manifest = await ReadAsync(folder, ct) ?? await MakeAsync(ctx, isXml, straightened, version);
            }
            catch (Exception ex) when (ex is IOException or StorageException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "The pages of document {Id} could not be drawn.", doc.Id);
            }
            finally
            {
                gate.Release();
                Locks.TryRemove(folder, out _);
            }

            if (manifest is null)
            {
                Failed[folder] = DateTime.UtcNow.AddHours(1);
            }
            else
            {
                Failed.TryRemove(folder, out _);
            }
        }

        if (manifest is null)
        {
            return Preview.None;
        }

        PreviewCache.Touch(folder);
        return new Preview(version, manifest.Pages, isXml ? manifest.Lines : LinesOf(ctx.Extraction), isXml, Math.Max(manifest.PageCount, manifest.Pages.Count));
    }

    /// <summary>How the pages were straightened is part of the version: read again, a scan may be turned another way.</summary>
    private static string Mark(IReadOnlyList<PageCorrection> straightened)
        => straightened.Count == 0 ? "" : "-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(CoreJson.Serialize(straightened))))[..8].ToLowerInvariant();

    /// <summary>The image of a page and its type, or null when there is none.</summary>
    public (string Path, string ContentType)? PageFileOf(long id, string version, int number)
    {
        if (version.Length is 0 or > 60 || !version.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
        {
            return null;
        }

        var stem = Path.Combine(cache.FolderOf(id, version), $"page-{number.ToString(CultureInfo.InvariantCulture)}");
        return File.Exists(stem + ".png") ? (stem + ".png", "image/png") : File.Exists(stem + ".jpg") ? (stem + ".jpg", "image/jpeg") : null;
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

    private const string ManifestFile = "pages.json";

    private static async Task<Manifest?> ReadAsync(string folder, CancellationToken ct)
    {
        var path = Path.Combine(folder, ManifestFile);
        return File.Exists(path) ? CoreJson.Deserialize<Manifest>(await File.ReadAllTextAsync(path, ct)) : null;
    }

    /// <summary>Draws the pages into a folder of their own and puts them into the cache when all are there. It is not broken off when the person leaves: the next one is glad of the pages.</summary>
    private async Task<Manifest?> MakeAsync(InvoiceContext ctx, bool isXml, IReadOnlyList<PageCorrection> straightened, string version)
    {
        await OneAtATime.WaitAsync();
        try
        {
            var bytes = isXml ? pdf.Invoice(ctx) : await files.ReadAllAsync(ctx.Doc.OriginalFile!);
            using var folder = new TempFolder("im-draw-");
            if (await reader.DrawAsync(folder, bytes, new DrawJob(FirstPages, LastPages, LongSide, straightened)) is not { } drawn)
            {
                return null;
            }

            var lines = new List<PreviewLine>();
            if (isXml)
            {
                var content = PdfContent.Read(bytes);
                var text = content.Text.Split('\n');
                lines.AddRange(content.Layout.Select(b => new PreviewLine(b, text[b.Line - 1])));
            }

            var manifest = new Manifest([.. drawn.Pages.Select(p => new PreviewPage(p.Number, p.Width, p.Height))], lines, drawn.PageCount);
            using var finished = new TempFolder("im-draw-");
            foreach (var page in drawn.Pages.Where(p => PageFile().IsMatch(p.File)))
            {
                File.Move(Path.Combine(folder.Path, page.File), Path.Combine(finished.Path, page.File));
            }

            await File.WriteAllTextAsync(Path.Combine(finished.Path, ManifestFile), CoreJson.Serialize(manifest));
            cache.Put(ctx.Doc.Id, version, finished.Path);
            return manifest;
        }
        finally
        {
            OneAtATime.Release();
        }
    }
}
