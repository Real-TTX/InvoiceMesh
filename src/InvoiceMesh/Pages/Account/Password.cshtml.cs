using System.ComponentModel.DataAnnotations;
using InvoiceMesh.Data;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Auth;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Account;

/// <summary>Changing the own password, or setting the first one for an account that came from MatIdentity. The other devices are signed out.</summary>
public sealed class PasswordModel(UserService users, ICurrentUser current, SignInService signIn, ActivityLogger log) : AccountPage(users, current)
{
    public sealed class InputModel
    {
        [Display(Name = "Aktuelles Passwort")]
        public string? Current { get; set; }

        [Required(ErrorMessage = "Bitte gib das neue Passwort ein.")]
        [Display(Name = "Neues Passwort")]
        public string New { get; set; } = "";

        [Required(ErrorMessage = "Bitte wiederhole das neue Passwort.")]
        [Display(Name = "Neues Passwort wiederholen")]
        public string Repeat { get; set; } = "";
    }

    protected override string TabKey => "password";

    [BindProperty]
    public InputModel Password { get; set; } = new();

    public bool HasPassword => Me.PasswordHash is not null;

    public Task OnGetAsync() => LoadAsync();

    public async Task<IActionResult> OnPostAsync()
    {
        await LoadAsync();
        if (UserService.CheckPassword(Password.New, Me.Email) is { } problem)
        {
            ModelState.AddModelError("Password.New", problem);
        }
        else if (Password.New != Password.Repeat)
        {
            ModelState.AddModelError("Password.Repeat", "Die Passwörter stimmen nicht überein.");
        }

        // The old password last: a typing error in the new one must not cost an attempt.
        if (ModelState.IsValid && HasPassword)
        {
            var proof = await signIn.ConfirmPasswordAsync(Me, Password.Current, HttpContext.Connection.RemoteIpAddress, HttpContext.RequestAborted);
            if (proof != CodeOutcome.Accepted)
            {
                ModelState.AddModelError("Password.Current", proof == CodeOutcome.Locked ? "Zu viele Fehlversuche. Versuche es in 15 Minuten wieder." : "Das aktuelle Passwort stimmt nicht.");
            }
        }

        if (!ModelState.IsValid)
        {
            return Page();
        }

        await Users.ChangePasswordAsync(Me, Password.New, ThisSession, HttpContext.RequestAborted);
        await log.LogAsync("Passwort geändert", "User", Me.Id, Me.Email);
        Flash("Das Passwort ist gespeichert. Andere Geräte sind abgemeldet.");
        return RedirectToPage();
    }
}
