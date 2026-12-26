using InvoiceMesh.UiKit;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace InvoiceMesh.Services.Processing;

/// <summary>
/// Processes the documents of the queue, one of each lane at a time. The queue lives in memory, the state in the database: after a restart, and every few minutes, what is waiting there and
/// not here is taken up, so no document stays "In Verarbeitung" for ever. A document whose processing was cut off twice is not tried a third time (see <see cref="InvoiceService.RecoverAsync"/>).
/// </summary>
public sealed class ProcessingWorker(IServiceScopeFactory scopes, ProcessingQueue queue, ILogger<ProcessingWorker> logger) : BackgroundService
{
    private static readonly TimeSpan SweepInterval = TimeSpan.FromMinutes(5);

    /// <summary>How often a document is tried again when the database fails over it, although it answers.</summary>
    private const int MaxTries = 3;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        TempFolder.RemoveForgotten();
        await SweepAsync(stoppingToken);
        await Task.WhenAll(RunLaneAsync(ProcessingLane.Quick, stoppingToken), RunLaneAsync(ProcessingLane.Scans, stoppingToken), SweepRegularlyAsync(stoppingToken));
    }

    private async Task RunLaneAsync(ProcessingLane lane, CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var id in queue.ReadAllAsync(lane, stoppingToken))
            {
                try
                {
                    if (!await ProcessAsync(id, lane, stoppingToken))
                    {
                        queue.Enqueue(id, ProcessingLane.Scans);
                        continue;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                {
                    // The next sweep finds the document and tries again.
                    logger.LogError(ex, "Processing document {Id} failed.", id);
                }

                queue.Done(id);
                GiveBackMemory();
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // the application is stopping
        }
    }

    /// <summary>
    /// One document. While the database is away nothing goes on: the document waits here and is tried again when the database answers, instead of the whole queue running past it. That
    /// counts as no attempt of the document.
    /// </summary>
    private async Task<bool> ProcessAsync(long id, ProcessingLane lane, CancellationToken ct)
    {
        for (var tries = 1; ; tries++)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var finished = await scope.ServiceProvider.GetRequiredService<InvoiceService>().ProcessAsync(id, ct, recognize: lane == ProcessingLane.Scans);
                scope.ServiceProvider.GetRequiredService<NavCounts>().Invalidate();
                return finished;
            }
            catch (Exception ex) when (DatabaseFault.IsAway(ex) && !ct.IsCancellationRequested)
            {
                if (await WaitForDatabaseAsync(ct))
                {
                    tries = 0;
                }
                else if (tries >= MaxTries)
                {
                    throw;
                }

                using var scope = scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<InvoiceService>().ReleaseAsync(id);
            }
        }
    }

    /// <summary>Comes back when the database answers. False when it did so at once: then it was not away, or only for a moment.</summary>
    private async Task<bool> WaitForDatabaseAsync(CancellationToken ct)
    {
        for (var checks = 0; ; checks++)
        {
            using (var scope = scopes.CreateScope())
            {
                if (await scope.ServiceProvider.GetRequiredService<ImDbContext>().Database.CanConnectAsync(ct))
                {
                    if (checks > 0)
                    {
                        logger.LogInformation("The database answers again.");
                    }

                    return checks > 0;
                }
            }

            if (checks == 0)
            {
                logger.LogWarning("The database does not answer: the processing waits for it.");
            }

            await Task.Delay(TimeSpan.FromSeconds(Math.Min(10, 1 + checks)), ct);
        }
    }

    /// <summary>
    /// A document with thousands of lines takes some hundred megabytes for a moment. The runtime would keep them for the next one; in a small container the reader process and the text
    /// recognition need them now.
    /// </summary>
    private static void GiveBackMemory()
    {
        if (GC.GetGCMemoryInfo().TotalCommittedBytes > 200L * 1024 * 1024)
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        }
    }

    private async Task SweepRegularlyAsync(CancellationToken stoppingToken)
    {
        try
        {
            using var timer = new PeriodicTimer(SweepInterval);
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await SweepAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // the application is stopping
        }
    }

    /// <summary>Takes up the documents the database says are waiting or in work, and nobody here knows of.</summary>
    private async Task SweepAsync(CancellationToken ct)
    {
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ImDbContext>();
            var open = await db.Invoice.AsNoTracking().Where(i => i.ProcessingStatus == ProcessingStatus.Processing || i.ProcessingStatus == ProcessingStatus.Queued)
                .OrderBy(i => i.Id).Select(i => new { i.Id, i.ProcessingStatus, i.FileKind, i.SizeBytes, i.ProcessingAttempts }).ToListAsync(ct);
            foreach (var doc in open.Where(d => !queue.IsKnown(d.Id)))
            {
                if (doc.ProcessingStatus == ProcessingStatus.Processing && !await scope.ServiceProvider.GetRequiredService<InvoiceService>().RecoverAsync(doc.Id, ct))
                {
                    continue;
                }

                // What was cut off once goes to the lane of the scans, where it does not hold up the others if it is the reason.
                queue.Enqueue(doc.Id, doc.ProcessingAttempts > 0 ? ProcessingLane.Scans : ProcessingQueue.LaneOf(doc.FileKind, doc.SizeBytes));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError(ex, "The waiting documents could not be read.");
        }
    }
}
