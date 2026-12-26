using System.Globalization;
using System.Text;
using System.Xml;
using InvoiceMesh.Core.Formats;
using InvoiceMesh.Core.Semantics;
using InvoiceMesh.Core.Xml;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.UiKit;
using InvoiceMesh.Storage;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Invoices;

/// <summary>What the preview of the files page shows: a PDF in a frame, or a text (XML, JSON).</summary>
public sealed record FilePreview(string Key, string Title, string? FrameUrl, string? Text);

/// <summary>A file of the document in the list of the outputs. "Not current" is one that was made before the data changed.</summary>
/// <param name="IsShown">False for a file the page only hands over: what a stranger attached is not opened here.</param>
public sealed record FileEntry(string Key, string Icon, string Title, string Detail, string Download, bool IsCurrent = true, bool IsShown = true);

/// <summary>
/// The outputs of a document, each on its own: the original, the embedded XML, the normalized data, the extracted data, the validation report and the files
/// InvoiceMesh made (XRechnung, PDF view), each with a preview. Files made from an older revision are marked as such.
/// </summary>
public sealed class FilesModel(InvoiceService invoices, FileStoreService files, NavCounts counts) : InvoicePage(invoices)
{
    protected override string TabKey => "files";

    /// <summary>Which file the preview shows: embedded, extracted, normalized, report, or g{id} for a generated file.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Show { get; set; }

    public FilePreview? Preview { get; private set; }

    public IReadOnlyList<FileEntry> Entries { get; private set; } = [];

    /// <summary>What was made of data that changed since: it stays, and does not stand in the way.</summary>
    public IReadOnlyList<FileEntry> Older { get; private set; } = [];

    /// <summary>What to ask before an XRechnung is made that would leave something out; null when it has everything.</summary>
    public string? Warning(InvoiceSyntax syntax) => Ctx.XRechnungLoss(syntax) is { } loss ? $"{loss} Trotzdem erstellen?" : null;

    /// <summary>What the shown file leaves out, when it is an XRechnung that is not complete.</summary>
    public string? PreviewLoss { get; private set; }

    /// <summary>A file was chosen: on a phone the page shows it in place of the list.</summary>
    public bool IsChosen => Show is not null && Preview is not null;

    public async Task<IActionResult> OnGetAsync()
    {
        if (!await LoadAsync())
        {
            return NotFound();
        }

        ViewData["Width"] = "wide";
        ViewData["PageClass"] = "im-workpage";
        var all = EntriesOf().ToLookup(e => e.IsCurrent);
        (Entries, Older) = ([.. all[true]], [.. all[false]]);

        // Without a choice the preview shows what InvoiceMesh made: the XRechnung, else the PDF view, else the data.
        var key = Show ?? Ctx.Files.Where(IsCurrent).OrderBy(f => f.Kind is GeneratedKind.XRechnungUbl or GeneratedKind.XRechnungCii ? 0 : 1).Select(f => $"g{f.Id}").FirstOrDefault() ?? "normalized";
        Preview = await PreviewAsync(key, HttpContext.RequestAborted);
        return Page();
    }

    private bool IsCurrent(GeneratedFile f) => f.RevisionId is null || f.RevisionId == Doc.CurrentRevisionId;

    private IEnumerable<FileEntry> EntriesOf()
    {
        foreach (var f in Ctx.Files.OrderByDescending(IsCurrent))
        {
            var isPdf = f.Kind == GeneratedKind.Pdf;
            yield return new FileEntry($"g{f.Id}", isPdf ? "file-text" : "file-code", isPdf ? "PDF-Ansicht" : Labels.Of(f.Kind), $"{f.StoredFile?.FileName} · {Fmt.Moment(f.CreateDate)}", $"/files/generated/{f.Id}?download=1", IsCurrent(f));
        }

        if (Ctx.NormalizedJson() is not null)
        {
            yield return new FileEntry("normalized", "columns", "Meine Felder", $"JSON · Feldliste „{Ctx.Report?.SchemaName}“", $"/files/{Doc.Id}/normalized.json");
        }

        if (Ctx.Extraction is not null)
        {
            yield return new FileEntry("extracted", "code", "Ausgelesene Daten", "JSON", $"/files/{Doc.Id}/extracted.json");
        }

        if (Ctx.ValidationReport is not null)
        {
            yield return new FileEntry("report", "shield", "Prüfbericht", $"PDF · {Labels.Of(Ctx.Validation!.Status)}", $"/files/{Doc.Id}/report.pdf?download=1");
        }

        if (Doc.EmbeddedXmlFile is { } xml)
        {
            yield return new FileEntry("embedded", "file-code", "XML aus dem PDF", $"{xml.FileName} · {Fmt.FileSize(xml.SizeBytes)}", $"/files/{Doc.Id}/embedded");
        }

        var number = 0;
        foreach (var a in Ctx.Extracted.Items(SemanticCatalog.Attachments))
        {
            number++;
            if (long.TryParse(a.Get(SemanticCatalog.AttachmentSize), NumberStyles.None, CultureInfo.InvariantCulture, out var size))
            {
                yield return new FileEntry($"a{number}", "paperclip", a.Get("BT-125") ?? a.Get("BT-122") ?? "Anhang", $"Anhang der Rechnung · {Fmt.FileSize(size)}", $"/files/{Doc.Id}/attachment/{number}", IsShown: false);
            }
        }

        yield return new FileEntry("original", "file", "Original", $"{Doc.FileName} · {Fmt.FileSize(Doc.SizeBytes)}", $"/files/{Doc.Id}/original?download=1");
    }

    /// <summary>The link that shows a file in the preview.</summary>
    public string PreviewUrl(string key) => $"/Invoices/Files?id={Doc.Id}&show={key}";

    private async Task<FilePreview?> PreviewAsync(string key, CancellationToken ct)
    {
        switch (key)
        {
            case "embedded" when Doc.EmbeddedXmlFile is { } xml:
                return new FilePreview(key, "XML aus dem PDF", null, PrettyXml(await files.ReadAllAsync(xml, ct)));
            case "extracted" when Ctx.ExtractedJson() is { } json:
                return new FilePreview(key, "Ausgelesene Daten", null, json);
            case "normalized" when Ctx.NormalizedJson() is { } json:
                return new FilePreview(key, "Meine Felder", null, json);
            case "report" when Ctx.ValidationReport is not null:
                return new FilePreview(key, "Prüfbericht", $"/files/{Doc.Id}/report.pdf", null);
            case "original" when Doc.FileKind == nameof(FileKind.Xml) && Doc.OriginalFile is { } original:
                return new FilePreview(key, "Original", null, PrettyXml(await files.ReadAllAsync(original, ct)));
            case "original" when Doc.FileKind == nameof(FileKind.Pdf) || (Doc.FileKind == nameof(FileKind.Image) && Doc.ContentType != "image/tiff"):
                return new FilePreview(key, "Original", $"/files/{Doc.Id}/original", null);
        }

        if (!key.StartsWith('g') || !long.TryParse(key[1..], out var id) || Ctx.Files.FirstOrDefault(f => f.Id == id) is not { StoredFile: { } stored } generated)
        {
            return null;
        }

        var at = generated.Check?.IndexOf("Nicht enthalten:", StringComparison.Ordinal) ?? -1;
        PreviewLoss = at < 0 ? null : generated.Check![at..];
        return generated.Kind is GeneratedKind.XRechnungUbl or GeneratedKind.XRechnungCii
            ? new FilePreview(key, Labels.Of(generated.Kind), null, PrettyXml(await files.ReadAllAsync(stored, ct)))
            : new FilePreview(key, "PDF-Ansicht", $"/files/generated/{generated.Id}", null);
    }

    private static string PrettyXml(byte[] bytes)
    {
        try
        {
            return XmlNames.Load(bytes).ToString();
        }
        catch (XmlException)
        {
            return Encoding.UTF8.GetString(bytes);
        }
    }

    private async Task<IActionResult> RunAsync(Func<InvoiceDocument, Task> action, string done)
    {
        var doc = await TrackedAsync();
        if (doc is null)
        {
            return NotFound();
        }

        try
        {
            await action(doc);
            counts.Invalidate();
            Flash(done);
        }
        catch (Exception ex) when (ex is InvoiceException or DefinitionException)
        {
            FlashError(ex.Message);
        }

        return Back("/Invoices/Files");
    }

    public Task<IActionResult> OnPostXRechnungAsync(string? syntax)
        => RunAsync(d => Invoices.GenerateXRechnungAsync(d, syntax == "cii" ? InvoiceSyntax.Cii : InvoiceSyntax.Ubl), "Die XRechnung ist fertig und geprüft.");

    public Task<IActionResult> OnPostPdfAsync() => RunAsync(d => Invoices.GeneratePdfAsync(d), "Die PDF-Ansicht ist fertig.");
}
