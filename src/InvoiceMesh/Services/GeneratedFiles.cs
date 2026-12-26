using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;

namespace InvoiceMesh.Services;

/// <summary>
/// Which of the files InvoiceMesh made belong to a document as it is now. An XRechnung and a PDF view are made of what was read and of what people changed in it; the field list and the values set
/// by hand in it play no part. So a file stays current until the document is read again or a value of it changes. Whoever offers a file (a page, the API, a link, a filter) asks here.
/// </summary>
public static class GeneratedFiles
{
    public static bool IsXRechnung(GeneratedKind kind) => kind is GeneratedKind.XRechnungUbl or GeneratedKind.XRechnungCii;

    /// <summary>
    /// The current files of all documents that are not deleted. A value that was only confirmed is the same value as before; just the PDF view says how many values were read with doubt, so it is
    /// made again for that.
    /// </summary>
    public static IQueryable<GeneratedFile> Current(ImDbContext db)
        => db.GeneratedFile.Where(f => f.ExtractionId == f.Invoice!.CurrentExtractionId && !db.InvoiceCorrection.Any(c => c.InvoiceId == f.InvoiceId && c.Scope == CorrectionScope.Source
            && c.Id > (f.CorrectionId ?? 0) && (f.Kind == GeneratedKind.Pdf || c.Reverted || c.Value != c.PreviousValue)));

    /// <summary>The current XRechnungen, in whichever syntax.</summary>
    public static IQueryable<GeneratedFile> CurrentXRechnung(ImDbContext db) => Current(db).Where(f => f.Kind == GeneratedKind.XRechnungUbl || f.Kind == GeneratedKind.XRechnungCii);
}
