using System.ComponentModel.DataAnnotations;
using InvoiceMesh.Configuration;
using InvoiceMesh.Services;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Admin;

/// <summary>How people sign in, and the links that are handed on: how long they live and which address they carry.</summary>
public sealed class SecurityModel(ConfigStore config, InstanceSettings instance, ActivityLogger log, PublicUrl urls) : PageModelBase
{
    public sealed class InputModel
    {
        [Range(1, 365, ErrorMessage = "Bitte gib 1 bis 365 Tage ein.")]
        public int SessionDays { get; set; } = 14;

        public bool RequireTotpForAdmins { get; set; }

        [Range(1, 365, ErrorMessage = "Bitte gib 1 bis 365 Tage ein.")]
        public int ShareLinkDays { get; set; } = 14;

        public string? PublicUrl { get; set; }
    }

    [BindProperty]
    public InputModel Input { get; set; } = new();

    /// <summary>The address that is used while the field is empty.</summary>
    public string CurrentBase => urls.Absolute("/").TrimEnd('/');

    /// <summary>The variable that sets the address, or null when it can be changed here.</summary>
    public string? AddressVariable => instance.PublicUrlVariable;

    public void OnGet()
    {
        Prepare();
        var s = config.Current.Security;
        Input = new InputModel { SessionDays = s.SessionDays, RequireTotpForAdmins = s.RequireTotpForAdmins, ShareLinkDays = s.ShareLinkDays, PublicUrl = instance.PublicUrl };
    }

    public async Task<IActionResult> OnPostAsync()
    {
        Prepare();
        if (AddressVariable is not null)
        {
            // The field is shown and not sent: the address of the deployment stays.
            Input.PublicUrl = instance.PublicUrl;
        }
        else if (!InstanceSettings.IsAddress(Input.PublicUrl))
        {
            ModelState.AddModelError("Input.PublicUrl", "Bitte gib die ganze Adresse ein, mit https:// am Anfang.");
        }

        if (!ModelState.IsValid)
        {
            return Page();
        }

        config.Update(c =>
        {
            c.Security.SessionDays = Input.SessionDays;
            c.Security.RequireTotpForAdmins = Input.RequireTotpForAdmins;
            c.Security.ShareLinkDays = Input.ShareLinkDays;
        });
        instance.SetPublicUrl(Input.PublicUrl);
        await log.LogAsync("Sicherheitseinstellungen geändert", "Security");
        Flash("Gespeichert.");
        return RedirectToPage();
    }

    private void Prepare()
    {
        Head("Sicherheit", null, ("Einstellungen", null), ("Sicherheit", null));
        ViewData["Width"] = "narrow";
    }
}
