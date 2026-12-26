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
                    using var scope = scopes.CreateScope();
                    var finished = await scope.ServiceProvider.GetRequiredService<InvoiceService>().ProcessAsync(id, stoppingToken, recognize: lane == ProcessingLane.Scans);
                    if (!finished)
                    {
                        queue.Enqueue(id, ProcessingLane.Scans);
                        continue;
                    }

                    scope.ServiceProvider.GetRequiredService<NavCounts>().Invalidate();
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                {
                    // The database was not reachable, for instance: the next sweep finds the document and tries again.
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
                .OrderBy(i => i.Id).Select(i => new { i.Id, i.ProcessingStatus, i.FileKind, i.ProcessingAttempts }).ToListAsync(ct);
            foreach (var doc in open.Where(d => !queue.IsKnown(d.Id)))
            {
                if (doc.ProcessingStatus == ProcessingStatus.Processing && !await scope.ServiceProvider.GetRequiredService<InvoiceService>().RecoverAsync(doc.Id, ct))
                {
                    continue;
                }

                // What was cut off once goes to the lane of the scans, where it does not hold up the others if it is the reason.
                queue.Enqueue(doc.Id, doc.ProcessingAttempts > 0 ? ProcessingLane.Scans : ProcessingQueue.LaneOf(doc.FileKind));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError(ex, "The waiting documents could not be read.");
        }
    }
}
