using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Backup;
using InvoiceMesh.UiKit;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Admin.Backup;

/// <summary>What became of one run of a plan.</summary>
public sealed class RunModel(BackupCatalog catalog) : BackupPage
{
    public BackupRun Run { get; private set; } = null!;

    public string Duration
    {
        get
        {
            var time = Run.EndDate - Run.StartDate;
            return time.TotalMinutes < 2 ? Ui.Plural(Math.Max(1, (int)time.TotalSeconds), "Sekunde", "Sekunden") : Ui.Plural((int)time.TotalMinutes, "Minute", "Minuten");
        }
    }

    public async Task<IActionResult> OnGetAsync(long id)
    {
        if (await catalog.GetRunAsync(id, HttpContext.RequestAborted) is not { } run)
        {
            return NotFound();
        }

        Run = run;
        BackupHead("Sicherung vom " + Fmt.Moment(run.StartDate), narrow: true);
        return Page();
    }
}
