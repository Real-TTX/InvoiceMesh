using InvoiceMesh.Configuration;
using InvoiceMesh.Services;
using InvoiceMesh.Storage;
using InvoiceMesh.UiKit;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace InvoiceMesh.Pages.Admin;

/// <summary>Where the files of the documents are kept: the data folder, or a NAS. Files written earlier stay where they are and work, or are moved on request.</summary>
public sealed class StorageModel(StorageSettings storage, SystemService system, FileStoreService files, ActivityLogger log) : PageModelBase
{
    public sealed class InputModel
    {
        public StorageMode Mode { get; set; } = StorageMode.Local;

        public string? Host { get; set; }

        public string? Share { get; set; }

        public string? Folder { get; set; } = StorageSettings.DefaultFolder;

        public string? Domain { get; set; }

        public string? UserName { get; set; }

        public string? Password { get; set; }
    }

    public static readonly List<SelectListItem> Modes = [new("Im Datenordner", nameof(StorageMode.Local)), new("Auf dem NAS", nameof(StorageMode.Smb))];

    [BindProperty]
    public InputModel Input { get; set; } = new();

    public bool HasPassword => storage.HasPassword;

    public StoredFiles Stored { get; private set; } = null!;

    /// <summary>What "Prüfen" found out.</summary>
    public (bool Ok, string Message, bool Saving)? Check { get; private set; }

    /// <summary>Files that are not in the place that is chosen: they can be moved there.</summary>
    public FileCount Elsewhere => storage.Current.Mode == StorageMode.Smb ? Stored.Local : Stored.Nas;

    public bool OnNas => storage.Current.Mode == StorageMode.Smb;

    public async Task OnGetAsync()
    {
        await PrepareAsync();
        var s = storage.Current;
        Input = new InputModel { Mode = s.Mode, Host = s.Host, Share = s.Share, Folder = s.Path, Domain = s.Domain, UserName = s.UserName };
    }

    public async Task<IActionResult> OnPostAsync()
    {
        await PrepareAsync();
        if (Input.Mode == StorageMode.Local)
        {
            // What was set up for the NAS stays, ready for the next switch.
            storage.UseDataFolder();
        }
        else
        {
            if (!IsComplete(withShare: true))
            {
                return Page();
            }

            var check = await storage.CheckAsync(Nas, HttpContext.RequestAborted);
            if (!check.Ok)
            {
                Check = (false, "Nicht gespeichert: " + check.Message, false);
                return Page();
            }

            storage.UseNas(Nas);
        }

        await log.LogAsync("Speicher geändert", "Storage", null, Input.Mode == StorageMode.Smb ? $"NAS {Input.Host}/{Input.Share}" : "Datenordner");
        Flash("Gespeichert. Neue Dateien liegen ab jetzt dort.");
        return RedirectToPage();
    }

    /// <summary>Tries what is in the form, without saving it.</summary>
    public async Task<IActionResult> OnPostTestAsync()
    {
        await PrepareAsync();
        if (IsComplete(withShare: false))
        {
            var (ok, message) = await storage.CheckAsync(Nas, HttpContext.RequestAborted);
            Check = (ok, message, false);
        }

        return Page();
    }

    /// <summary>Moves the files that lie elsewhere to the place that is chosen.</summary>
    public async Task<IActionResult> OnPostMoveAsync()
    {
        try
        {
            var result = await files.MoveAllAsync(OnNas ? FileStoreService.SmbScheme : FileStoreService.LocalScheme, HttpContext.RequestAborted);
            await log.LogAsync("Dateien verschoben", "Storage", null, $"{result.Moved} verschoben, {result.Failed} Fehler");
            if (result.Failed == 0)
            {
                Flash($"{Ui.Plural(result.Moved, "Datei ist", "Dateien sind")} verschoben.");
            }
            else
            {
                FlashError($"{result.Moved} verschoben, {result.Failed} nicht: {result.FirstError}");
            }
        }
        catch (StorageException ex)
        {
            FlashError(ex.Message);
        }

        return RedirectToPage();
    }

    private NasAccess Nas => new(Input.Host?.Trim() ?? "", Input.Share?.Trim() ?? "", Input.Folder?.Trim() ?? "", Input.Domain?.Trim(), Input.UserName?.Trim(), Input.Password);

    private bool IsComplete(bool withShare)
    {
        if (string.IsNullOrWhiteSpace(Input.Host))
        {
            ModelState.AddModelError("Input.Host", "Bitte gib den Namen oder die Adresse des NAS ein.");
        }

        if (withShare && string.IsNullOrWhiteSpace(Input.Share))
        {
            ModelState.AddModelError("Input.Share", "Bitte gib die Freigabe ein.");
        }

        return ModelState.IsValid;
    }

    private async Task PrepareAsync()
    {
        Head("Speicher", null, ("Einstellungen", null), ("Speicher", null));
        ViewData["Width"] = "narrow";
        Stored = await system.GetFilesAsync(HttpContext.RequestAborted);
    }
}
