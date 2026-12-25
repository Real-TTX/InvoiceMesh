using System.ComponentModel.DataAnnotations;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Account;

/// <summary>
/// The page behind a one-time link for a new password: an administrator made it on the page of the user, or the command <c>--reset-password</c> printed it.
/// It does not sign anybody in, so the second factor of the account is still asked for.
/// </summary>
[AllowAnonymous]
public sealed class ResetModel(UserService users, ActivityLogger log) : PageModelBase
{
    [BindProperty(SupportsGet = true)]
    public string? Token { get; set; }

    [BindProperty]
    [Required(ErrorMessage = "Bitte wähle ein Passwort.")]
    [Display(Name = "Neues Passwort")]
    public string Password { get; set; } = "";

    [BindProperty]
    [Required(ErrorMessage = "Bitte wiederhole das Passwort.")]
    [Display(Name = "Passwort wiederholen")]
    public string PasswordRepeat { get; set; } = "";

    /// <summary>The account of the link; null when the link is used, too old or unknown.</summary>
    public string? Email { get; private set; }

    public async Task OnGetAsync()
    {
        Prepare();
        Email = (await users.FindByResetTokenAsync(Token, HttpContext.RequestAborted))?.Email;
        ModelState.Clear();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        Prepare();
        if (await users.FindByResetTokenAsync(Token, HttpContext.RequestAborted) is not { } user)
        {
            return Page();
        }

        Email = user.Email;
        if (ModelState.IsValid)
        {
            if (UserService.CheckPassword(Password, user.Email) is { } problem)
            {
                ModelState.AddModelError(nameof(Password), problem);
            }
            else if (Password != PasswordRepeat)
            {
                ModelState.AddModelError(nameof(PasswordRepeat), "Die Passwörter stimmen nicht überein.");
            }
        }

        if (!ModelState.IsValid)
        {
            return Page();
        }

        if (!await users.UseResetTokenAsync(user, Token!, Password, HttpContext.RequestAborted))
        {
            Email = null;
            return Page();
        }

        await log.LogAsync("Passwort über Einmal-Link gesetzt", "User", user.Id, user.Email, user);
        Flash("Das Passwort ist gespeichert. Melde dich jetzt damit an.");
        return LocalRedirect("/Account/Login?local=1");
    }

    private void Prepare()
    {
        ViewData["Title"] = "Neues Passwort";
        // The address holds the secret of the link: no copy of the page is kept.
        Response.Headers.CacheControl = "no-store";
    }
}
