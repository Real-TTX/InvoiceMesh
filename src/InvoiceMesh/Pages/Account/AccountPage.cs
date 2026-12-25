using System.Security.Claims;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Auth;
using InvoiceMesh.UiKit;

namespace InvoiceMesh.Pages.Account;

/// <summary>The pages of the own account: one head, one page per topic.</summary>
public abstract class AccountPage(UserService users, ICurrentUser current) : PageModelBase
{
    protected UserService Users { get; } = users;

    public User Me { get; private set; } = null!;

    protected abstract string TabKey { get; }

    /// <summary>The session of this browser: it stays when the others are signed out.</summary>
    protected Guid? ThisSession => Guid.TryParse(User.FindFirstValue(AppClaims.Session), out var token) ? token : null;

    protected async Task LoadAsync()
    {
        Me = await Users.GetAsync(current.UserId ?? 0, HttpContext.RequestAborted) ?? throw new InvalidOperationException("The account of this session is gone.");
        Head("Mein Konto", Me.Email);
        ViewData["Width"] = "narrow";
        ViewData["ActiveHref"] = "/Account/Profile";
        ViewData["Tabs"] = new LinkTabsModel("Bereiche des Kontos",
        [
            new("profile", "Profil", "/Account/Profile", "user"),
            new("password", "Passwort", "/Account/Password", "key"),
            new("security", "Zweiter Faktor", "/Account/Security", "shield"),
            new("sessions", "Geräte", "/Account/Sessions", "smartphone"),
        ], TabKey);
    }
}
