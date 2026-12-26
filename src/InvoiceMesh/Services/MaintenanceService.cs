using InvoiceMesh.Data;
using InvoiceMesh.Services.Documents;
using InvoiceMesh.Services.Processing;
using Microsoft.EntityFrameworkCore;

namespace InvoiceMesh.Services;

/// <summary>What was cleaned up: how many rows of each kind were removed.</summary>
public sealed record MaintenanceResult(int Sessions, int ActivityEntries, int BackupRuns, int ExpiredLinks, int SignInAttempts)
{
    public int Total => Sessions + ActivityEntries + BackupRuns + ExpiredLinks + SignInAttempts;
}

/// <summary>
/// Keeps the tables that only grow small: sessions that ended long ago, share links that ran out long ago, and the logs after a year. Runs once a day (and on request
/// on the system page). It deletes with single statements and never touches documents, their history or the definitions. Once a day the drawn pages nobody needs any more go as well.
/// </summary>
public sealed class MaintenanceService(IServiceScopeFactory scopes, ILogger<MaintenanceService> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromHours(24);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(2), stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    using var scope = scopes.CreateScope();
                    var result = await RunAsync(scope.ServiceProvider.GetRequiredService<ImDbContext>(), scope.ServiceProvider.GetRequiredService<TimeProvider>(), stoppingToken);
                    if (result.Total > 0)
                    {
                        logger.LogInformation("Maintenance removed {Total} old rows.", result.Total);
                    }

                    await scope.ServiceProvider.GetRequiredService<PreviewCache>().CleanAsync(scope.ServiceProvider.GetRequiredService<ImDbContext>(), ct: stoppingToken);
                    TempFolder.RemoveForgotten();
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(ex, "The maintenance run failed.");
                }

                await Task.Delay(Interval, stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
            // the application is stopping
        }
    }

    public static async Task<MaintenanceResult> RunAsync(ImDbContext db, TimeProvider clock, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var month = now.AddDays(-30);
        var day = now.AddDays(-1);
        var year = now.AddDays(-365);

        var sessions = await db.UserSession.Where(s => s.ExpiresDate < month || (s.RevokedDate != null && s.RevokedDate < month)).ExecuteDeleteAsync(ct);
        var activity = await db.ActivityLog.Where(a => a.OccurredDate < year).ExecuteDeleteAsync(ct);
        // A run whose file is still kept stays: by it the plan knows its own files (BackupService.ApplyRetentionAsync).
        var runs = await db.BackupRun.Where(r => r.EndDate < year && (r.PlanId == null || r.FileName == null)).ExecuteDeleteAsync(ct);
        var links = await db.ShareLink.Where(l => l.ExpiresDate < month || (l.RevokedDate != null && l.RevokedDate < month)).ExecuteDeleteAsync(ct);
        var attempts = await db.SignInAttempt.Where(a => a.LastDate < day).ExecuteDeleteAsync(ct);
        return new MaintenanceResult(sessions, activity, runs, links, attempts);
    }
}
