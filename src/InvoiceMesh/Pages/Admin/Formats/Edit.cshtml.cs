using System.ComponentModel.DataAnnotations;
using InvoiceMesh.Configuration;
using InvoiceMesh.Services;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Admin.Formats;

/// <summary>
/// One specification identifier of the administrator: what it is, which version, which rules apply. The page is addressed by the identifier, which is there only once: when somebody else has
/// deleted the format in the meantime, nothing is changed and no other one is hit.
/// </summary>
public sealed class EditModel(ConfigStore config, ActivityLogger log) : PageModelBase
{
    public sealed class InputModel
    {
        [Required(ErrorMessage = "Bitte gib die Kennung ein."), StringLength(300, ErrorMessage = "Die Kennung ist zu lang.")]
        public string Identifier { get; set; } = "";

        public bool IsPrefix { get; set; }

        [Required(ErrorMessage = "Bitte gib den Standard an."), StringLength(100)]
        public string Standard { get; set; } = "";

        [Required(ErrorMessage = "Bitte gib das Profil an."), StringLength(100)]
        public string Profile { get; set; } = "";

        [Required(ErrorMessage = "Bitte gib die Version an."), StringLength(50)]
        public string Version { get; set; } = "";

        public bool En16931 { get; set; } = true;

        public bool XRechnung { get; set; }

        public bool Peppol { get; set; }

        [StringLength(500)]
        public string? Note { get; set; }
    }

    [BindProperty(SupportsGet = true)]
    public string? Id { get; set; }

    /// <summary>The name of the format as it is stored; "" for a new one.</summary>
    public string Name { get; private set; } = "";

    [BindProperty]
    public InputModel Input { get; set; } = new();

    private static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    private int PlaceOf(AppConfig c) => Id is null ? -1 : c.Formats.Custom.FindIndex(f => Same(f.Identifier, Id));

    /// <summary>False when the format is gone.</summary>
    private bool Prepare(out CustomSpecification? stored)
    {
        var place = PlaceOf(config.Current);
        stored = place < 0 ? null : config.Current.Formats.Custom[place];
        if (Id is not null && stored is null)
        {
            return false;
        }

        Name = stored is null ? "" : $"{stored.Standard} · {stored.Profile}";
        var title = stored is null ? "Eigenes Format" : Name;
        Head(title, "Woran InvoiceMesh das Format erkennt.", ("Formate", "/Formats"), (title, null));
        ViewData["ActiveHref"] = "/Formats";
        ViewData["Width"] = "narrow";
        return true;
    }

    public IActionResult OnGet()
    {
        if (!Prepare(out var c))
        {
            return NotFound();
        }

        if (c is not null)
        {
            Input = new InputModel { Identifier = c.Identifier, IsPrefix = c.IsPrefix, Standard = c.Standard, Profile = c.Profile, Version = c.Version, En16931 = c.En16931, XRechnung = c.XRechnung, Peppol = c.Peppol, Note = c.Note };
        }

        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!Prepare(out _))
        {
            return NotFound();
        }

        if (Input.Identifier is { } wanted && (Id is null || !Same(Id, wanted)) && config.Current.Formats.Custom.Any(c => Same(c.Identifier, wanted)))
        {
            // The first one that matches wins, so a second one with the same identifier would never be used.
            ModelState.AddModelError("Input.Identifier", "Diese Kennung hat schon ein eigenes Format.");
        }

        if (!ModelState.IsValid)
        {
            return Page();
        }

        var entry = new CustomSpecification
        {
            Identifier = Input.Identifier.Trim(), IsPrefix = Input.IsPrefix, Standard = Input.Standard.Trim(), Profile = Input.Profile.Trim(), Version = Input.Version.Trim(),
            En16931 = Input.En16931, XRechnung = Input.XRechnung, Peppol = Input.Peppol, Note = string.IsNullOrWhiteSpace(Input.Note) ? null : Input.Note.Trim(),
        };
        config.Update(c =>
        {
            if (PlaceOf(c) is >= 0 and var place)
            {
                c.Formats.Custom[place] = entry;
            }
            else
            {
                c.Formats.Custom.Add(entry);
            }
        });
        await log.LogAsync("Format gespeichert", "Settings", null, entry.Identifier);
        Flash("Gespeichert. Neue Belege werden damit erkannt.");
        return RedirectToPage("/Formats/Index");
    }

    public async Task<IActionResult> OnPostDeleteAsync()
    {
        if (Id is null || !Prepare(out var stored))
        {
            return NotFound();
        }

        config.Update(c => c.Formats.Custom.RemoveAll(f => Same(f.Identifier, Id)));
        await log.LogAsync("Format gelöscht", "Settings", null, $"{Name} ({stored!.Identifier})");
        Flash($"„{Name}“ ist gelöscht.");
        return RedirectToPage("/Formats/Index");
    }
}
