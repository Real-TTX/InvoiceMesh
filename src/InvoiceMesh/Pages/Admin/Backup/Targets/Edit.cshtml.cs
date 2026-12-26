using System.ComponentModel.DataAnnotations;
using InvoiceMesh.Configuration;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Backup;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Admin.Backup.Targets;

/// <summary>A target: a share of a NAS with its sign-in, or a folder. The password is kept protected. "Prüfen" writes and removes a small file there; saving does it by itself.</summary>
public sealed class EditModel(BackupCatalog catalog, SecretProtector secrets, ActivityLogger log) : BackupPage
{
    public sealed class InputModel
    {
        [Required(ErrorMessage = "Bitte gib dem Ziel einen Namen.")]
        [Display(Name = "Name")]
        public string Name { get; set; } = "";

        public BackupTargetKind Kind { get; set; } = BackupTargetKind.Smb;

        /// <summary>The folder inside the share.</summary>
        public string? ShareFolder { get; set; } = "InvoiceMesh";

        /// <summary>The folder on the server.</summary>
        public string? Folder { get; set; }

        public string? Host { get; set; }

        public string? Share { get; set; }

        public string? Domain { get; set; }

        public string? UserName { get; set; }

        public string? Password { get; set; }
    }

    [BindProperty(SupportsGet = true)]
    public long? Id { get; set; }

    [BindProperty]
    public InputModel Input { get; set; } = new();

    public BackupTarget? Target { get; private set; }

    /// <summary>The answer of the target: was it reached, what did it say, and was it asked while saving (then the person may save anyway).</summary>
    public (bool Ok, string Message, bool Saving)? Check { get; private set; }

    public bool HasPassword => !string.IsNullOrEmpty(Target?.PasswordProtected);

    public async Task<IActionResult> OnGetAsync()
    {
        if (!await PrepareAsync())
        {
            return NotFound();
        }

        if (Target is { } t)
        {
            var isShare = t.Kind == BackupTargetKind.Smb;
            Input = new InputModel
            {
                Name = t.Name, Kind = t.Kind, ShareFolder = isShare ? t.Path : "InvoiceMesh", Folder = isShare ? null : t.Path, Host = t.Host, Share = t.Share, Domain = t.Domain, UserName = t.UserName,
            };
        }

        return Page();
    }

    public async Task<IActionResult> OnPostAsync(bool force = false)
    {
        if (!await PrepareAsync())
        {
            return NotFound();
        }

        if (!IsComplete())
        {
            return Page();
        }

        if (!force)
        {
            var (ok, message) = await catalog.CheckTargetAsync(Probe(), HttpContext.RequestAborted);
            if (!ok)
            {
                Check = (false, message, true);
                return Page();
            }
        }

        var target = Target ?? new BackupTarget();
        Apply(target);
        await catalog.SaveTargetAsync(target, HttpContext.RequestAborted);
        await log.LogAsync("Sicherungsziel gespeichert", nameof(BackupTarget), target.Id, target.Name);
        Flash($"Das Ziel „{target.Name}“ ist gespeichert.");
        return RedirectToPage("/Admin/Backup/Targets/Index");
    }

    /// <summary>Tries what is in the form, without saving it.</summary>
    public async Task<IActionResult> OnPostTestAsync()
    {
        if (!await PrepareAsync())
        {
            return NotFound();
        }

        ModelState.Remove("Input.Name");
        if (IsComplete())
        {
            var (ok, message) = await catalog.CheckTargetAsync(Probe(), HttpContext.RequestAborted);
            Check = (ok, message, false);
        }

        return Page();
    }

    public async Task<IActionResult> OnPostDeleteAsync()
    {
        if (!await PrepareAsync() || Target is not { } target)
        {
            return RedirectToPage("/Admin/Backup/Targets/Index");
        }

        if (await catalog.DeleteTargetAsync(target, HttpContext.RequestAborted) is { } problem)
        {
            FlashError(problem);
            return RedirectToPage(new { id = Id });
        }

        await log.LogAsync("Sicherungsziel gelöscht", nameof(BackupTarget), target.Id, target.Name);
        Flash($"Das Ziel „{target.Name}“ ist gelöscht.");
        return RedirectToPage("/Admin/Backup/Targets/Index");
    }

    private bool IsComplete()
    {
        if (Input.Kind == BackupTargetKind.Smb)
        {
            if (string.IsNullOrWhiteSpace(Input.Host))
            {
                ModelState.AddModelError("Input.Host", "Bitte gib den Namen oder die Adresse des NAS an.");
            }

            if (string.IsNullOrWhiteSpace(Input.Share))
            {
                ModelState.AddModelError("Input.Share", "Bitte gib die Freigabe an.");
            }
        }

        return ModelState.IsValid;
    }

    private BackupTarget Probe()
    {
        var probe = new BackupTarget { PasswordProtected = Target?.PasswordProtected };
        Apply(probe);
        return probe;
    }

    private void Apply(BackupTarget target)
    {
        target.Name = Input.Name?.Trim() ?? "";
        target.Kind = Input.Kind;
        target.Path = ((Input.Kind == BackupTargetKind.Smb ? Input.ShareFolder : Input.Folder) ?? "").Trim();
        if (Input.Kind == BackupTargetKind.Local)
        {
            return;
        }

        target.Host = Input.Host?.Trim();
        target.Share = Input.Share?.Trim();
        target.Domain = Input.Domain?.Trim();
        target.UserName = Input.UserName?.Trim();
        if (!string.IsNullOrEmpty(Input.Password))
        {
            target.PasswordProtected = secrets.Protect(Input.Password);
        }
    }

    private async Task<bool> PrepareAsync()
    {
        if (Id is { } id)
        {
            Target = await catalog.GetTargetAsync(id, HttpContext.RequestAborted);
            if (Target is null)
            {
                return false;
            }
        }

        BackupHead(Target?.Name ?? "Neues Ziel", ("Ziele", "/Admin/Backup/Targets"), narrow: true);
        return true;
    }
}
