using System.ComponentModel.DataAnnotations;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Automation;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Admin.ApiKeys;

/// <summary>
/// A key of the API: its name, what it may do, until when. The key itself is made when the record is made and shown once, on the page that follows;
/// "Neu erzeugen" replaces it (the old one stops working at once).
/// </summary>
public sealed class EditModel(ApiKeyService keys, TimeProvider clock) : PageModelBase
{
    public sealed class InputModel
    {
        [Required(ErrorMessage = "Gib dem Schlüssel einen Namen."), StringLength(200)]
        public string Name { get; set; } = "";

        public bool CanImport { get; set; } = true;

        public bool CanRead { get; set; } = true;

        public bool IsEnabled { get; set; } = true;

        public DateOnly? ExpiresDate { get; set; }
    }

    [BindProperty(SupportsGet = true)]
    public long? Id { get; set; }

    [BindProperty]
    public InputModel Input { get; set; } = new();

    public ApiKey? Key { get; private set; }

    /// <summary>The key just made: shown once, then never again.</summary>
    [TempData]
    public string? NewKey { get; set; }

    public async Task<IActionResult> OnGetAsync()
    {
        if (!await PrepareAsync())
        {
            return NotFound();
        }

        if (Key is { } k)
        {
            Input = new InputModel { Name = k.Name, CanImport = k.CanImport, CanRead = k.CanRead, IsEnabled = k.IsEnabled, ExpiresDate = k.ExpiresDate is { } e ? DateOnly.FromDateTime(Fmt.Local(e)) : null };
        }

        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!await PrepareAsync())
        {
            return NotFound();
        }

        if (!Input.CanImport && !Input.CanRead)
        {
            ModelState.AddModelError("Input.CanImport", "Erlaube das Einliefern, das Lesen oder beides.");
        }

        if (Input.ExpiresDate is { } date && date <= Fmt.Today(clock))
        {
            ModelState.AddModelError("Input.ExpiresDate", "Das Datum liegt nicht in der Zukunft.");
        }

        if (!ModelState.IsValid)
        {
            return Page();
        }

        // valid through the whole day of the date, on the clock of the installation
        var expires = Input.ExpiresDate is { } d ? Fmt.UtcFromLocal(d.AddDays(1).ToDateTime(TimeOnly.MinValue)) : (DateTime?)null;
        if (Key is null)
        {
            var (created, plain) = await keys.CreateAsync(Input.Name, Input.CanImport, Input.CanRead, expires, HttpContext.RequestAborted);
            NewKey = plain;
            return RedirectToPage(new { id = created.Id });
        }

        await keys.SaveAsync(Key.Id, Input.Name, Input.CanImport, Input.CanRead, Input.IsEnabled, expires, HttpContext.RequestAborted);
        Flash("Gespeichert.");
        return RedirectToPage("/Admin/ApiKeys/Index");
    }

    /// <summary>Makes a new key for the record; the old one stops working at once.</summary>
    public async Task<IActionResult> OnPostRenewAsync()
    {
        if (Id is not { } id || await keys.RenewAsync(id, HttpContext.RequestAborted) is not { } plain)
        {
            return NotFound();
        }

        NewKey = plain;
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostDeleteAsync()
    {
        if (Id is { } id && await keys.FindAsync(id, HttpContext.RequestAborted) is { } key)
        {
            await keys.DeleteAsync(id, HttpContext.RequestAborted);
            Flash($"„{key.Name}“ ist gelöscht und gilt nicht mehr.");
        }

        return RedirectToPage("/Admin/ApiKeys/Index");
    }

    private async Task<bool> PrepareAsync()
    {
        if (Id is { } id)
        {
            Key = await keys.FindAsync(id, HttpContext.RequestAborted);
            if (Key is null)
            {
                return false;
            }
        }

        var title = Key is null ? "Neuer Schlüssel" : Key.Name;
        Head(title, null, ("Einstellungen", null), ("API", "/Admin/ApiKeys"), (title, null));
        ViewData["ActiveHref"] = "/Admin/ApiKeys";
        ViewData["Width"] = "narrow";
        return true;
    }
}
