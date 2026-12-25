using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace InvoiceMesh.Services.Documents;

/// <summary>A version of the target data with the versions of the schema and the mapping it was made with.</summary>
public sealed record RevisionRow(InvoiceRevision Revision, string Schema, string Mapping);

/// <summary>Everything that happened to a document. Nothing of it is ever overwritten.</summary>
public sealed record DocumentHistory(IReadOnlyList<InvoiceEvent> Events, IReadOnlyList<RevisionRow> Revisions, IReadOnlyList<InvoiceExtraction> Extractions, IReadOnlyList<InvoiceValidation> Validations);

public sealed class DocumentHistoryService(ImDbContext db)
{
    public async Task<DocumentHistory> OfAsync(long id, CancellationToken ct = default) => new(
        await db.InvoiceEvent.AsNoTracking().Where(e => e.InvoiceId == id).OrderByDescending(e => e.OccurredDate).ThenByDescending(e => e.Id).ToListAsync(ct),
        await db.InvoiceRevision.AsNoTracking().Where(r => r.InvoiceId == id).OrderByDescending(r => r.Number)
            .Select(r => new RevisionRow(r, r.SchemaVersion!.TargetSchema!.Name + ", Version " + r.SchemaVersion.Number, r.MappingVersion!.MappingSet!.Name + ", Version " + r.MappingVersion.Number))
            .ToListAsync(ct),
        await db.InvoiceExtraction.AsNoTracking().Where(e => e.InvoiceId == id).OrderByDescending(e => e.Number)
            .Select(e => new InvoiceExtraction { Id = e.Id, Number = e.Number, Method = e.Method, CreateDate = e.CreateDate, DurationMs = e.DurationMs, OcrConfidence = e.OcrConfidence, OcrEngine = e.OcrEngine })
            .ToListAsync(ct),
        await db.InvoiceValidation.AsNoTracking().Where(v => v.InvoiceId == id).OrderByDescending(v => v.Id)
            .Select(v => new InvoiceValidation { Id = v.Id, Status = v.Status, Errors = v.Errors, Warnings = v.Warnings, XRechnungReady = v.XRechnungReady, CreateDate = v.CreateDate })
            .ToListAsync(ct));
}
