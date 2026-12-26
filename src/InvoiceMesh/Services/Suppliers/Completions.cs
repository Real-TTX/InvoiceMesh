using System.Threading.Channels;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services.Automation;
using InvoiceMesh.UiKit;
using Microsoft.EntityFrameworkCore;

namespace InvoiceMesh.Services.Suppliers;

/// <summary>What has to be looked at because more is known than before: the documents of a supplier, or a single one a person confirmed.</summary>
public sealed class Completions
{
    private readonly Channel<(long? SupplierId, long? DocumentId)> _channel = Channel.CreateUnbounded<(long?, long?)>(new UnboundedChannelOptions { SingleReader = true });

    public void Add(Supplier supplier) => _channel.Writer.TryWrite((supplier.Id, null));

    public void Add(InvoiceDocument doc) => _channel.Writer.TryWrite((null, doc.Id));

    internal void AddSupplier(long id) => _channel.Writer.TryWrite((id, null));

    internal void AddDocument(long id) => _channel.Writer.TryWrite((null, id));

    internal ValueTask<(long? SupplierId, long? DocumentId)> ReadAsync(CancellationToken ct) => _channel.Reader.ReadAsync(ct);
}

/// <summary>
/// Completes the documents that were there before their supplier was known: whoever has ten invoices of one supplier enters the values at one of them. One after the other, beside everything
/// else. What a restart, a database that was away or a restored backup left undone is found again (<see cref="Supplier.IsPending"/>).
/// </summary>
public sealed class CompletionWorker(IServiceScopeFactory scopes, Completions completions, ILogger<CompletionWorker> logger) : BackgroundService
{
    private static readonly TimeSpan Look = TimeSpan.FromMinutes(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await QueuePendingAsync(isStart: true, stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            (long? SupplierId, long? DocumentId) next;
            using (var wait = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken))
            {
                wait.CancelAfter(Look);
                try
                {
                    next = await completions.ReadAsync(wait.Token);
                }
                catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
                {
                    await QueuePendingAsync(isStart: false, stoppingToken); // only while the queue is empty, so nothing is in it twice
                    continue;
                }
            }

            try
            {
                await (next.SupplierId is { } supplier ? RunAsync(supplier, stoppingToken) : TryAsync(next.DocumentId!.Value, stoppingToken));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "The documents of supplier {Id} could not be completed.", next.SupplierId);
            }
        }
    }

    /// <summary>Puts into the queue what the database says is still to do.</summary>
    /// <param name="isStart">Also the documents that were confirmed lately: they wait in memory only. Not every time: some can never be completed.</param>
    internal async Task QueuePendingAsync(bool isStart, CancellationToken ct)
    {
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ImDbContext>();
            foreach (var id in await db.Supplier.AsNoTracking().Where(s => s.IsPending).OrderBy(s => s.Id).Select(s => s.Id).ToListAsync(ct))
            {
                completions.AddSupplier(id);
            }

            if (isStart)
            {
                var lately = DateTime.UtcNow.AddDays(-7);
                foreach (var doc in await db.Invoice.AsNoTracking().Where(i => i.ProcessingStatus == ProcessingStatus.Processed && !i.XRechnungReady && i.ReviewedDate > lately).OrderBy(i => i.Id).ToListAsync(ct))
                {
                    completions.Add(doc);
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "The suppliers with something left to do could not be read.");
        }
    }

    /// <summary>
    /// The documents of a supplier that still lack something for an XRechnung, the newest first. Whether they really are of this supplier the document decides, not its name in the list: that only
    /// leaves out those with quite another one, so that not every open document has to be checked with the official rules.
    /// </summary>
    private async Task RunAsync(long supplierId, CancellationToken ct)
    {
        List<long> ids = [];
        DateTime seen;
        using (var scope = scopes.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ImDbContext>();
            if (await db.Supplier.AsNoTracking().FirstOrDefaultAsync(s => s.Id == supplierId, ct) is not { } supplier)
            {
                return;
            }

            seen = supplier.UpdateDate;
            if (supplier.FillsIn)
            {
                // One that is just being processed asked for the supplier before there was one: it is looked at as soon as its turn is over.
                var open = await db.Invoice.AsNoTracking().Where(i => (i.ProcessingStatus == ProcessingStatus.Processed || i.ProcessingStatus == ProcessingStatus.Processing) && !i.XRechnungReady)
                    .OrderByDescending(i => i.Id).Select(i => new { i.Id, i.SellerName }).ToListAsync(ct);
                ids = [.. open.Where(i => InvoiceParties.IsSameName(InvoiceParties.Plain(i.SellerName), supplier.NameKey)).Select(i => i.Id)];
            }

            ids = [.. ids.Union(await FollowersAsync(db, ct))];
        }

        var done = 0;
        foreach (var id in ids)
        {
            done += await TryAsync(id, ct) ? 1 : 0;
        }

        using (var scope = scopes.CreateScope())
        {
            // Not when something was remembered since: that has its own turn in the queue.
            await scope.ServiceProvider.GetRequiredService<ImDbContext>().Supplier.Where(s => s.Id == supplierId && s.UpdateDate == seen).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsPending, false), ct);
        }

        if (done > 0)
        {
            logger.LogInformation("{Done} of {Count} documents of supplier {Id} completed.", done, ids.Count, supplierId);
        }
    }

    /// <summary>
    /// The documents with a value the document it was taken from does not say any more: a slip of the pen is put right once, not everywhere. A unit that is still at one of its lines is still said.
    /// </summary>
    private static Task<List<long>> FollowersAsync(ImDbContext db, CancellationToken ct)
        => db.InvoiceCorrection.AsNoTracking()
            .Where(c => c.FilledFromId != null && !c.Reverted && !db.InvoiceCorrection.Any(n => n.InvoiceId == c.InvoiceId && n.Scope == c.Scope && n.Key == c.Key && n.Id > c.Id)
                && db.InvoiceCorrection.Any(s => s.InvoiceId == c.FilledFromId && s.Scope == c.Scope && !s.Ended && (s.Reverted || s.Value != c.Value)
                    && (s.Key == c.Key || (s.Key.Contains("/") && c.Key.Contains("/") && s.Key.Substring(s.Key.IndexOf("/")) == c.Key.Substring(c.Key.IndexOf("/")))) // a unit was entered at another line
                    && !db.InvoiceCorrection.Any(n => n.InvoiceId == s.InvoiceId && n.Scope == s.Scope && n.Key == s.Key && n.Id > s.Id))
                && !db.InvoiceCorrection.Any(s => s.InvoiceId == c.FilledFromId && s.Scope == c.Scope && !s.Ended && !s.Reverted && s.Value == c.Value
                    && (s.Key == c.Key || (s.Key.Contains("/") && c.Key.Contains("/") && s.Key.Substring(s.Key.IndexOf("/")) == c.Key.Substring(c.Key.IndexOf("/"))))
                    && !db.InvoiceCorrection.Any(n => n.InvoiceId == s.InvoiceId && n.Scope == s.Scope && n.Key == s.Key && n.Id > s.Id)))
            .Select(c => c.InvoiceId).Distinct().ToListAsync(ct);

    private async Task<bool> TryAsync(long documentId, CancellationToken ct)
    {
        try
        {
            using var scope = scopes.CreateScope();
            if (!await scope.ServiceProvider.GetRequiredService<InvoiceService>().CompleteAsync(documentId, ct))
            {
                return false;
            }

            scope.ServiceProvider.GetRequiredService<NavCounts>().Invalidate();
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException && Failure.OfInstallation(ex) is null)
        {
            logger.LogWarning(ex, "Document {Id} could not be completed.", documentId);
            return false;
        }
    }
}
