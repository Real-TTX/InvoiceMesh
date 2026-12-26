using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services.Processing;
using Microsoft.EntityFrameworkCore;

namespace InvoiceMesh.Services;

/// <summary>What a person decides about a document as a whole: that it is confirmed (or not any more), that it goes, that it comes back, and which of two equal files is the first one.</summary>
public sealed partial class InvoiceService
{
    // ------------------------------------------------------------------------------------------------------------ the same file twice

    /// <summary>
    /// A document that goes is not the first one of its doubles any more: the oldest that is left takes its place, and is itself no double. The caller saves.
    /// </summary>
    private async Task PassOnDoublesAsync(InvoiceDocument doc, CancellationToken ct)
    {
        var doubles = await db.Invoice.Where(i => i.DuplicateOfId == doc.Id && i.Id != doc.Id).OrderBy(i => i.Id).ToListAsync(ct);
        foreach (var d in doubles)
        {
            d.DuplicateOfId = d == doubles[0] ? null : doubles[0].Id;
        }
    }

    /// <summary>The document with the same file that was there before this one; null when there is none (any more).</summary>
    public async Task<InvoiceDocument?> FirstOfAsync(InvoiceDocument doc, CancellationToken ct = default)
        => doc.DuplicateOfId is { } first ? await db.Invoice.AsNoTracking().FirstOrDefaultAsync(i => i.Id == first, ct) : null;

    // ------------------------------------------------------------------------------------------------------------ gone and back again

    /// <summary>The deleted documents, for the view of the list and to bring them back. Everything else in the application does not see them.</summary>
    public IQueryable<InvoiceDocument> Deleted => db.Invoice.IgnoreQueryFilters().AsNoTracking().Where(i => i.UpdateState == Data.UpdateState.Deleted);

    /// <summary>
    /// Brings a deleted document back as it was: its data, its history, its files, and the links that were given to others. Null when there is none with this id. When the same file came in
    /// again meanwhile, the one that comes back is the double, and a person decides about it.
    /// </summary>
    public async Task<InvoiceDocument?> RestoreAsync(long id, CancellationToken ct = default)
    {
        if (await db.Invoice.IgnoreQueryFilters().FirstOrDefaultAsync(i => i.Id == id && i.UpdateState == Data.UpdateState.Deleted, ct) is not { } doc)
        {
            return null;
        }

        var first = await db.Invoice.Where(i => i.Sha256 == doc.Sha256).OrderBy(i => i.Id).Select(i => (long?)i.Id).FirstOrDefaultAsync(ct);
        if (first is not null && doc.DuplicateOfId is null)
        {
            // It was the only one when somebody confirmed it; that there are two now is a new question.
            (doc.ReviewedDate, doc.ReviewedUserId) = (null, null);
        }

        doc.DuplicateOfId = first;
        doc.UpdateState = Data.UpdateState.Updated;
        var isWaiting = doc.ProcessingStatus is ProcessingStatus.Queued or ProcessingStatus.Processing;
        if (isWaiting)
        {
            doc.ProcessingStatus = ProcessingStatus.Queued; // it was deleted before its turn came
        }

        await db.SaveChangesAsync(ct);
        await EventAsync(doc, "Wiederhergestellt", "Der Beleg ist wieder in den Listen.", ct);
        if (isWaiting)
        {
            queue.Enqueue(doc.Id, ProcessingQueue.LaneOf(doc.FileKind, doc.SizeBytes));
        }

        return doc;
    }
}
