using System.ComponentModel.DataAnnotations;
using InvoiceMesh.Configuration;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Auth;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Admin;

/// <summary>How people sign in, and the links that are handed on: how long they live and which address they carry.</summary>
public sealed class SecurityModel(ConfigStore config, InstanceSettings instance, ActivityLogger log, PublicUrl urls, UserService users) : PageModelBase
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

    /// <summary>The switch was turned on by somebody who has no second factor: the page offers the way there instead of locking the person out of the settings.</summary>
    public bool OwnIsMissing { get; private set; }

    /// <summary>Whom the switch concerns; null when it is on already or everybody has one.</summary>
    public string? WhoIsAsked { get; private set; }

    public async Task OnGetAsync()
    {
        await PrepareAsync();
        var s = config.Current.Security;
        Input = new InputModel { SessionDays = s.SessionDays, RequireTotpForAdmins = s.RequireTotpForAdmins, ShareLinkDays = s.ShareLinkDays, PublicUrl = instance.PublicUrl };
    }

    public async Task<IActionResult> OnPostAsync()
    {
        await PrepareAsync();
        if (AddressVariable is not null)
        {
            // The field is shown and not sent: the address of the deployment stays.
            Input.PublicUrl = instance.PublicUrl;
        }
        else if (!InstanceSettings.IsAddress(Input.PublicUrl))
        {
            ModelState.AddModelError("Input.PublicUrl", "Bitte gib die ganze Adresse ein, mit https:// am Anfang.");
        }

        if (Input.RequireTotpForAdmins && !config.Current.Security.RequireTotpForAdmins && await RequiredSecondFactor.IsMissingAsync(HttpContext))
        {
            OwnIsMissing = true;
            ModelState.AddModelError("Input.RequireTotpForAdmins", "Richte zuerst deinen eigenen zweiten Faktor ein.");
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

    private async Task PrepareAsync()
    {
        var missing = config.Current.Security.RequireTotpForAdmins ? 0 : await users.AdminsWithoutSecondFactorAsync(HttpContext.RequestAborted);
        WhoIsAsked = missing switch { 0 => null, 1 => "Ein Administrator hat noch keinen und muss ihn dann zuerst einrichten.", _ => $"{missing} Administratoren haben noch keinen und müssen ihn dann zuerst einrichten." };

        Head("Sicherheit", null, ("Einstellungen", null), ("Sicherheit", null));
        ViewData["Width"] = "narrow";
    }
}
