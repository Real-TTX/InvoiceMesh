using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Backup;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Admin.Backup;

/// <summary>What became of one run of a plan.</summary>
public sealed class RunModel(BackupCatalog catalog) : BackupPage
{
    public BackupRun Run { get; private set; } = null!;

    public string Duration => (Run.EndDate - Run.StartDate) is var time && time.TotalMinutes < 2 ? $"{Math.Max(1, (int)time.TotalSeconds)} Sekunden" : $"{(int)time.TotalMinutes} Minuten";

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
