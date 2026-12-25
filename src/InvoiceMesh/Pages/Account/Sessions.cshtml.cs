using InvoiceMesh.Data;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Auth;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Account;

/// <summary>The devices the person is signed in with.</summary>
public sealed class SessionsModel(UserService users, ICurrentUser current, SessionService sessions, SignInService signIn) : AccountPage(users, current)
{
    protected override string TabKey => "sessions";

    public IReadOnlyList<DeviceSession> Sessions { get; private set; } = [];

    public async Task OnGetAsync()
    {
        await LoadAsync();
        Sessions = await sessions.ListAsync(Me.Id, ThisSession, HttpContext.RequestAborted);
    }

    public async Task<IActionResult> OnPostEndAsync(long id)
    {
        await LoadAsync();
        if (await sessions.EndAsync(Me.Id, id, HttpContext.RequestAborted))
        {
            Flash("Das Gerät ist abgemeldet.");
        }

        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostEndOthersAsync()
    {
        await LoadAsync();
        await signIn.EndAllSessionsAsync(Me.Id, ThisSession, HttpContext.RequestAborted);
        Flash("Alle anderen Geräte sind abgemeldet.");
        return RedirectToPage();
    }
}
