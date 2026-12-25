using System.Linq.Expressions;
using InvoiceMesh.Core;
using InvoiceMesh.Core.Validation;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace InvoiceMesh.Services.Documents;

/// <summary>What happened to the documents an action was meant for.</summary>
public sealed record BulkResult(int Done, int Skipped);

/// <summary>The list of the documents: its views, what a search looks at, the filters, and the actions for several documents at once.</summary>
public sealed class DocumentListService(ImDbContext db, InvoiceService invoices)
{
    /// <summary>The views of the list by the key in the address; the empty key is the whole list.</summary>
    public static readonly IReadOnlyDictionary<string, Expression<Func<InvoiceDocument, bool>>> Views = new Dictionary<string, Expression<Func<InvoiceDocument, bool>>>(StringComparer.Ordinal)
    {
        ["review"] = DocumentViews.Review,
        ["failed"] = DocumentViews.Failed,
        ["waiting"] = DocumentViews.Waiting,
        ["done"] = DocumentViews.Done,
    };

    public IQueryable<InvoiceDocument> Documents(string? view)
        => view is not null && Views.TryGetValue(view, out var where) ? db.Invoice.AsNoTracking().Where(where) : db.Invoice.AsNoTracking();

    /// <summary>A search looks at everything a person remembers of an invoice: the number, the names, the file and an amount typed the German way.</summary>
    public static IQueryable<InvoiceDocument> Search(IQueryable<InvoiceDocument> query, string text)
    {
        var like = Like.Contains(text);
        if (ValueText.TryAmount(text) is { } amount)
        {
            return query.Where(i => i.GrossTotal == amount || EF.Functions.ILike(i.InvoiceNumber ?? "", like) || EF.Functions.ILike(i.FileName, like) || EF.Functions.ILike(i.SellerName ?? "", like));
        }

        return query.Where(i => EF.Functions.ILike(i.InvoiceNumber ?? "", like) || EF.Functions.ILike(i.SellerName ?? "", like) || EF.Functions.ILike(i.BuyerName ?? "", like)
                                || EF.Functions.ILike(i.FileName, like) || EF.Functions.ILike(i.SourceDetail ?? "", like));
    }

    public IQueryable<InvoiceDocument> WithXRechnung(IQueryable<InvoiceDocument> query, bool written)
    {
        var files = db.GeneratedFile.Where(f => f.Kind == GeneratedKind.XRechnungUbl || f.Kind == GeneratedKind.XRechnungCii);
        return written ? query.Where(i => files.Any(f => f.InvoiceId == i.Id)) : query.Where(i => i.XRechnungReady && !files.Any(f => f.InvoiceId == i.Id));
    }

    /// <summary>The documents whose data are in an older version of the target schema than the active one.</summary>
    public IQueryable<InvoiceDocument> OnOlderSchema(IQueryable<InvoiceDocument> query)
    {
        var active = db.TargetSchemaVersion.Where(v => v.State == VersionState.Active).Select(v => v.Id);
        return query.Where(i => i.SchemaVersionId != null && !active.Contains(i.SchemaVersionId.Value));
    }

    public async Task<IReadOnlyList<string>> FormatsAsync(CancellationToken ct = default)
        => await db.Invoice.Where(i => i.FormatCode != "").Select(i => i.FormatCode).Distinct().OrderBy(c => c).ToListAsync(ct);

    /// <summary>
    /// Why a document is to be looked at, in one sentence for a list: the first error in plain words, or that values were read with doubt. Documents without a reason are left out.
    /// </summary>
    public async Task<IReadOnlyDictionary<long, string>> ReasonsAsync(IReadOnlyCollection<InvoiceDocument> documents, CancellationToken ct = default)
    {
        var reasons = new Dictionary<long, string>();
        foreach (var failed in documents.Where(d => d.ProcessingStatus == ProcessingStatus.Failed))
        {
            reasons[failed.Id] = failed.ProcessingError ?? "Die Datei konnte nicht gelesen werden.";
        }

        var ids = documents.Where(d => d.ProcessingStatus == ProcessingStatus.Processed && d.CurrentValidationId is not null).Select(d => d.CurrentValidationId!.Value).ToList();
        var reports = await db.InvoiceValidation.AsNoTracking().Where(v => ids.Contains(v.Id)).Select(v => new { v.InvoiceId, v.ReportJson }).ToListAsync(ct);
        foreach (var r in reports)
        {
            var findings = CoreJson.Deserialize<ValidationReport>(r.ReportJson).Findings;
            var errors = findings.Where(f => f.Severity == Severity.Error).ToList();
            if (errors.Count > 0)
            {
                reasons[r.InvoiceId] = FindingText.Plain(errors[0]) + (errors.Count == 1 ? "" : errors.Count == 2 ? " Und ein weiterer Fehler." : $" Und {errors.Count - 1} weitere Fehler.");
            }
            else if (documents.First(d => d.Id == r.InvoiceId).NeedsReview)
            {
                reasons[r.InvoiceId] = "Werte wurden unsicher gelesen. Vergleiche sie mit dem Original.";
            }
        }

        return reasons;
    }

    // ------------------------------------------------------------------------------------------------ several documents at once

    /// <summary>Says for each of them that a person looked at it. A document that is not processed yet is left out.</summary>
    public Task<BulkResult> MarkReviewedAsync(IReadOnlyCollection<long> ids, CancellationToken ct = default)
        => EachAsync(ids, d => d.ProcessingStatus == ProcessingStatus.Processed && d.ReviewedDate is null, d => invoices.MarkReviewedAsync(d, ct), ct);

    public Task<BulkResult> ReprocessAsync(IReadOnlyCollection<long> ids, CancellationToken ct = default)
        => EachAsync(ids, d => d.ProcessingStatus is ProcessingStatus.Processed or ProcessingStatus.Failed, d => invoices.ReprocessAsync(d, ct), ct);

    public Task<BulkResult> DeleteAsync(IReadOnlyCollection<long> ids, CancellationToken ct = default) => EachAsync(ids, _ => true, d => invoices.DeleteAsync(d, ct), ct);

    private async Task<BulkResult> EachAsync(IReadOnlyCollection<long> ids, Func<InvoiceDocument, bool> applies, Func<InvoiceDocument, Task> action, CancellationToken ct)
    {
        var documents = await db.Invoice.Where(i => ids.Contains(i.Id)).OrderBy(i => i.Id).ToListAsync(ct);
        var done = 0;
        foreach (var d in documents.Where(applies))
        {
            await action(d);
            done++;
        }

        return new BulkResult(done, documents.Count - done);
    }
}
