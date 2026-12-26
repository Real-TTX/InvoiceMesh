using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Backup;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Admin.Backup;

/// <summary>A backup right now, as a download: before an update, or while there is no target yet.</summary>
public sealed class DownloadModel(BackupService backups, ActivityLogger log, TimeProvider clock, ILogger<DownloadModel> logger) : BackupPage
{
    [BindProperty]
    public BackupScope Scope { get; set; } = BackupScope.SystemAndFiles;

    [BindProperty]
    public string? Passphrase { get; set; }

    public void OnGet() => BackupHead("Sicherung herunterladen", narrow: true);

    public async Task<IActionResult> OnPostAsync()
    {
        BackupHead("Sicherung herunterladen", narrow: true);
        if (BackupService.IsBusy)
        {
            ModelState.AddModelError(string.Empty, Busy);
            return Page();
        }

        try
        {
            var made = await backups.CreateFileAsync(Scope, Passphrase, HttpContext.RequestAborted);
            var name = BackupNames.Make("manuell", clock.GetUtcNow().UtcDateTime, !string.IsNullOrEmpty(Passphrase));
            await log.LogAsync("Sicherung heruntergeladen", "Backup", null, made.Manifest.Problems.Count == 0 ? BackupCatalog.Of(Scope) : BackupService.MissingText(made.Manifest.Problems));

            // The file goes away when the download is done, however it ends.
            return File(new FileStream(made.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.DeleteOnClose | FileOptions.Asynchronous), "application/octet-stream", name);
        }
        catch (Exception ex) when (ex is IOException or Npgsql.NpgsqlException or BackupException)
        {
            logger.LogError(ex, "The backup for a download failed.");
            ModelState.AddModelError(string.Empty, "Die Sicherung ist nicht gelungen: " + BackupService.Reason(ex));
            return Page();
        }
    }
}
