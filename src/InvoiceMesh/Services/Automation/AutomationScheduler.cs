namespace InvoiceMesh.Services.Automation;

/// <summary>
/// Looks every half minute whether an intake source, a finished XRechnung for a mailbox or a planned export is due and runs it. It lives as long as the application; a failure of one tick
/// never ends it.
/// </summary>
public sealed class AutomationScheduler(IServiceScopeFactory scopes, ILogger<AutomationScheduler> logger) : BackgroundService
{
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(25), stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                await RunOnceAsync(stoppingToken);
                await Task.Delay(Tick, stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
            // the application is stopping
        }
    }

    /// <summary>The intake, the filing and the exports are on their own: when one of them fails, the others still run.</summary>
    private async Task RunOnceAsync(CancellationToken ct)
    {
        await TryAsync(services => services.GetRequiredService<IntakeService>().RunDueAsync(ct), "intake", ct);
        await TryAsync(services => services.GetRequiredService<MailFilingService>().RunDueAsync(ct), "filing", ct);
        await TryAsync(services => services.GetRequiredService<ExportPlanService>().RunDueAsync(ct), "exports", ct);
    }

    private async Task TryAsync(Func<IServiceProvider, Task> run, string what, CancellationToken ct)
    {
        try
        {
            using var scope = scopes.CreateScope();
            await run(scope.ServiceProvider);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogError(ex, "The scheduler could not run the {What}; it tries again at the next tick.", what);
        }
    }
}
