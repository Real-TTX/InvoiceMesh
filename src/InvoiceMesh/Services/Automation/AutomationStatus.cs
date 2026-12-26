using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.UiKit;
using Microsoft.EntityFrameworkCore;

namespace InvoiceMesh.Services.Automation;

/// <summary>
/// What runs by itself and needs a person: an intake, a planned export or a mailbox for finished XRechnungen that failed last, and mails and files that were set aside. Nobody sits in front of these runs, so the state
/// of the system, the start page and the lists say it. It only asks the database: the start page asks it with every visit.
/// </summary>
public sealed class AutomationStatus(ImDbContext db)
{
    /// <summary>What was set aside and nobody has said yet that it is dealt with.</summary>
    private IQueryable<IntakeItem> Open => db.IntakeItem.AsNoTracking().Where(i => i.State == IntakeState.SetAside && i.NotedDate == null);

    /// <summary>One line for the intakes, one for the mailboxes that get the finished XRechnungen back (when there are any) and one for the planned exports.</summary>
    public async Task<IReadOnlyList<SystemCheck>> ChecksAsync(CancellationToken ct = default)
        => [await IntakeAsync(ct), .. await FilingAsync(ct) is { } filing ? [filing] : Array.Empty<SystemCheck>(), await ExportsAsync(ct)];

    /// <summary>How many mails and files of each source are set aside.</summary>
    public Task<Dictionary<long, int>> SetAsideAsync(CancellationToken ct = default)
        => Open.GroupBy(i => i.IntakeSourceId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);

    /// <summary>The sources with something that was set aside.</summary>
    public IQueryable<IntakeSource> WithSetAside(IQueryable<IntakeSource> sources) => sources.Where(s => Open.Any(i => i.IntakeSourceId == s.Id));

    /// <summary>A person has dealt with what was set aside until this moment. What came later stays open: it was not on the page.</summary>
    public Task<int> NoteAsync(long sourceId, DateTime until, DateTime now, CancellationToken ct = default)
        => db.IntakeItem.Where(i => i.IntakeSourceId == sourceId && i.State == IntakeState.SetAside && i.NotedDate == null && i.SeenDate <= until)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.NotedDate, now), ct);

    private async Task<SystemCheck> IntakeAsync(CancellationToken ct)
    {
        var sources = await db.IntakeSource.AsNoTracking().Where(s => s.IsEnabled).OrderBy(s => s.Name)
            .Select(s => new { s.Id, s.Name, Failed = s.LastRunDate != null && !s.LastRunOk, s.LastStatus }).ToListAsync(ct);
        var failed = sources.Where(s => s.Failed).ToList();
        var aside = await SetAsideAsync(ct);
        var left = aside.Count == 0 ? "" : $"{Ui.Plural(aside.Values.Sum(), "Datei oder E-Mail ist", "Dateien und E-Mails sind")} beiseitegelegt.";

        SystemCheck Check(CheckLevel level, string text, string url) => new("intake", "Eingänge", level, text, url);
        return failed.Count switch
        {
            1 => Check(CheckLevel.Error, $"„{failed[0].Name}“: {failed[0].LastStatus} {left}".TrimEnd(), $"/Admin/Intake/Edit?id={failed[0].Id}"),
            > 1 => Check(CheckLevel.Error, $"{failed.Count} sind fehlgeschlagen. {left}".TrimEnd(), "/Admin/Intake?status=fehler"),
            _ when aside.Count == 1 => Check(CheckLevel.Warning, left, $"/Admin/Intake/Edit?id={aside.Keys.First()}"),
            _ when aside.Count > 1 => Check(CheckLevel.Warning, left, "/Admin/Intake?status=beiseite"),
            _ => Check(CheckLevel.Ok, sources.Count == 0 ? "Keiner holt von selbst ab." : $"{sources.Count} aktiv.", "/Admin/Intake"),
        };
    }

    /// <summary>
    /// Whether the mailboxes take the finished XRechnungen. One that cannot be reached at all is named with the intakes already. That a document waits for a person is no fault: the start page
    /// says it to everybody.
    /// </summary>
    private async Task<SystemCheck?> FilingAsync(CancellationToken ct)
    {
        var sources = await db.IntakeSource.AsNoTracking().Where(s => s.FileFolder != null).OrderBy(s => s.Name)
            .Select(s => new { s.Id, s.Name, s.FilingOk, IsNamed = s.IsEnabled && s.LastRunDate != null && !s.LastRunOk, s.FilingStatus }).ToListAsync(ct);
        if (sources.Count == 0)
        {
            return null;
        }

        var failed = sources.Where(s => !s.FilingOk && !s.IsNamed).ToList();
        var refused = failed.Count > 0 ? [] : await MailFilings.Waiting(db).Where(f => f.Attempts >= MailFilings.WorthSaying).Select(f => f.IntakeSourceId).ToListAsync(ct);
        SystemCheck Check(CheckLevel level, string text, string url) => new("filing", "Fertige XRechnungen", level, text, url);
        string One(long id) => $"/Admin/Intake/Edit?id={id}";
        return failed.Count switch
        {
            1 => Check(CheckLevel.Error, $"„{failed[0].Name}“: {failed[0].FilingStatus}", One(failed[0].Id)),
            > 1 => Check(CheckLevel.Error, $"{failed.Count} Postfächer nehmen nichts an.", "/Admin/Intake?status=ablage"),
            _ when refused.Count > 0 => Check(CheckLevel.Warning, $"{Ui.Plural(refused.Count, "XRechnung kommt", "XRechnungen kommen")} nicht ins Postfach.", refused.Distinct().Count() == 1 ? One(refused[0]) : "/Admin/Intake"),
            _ when sources.Any(s => !s.FilingOk) => Check(CheckLevel.Ok, "Warten, bis das Postfach wieder erreichbar ist.", "/Admin/Intake"),
            _ => Check(CheckLevel.Ok, "Kommen ins Postfach.", sources.Count == 1 ? One(sources[0].Id) : "/Admin/Intake"),
        };
    }

    private async Task<SystemCheck> ExportsAsync(CancellationToken ct)
    {
        var plans = await db.ExportPlan.AsNoTracking().Where(p => p.IsEnabled).OrderBy(p => p.Name)
            .Select(p => new { p.Id, p.Name, Failed = p.LastRunDate != null && !p.LastRunOk, p.LastStatus }).ToListAsync(ct);
        var failed = plans.Where(p => p.Failed).ToList();

        SystemCheck Check(CheckLevel level, string text, string url) => new("exports", "Geplante Exporte", level, text, url);
        return failed.Count switch
        {
            1 => Check(CheckLevel.Error, $"„{failed[0].Name}“: {failed[0].LastStatus}", $"/Admin/ExportPlans/Edit?id={failed[0].Id}"),
            > 1 => Check(CheckLevel.Error, $"{failed.Count} sind fehlgeschlagen.", "/Admin/ExportPlans?status=fehler"),
            _ => Check(CheckLevel.Ok, plans.Count == 0 ? "Keiner läuft von selbst." : $"{plans.Count} aktiv.", "/Admin/ExportPlans"),
        };
    }
}
