using System.Linq.Expressions;
using InvoiceMesh.Core.Validation;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace InvoiceMesh.Services;

/// <summary>What a person looks for in the documents. The conditions are defined once, here: the menu badge, the start page, the list and the platform API count the same.</summary>
public static class DocumentViews
{
    /// <summary>Processed, and a person should look: values were read with doubt, the validation found errors, or the same file is there already; and nobody confirmed the data yet.</summary>
    public static readonly Expression<Func<InvoiceDocument, bool>> Review = i =>
        i.ProcessingStatus == ProcessingStatus.Processed && i.ReviewedDate == null && (i.NeedsReview || i.ValidationStatus == ValidationStatus.Invalid || i.DuplicateOfId != null);

    /// <summary>The file could not be read.</summary>
    public static readonly Expression<Func<InvoiceDocument, bool>> Failed = i => i.ProcessingStatus == ProcessingStatus.Failed;

    /// <summary>Everything a person has to do something about: <see cref="Review"/> and <see cref="Failed"/>. The number at the menu, on the start page and over the list.</summary>
    public static readonly Expression<Func<InvoiceDocument, bool>> ToDo = i => i.ProcessingStatus == ProcessingStatus.Failed
        || (i.ProcessingStatus == ProcessingStatus.Processed && i.ReviewedDate == null && (i.NeedsReview || i.ValidationStatus == ValidationStatus.Invalid || i.DuplicateOfId != null));

    /// <summary>Queued or being processed right now.</summary>
    public static readonly Expression<Func<InvoiceDocument, bool>> Waiting = i =>
        i.ProcessingStatus == ProcessingStatus.Queued || i.ProcessingStatus == ProcessingStatus.Processing;

    /// <summary>Processed, and nobody has to look at it (any more).</summary>
    public static readonly Expression<Func<InvoiceDocument, bool>> Done = i =>
        i.ProcessingStatus == ProcessingStatus.Processed && (i.ReviewedDate != null || (!i.NeedsReview && i.ValidationStatus != ValidationStatus.Invalid && i.DuplicateOfId == null));

    /// <summary>The same file came in before, and nobody has said yet whether this one is wanted: it goes into no export that nobody ticked it for.</summary>
    public static readonly Expression<Func<InvoiceDocument, bool>> OpenDouble = i => i.DuplicateOfId != null && i.ReviewedDate == null;

    private static readonly Func<InvoiceDocument, bool> InDone = Done.Compile();

    private static readonly Func<InvoiceDocument, bool> InReview = Review.Compile();

    private static readonly Func<InvoiceDocument, bool> InOpenDoubles = OpenDouble.Compile();

    /// <summary><see cref="Review"/> for one document that is loaded already.</summary>
    public static bool IsInReview(InvoiceDocument d) => InReview(d);

    public static bool IsOpenDouble(InvoiceDocument d) => InOpenDoubles(d);

    public static bool IsDone(InvoiceDocument d) => InDone(d);
}

/// <summary>The figures of the installation: for the start page, the menu and the platform API.</summary>
public sealed record Figures(int Documents, int DocumentsLast7Days, int Review, int Failed, int Waiting, int Done, int Users, DateTime? LastBackup);

public sealed record DayCount(DateOnly Date, int Count);

public sealed record FormatCount(string Code, int Count);

/// <summary>The numbers and the lists of the start page. The pages and the platform API never touch the database for them.</summary>
public sealed class OverviewService(ImDbContext db, TimeProvider clock)
{
    public Task<bool> CanConnectAsync(CancellationToken ct = default) => db.Database.CanConnectAsync(ct);

    public async Task<Figures> FiguresAsync(CancellationToken ct = default)
    {
        var week = clock.GetUtcNow().UtcDateTime.AddDays(-7);
        return new Figures(
            await db.Invoice.CountAsync(ct),
            await db.Invoice.CountAsync(i => i.ReceivedDate >= week, ct),
            await db.Invoice.CountAsync(DocumentViews.Review, ct),
            await db.Invoice.CountAsync(DocumentViews.Failed, ct),
            await db.Invoice.CountAsync(DocumentViews.Waiting, ct),
            await db.Invoice.CountAsync(DocumentViews.Done, ct),
            await db.User.CountAsync(u => u.IsActive, ct),
            await db.BackupRun.Where(r => r.Status == BackupRunStatus.Success).MaxAsync(r => (DateTime?)r.EndDate, ct));
    }

    /// <summary>What is to do, the oldest first: files that could not be read, then documents a person should look at.</summary>
    public async Task<IReadOnlyList<InvoiceDocument>> ToDoAsync(int take, CancellationToken ct = default)
    {
        var failed = await db.Invoice.AsNoTracking().Where(DocumentViews.Failed).OrderBy(i => i.ReceivedDate).ThenBy(i => i.Id).Take(take).ToListAsync(ct);
        var review = await db.Invoice.AsNoTracking().Where(DocumentViews.Review).OrderBy(i => i.ReceivedDate).ThenBy(i => i.Id).Take(take).ToListAsync(ct);
        return [.. failed.Concat(review).Take(take)];
    }

    /// <summary>How many documents are done and still wait for something before their XRechnung can go back into the mailbox they came from.</summary>
    public Task<int> IncompleteForMailboxAsync(CancellationToken ct = default) => Automation.MailFilings.Incomplete(db).CountAsync(ct);

    /// <summary>The next document somebody should look at after this one: the oldest that is left.</summary>
    public async Task<long?> NextToReviewAsync(long after, CancellationToken ct = default)
        => await db.Invoice.Where(DocumentViews.Review).Where(i => i.Id != after).OrderBy(i => i.ReceivedDate).ThenBy(i => i.Id).Select(i => (long?)i.Id).FirstOrDefaultAsync(ct);

    /// <summary>The documents that came in last, whatever their state.</summary>
    public async Task<IReadOnlyList<InvoiceDocument>> RecentAsync(int take, CancellationToken ct = default)
        => await db.Invoice.AsNoTracking().OrderByDescending(i => i.ReceivedDate).ThenByDescending(i => i.Id).Take(take).ToListAsync(ct);

    /// <summary>The documents that are waiting or being processed: a page that shows them reloads when they are done.</summary>
    public async Task<IReadOnlyList<long>> WaitingIdsAsync(CancellationToken ct = default)
        => await db.Invoice.Where(DocumentViews.Waiting).OrderBy(i => i.Id).Select(i => i.Id).Take(100).ToListAsync(ct);

    /// <summary>How many documents came in per day (the local date), for the last <paramref name="days"/> days including today.</summary>
    public async Task<IReadOnlyList<DayCount>> PerDayAsync(int days, CancellationToken ct = default)
    {
        var today = Fmt.Today(clock);
        var first = today.AddDays(1 - days);
        var since = Fmt.UtcFromLocal(first.ToDateTime(TimeOnly.MinValue));
        var received = await db.Invoice.Where(i => i.ReceivedDate >= since).Select(i => i.ReceivedDate).ToListAsync(ct);
        var perDay = received.GroupBy(d => DateOnly.FromDateTime(Fmt.Local(d))).ToDictionary(g => g.Key, g => g.Count());
        return [.. Enumerable.Range(0, days).Select(first.AddDays).Select(d => new DayCount(d, perDay.GetValueOrDefault(d)))];
    }

    /// <summary>How many documents there are of each format, the most frequent first.</summary>
    public async Task<IReadOnlyList<FormatCount>> FormatsAsync(CancellationToken ct = default)
        => [.. (await db.Invoice.Where(i => i.FormatCode != "").GroupBy(i => i.FormatCode).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct))
            .OrderByDescending(g => g.Count).ThenBy(g => g.Key, StringComparer.Ordinal).Select(g => new FormatCount(g.Key, g.Count))];
}
