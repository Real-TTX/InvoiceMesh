using InvoiceMesh.Configuration;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Auth;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Account;

/// <summary>The second factor: setting up the authenticator app, new recovery codes, removing it. Changing it needs the password (or a code, for an account without one).</summary>
public sealed class SecurityModel(UserService users, ICurrentUser current, TwoFactorService twoFactor, SignInService signIn, ConfigStore config, ActivityLogger log) : AccountPage(users, current)
{
    protected override string TabKey => "security";

    public bool Enabled => Me.Totp is { IsConfirmed: true };

    public bool HasPassword => Me.PasswordHash is not null;

    /// <summary>The administration demands it, so the rest of the application waits for it (<see cref="RequiredSecondFactor"/>).</summary>
    public bool RequiredButMissing => !Enabled && Me.Role == UserRole.Admin && config.Current.Security.RequireTotpForAdmins;

    public TwoFactorEnrollment? Enrollment { get; private set; }

    /// <summary>Shown once, right after the second factor was set up or the codes were renewed.</summary>
    public IReadOnlyList<string>? RecoveryCodes { get; private set; }

    public int RemainingCodes { get; private set; }

    [BindProperty]
    public string? Code { get; set; }

    [BindProperty]
    public string? Confirm { get; set; }

    public async Task OnGetAsync()
    {
        await LoadAsync();
        await CountCodesAsync();
    }

    public async Task<IActionResult> OnPostBeginAsync()
    {
        await LoadAsync();
        if (Enabled)
        {
            return RedirectToPage();
        }

        Enrollment = await twoFactor.BeginEnrollmentAsync(Me, HttpContext.RequestAborted);
        return Page();
    }

    public async Task<IActionResult> OnPostConfirmAsync()
    {
        await LoadAsync();
        RecoveryCodes = await twoFactor.ConfirmEnrollmentAsync(Me, Code, HttpContext.RequestAborted);
        if (RecoveryCodes is null)
        {
            if (await twoFactor.PendingAsync(Me, HttpContext.RequestAborted) is not { } pending)
            {
                return RedirectToPage();
            }

            Enrollment = pending;
            ModelState.AddModelError(nameof(Code), "Der Code stimmt nicht. Prüfe die Uhrzeit deines Handys.");
            return Page();
        }

        await log.LogAsync("Zweiter Faktor eingerichtet", "User", Me.Id, Me.Email);
        return Page();
    }

    public async Task<IActionResult> OnPostNewCodesAsync()
    {
        await LoadAsync();
        if (!Enabled)
        {
            return RedirectToPage();
        }

        if (await IsOwnerAsync())
        {
            RecoveryCodes = await twoFactor.NewRecoveryCodesAsync(Me, HttpContext.RequestAborted);
            await log.LogAsync("Neue Wiederherstellungscodes", "User", Me.Id, Me.Email);
        }

        await CountCodesAsync();
        return Page();
    }

    public async Task<IActionResult> OnPostDisableAsync()
    {
        await LoadAsync();
        if (!Enabled)
        {
            return RedirectToPage();
        }

        if (!await IsOwnerAsync())
        {
            await CountCodesAsync();
            return Page();
        }

        await twoFactor.DisableAsync(Me, HttpContext.RequestAborted);
        await log.LogAsync("Zweiter Faktor entfernt", "User", Me.Id, Me.Email);
        Flash("Der zweite Faktor ist entfernt.");
        return RedirectToPage();
    }

    private async Task CountCodesAsync() => RemainingCodes = Enabled ? await twoFactor.RemainingRecoveryCodesAsync(Me, HttpContext.RequestAborted) : 0;

    /// <summary>The person at the keyboard has to prove that the account is theirs: with the password, or with a code of the app for an account without one.</summary>
    private async Task<bool> IsOwnerAsync()
    {
        var proof = HasPassword
            ? await signIn.ConfirmPasswordAsync(Me, Confirm, HttpContext.Connection.RemoteIpAddress, HttpContext.RequestAborted)
            : await twoFactor.VerifyAsync(Me, Confirm, HttpContext.RequestAborted);
        if (proof == CodeOutcome.Accepted)
        {
            return true;
        }

        ModelState.AddModelError(nameof(Confirm), proof == CodeOutcome.Locked ? "Zu viele Fehlversuche. Versuche es in 15 Minuten wieder." : HasPassword ? "Das Passwort stimmt nicht." : "Der Code stimmt nicht.");
        return false;
    }
}
