using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Auth;
using InvoiceMesh.UiKit;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Admin.Users;

/// <summary>One account: who it is, what it may do, and its sign-in (a link for a new password, the second factor, the lock, the devices).</summary>
public sealed class EditModel(UserService users, SignInService signIn, TwoFactorService twoFactor, PublicUrl publicUrl, ICurrentUser current, ActivityLogger log) : PageModelBase
{
    public sealed class InputModel
    {
        [Required(ErrorMessage = "Bitte gib den Namen ein.")]
        [Display(Name = "Name")]
        public string DisplayName { get; set; } = "";

        [Required(ErrorMessage = "Bitte gib die E-Mail-Adresse ein.")]
        [EmailAddress(ErrorMessage = "Das ist keine gültige E-Mail-Adresse.")]
        [Display(Name = "E-Mail")]
        public string Email { get; set; } = "";

        [Display(Name = "Telefon")]
        public string? Phone { get; set; }

        [Display(Name = "Rolle")]
        public UserRole Role { get; set; } = UserRole.User;

        public bool IsActive { get; set; } = true;

        [Display(Name = "Passwort")]
        public string? Password { get; set; }
    }

    [BindProperty(SupportsGet = true)]
    public long? Id { get; set; }

    [BindProperty]
    public InputModel Input { get; set; } = new();

    public User? Account { get; private set; }

    public bool IsMe => Account is not null && Account.Id == current.UserId;

    public bool HasTotp => Account?.Totp is { IsConfirmed: true };

    public UserSignInState Access { get; private set; } = new(0, 0, null);

    /// <summary>The one-time link that was just made: shown once, to be handed on.</summary>
    public string? ResetLink { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        if (!await LoadAsync())
        {
            return NotFound();
        }

        Fill();
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!await LoadAsync())
        {
            return NotFound();
        }

        if (ModelState.IsValid)
        {
            var before = Account?.Role;
            var saved = await users.SaveAsync(Id, new UserData(Input.DisplayName, Input.Email, Input.Phone, Input.Role, Input.IsActive, Input.Password), current.UserId, HttpContext.RequestAborted);
            if (saved.User is { } user)
            {
                await log.LogAsync(Id is null ? "Benutzer angelegt" : "Benutzer geändert", nameof(User), user.Id, before == user.Role ? user.Email : $"{user.Email} ({Labels.Of(user.Role)})");
                Flash(Id is null ? $"{user.DisplayName} ist angelegt." : $"{user.DisplayName} ist gespeichert.");
                return RedirectToPage("/Admin/Users/Index");
            }

            foreach (var (field, message) in saved.Problems)
            {
                ModelState.AddModelError("Input." + field, message);
            }
        }

        return Page();
    }

    public async Task<IActionResult> OnPostLinkAsync()
    {
        if (!await LoadAsync() || Account is null)
        {
            return NotFound();
        }

        ResetLink = publicUrl.Absolute("/Account/Reset?token=" + await users.CreateResetTokenAsync(Account, HttpContext.RequestAborted));
        await log.LogAsync("Einmal-Link für ein neues Passwort erstellt", nameof(User), Account.Id, Account.Email);
        ModelState.Clear();
        Fill();
        return Page();
    }

    public async Task<IActionResult> OnPostResetTotpAsync()
    {
        if (!await LoadAsync() || Account is null)
        {
            return NotFound();
        }

        await twoFactor.DisableAsync(Account, HttpContext.RequestAborted);
        await log.LogAsync("Zweiter Faktor entfernt", nameof(User), Account.Id, Account.Email);
        Flash("Der zweite Faktor ist entfernt.");
        return RedirectToPage(new { id = Id });
    }

    public async Task<IActionResult> OnPostEndSessionsAsync()
    {
        if (!await LoadAsync() || Account is null)
        {
            return NotFound();
        }

        // An administrator who signs out all of their own devices keeps the one in use.
        Guid? keep = IsMe && Guid.TryParse(User.FindFirstValue(AppClaims.Session), out var token) ? token : null;
        await signIn.EndAllSessionsAsync(Account.Id, keep, HttpContext.RequestAborted);
        await log.LogAsync("Geräte abgemeldet", nameof(User), Account.Id, Account.Email);
        Flash("Alle Geräte sind abgemeldet.");
        return RedirectToPage(new { id = Id });
    }

    public async Task<IActionResult> OnPostUnlockAsync()
    {
        if (!await LoadAsync() || Account is null)
        {
            return NotFound();
        }

        await users.UnlockAsync(Account, HttpContext.RequestAborted);
        await log.LogAsync("Sperre aufgehoben", nameof(User), Account.Id, Account.Email);
        Flash("Die Sperre ist aufgehoben.");
        return RedirectToPage(new { id = Id });
    }

    public async Task<IActionResult> OnPostDeleteAsync()
    {
        if (!await LoadAsync() || Account is null)
        {
            return RedirectToPage("/Admin/Users/Index");
        }

        if (await users.DeleteAsync(Account, current.UserId, HttpContext.RequestAborted) is { } problem)
        {
            FlashError(problem);
            return RedirectToPage(new { id = Id });
        }

        await log.LogAsync("Benutzer gelöscht", nameof(User), Account.Id, Account.Email);
        Flash($"{Account.DisplayName} ist gelöscht.");
        return RedirectToPage("/Admin/Users/Index");
    }

    private void Fill()
    {
        if (Account is { } a)
        {
            Input = new InputModel { DisplayName = a.DisplayName, Email = a.Email, Phone = a.Phone, Role = a.Role, IsActive = a.IsActive };
        }
    }

    private async Task<bool> LoadAsync()
    {
        if (Id is { } id)
        {
            Account = await users.GetAsync(id, HttpContext.RequestAborted);
            if (Account is null)
            {
                return false;
            }

            Access = await users.SignInStateAsync(Account, HttpContext.RequestAborted);
        }

        var title = Account?.DisplayName ?? "Neuer Benutzer";
        Head(title, null, ("Einstellungen", null), ("Benutzer", "/Admin/Users"), (title, null));
        ViewData["ActiveHref"] = "/Admin/Users";
        ViewData["Width"] = "narrow";
        return true;
    }
}
