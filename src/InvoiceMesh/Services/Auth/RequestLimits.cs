using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Http.Features;

namespace InvoiceMesh.Services.Auth;

/// <summary>
/// How many requests one address may send per minute where nobody is signed in yet, or where a key instead of a person asks: the sign-in, the second factor, the
/// setup and the one-time link (posts), the share links, and the import API. Whatever is above gets 429 with <c>Retry-After</c>. The numbers can be changed with
/// <c>INVOICEMESH__Security__SignInsPerMinute</c>, <c>__SharesPerMinute</c> and <c>__ApiRequestsPerMinute</c>.
/// </summary>
public static class RequestLimits
{
    private static readonly PathString[] SignInPages = ["/Account/Login", "/Account/TwoFactor", "/Account/Setup", "/Account/Reset"];

    public static IServiceCollection AddRequestLimits(this IServiceCollection services)
        => services.AddRequestLimits(FromEnvironment("SignInsPerMinute", 10), FromEnvironment("SharesPerMinute", 60), FromEnvironment("ApiRequestsPerMinute", 120));

    public static IServiceCollection AddRequestLimits(this IServiceCollection services, int signIns, int shares, int api)
    {
        return services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.OnRejected = async (context, ct) =>
            {
                // A page gets the words of /Error; a program gets JSON like every other answer of the API.
                context.HttpContext.Response.Headers.RetryAfter = "60";
                if (context.HttpContext.Request.Path.StartsWithSegments("/api"))
                {
                    await context.HttpContext.Response.WriteAsJsonAsync(new { error = "Zu viele Anfragen. Versuche es in einer Minute wieder." }, ct);
                }
            };
            o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(http =>
            {
                var path = http.Request.Path;
                return HttpMethods.IsPost(http.Request.Method) && SignInPages.Any(p => path.StartsWithSegments(p)) ? Window(http, "signin", signIns)
                    : path.StartsWithSegments("/s", out var shared) ? IsPicture(shared) ? Window(http, "sharepicture", shares * 10) : Window(http, "share", shares)
                    : path.StartsWithSegments("/api/v1") ? Window(http, "api", api)
                    : RateLimitPartition.GetNoLimiter("none");
            });
        });
    }

    /// <summary>A drawn page of a shared document (/s/{token}/page/…): a document has many, and they are only read. In one window with the rest a long one would stay empty at the second look.</summary>
    private static bool IsPicture(PathString shared) => shared.Value?.Split('/', StringSplitOptions.RemoveEmptyEntries) is [_, "page", ..];

    /// <summary>
    /// The body of a request that nobody is signed in for: a form with a few fields, never a file. The large limit of the server is for uploads, and an anonymous
    /// visitor must not make the application read 200 MB. The import API checks its key before it reads the body, and has its own limit.
    /// </summary>
    public static IApplicationBuilder UseAnonymousBodyLimit(this IApplicationBuilder app) => app.Use((http, next) =>
    {
        if (http.User.Identity?.IsAuthenticated != true && !http.Request.Path.StartsWithSegments("/api")
            && http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
        {
            limit.MaxRequestBodySize = 1024 * 1024;
        }

        return next(http);
    });

    private static RateLimitPartition<string> Window(HttpContext http, string kind, int perMinute)
        => RateLimitPartition.GetFixedWindowLimiter(kind + ":" + SignInGuard.AddressOf(http.Connection.RemoteIpAddress),
            _ => new FixedWindowRateLimiterOptions { PermitLimit = perMinute, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });

    private static int FromEnvironment(string key, int fallback)
        => int.TryParse(Environment.GetEnvironmentVariable("INVOICEMESH__Security__" + key), out var value) && value > 0 ? value : fallback;
}
