using System.Net;
using InvoiceMesh.Services;
using Microsoft.AspNetCore.HttpOverrides;

namespace InvoiceMesh.Configuration;

/// <summary>
/// What the application believes about the address of a request. Behind a reverse proxy the proxy says who asked and over which scheme; those headers count only
/// from the networks in <c>INVOICEMESH__Server__TrustedProxies</c> (without it: the private networks, where a proxy on the same host or in the same LAN is).
/// Over the public address of the installation every request counts as https when that address is https: then the cookies are Secure and the browser is told to
/// stay on https, also when the proxy forgets to say so. A call over an address in the LAN stays as it is, or nobody could sign in there.
/// </summary>
public static class ProxySettings
{
    public const string Variable = "INVOICEMESH__Server__TrustedProxies";

    private static readonly string[] PrivateNetworks = ["127.0.0.0/8", "::1/128", "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "100.64.0.0/10", "fc00::/7", "fe80::/10"];

    /// <summary>The networks in a text of addresses and networks, separated by commas or spaces; what is neither is left out.</summary>
    public static IReadOnlyList<System.Net.IPNetwork> Networks(string? text)
    {
        var parts = (text ?? "").Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var networks = new List<System.Net.IPNetwork>();
        foreach (var part in parts.Length == 0 ? PrivateNetworks : parts)
        {
            if (System.Net.IPNetwork.TryParse(part, out var network))
            {
                networks.Add(network);
            }
            else if (IPAddress.TryParse(part, out var address))
            {
                networks.Add(new System.Net.IPNetwork(address, address.GetAddressBytes().Length * 8));
            }
        }

        return networks;
    }

    public static IServiceCollection AddTrustedProxies(this IServiceCollection services) => services.Configure<ForwardedHeadersOptions>(options =>
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;
        options.KnownProxies.Clear();
        options.KnownIPNetworks.Clear();
        foreach (var network in Networks(Environment.GetEnvironmentVariable(Variable)))
        {
            options.KnownIPNetworks.Add(network);
        }
    });

    public static IApplicationBuilder UsePublicAddress(this IApplicationBuilder app)
    {
        // A host name in a header is only of use where no public address is set; with one, a foreign name must not end up in a redirect.
        app.Use((http, next) =>
        {
            if (http.Request.Headers["X-Forwarded-Host"].ToString() is { Length: > 0 } said && PublicAddress(http) is { } address
                && !string.Equals(new HostString(said).Host, address.Host, StringComparison.OrdinalIgnoreCase))
            {
                http.Request.Headers.Remove("X-Forwarded-Host");
            }

            return next(http);
        });
        app.UseForwardedHeaders();
        return app.Use((http, next) =>
        {
            if (PublicAddress(http) is { Scheme: "https" } address && string.Equals(http.Request.Host.Host, address.Host, StringComparison.OrdinalIgnoreCase))
            {
                http.Request.Scheme = Uri.UriSchemeHttps;
                http.Response.Headers.StrictTransportSecurity = "max-age=31536000";
            }

            return next(http);
        });
    }

    private static Uri? PublicAddress(HttpContext http)
        => http.RequestServices.GetRequiredService<InstanceSettings>().PublicUrl is { } url && Uri.TryCreate(url, UriKind.Absolute, out var address) ? address : null;
}
