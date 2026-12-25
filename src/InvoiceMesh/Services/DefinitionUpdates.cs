using System.Threading.Channels;
using InvoiceMesh.Core.Extraction;
using InvoiceMesh.Core.Formats;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace InvoiceMesh.Services;

/// <summary>
/// How far the documents are with the fields and sources in force. It lives in memory: what is still to do stands in the database (<see cref="OutdatedDocuments"/>), so a restart loses
/// nothing but the count of what was done.
/// </summary>
public sealed class DefinitionUpdates
{
    private readonly Channel<bool> _signal = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });

    /// <summary>A pass over the documents: how many it had to change, how many it did, how many could not be changed.</summary>
    public sealed record Progress(bool IsRunning, int Total, int Done, int Failed)
    {
        public int Percent => Total == 0 ? 100 : (int)Math.Round(100.0 * (Done + Failed) / Total);
    }

    public Progress Current { get; internal set; } = new(false, 0, 0, 0);

    /// <summary>Something in force changed: the documents are looked through again. A signal during a pass starts another one after it.</summary>
    public void Signal()
    {
        // Said before the pass has counted anything: the page that comes next shows that it is under way.
        if (!Current.IsRunning)
        {
            Current = new Progress(true, 0, 0, 0);
        }

        _signal.Writer.TryWrite(true);
    }

    public IAsyncEnumerable<bool> ReadAllAsync(CancellationToken ct) => _signal.Reader.ReadAllAsync(ct);
}

/// <summary>
/// Finds the documents whose data were made with fields or sources that are not in force any more. Documents of the same versions and the same format share the answer, so the database is
/// asked once per combination and not once per document.
/// </summary>
public sealed class OutdatedDocuments(ImDbContext db)
{
    /// <summary>The ids of the documents that would get other versions now, the newest first; with <paramref name="withFailed"/> also those that could not be processed for want of a mapping.</summary>
    public async Task<List<long>> IdsAsync(long? schemaId = null, bool withFailed = false, CancellationToken ct = default)
    {
        var schemas = await db.TargetSchemaVersion.AsNoTracking().Where(v => v.State == VersionState.Active && v.TargetSchema!.UpdateState != UpdateState.Deleted)
            .Select(v => new { v.Id, v.TargetSchemaId, v.TargetSchema!.IsDefault }).ToListAsync(ct);
        if (schemas.Count == 0)
        {
            return [];
        }

        var standard = schemas.OrderByDescending(s => s.IsDefault).ThenBy(s => s.TargetSchemaId).First();
        var sets = await db.MappingSet.AsNoTracking().Where(m => m.IsEnabled).ToListAsync(ct);
        var mappings = (await db.MappingSetVersion.AsNoTracking().Where(v => v.State == VersionState.Active).Select(v => new { v.Id, v.MappingSetId, v.Number }).ToListAsync(ct))
            .GroupBy(v => v.MappingSetId).ToDictionary(g => g.Key, g => g.MaxBy(v => v.Number)!.Id);
        var owners = await db.TargetSchemaVersion.AsNoTracking().Select(v => new { v.Id, v.TargetSchemaId }).ToDictionaryAsync(v => v.Id, v => v.TargetSchemaId, ct);

        var query = db.Invoice.AsNoTracking().Where(i => i.CurrentExtractionId != null
            && (i.ProcessingStatus == ProcessingStatus.Processed || (withFailed && i.ProcessingStatus == ProcessingStatus.Failed && i.Method != nameof(ExtractionMethod.None))));
        var kinds = await query.GroupBy(i => new { i.SchemaVersionId, i.MappingVersionId, i.Syntax, i.Standard, i.Profile, i.FormatVersion }).Select(g => g.Key).ToListAsync(ct);
        var ids = new List<long>();
        foreach (var kind in kinds)
        {
            // A document stays with its schema; one whose schema was deleted, and one that never got data, belongs to the default one.
            var schema = kind.SchemaVersionId is { } was && owners.TryGetValue(was, out var owner) ? schemas.FirstOrDefault(s => s.TargetSchemaId == owner) ?? standard : standard;
            if (schemaId is not null && schema.TargetSchemaId != schemaId)
            {
                continue;
            }

            var format = FormatOf(kind.Syntax, kind.Standard, kind.Profile, kind.FormatVersion);
            var set = DefinitionService.InOrder(sets.Where(m => m.TargetSchemaId == schema.TargetSchemaId && mappings.ContainsKey(m.Id) && DefinitionService.Fits(m, format))).FirstOrDefault();
            if (set is null || (kind.SchemaVersionId == schema.Id && kind.MappingVersionId == mappings[set.Id]))
            {
                continue;
            }

            ids.AddRange(await query.Where(i => i.SchemaVersionId == kind.SchemaVersionId && i.MappingVersionId == kind.MappingVersionId && i.Syntax == kind.Syntax && i.Standard == kind.Standard
                                                && i.Profile == kind.Profile && i.FormatVersion == kind.FormatVersion).Select(i => i.Id).ToListAsync(ct));
        }

        return [.. ids.OrderDescending()];
    }

    /// <summary>The format of a document as its columns say it: enough to choose the mapping.</summary>
    public static DetectedFormat FormatOf(string? syntax, string? standard, string? profile, string? version)
        => new() { Syntax = Enum.TryParse<InvoiceSyntax>(syntax, out var known) ? known : InvoiceSyntax.None, Standard = standard, Profile = profile, Version = version };
}

/// <summary>
/// Brings the documents up to date after the fields or their sources changed, one after the other and beside the processing of new ones. It also runs once at the start: a pass the last
/// stop interrupted is finished, and nobody has to know that it was.
/// </summary>
public sealed class DefinitionUpdateWorker(IServiceScopeFactory scopes, DefinitionUpdates updates, ILogger<DefinitionUpdateWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        updates.Signal();
        await foreach (var _ in updates.ReadAllAsync(stoppingToken))
        {
            try
            {
                await RunAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "The documents could not be brought up to date.");
                updates.Current = updates.Current with { IsRunning = false };
            }
        }
    }

    private async Task RunAsync(CancellationToken ct)
    {
        List<long> ids;
        using (var scope = scopes.CreateScope())
        {
            ids = await scope.ServiceProvider.GetRequiredService<OutdatedDocuments>().IdsAsync(withFailed: true, ct: ct);
        }

        if (ids.Count == 0)
        {
            updates.Current = new DefinitionUpdates.Progress(false, 0, 0, 0);
            return;
        }

        updates.Current = new DefinitionUpdates.Progress(true, ids.Count, 0, 0);
        foreach (var id in ids)
        {
            var done = false;
            try
            {
                using var scope = scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<InvoiceService>().UpdateAsync(id, ct);
                done = true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Document {Id} could not be brought up to date.", id);
            }

            updates.Current = updates.Current with { Done = updates.Current.Done + (done ? 1 : 0), Failed = updates.Current.Failed + (done ? 0 : 1) };
        }

        updates.Current = updates.Current with { IsRunning = false };
        logger.LogInformation("{Done} documents brought up to date, {Failed} not possible.", updates.Current.Done, updates.Current.Failed);
    }
}
