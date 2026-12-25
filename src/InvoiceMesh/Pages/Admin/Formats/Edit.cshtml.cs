using System.ComponentModel.DataAnnotations;
using InvoiceMesh.Configuration;
using InvoiceMesh.Services;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Admin.Formats;

/// <summary>One format of the administrator: the identifier in the invoice it is recognised by, what it is called, which rules apply.</summary>
public sealed class EditModel(FormatService formats, ActivityLogger log) : PageModelBase
{
    public sealed class InputModel
    {
        [Required(ErrorMessage = "Bitte gib die Kennung ein."), StringLength(300)]
        public string Identifier { get; set; } = "";

        public bool IsPrefix { get; set; }

        [Required(ErrorMessage = "Bitte gib den Standard ein."), StringLength(100)]
        public string Standard { get; set; } = "";

        [Required(ErrorMessage = "Bitte gib das Profil ein."), StringLength(100)]
        public string Profile { get; set; } = "";

        [Required(ErrorMessage = "Bitte gib die Version ein."), StringLength(50)]
        public string Version { get; set; } = "";

        public bool En16931 { get; set; } = true;

        public bool XRechnung { get; set; }

        public bool Peppol { get; set; }

        [StringLength(500)]
        public string? Note { get; set; }
    }

    [BindProperty(SupportsGet = true)]
    public int? Index { get; set; }

    [BindProperty]
    public InputModel Input { get; set; } = new();

    public IActionResult OnGet()
    {
        if (Index is { } index)
        {
            if (formats.Get(index) is not { } c)
            {
                return NotFound();
            }

            Input = new InputModel { Identifier = c.Identifier, IsPrefix = c.IsPrefix, Standard = c.Standard, Profile = c.Profile, Version = c.Version, En16931 = c.En16931, XRechnung = c.XRechnung, Peppol = c.Peppol, Note = c.Note };
        }

        Prepare();
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        Prepare();
        if (!ModelState.IsValid)
        {
            return Page();
        }

        var entry = new CustomSpecification
        {
            Identifier = Input.Identifier.Trim(), IsPrefix = Input.IsPrefix, Standard = Input.Standard.Trim(), Profile = Input.Profile.Trim(), Version = Input.Version.Trim(),
            En16931 = Input.En16931, XRechnung = Input.XRechnung, Peppol = Input.Peppol, Note = string.IsNullOrWhiteSpace(Input.Note) ? null : Input.Note.Trim(),
        };
        formats.Save(Index, entry);
        await log.LogAsync("Format gespeichert", "Settings", null, entry.Identifier);
        Flash($"„{entry.Standard}“ ist gespeichert. Es gilt für die nächsten Belege.");
        return RedirectToPage("/Admin/Formats/Index");
    }

    public async Task<IActionResult> OnPostDeleteAsync()
    {
        if (Index is { } index && formats.Get(index) is { } entry)
        {
            formats.Delete(index);
            await log.LogAsync("Format gelöscht", "Settings", null, entry.Identifier);
            Flash($"„{entry.Standard}“ ist gelöscht.");
        }

        return RedirectToPage("/Admin/Formats/Index");
    }

    private void Prepare()
    {
        var title = Index is null ? "Neues Format" : formats.Get(Index.Value)?.Standard ?? "Format";
        Head(title, null, ("Einstellungen", null), ("Formate", "/Admin/Formats"), (title, null));
        ViewData["ActiveHref"] = "/Admin/Formats";
        ViewData["Width"] = "narrow";
    }
}
