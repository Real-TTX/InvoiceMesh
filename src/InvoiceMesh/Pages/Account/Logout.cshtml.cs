using InvoiceMesh.Services;
using InvoiceMesh.Services.Auth;
using MatPlatform;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Account;

public sealed class LogoutModel(SignInService signIn, ActivityLogger log, MatPlatformSettings platform) : PageModelBase
{
    /// <summary>Signing out changes state, so it is a POST (with the anti-forgery token of the menu): a link from another site cannot do it.</summary>
    public IActionResult OnGet() => RedirectToPage("/Index");

    public async Task<IActionResult> OnPostAsync()
    {
        await log.LogAsync("Abmeldung");
        // After a sign-in through MatIdentity the session there ends too, then the browser comes back to the sign-in page.
        if (await signIn.EndSessionAsync(HttpContext, HttpContext.RequestAborted) is { } identityToken && platform.IdentityEnabled)
        {
            return MatIdentitySignIn.SignOutAtIdentity(HttpContext, identityToken);
        }

        return LocalRedirect(platform.IdentityEnabled ? "/Account/Login?signedOut=1" : "/Account/Login");
    }
}
