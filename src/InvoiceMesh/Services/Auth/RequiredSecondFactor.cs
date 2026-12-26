using System.Security.Claims;
using InvoiceMesh.Configuration;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;

namespace InvoiceMesh.Services.Auth;

/// <summary>
/// "Administratoren müssen die Zwei-Faktor-Anmeldung einrichten": while the setting is on, an administrator without an authenticator app gets no page but the one
/// that sets it up. A session of MatIdentity is let through: MatIdentity asks for its own second factor.
/// </summary>
public static class RequiredSecondFactor
{
    private const string SetUpPage = "/Account/Security";

    /// <summary>Whether the person of this request would be asked to set it up.</summary>
    public static async Task<bool> IsMissingAsync(HttpContext http) => Guid.TryParse(http.User.FindFirstValue(AppClaims.Session), out var token)
        && await http.RequestServices.GetRequiredService<SessionCache>().GetAsync(token, http.RequestServices.GetRequiredService<ImDbContext>(), http.RequestAborted)
            is { HasTotp: false, ViaIdentity: false };

    public static IApplicationBuilder UseRequiredSecondFactor(this IApplicationBuilder app) => app.Use(async (http, next) =>
    {
        if (!Allowed(http.Request.Path) && http.User.IsInRole(nameof(UserRole.Admin))
            && http.RequestServices.GetRequiredService<ConfigStore>().Current.Security.RequireTotpForAdmins
            && await IsMissingAsync(http))
        {
            if (http.Request.Path.StartsWithSegments("/api"))
            {
                await Results.Json(new { error = "Richte zuerst den zweiten Faktor ein (Mein Konto, Sicherheit)." }, statusCode: StatusCodes.Status403Forbidden).ExecuteAsync(http);
                return;
            }

            http.Response.Redirect(SetUpPage);
            return;
        }

        await next(http);
    });

    /// <summary>What an administrator still reaches: the page that sets it up, signing out, the pages for everybody, and the theme switch of the menu.</summary>
    private static bool Allowed(PathString path)
        => path.StartsWithSegments(SetUpPage) || path.StartsWithSegments("/Account/Logout") || path.StartsWithSegments("/Account/AccessDenied")
            || path.StartsWithSegments("/Error") || path.StartsWithSegments("/Offline") || path.StartsWithSegments("/s") || path.StartsWithSegments("/health")
            || path.StartsWithSegments("/api/health") || path.StartsWithSegments("/api/theme") || path.StartsWithSegments("/api/v1");
}
