using System.Linq.Expressions;
using InvoiceMesh.Core;
using InvoiceMesh.Core.Validation;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace InvoiceMesh.Services.Documents;

/// <summary>What happened to the documents an action was meant for.</summary>
public sealed record BulkResult(int Done, int Skipped)
{
    /// <summary>The documents it was done to.</summary>
    public IReadOnlyList<long> Ids { get; init; } = [];
}

/// <summary>The document whose XRechnung is in the mailbox, or gets there, instead of the one of another document of the same mail.</summary>
public sealed record FiledInstead(long Id, bool IsDeleted);

/// <summary>The list of the documents: its views, what a search looks at, the filters, and the actions for several documents at once.</summary>
public sealed class DocumentListService(ImDbContext db, InvoiceService invoices)
{
    /// <summary>The views of the list by the key in the address; the empty key is the whole list.</summary>
    public static readonly IReadOnlyDictionary<string, Expression<Func<InvoiceDocument, bool>>> Views = new Dictionary<string, Expression<Func<InvoiceDocument, bool>>>(StringComparer.Ordinal)
    {
        ["todo"] = DocumentViews.ToDo,
        ["review"] = DocumentViews.Review,
        ["failed"] = DocumentViews.Failed,
        ["waiting"] = DocumentViews.Waiting,
        ["done"] = DocumentViews.Done,
    };

    /// <summary>The view of the deleted documents. It is no part of the whole list and stands beside the others.</summary>
    public const string Deleted = "deleted";

    public static bool IsView(string? key) => key is not null && (key == Deleted || Views.ContainsKey(key));

    public IQueryable<InvoiceDocument> Documents(string? view)
        => view == Deleted ? invoices.Deleted : view is not null && Views.TryGetValue(view, out var where) ? db.Invoice.AsNoTracking().Where(where) : db.Invoice.AsNoTracking();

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

    /// <summary>The documents that have an XRechnung of the data as they are now, or those that could have one.</summary>
    public IQueryable<InvoiceDocument> WithXRechnung(IQueryable<InvoiceDocument> query, bool written)
    {
        var files = GeneratedFiles.CurrentXRechnung(db);
        return written ? query.Where(i => files.Any(f => f.InvoiceId == i.Id)) : query.Where(i => i.XRechnungReady && !files.Any(f => f.InvoiceId == i.Id));
    }

    /// <summary>The documents whose XRechnung does not lie in the mailbox they came from, whatever the reason.</summary>
    public IQueryable<InvoiceDocument> WaitingForMailbox(IQueryable<InvoiceDocument> query)
    {
        var waiting = Automation.MailFilings.Waiting(db);
        return query.Where(i => waiting.Any(f => f.InvoiceId == i.Id));
    }

    /// <summary>The documents that are done and still wait for something before their XRechnung can go back into the mailbox they came from.</summary>
    public IQueryable<InvoiceDocument> IncompleteForMailbox(IQueryable<InvoiceDocument> query)
    {
        var incomplete = Automation.MailFilings.Incomplete(db);
        return query.Where(i => incomplete.Any(d => d.Id == i.Id));
    }

    /// <summary>Whether one document is among them.</summary>
    public Task<bool> IsIncompleteForMailboxAsync(long id, CancellationToken ct = default) => Automation.MailFilings.Incomplete(db).AnyAsync(d => d.Id == id, ct);

    /// <summary>
    /// The document of the same mail that is the same invoice and whose XRechnung goes into the mailbox instead of the one of this document; null when there is none. One that was deleted counts when
    /// its XRechnung lies there.
    /// </summary>
    public Task<FiledInstead?> FiledInsteadAsync(long id, CancellationToken ct = default)
        => db.MailFiling.IgnoreQueryFilters().Where(f => f.InvoiceId == id && db.IntakeSource.Any(s => s.Id == f.IntakeSourceId && s.FileFolder != null))
            .SelectMany(f => db.Invoice.Where(i => i.Id == f.CoveredById && (i.UpdateState != UpdateState.Deleted || db.MailFiling.Any(o => o.InvoiceId == i.Id && o.FiledDate != null))))
            .Select(i => new FiledInstead(i.Id, i.UpdateState == UpdateState.Deleted)).FirstOrDefaultAsync(ct);

    /// <summary>When the XRechnung of a document was put into the mailbox it came from; null when it was not.</summary>
    public Task<DateTime?> FiledDateAsync(long id, CancellationToken ct = default) => db.MailFiling.Where(f => f.InvoiceId == id).MaxAsync(f => f.FiledDate, ct);

    public async Task<IReadOnlyList<string>> FormatsAsync(CancellationToken ct = default)
        => await db.Invoice.Where(i => i.FormatCode != "").Select(i => i.FormatCode).Distinct().OrderBy(c => c).ToListAsync(ct);

    /// <summary>
    /// Why a document is to be looked at, in one sentence for a list: the first error in plain words, or that values were read with doubt. Documents without a reason are left out.
    /// </summary>
    public async Task<IReadOnlyDictionary<long, string>> ReasonsAsync(IReadOnlyCollection<InvoiceDocument> documents, CancellationToken ct = default)
    {
        var reasons = new Dictionary<long, string>();
        var firsts = documents.Where(DocumentViews.IsOpenDouble).Select(d => d.DuplicateOfId!.Value).ToHashSet();
        var names = firsts.Count == 0 ? [] : await db.Invoice.AsNoTracking().Where(i => firsts.Contains(i.Id)).ToDictionaryAsync(i => i.Id, i => i.DisplayName, ct);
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

        foreach (var d in documents.Where(d => DocumentViews.IsOpenDouble(d) && names.ContainsKey(d.DuplicateOfId!.Value)))
        {
            reasons[d.Id] = $"Diese Datei gibt es schon: {names[d.DuplicateOfId!.Value]}."; // the first thing to decide, whatever else is wrong with it
        }

        return reasons;
    }

    // ------------------------------------------------------------------------------------------------ several documents at once

    /// <summary>
    /// Says for each of them that a person looked at it. A document that is not processed yet is left out, and so is one with errors: whoever confirms it in spite of them is asked on its page.
    /// </summary>
    public Task<BulkResult> MarkReviewedAsync(IReadOnlyCollection<long> ids, CancellationToken ct = default)
        => EachAsync(ids, d => d.ProcessingStatus == ProcessingStatus.Processed && d.ReviewedDate is null && d.ErrorCount == 0, d => invoices.MarkReviewedAsync(d, ct), ct);

    public Task<BulkResult> TakeBackAsync(IReadOnlyCollection<long> ids, CancellationToken ct = default) => EachAsync(ids, d => d.ReviewedDate is not null, d => invoices.TakeBackReviewAsync(d, ct), ct);

    /// <summary>Brings deleted documents back.</summary>
    public async Task<BulkResult> RestoreAsync(IReadOnlyCollection<long> ids, CancellationToken ct = default)
    {
        var done = 0;
        foreach (var id in ids.Order())
        {
            done += await invoices.RestoreAsync(id, ct) is null ? 0 : 1;
        }

        return new BulkResult(done, ids.Count - done);
    }

    public Task<BulkResult> ReprocessAsync(IReadOnlyCollection<long> ids, CancellationToken ct = default)
        => EachAsync(ids, d => d.ProcessingStatus is ProcessingStatus.Processed or ProcessingStatus.Failed, d => invoices.ReprocessAsync(d, ct), ct);

    public Task<BulkResult> DeleteAsync(IReadOnlyCollection<long> ids, CancellationToken ct = default) => EachAsync(ids, _ => true, d => invoices.DeleteAsync(d, ct), ct);

    private async Task<BulkResult> EachAsync(IReadOnlyCollection<long> ids, Func<InvoiceDocument, bool> applies, Func<InvoiceDocument, Task> action, CancellationToken ct)
    {
        var documents = await db.Invoice.Where(i => ids.Contains(i.Id)).OrderBy(i => i.Id).ToListAsync(ct);
        var done = new List<long>();
        foreach (var d in documents.Where(applies))
        {
            await action(d);
            done.Add(d.Id);
        }

        return new BulkResult(done.Count, documents.Count - done.Count) { Ids = done };
    }
}
