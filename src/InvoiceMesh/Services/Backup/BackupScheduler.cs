using System.Diagnostics;

namespace InvoiceMesh.Services.Backup;

/// <summary>Looks every half minute whether a plan is due and runs it. It lives as long as the application; a failure of one tick never ends it.</summary>
public sealed class BackupScheduler(IServiceScopeFactory scopes, ILogger<BackupScheduler> logger) : BackgroundService
{
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            // Older than this process: whoever wrote it is gone, and nobody comes back to it.
            Clean(Process.GetCurrentProcess().StartTime.ToUniversalTime());
            await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                await RunOnceAsync(stoppingToken);
                Clean(null);
                await Task.Delay(Tick, stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
            // the application is stopping
        }
    }

    private void Clean(DateTime? before)
    {
        try
        {
            using var scope = scopes.CreateScope();
            scope.ServiceProvider.GetRequiredService<BackupService>().CleanTemporary(before);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "The temporary files of backups could not be looked through.");
        }
    }

    private async Task RunOnceAsync(CancellationToken ct)
    {
        try
        {
            using var scope = scopes.CreateScope();
            await scope.ServiceProvider.GetRequiredService<BackupService>().RunDueAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "The backup scheduler failed; it tries again at the next tick.");
        }
    }
}
