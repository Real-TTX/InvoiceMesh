using InvoiceMesh.Configuration;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Storage;
using InvoiceMesh.UiKit;
using Microsoft.EntityFrameworkCore;

namespace InvoiceMesh.Services.Backup;

/// <summary>Whether the backups run by themselves, in one word for the overview, the dashboard and the platform.</summary>
public enum BackupState
{
    /// <summary>No target or no active plan: nothing is backed up by itself.</summary>
    NotSetUp,
    Paused,
    /// <summary>Set up, and has not run yet.</summary>
    Waiting,
    Failed,
    /// <summary>The last backup is made, but files are missing in it.</summary>
    Incomplete,
    Good,
}

/// <param name="LastGood">The end of the last whole backup.</param>
/// <param name="LastRun">The last run, whatever became of it.</param>
/// <param name="NextRun">When the next plan runs; null while the plans are paused.</param>
public sealed record BackupSummary(BackupState State, DateTime? LastGood, BackupRun? LastRun, DateTime? NextRun, int ActivePlans, int Targets);

/// <summary>A backup that lies somewhere: at a target, or in the folder of the safety copies (<see cref="TargetId"/> null).</summary>
public sealed record StoredBackup(long? TargetId, string Place, string Name, DateTime CreatedUtc, long Size)
{
    /// <summary>The name of the plan that made it, when this installation remembers the run.</summary>
    public string? Plan { get; init; }

    public bool IsEncrypted => BackupNames.IsEncrypted(Name);

    /// <summary>The plan, as it is called or as the file name writes it; the pages show it instead of the file name.</summary>
    public string Label => TargetId is null ? "Vor einer Wiederherstellung" : Plan ?? BackupNames.LabelOf(Name) ?? Name;
}

/// <summary>The backups of all places, and the places that did not answer (with the reason).</summary>
public sealed record BackupShelf(IReadOnlyList<StoredBackup> Backups, IReadOnlyList<(string Place, string Reason)> Unreachable);

/// <summary>The plans, the targets, the runs, and the backups that exist: what the pages show and change. Making and restoring is <see cref="BackupService"/>.</summary>
public sealed class BackupCatalog(ImDbContext db, ConfigStore config, SecretProtector secrets, BackupStoreFactory stores, TimeProvider clock, IServiceScopeFactory scopes, ILogger<BackupCatalog> logger)
{
    /// <summary>A NAS that is switched off must not keep a page waiting.</summary>
    private static readonly TimeSpan ListPatience = TimeSpan.FromSeconds(10);

    private string SafetyFolder => Path.Combine(config.DataDir, "backups", BackupService.SafetyFolderName);

    // ------------------------------------------------------------------------------------------------ the overview

    public async Task<BackupSummary> SummaryAsync(CancellationToken ct = default)
    {
        var plans = await db.BackupPlan.AsNoTracking().Where(p => p.IsEnabled).ToListAsync(ct);
        var last = await db.BackupRun.AsNoTracking().OrderByDescending(r => r.StartDate).FirstOrDefaultAsync(ct);
        var good = await db.BackupRun.Where(r => r.Status == BackupRunStatus.Success).MaxAsync(r => (DateTime?)r.EndDate, ct);
        var enabled = config.Current.Backup.Enabled;
        var state = plans.Count == 0 ? BackupState.NotSetUp
            : !enabled ? BackupState.Paused
            : last?.Status switch
            {
                null => BackupState.Waiting,
                BackupRunStatus.Failed => BackupState.Failed,
                BackupRunStatus.Warning => BackupState.Incomplete,
                _ => BackupState.Good,
            };
        return new BackupSummary(state, good, last, enabled ? plans.Min(p => p.NextRunDate) : null, plans.Count, await db.BackupTarget.CountAsync(ct));
    }

    public IQueryable<BackupRun> Runs() => db.BackupRun.AsNoTracking();

    public Task<BackupRun?> GetRunAsync(long id, CancellationToken ct = default) => db.BackupRun.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);

    // ------------------------------------------------------------------------------------------------ plans

    public IQueryable<BackupPlan> Plans() => db.BackupPlan.AsNoTracking().Include(p => p.Target);

    public static IQueryable<BackupPlan> SearchPlans(IQueryable<BackupPlan> query, string text) => query.Where(p => EF.Functions.ILike(p.Name, Like.Contains(text)));

    public Task<BackupPlan?> GetPlanAsync(long id, CancellationToken ct = default) => db.BackupPlan.Include(p => p.Target).FirstOrDefaultAsync(p => p.Id == id, ct);

    /// <summary>Another plan writes to the same target under this name: their files could not be told apart.</summary>
    public async Task<bool> IsNameTakenAsync(string name, long targetId, long? planId, CancellationToken ct = default)
        => (await db.BackupPlan.Where(p => p.TargetId == targetId && p.Id != planId).Select(p => p.Name).ToListAsync(ct)).Exists(n => BackupNames.Slug(n) == BackupNames.Slug(name));

    /// <summary>The name a new plan gets when nobody chooses one: "Jede Nacht", then "Jede Nacht 2".</summary>
    public async Task<string> SuggestNameAsync(string name, CancellationToken ct = default)
    {
        var taken = await db.BackupPlan.Select(p => p.Name).ToListAsync(ct);
        return Enumerable.Range(1, taken.Count + 1).Select(i => i == 1 ? name : $"{name} {i}").First(n => !taken.Exists(t => BackupNames.Slug(t) == BackupNames.Slug(n)));
    }

    /// <summary>Saves a plan and works out when it runs next.</summary>
    /// <param name="passphrase">Null: as it is; empty: the backups are not encrypted (any more); a text: the new password.</param>
    public async Task SavePlanAsync(BackupPlan plan, string? passphrase, CancellationToken ct = default)
    {
        if (passphrase is not null)
        {
            plan.PassphraseProtected = passphrase.Length == 0 ? null : secrets.Protect(passphrase);
        }

        plan.NextRunDate = BackupSchedule.Next(plan, clock.GetUtcNow().UtcDateTime, Fmt.Zone);
        plan.FailedAttempts = 0;
        if (plan.Id == 0)
        {
            db.BackupPlan.Add(plan);
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task DeletePlanAsync(BackupPlan plan, CancellationToken ct = default)
    {
        db.BackupPlan.Remove(plan);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Runs plans now, one after the other, in the background (many files take a while). Each result is a run like every other.
    /// The next page shows that it runs, so the answer waits a moment until it does.
    /// </summary>
    public async Task StartAsync(params long[] planIds)
    {
        _ = Task.Run(async () =>
        {
            foreach (var id in planIds)
            {
                using var scope = scopes.CreateScope();
                try
                {
                    if (await scope.ServiceProvider.GetRequiredService<BackupCatalog>().GetPlanAsync(id) is { } plan)
                    {
                        await scope.ServiceProvider.GetRequiredService<BackupService>().RunPlanAsync(plan, manual: true);
                    }
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "The backup plan {Plan} could not be started.", id);
                }
            }
        });
        for (var i = 0; i < 20 && !BackupService.IsBusy; i++)
        {
            await Task.Delay(50);
        }
    }

    /// <summary>The plans that run by themselves.</summary>
    public Task<long[]> ActivePlanIdsAsync(CancellationToken ct = default) => db.BackupPlan.Where(p => p.IsEnabled).OrderBy(p => p.Id).Select(p => p.Id).ToArrayAsync(ct);

    // ------------------------------------------------------------------------------------------------ targets

    public IQueryable<BackupTarget> Targets() => db.BackupTarget.AsNoTracking();

    public static IQueryable<BackupTarget> SearchTargets(IQueryable<BackupTarget> query, string text)
    {
        var like = Like.Contains(text);
        return query.Where(t => EF.Functions.ILike(t.Name, like) || EF.Functions.ILike(t.Path, like) || EF.Functions.ILike(t.Host ?? "", like));
    }

    public Task<BackupTarget?> GetTargetAsync(long id, CancellationToken ct = default) => db.BackupTarget.FirstOrDefaultAsync(t => t.Id == id, ct);

    public async Task SaveTargetAsync(BackupTarget target, CancellationToken ct = default)
    {
        if (target.Id == 0)
        {
            db.BackupTarget.Add(target);
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>Deletes a target. Returns why not (a plan uses it), or null.</summary>
    public async Task<string?> DeleteTargetAsync(BackupTarget target, CancellationToken ct = default)
    {
        if (await db.BackupPlan.Where(p => p.TargetId == target.Id).Select(p => p.Name).FirstOrDefaultAsync(ct) is { } plan)
        {
            return $"Der Plan „{plan}“ sichert hierher. Gib ihm zuerst ein anderes Ziel.";
        }

        db.BackupTarget.Remove(target);
        await db.SaveChangesAsync(ct);
        return null;
    }

    /// <summary>Tries a target: writes a small file there and removes it.</summary>
    public async Task<(bool Ok, string Message)> CheckTargetAsync(BackupTarget target, CancellationToken ct = default)
    {
        try
        {
            return await stores.Create(target).CheckAsync(ct);
        }
        catch (Exception ex) when (ex is StorageException or IOException)
        {
            return (false, BackupService.Reason(ex));
        }
    }

    /// <summary>Where a target is, as a person writes it.</summary>
    public static string PlaceOf(BackupTarget t) => t.Kind == BackupTargetKind.Local
        ? string.IsNullOrWhiteSpace(t.Path) ? "Datenordner, backups" : Path.IsPathRooted(t.Path) ? t.Path : $"Datenordner, {t.Path}"
        : $@"\\{t.Host}\{t.Share}\{t.Path}".TrimEnd('\\');

    // ------------------------------------------------------------------------------------------------ the backups that exist

    /// <summary>The backups at every target and the safety copies, the newest first. All places are asked at the same time.</summary>
    public async Task<BackupShelf> ShelfAsync(CancellationToken ct = default)
    {
        var targets = await db.BackupTarget.AsNoTracking().OrderBy(t => t.Name).ToListAsync(ct);
        var answers = await Task.WhenAll(targets.Select(t => ListAsync(t, ct)).Append(SafetyCopiesAsync(ct)));
        return new BackupShelf(
            await WithPlansAsync([.. answers.SelectMany(a => a.Backups).OrderByDescending(b => b.CreatedUtc)], ct),
            [.. answers.Where(a => a.Reason is not null).Select(a => (a.Place, a.Reason!))]);
    }

    private async Task<List<StoredBackup>> WithPlansAsync(List<StoredBackup> backups, CancellationToken ct)
    {
        var names = backups.Where(b => b.TargetId is not null).Select(b => b.Name).ToList();
        var runs = await db.BackupRun.AsNoTracking().Where(r => r.PlanName != null && names.Contains(r.FileName!)).Select(r => new { r.FileName, r.PlanName }).ToListAsync(ct);
        var plans = runs.DistinctBy(r => r.FileName).ToDictionary(r => r.FileName!, r => r.PlanName);
        return [.. backups.Select(b => b with { Plan = plans.GetValueOrDefault(b.Name) })];
    }

    private async Task<(string Place, IReadOnlyList<StoredBackup> Backups, string? Reason)> ListAsync(BackupTarget target, CancellationToken ct)
    {
        try
        {
            var files = await Task.Run(() => stores.Create(target).ListAsync(ct), ct).WaitAsync(ListPatience, ct);
            return (target.Name, [.. files.Select(f => new StoredBackup(target.Id, target.Name, f.Name, f.CreatedUtc, f.Size))], null);
        }
        catch (Exception ex) when (ex is StorageException or IOException or UnauthorizedAccessException or TimeoutException)
        {
            return (target.Name, [], ex is TimeoutException ? "Das Ziel antwortet nicht." : BackupService.Reason(ex));
        }
    }

    private async Task<(string Place, IReadOnlyList<StoredBackup> Backups, string? Reason)> SafetyCopiesAsync(CancellationToken ct)
    {
        var files = await new LocalBackupStore(SafetyFolder).ListAsync(ct);
        return ("Datenordner", [.. files.Select(f => new StoredBackup(null, "Datenordner", f.Name, f.CreatedUtc, f.Size))], null);
    }

    /// <summary>One backup of a place, by its name; null when it is not there.</summary>
    public async Task<StoredBackup?> FindAsync(long? targetId, string? name, CancellationToken ct = default)
    {
        if (name is null || !BackupNames.IsBackup(name))
        {
            return null;
        }

        if (targetId is not { } id)
        {
            return (await SafetyCopiesAsync(ct)).Backups.FirstOrDefault(b => b.Name == name);
        }

        return await db.BackupTarget.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id, ct) is { } target && (await ListAsync(target, ct)).Backups.FirstOrDefault(b => b.Name == name) is { } found
            ? (await WithPlansAsync([found], ct))[0]
            : null;
    }

    public async Task<Stream> OpenAsync(StoredBackup backup, CancellationToken ct = default)
    {
        IBackupStore store = backup.TargetId is { } id
            ? stores.Create(await db.BackupTarget.AsNoTracking().FirstAsync(t => t.Id == id, ct))
            : new LocalBackupStore(SafetyFolder);
        return await store.OpenReadAsync(backup.Name, ct);
    }

    // ------------------------------------------------------------------------------------------------ words

    public static string Of(BackupScope scope) => scope == BackupScope.SystemOnly ? "Ohne Belegdateien" : "Alles";

    public static string Of(BackupState state) => state switch
    {
        BackupState.NotSetUp => "Nicht eingerichtet",
        BackupState.Paused => "Angehalten",
        BackupState.Waiting => "Noch nicht gelaufen",
        BackupState.Failed => "Fehlgeschlagen",
        BackupState.Incomplete => "Mit Fehlern",
        _ => "In Ordnung",
    };

    public static Microsoft.AspNetCore.Html.IHtmlContent Pill(BackupRunStatus status) => status switch
    {
        BackupRunStatus.Success => Ui.Pill("Erfolgreich", "ok", "check"),
        BackupRunStatus.Warning => Ui.Pill("Mit Fehlern", "warn", "alert"),
        _ => Ui.Pill("Fehlgeschlagen", "error", "alert"),
    };
}
