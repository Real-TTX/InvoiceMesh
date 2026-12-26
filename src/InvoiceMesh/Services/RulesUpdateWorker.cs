using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace InvoiceMesh.Services;

/// <summary>
/// After an update with newer rules the documents that are there are validated with them, once at the start and beside everything else: otherwise two equal invoices would have two different
/// results, depending on when they came in. What was read and what a person confirmed stays as it is.
/// </summary>
public sealed class RulesUpdateWorker(IServiceScopeFactory scopes, ILogger<RulesUpdateWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await RunAsync(stoppingToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "The documents could not be validated with the present rules.");
        }
    }

    public async Task<int> RunAsync(CancellationToken ct = default)
    {
        List<long> ids;
        using (var scope = scopes.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ImDbContext>();
            ids = await db.Invoice.AsNoTracking()
                .Where(i => i.ProcessingStatus == ProcessingStatus.Processed && db.InvoiceValidation.Any(v => v.Id == i.CurrentValidationId && v.Rules != InvoiceService.Rules))
                .OrderByDescending(i => i.Id).Select(i => i.Id).ToListAsync(ct);
        }

        var changed = 0;
        foreach (var id in ids)
        {
            try
            {
                using var scope = scopes.CreateScope();
                changed += await scope.ServiceProvider.GetRequiredService<InvoiceService>().ValidateAgainAsync(id, ct) ? 1 : 0;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Document {Id} could not be validated with the present rules.", id);
            }
        }

        if (ids.Count > 0)
        {
            logger.LogInformation("{Count} documents validated with the present rules, {Changed} with another result.", ids.Count, changed);
        }

        return changed;
    }
}
