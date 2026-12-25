using System.ComponentModel.DataAnnotations;
using InvoiceMesh.Platform;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Account;

/// <summary>
/// The second step: the code of the authenticator app, or with <c>?recovery=1</c> a recovery code. Only here, and only with the ticket of the first step, a session
/// is opened.
/// </summary>
[AllowAnonymous]
public sealed class TwoFactorModel(UserService users, TwoFactorService twoFactor, PasswordSignIn finish, TwoFactorTicket ticket, ActivityLogger log) : PageModelBase
{
    [BindProperty]
    [Required(ErrorMessage = "Bitte gib den Code ein.")]
    [Display(Name = "Code")]
    public string Code { get; set; } = "";

    /// <summary>The page asks for a recovery code: a text instead of six digits.</summary>
    [BindProperty(SupportsGet = true)]
    public bool Recovery { get; set; }

    public IActionResult OnGet()
    {
        ViewData["Title"] = "Zweiter Faktor";
        return ticket.Read(HttpContext) is null ? RedirectToPage("/Account/Login") : Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        ViewData["Title"] = "Zweiter Faktor";
        if (ticket.Read(HttpContext) is not var (userId, returnUrl))
        {
            FlashError("Die Zeit ist abgelaufen. Bitte melde dich noch einmal an.");
            return LocalRedirect("/Account/Login?local=1");
        }

        if (!ModelState.IsValid)
        {
            return Page();
        }

        if (await users.GetAsync(userId, HttpContext.RequestAborted) is not { IsActive: true } user)
        {
            return LocalRedirect("/Account/Login?local=1");
        }

        var outcome = await twoFactor.VerifyAsync(user, Code, HttpContext.RequestAborted);
        if (outcome != CodeOutcome.Accepted)
        {
            ModelState.AddModelError(nameof(Code), outcome == CodeOutcome.Locked ? "Zu viele Fehlversuche. Versuche es in 15 Minuten wieder." : "Der Code stimmt nicht.");
            return Page();
        }

        ticket.Clear(HttpContext);
        if (await finish.FinishAsync(HttpContext, user, HttpContext.RequestAborted))
        {
            Flash("Dein Konto ist jetzt mit MatIdentity verbunden.");
        }

        await log.LogAsync("Anmeldung mit zweitem Faktor", "User", user.Id, user.Email, user);
        return LocalRedirect(SafeReturn(returnUrl, "/"));
    }
}
