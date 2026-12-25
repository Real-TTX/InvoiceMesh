using System.ComponentModel.DataAnnotations;
using InvoiceMesh.Platform;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Auth;
using MatPlatform;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace InvoiceMesh.Pages.Account;

/// <summary>
/// The sign-in with address and password. With MatIdentity (<c>MATIDENTITY_AUTHORITY</c>) a visit goes straight on to MatIdentity; the form here stays reachable with
/// <c>?local=1</c> (the way in when MatIdentity is down), and <c>?signedOut=1</c>, <c>?ssoError=1</c>, <c>?denied=1</c> show it too instead of signing in again at once.
/// <c>?local=1&amp;link=1</c>: the person signed in at MatIdentity has the address of an account that is not linked yet; the password of that account links it.
/// </summary>
[AllowAnonymous]
[EnableRateLimiting("signin")]
public sealed class LoginModel(SignInService signIn, PasswordSignIn finish, TwoFactorTicket ticket, SetupState setup, MatPlatformSettings platform, ActivityLogger log, ILogger<LoginModel> logger)
    : PageModelBase
{
    public sealed class InputModel
    {
        [Required(ErrorMessage = "Bitte gib deine E-Mail-Adresse ein.")]
        [EmailAddress(ErrorMessage = "Das ist keine gültige E-Mail-Adresse.")]
        [Display(Name = "E-Mail-Adresse")]
        public string Email { get; set; } = "";

        [Required(ErrorMessage = "Bitte gib dein Passwort ein.")]
        [Display(Name = "Passwort")]
        public string Password { get; set; } = "";
    }

    [BindProperty]
    public InputModel Input { get; set; } = new();

    [BindProperty(SupportsGet = true)]
    public string? ReturnUrl { get; set; }

    public bool IdentityEnabled => platform.IdentityEnabled;

    /// <summary>The account MatIdentity sent the person here to prove.</summary>
    public MatIdentityPendingLink? PendingLink { get; private set; }

    /// <summary>One sentence above the form: why it is shown although MatIdentity is connected.</summary>
    public (string Tone, string Icon, string Text)? Notice { get; private set; }

    /// <summary>Starts the sign-in at MatIdentity and comes back to <see cref="ReturnUrl"/>.</summary>
    public string IdentityUrl => string.IsNullOrEmpty(ReturnUrl) ? "/Account/Login" : "/Account/Login?returnUrl=" + Uri.EscapeDataString(ReturnUrl);

    public async Task<IActionResult> OnGetAsync()
    {
        if (User.Identity?.IsAuthenticated == true)
        {
            return LocalRedirect(Landing());
        }

        Prepare();
        var unreachable = false;
        if (IdentityEnabled && !Flag("local") && !Flag("signedOut") && !Flag("ssoError"))
        {
            try
            {
                await HttpContext.ChallengeAsync(MatIdentitySignIn.Scheme, new AuthenticationProperties { RedirectUri = Landing() });
                return new EmptyResult();
            }
            catch (InvalidOperationException ex)
            {
                logger.LogWarning(ex, "MatIdentity is not reachable, showing the local sign-in");
                unreachable = true;
            }
        }

        if (!await setup.HasAdminAsync(HttpContext.RequestServices))
        {
            return RedirectToPage("/Account/Setup");
        }

        Notice = PendingLink is { } link ? ("info", "link", $"Melde dich einmal mit dem Passwort von {link.Email} an. Danach ist das Konto mit MatIdentity verbunden.")
            : Flag("link") ? ("warning", "alert", "Die Zeit ist abgelaufen. Bitte melde dich noch einmal über MatIdentity an.")
            : Flag("denied") ? ("danger", "alert", "Dieses Konto darf InvoiceMesh nicht benutzen. Bitte frage die Administration.")
            : unreachable || Flag("ssoError") ? ("warning", "alert", "MatIdentity antwortet gerade nicht. Melde dich mit deinem Passwort an.")
            : Flag("signedOut") ? ("info", "info", "Du bist abgemeldet.")
            : null;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        Prepare();
        if (!ModelState.IsValid)
        {
            return Page();
        }

        var result = await signIn.CheckPasswordAsync(Input.Email, Input.Password, HttpContext.RequestAborted);
        switch (result.Outcome)
        {
            case SignInOutcome.SecondFactor:
                ticket.Issue(HttpContext, result.User!.Id, ReturnUrl);
                return RedirectToPage("/Account/TwoFactor");

            case SignInOutcome.Success:
                if (await finish.FinishAsync(HttpContext, result.User!, HttpContext.RequestAborted))
                {
                    Flash("Dein Konto ist jetzt mit MatIdentity verbunden.");
                }

                await log.LogAsync("Anmeldung", "User", result.User!.Id, result.User.Email);
                return LocalRedirect(Landing());

            case SignInOutcome.LockedOut:
                ModelState.AddModelError(string.Empty, "Zu viele Fehlversuche. Das Konto ist für einige Minuten gesperrt.");
                return Page();

            case SignInOutcome.Inactive:
                ModelState.AddModelError(string.Empty, "Dieses Konto ist deaktiviert. Bitte frage die Administration.");
                return Page();

            default:
                ModelState.AddModelError(string.Empty, "E-Mail-Adresse oder Passwort stimmen nicht.");
                return Page();
        }
    }

    /// <summary>Cancel: the account is not linked.</summary>
    public IActionResult OnPostCancelLink()
    {
        MatIdentityPendingLink.Clear(HttpContext);
        return LocalRedirect("/Account/Login?local=1");
    }

    private void Prepare()
    {
        ViewData["Title"] = "Anmelden";
        ViewData["ClearKept"] = true;
        PendingLink = MatIdentityPendingLink.Peek(HttpContext);
    }

    private bool Flag(string name) => Request.Query[name].ToString() is "1" or "true" or "True";

    private string Landing() => SafeReturn(ReturnUrl, "/");
}
