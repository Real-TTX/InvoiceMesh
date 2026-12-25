using InvoiceMesh.Configuration;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Backup;
using InvoiceMesh.UiKit;
using MatUi.Razor;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace InvoiceMesh.Pages.Admin.Backup;

/// <summary>The backups at a glance: does it run by itself, when was the last one, when is the next, and what became of the runs.</summary>
public sealed class IndexModel(BackupCatalog catalog, ConfigStore config, ActivityLogger log) : BackupPage
{
    private const int PageSize = 10;

    public BackupSummary Summary { get; private set; } = null!;

    public TableModel Runs { get; private set; } = null!;

    public PagerModel Pager { get; private set; } = null!;

    public bool Running => BackupService.IsBusy;

    public async Task OnGetAsync()
    {
        BackupHead("Sicherung");
        var ct = HttpContext.RequestAborted;
        Summary = await catalog.SummaryAsync(ct);
        var total = await catalog.Runs().CountAsync(ct);
        var page = Math.Clamp(ListQuery.Page(Request), 1, Math.Max(1, (total + PageSize - 1) / PageSize));
        var runs = await catalog.Runs().OrderByDescending(r => r.StartDate).ThenByDescending(r => r.Id).Skip((page - 1) * PageSize).Take(PageSize).ToListAsync(ct);
        Pager = new PagerModel { Page = page, PageSize = PageSize, Total = total, Url = p => Url.Page("/Admin/Backup/Index", new { page = p })! };
        Runs = TableModel.Of("run-table", "Letzte Sicherungen", runs,
        [
            (new TableColumn("Zeit", Primary: true), r => Ui.NameWithSub(Fmt.Moment(r.StartDate), $"/Admin/Backup/Run?id={r.Id}", r.PlanName)),
            (new TableColumn("Ziel", HideOnPhone: true), r => Ui.Text(r.TargetName)),
            (new TableColumn("Größe", Numeric: true, HideOnPhone: true), r => Ui.Text(r.Status == BackupRunStatus.Failed ? "" : Fmt.FileSize(r.SizeBytes))),
            (new TableColumn("Ergebnis"), r => BackupCatalog.Pill(r.Status)),
        ]) with { EmptyTitle = "Noch keine Sicherung", EmptyText = "Hier steht, was aus jeder Sicherung geworden ist.", EmptyIcon = "archive" };
    }

    /// <summary>For the script of the page: it loads the page again when the backup that is running is done.</summary>
    public IActionResult OnGetState() => new JsonResult(new { busy = BackupService.IsBusy });

    /// <summary>Runs every active plan now, one after the other.</summary>
    public async Task<IActionResult> OnPostRunAsync()
    {
        if (BackupService.IsBusy)
        {
            FlashError(Busy);
            return RedirectToPage();
        }

        var plans = await catalog.ActivePlanIdsAsync(HttpContext.RequestAborted);
        if (plans.Length == 0)
        {
            FlashError("Kein Plan ist aktiv.");
            return RedirectToPage();
        }

        await catalog.StartAsync(plans);
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostToggleAsync()
    {
        var enabled = !config.Current.Backup.Enabled;
        config.Update(c => c.Backup.Enabled = enabled);
        await log.LogAsync(enabled ? "Sicherungen fortgesetzt" : "Sicherungen angehalten", "Backup");
        Flash(enabled ? "Die Pläne laufen wieder." : "Die Pläne sind angehalten.");
        return RedirectToPage();
    }
}
