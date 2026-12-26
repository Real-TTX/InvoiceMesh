using InvoiceMesh.Core;
using InvoiceMesh.Core.Extraction;
using InvoiceMesh.Core.Formats;
using InvoiceMesh.Core.Semantics;
using InvoiceMesh.Core.Validation;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services.Documents;
using InvoiceMesh.Services.Suppliers;
using InvoiceMesh.Storage;
using Microsoft.EntityFrameworkCore;

namespace InvoiceMesh.Services;

/// <summary>A file with its content.</summary>
public sealed record FinishedFile(string Name, string ContentType, byte[] Bytes);

/// <summary>A finished document with what goes to somebody who only books it.</summary>
/// <param name="Document">The document as it was when the files were taken.</param>
/// <param name="FileId">The XRechnung among the files of the document.</param>
/// <param name="Hash">The hash of its bytes.</param>
/// <param name="Readable">The invoice for a person: the original when that is a PDF or a picture, else the PDF view; null when that cannot be made.</param>
/// <param name="Notes">What to look at before it is booked, one sentence each.</param>
public sealed record FinishedInvoice(InvoiceDocument Document, long FileId, string Hash, FinishedFile XRechnung, FinishedFile? Readable, IReadOnlyList<string> Notes);

/// <summary>What is handed on of a finished document without anybody asking for it.</summary>
public sealed partial class InvoiceService
{
    /// <summary>In front of what an XRechnung could not carry, in the check of the file.</summary>
    private const string LossMark = "Nicht enthalten: ";

    /// <summary>
    /// The files of a finished document: its present XRechnung, made when there is none, and what a person can read. Null when the document is not finished (any more) or was changed after
    /// <paramref name="settled"/>: whoever corrects it may not be through. Nobody can change it meanwhile, so the two belong together, and both are read before that ends.
    /// </summary>
    /// <param name="readable">A PDF of the same invoice that is to be used instead of the PDF view.</param>
    /// <exception cref="InvoiceException">There is no XRechnung, and one that is made now would leave something out: only a person makes that.</exception>
    public async Task<FinishedInvoice?> FinishAsync(long id, StoredFile? readable, DateTime settled, CancellationToken ct = default)
    {
        if (await db.Invoice.FirstOrDefaultAsync(i => i.Id == id, ct) is not { } doc)
        {
            return null;
        }

        using var turn = await TurnAsync(doc, ct);
        if (doc.UpdateState == UpdateState.Deleted || !DocumentViews.IsDone(doc) || !doc.XRechnungReady || doc.ReviewedDate > settled || await db.InvoiceCorrection.AnyAsync(c => c.InvoiceId == id && c.CreateDate > settled, ct))
        {
            return null;
        }

        // One that has everything counts more than one that leaves something out, whichever is newer.
        var current = await GeneratedFiles.CurrentXRechnung(db).Include(f => f.StoredFile).Where(f => f.InvoiceId == id).OrderByDescending(f => f.Id).ToListAsync(ct);
        var xrechnung = current.FirstOrDefault(f => LossOf(f) is null) ?? current.FirstOrDefault() ?? await GenerateXRechnungAsync(doc, null, ct, onlyComplete: true);
        var stem = SafeStem(doc);
        FinishedFile? shown;
        if (doc.FileKind is nameof(FileKind.Pdf) or nameof(FileKind.Image))
        {
            // The name of the original is text of whoever sent it, and says nothing beside the name of the XRechnung.
            readable = await db.StoredFile.FirstAsync(f => f.Id == doc.OriginalFileId, ct);
        }

        if (readable is not null)
        {
            shown = new FinishedFile($"{stem}.original{ExtensionOf(readable.ContentType)}", readable.ContentType, await ReadOwnAsync(readable, ct));
        }
        else
        {
            shown = await ViewAsync(doc, ct) is { } view ? new FinishedFile($"{stem}.ansicht.pdf", "application/pdf", await ReadOwnAsync(view.StoredFile!, ct)) : null;
        }

        var file = xrechnung.StoredFile!;
        return new FinishedInvoice(doc, xrechnung.Id, file.Sha256, new FinishedFile(file.FileName, "application/xml", await ReadOwnAsync(file, ct)), shown, await NotesAsync(doc, xrechnung, ct));
    }

    /// <summary>The PDF view of a document, made when there is none. Null when it cannot be made (a name that fills more than a page): the XRechnung is what counts, and it is there.</summary>
    private async Task<GeneratedFile?> ViewAsync(InvoiceDocument doc, CancellationToken ct)
    {
        if (await GeneratedFiles.Current(db).Include(f => f.StoredFile).Where(f => f.InvoiceId == doc.Id && f.Kind == GeneratedKind.Pdf).OrderByDescending(f => f.Id).FirstOrDefaultAsync(ct) is { } view)
        {
            return view;
        }

        try
        {
            return await GeneratePdfAsync(doc, ct, isAutomatic: true);
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or StorageException or DbUpdateException) && Automation.Failure.OfInstallation(ex) is null)
        {
            logger.LogWarning(ex, "There is no PDF view of document {Id}: it cannot be made.", doc.Id);
            return null;
        }
    }

    /// <summary>What a kept XRechnung does not carry, as a sentence; null when it has everything.</summary>
    public static string? LossOf(GeneratedFile file) => file.Check?.IndexOf(LossMark, StringComparison.Ordinal) is { } at and >= 0 ? file.Check[at..] : null;

    /// <summary>What somebody should know who books the invoice and has not seen it in InvoiceMesh.</summary>
    private async Task<List<string>> NotesAsync(InvoiceDocument doc, GeneratedFile xrechnung, CancellationToken ct)
    {
        var notes = new List<string>();
        if (doc.ReviewedDate is null)
        {
            notes.Add("Automatisch übernommen, noch von niemandem bestätigt.");
        }

        if (doc.Method is nameof(ExtractionMethod.PdfText) or nameof(ExtractionMethod.Ocr))
        {
            notes.Add($"InvoiceMesh hat die Werte aus dem {(doc.FileKind == nameof(FileKind.Image) ? "Bild" : "PDF")} gelesen. Vergleiche sie mit dem Original.");
        }

        var corrections = await db.InvoiceCorrection.AsNoTracking().Where(c => c.InvoiceId == doc.Id && c.Scope == CorrectionScope.Source).ToListAsync(ct);
        var filled = new InvoiceContext { Doc = doc, Corrections = corrections }.ActiveCorrections(CorrectionScope.Source).Where(c => c.FilledFor is not null).Select(c => SemanticCatalog.LabelOfKey(SupplierTerms.TermOf(c.Key))).Distinct().ToList();
        if (filled.Count > 0)
        {
            notes.Add($"InvoiceMesh hat ergänzt, was auf der Rechnung fehlt: {string.Join(", ", filled)}.");
        }

        if (await db.InvoiceValidation.AsNoTracking().Where(v => v.Id == doc.CurrentValidationId).Select(v => v.ReportJson).FirstOrDefaultAsync(ct) is { } report)
        {
            notes.AddRange(CoreJson.Deserialize<ValidationReport>(report).Findings.Where(f => f.RuleId is HybridCheck.Code or InvoiceReader.PagesSkipped).Select(f => f.Message));
        }

        if (LossOf(xrechnung) is { } loss)
        {
            notes.Add(loss);
        }

        return notes;
    }

    /// <summary>
    /// A file of our own, whole and unchanged. When the storage that is in use does not answer, that is a fault of the installation; one that is missing or cannot be read there is one of the
    /// document, and so is one that still lies on a NAS that was given up.
    /// </summary>
    private async Task<byte[]> ReadOwnAsync(StoredFile file, CancellationToken ct)
    {
        try
        {
            var bytes = await files.ReadAllAsync(file, ct);
            return FileStoreService.HashOf(bytes).Equals(file.Sha256, StringComparison.OrdinalIgnoreCase) ? bytes : throw new StorageException("Die Datei ist nicht mehr die, die gespeichert wurde.");
        }
        catch (Exception ex) when (ex is StorageException or IOException or UnauthorizedAccessException)
        {
            try
            {
                await files.ExistsAsync(file, ct);
            }
            catch (Exception away) when (away is StorageException or IOException or UnauthorizedAccessException)
            {
                throw files.IsInUse(file) ? StorageFaultException.Of(away) : new StorageException("Eine Datei des Belegs liegt noch in einem Speicher, der nicht mehr erreichbar ist.", away);
            }

            throw new StorageException("Eine Datei des Belegs fehlt im Speicher oder ist nicht lesbar.", ex);
        }
    }

    private static string ExtensionOf(string contentType) => contentType switch
    {
        "application/pdf" => ".pdf",
        "image/png" => ".png",
        "image/jpeg" => ".jpg",
        "image/tiff" => ".tif",
        _ => "",
    };
}
