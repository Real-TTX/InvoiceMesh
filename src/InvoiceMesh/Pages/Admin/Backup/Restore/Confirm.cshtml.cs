using InvoiceMesh.Services.Backup;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;

namespace InvoiceMesh.Pages.Admin.Backup.Restore;

/// <summary>Step two of a restore: the backup is checked completely, the page says what is in it, and the word has to be typed before anything is replaced.</summary>
public sealed class ConfirmModel(BackupService backups, IMemoryCache cache) : BackupPage
{
    public const string Phrase = "WIEDERHERSTELLEN";

    public sealed class InputModel
    {
        public bool Files { get; set; } = true;

        public bool Settings { get; set; }

        /// <summary>Go on without the damaged files.</summary>
        public bool WithoutDamaged { get; set; }

        public string? Confirmation { get; set; }
    }

    [BindProperty(SupportsGet = true, Name = "file")]
    public string? Staged { get; set; }

    [BindProperty]
    public InputModel Input { get; set; } = new();

    public BackupCheck Check { get; private set; } = null!;

    public BackupManifest Manifest => Check.Manifest;

    public RestoreResult? Result { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        if (!await LoadAsync())
        {
            return RedirectToPage("/Admin/Backup/Restore/Index");
        }

        // A backup of another installation moves in with its settings; at home the present ones are the ones to keep.
        Input.Settings = Check.Keys != BackupKeys.Here;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!await LoadAsync())
        {
            return RedirectToPage("/Admin/Backup/Restore/Index");
        }

        if (Check.Damaged.Count > 0 && Input is { Files: true, WithoutDamaged: false })
        {
            ModelState.AddModelError("Input.WithoutDamaged", "Nimm eine andere Sicherung, oder lass die beschädigten Dateien aus.");
        }

        if (!string.Equals(Input.Confirmation?.Trim(), Phrase, StringComparison.OrdinalIgnoreCase))
        {
            ModelState.AddModelError("Input.Confirmation", $"Bitte tippe {Phrase}.");
        }

        if (!ModelState.IsValid)
        {
            return Page();
        }

        var path = backups.StagedPath(Staged)!;
        try
        {
            // Not tied to the request: many files take longer than a proxy waits, and a closed tab must not stop it half way.
            Result = await backups.RestoreAsync(path, new RestoreOptions(Input.Files, Input.Settings, Input.WithoutDamaged), CancellationToken.None);
            backups.DeleteStaged(path);
        }
        catch (BackupException ex)
        {
            // The backup stays where it is: the person can change the choice, or try again.
            ModelState.AddModelError(string.Empty, ex.Message);
        }

        return Page();
    }

    public IActionResult OnPostCancel()
    {
        if (backups.StagedPath(Staged) is { } path)
        {
            backups.DeleteStaged(path);
        }

        return RedirectToPage("/Admin/Backup/Restore/Index");
    }

    private async Task<bool> LoadAsync()
    {
        if (backups.StagedPath(Staged) is not { } path)
        {
            FlashError("Die Zeit ist abgelaufen. Bitte wähle die Sicherung noch einmal.");
            return false;
        }

        try
        {
            // Reading a large backup takes a while: the answer is kept between showing the page and sending it (the restore itself checks once more).
            Check = (await cache.GetOrCreateAsync("restore:" + Staged, entry =>
            {
                entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(2);
                return backups.CheckAsync(path, HttpContext.RequestAborted);
            }))!;
        }
        catch (BackupException ex)
        {
            FlashError(ex.Message);
            backups.DeleteStaged(path);
            return false;
        }

        BackupHead("Sicherung vom " + Services.Fmt.Moment(Manifest.CreatedUtc), ("Wiederherstellen", "/Admin/Backup/Restore"), narrow: true);
        return true;
    }
}
