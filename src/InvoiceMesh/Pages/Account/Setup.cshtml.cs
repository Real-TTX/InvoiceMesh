using System.ComponentModel.DataAnnotations;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Account;

/// <summary>The first start: creates the first administrator. The page exists only while there is none (<see cref="SetupService"/>).</summary>
[AllowAnonymous]
public sealed class SetupModel(SetupService setup, SignInService signIn, ActivityLogger log) : PageModelBase
{
    public sealed class InputModel
    {
        [Display(Name = "Einrichtungscode")]
        public string? Code { get; set; }

        [Required(ErrorMessage = "Bitte gib deinen Namen ein.")]
        [Display(Name = "Name")]
        public string DisplayName { get; set; } = "";

        [Required(ErrorMessage = "Bitte gib eine E-Mail-Adresse ein.")]
        [EmailAddress(ErrorMessage = "Das ist keine gültige E-Mail-Adresse.")]
        [Display(Name = "E-Mail")]
        public string Email { get; set; } = "";

        [Required(ErrorMessage = "Bitte wähle ein Passwort.")]
        [Display(Name = "Passwort")]
        public string Password { get; set; } = "";

        [Required(ErrorMessage = "Bitte wiederhole das Passwort.")]
        [Display(Name = "Passwort wiederholen")]
        public string PasswordRepeat { get; set; } = "";
    }

    [BindProperty]
    public InputModel Input { get; set; } = new();

    public bool NeedsCode => SetupService.NeedsCode;

    public async Task<IActionResult> OnGetAsync()
    {
        ViewData["Title"] = "Einrichtung";
        return await setup.HasAdminAsync(HttpContext.RequestAborted) ? RedirectToPage("/Account/Login") : Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        ViewData["Title"] = "Einrichtung";
        if (await setup.HasAdminAsync(HttpContext.RequestAborted))
        {
            return RedirectToPage("/Account/Login");
        }

        // The code comes first: without it the page says nothing about the rest.
        if (!SetupService.CodeMatches(Input.Code))
        {
            ModelState.Clear();
            ModelState.AddModelError("Input.Code", "Der Einrichtungscode stimmt nicht.");
            return Page();
        }

        if (ModelState.IsValid)
        {
            if (UserService.CheckPassword(Input.Password, Input.Email) is { } problem)
            {
                ModelState.AddModelError("Input.Password", problem);
            }
            else if (Input.Password != Input.PasswordRepeat)
            {
                ModelState.AddModelError("Input.PasswordRepeat", "Die Passwörter stimmen nicht überein.");
            }
        }

        if (!ModelState.IsValid)
        {
            return Page();
        }

        if (await setup.CreateAdminAsync(Input.Email, Input.DisplayName, Input.Password, HttpContext.RequestAborted) is not { } admin)
        {
            return RedirectToPage("/Account/Login");
        }

        await signIn.StartSessionAsync(HttpContext, admin);
        await log.LogAsync("Einrichtung", "User", admin.Id, "Erster Administrator angelegt", admin);
        Flash("Willkommen! Lade deine ersten Belege hoch.");
        return RedirectToPage("/Index");
    }
}
