using InvoiceMesh.Services.Backup;
using InvoiceMesh.Storage;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Admin.Backup.Restore;

/// <summary>
/// One backup: from a target, from the safety copies, or a file of this computer. It is brought into the temporary folder, decrypted and checked there: what is no
/// backup is said beside the file. The next page asks before anything is replaced.
/// </summary>
[DisableRequestSizeLimit]
[RequestFormLimits(MultipartBodyLengthLimit = long.MaxValue)]
public sealed class OpenModel(BackupCatalog catalog, BackupService backups, ILogger<OpenModel> logger) : BackupPage
{
    [BindProperty(SupportsGet = true)]
    public long? TargetId { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? Name { get; set; }

    [BindProperty]
    public IFormFile? Upload { get; set; }

    [BindProperty]
    public string? Passphrase { get; set; }

    /// <summary>The chosen backup; null when a file is uploaded.</summary>
    public StoredBackup? Backup { get; private set; }

    public async Task<IActionResult> OnGetAsync() => await PrepareAsync() ? Page() : RedirectToPage("/Admin/Backup/Restore/Index");

    public async Task<IActionResult> OnPostAsync()
    {
        if (!await PrepareAsync())
        {
            return RedirectToPage("/Admin/Backup/Restore/Index");
        }

        if (Backup is null && Upload is not { Length: > 0 })
        {
            ModelState.AddModelError(nameof(Upload), "Bitte wähle die Datei der Sicherung.");
            return Page();
        }

        string? staged = null;
        try
        {
            await using var stream = Backup is { } backup ? await catalog.OpenAsync(backup, HttpContext.RequestAborted) : Upload!.OpenReadStream();
            staged = await backups.StageAsync(stream, Passphrase, HttpContext.RequestAborted);
            await backups.CheckAsync(backups.StagedPath(staged)!, HttpContext.RequestAborted);
            return RedirectToPage("/Admin/Backup/Restore/Confirm", new { file = staged });
        }
        catch (BackupException ex) when (staged is null)
        {
            ModelState.AddModelError(ex.IsAboutPassword ? nameof(Passphrase) : Backup is null ? nameof(Upload) : string.Empty, ex.Message);
        }
        catch (BackupException ex)
        {
            backups.DeleteStaged(backups.StagedPath(staged)!);
            ModelState.AddModelError(Backup is null ? nameof(Upload) : string.Empty, ex.Message);
        }
        catch (Exception ex) when (ex is StorageException or IOException)
        {
            logger.LogWarning(ex, "The backup could not be brought into the temporary folder.");
            ModelState.AddModelError(string.Empty, "Die Sicherung ließ sich nicht holen: " + BackupService.Reason(ex));
        }

        return Page();
    }

    private async Task<bool> PrepareAsync()
    {
        if (Name is not null)
        {
            Backup = await catalog.FindAsync(TargetId, Name, HttpContext.RequestAborted);
            if (Backup is null)
            {
                FlashError("Diese Sicherung ist nicht mehr da.");
                return false;
            }
        }

        BackupHead(Backup is null ? "Datei hochladen" : "Sicherung vom " + Services.Fmt.Moment(Backup.CreatedUtc), ("Wiederherstellen", "/Admin/Backup/Restore"), narrow: true);
        return true;
    }
}
