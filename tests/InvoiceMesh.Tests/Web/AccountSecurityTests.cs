using System.Net;
using InvoiceMesh.Configuration;
using InvoiceMesh.Services.Auth;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Logging;

namespace InvoiceMesh.Tests.Web;

/// <summary>The parts of the sign-in and of the request handling that need no database.</summary>
public sealed class AccountSecurityTests
{
    [Fact]
    public void Attempts_are_counted_per_ipv4_address_and_per_ipv6_network()
    {
        Assert.Equal("203.0.113.7", SignInGuard.AddressOf(IPAddress.Parse("203.0.113.7")));
        Assert.Equal("203.0.113.7", SignInGuard.AddressOf(IPAddress.Parse("::ffff:203.0.113.7")));
        Assert.Equal(SignInGuard.AddressOf(IPAddress.Parse("2001:db8:1:2::1")), SignInGuard.AddressOf(IPAddress.Parse("2001:db8:1:2:ffff::9")));
        Assert.NotEqual(SignInGuard.AddressOf(IPAddress.Parse("2001:db8:1:2::1")), SignInGuard.AddressOf(IPAddress.Parse("2001:db8:1:3::1")));
    }

    [Fact]
    public void Only_a_proxy_in_the_own_network_is_believed_unless_others_are_named()
    {
        static bool Trusted(string? setting, string address) => ProxySettings.Networks(setting).Any(n => n.Contains(IPAddress.Parse(address)));

        Assert.True(Trusted(null, "127.0.0.1"));
        Assert.True(Trusted(null, "172.18.0.1"));
        Assert.True(Trusted(null, "192.168.1.10"));
        Assert.False(Trusted(null, "203.0.113.7"));

        Assert.True(Trusted("203.0.113.7, 198.51.100.0/24", "203.0.113.7"));
        Assert.True(Trusted("203.0.113.7, 198.51.100.0/24", "198.51.100.200"));
        Assert.False(Trusted("203.0.113.7, 198.51.100.0/24", "192.168.1.10"));
    }

    [Fact]
    public async Task Sign_in_share_links_and_api_have_a_limit_per_minute_and_the_rest_has_none()
    {
        await using var app = await LimitedAsync(signIns: 3, shares: 4, api: 5);
        var client = app.GetTestClient();

        async Task<int> AllowedAsync(Func<HttpRequestMessage> request)
        {
            var allowed = 0;
            for (var i = 0; i < 10; i++)
            {
                allowed += (await client.SendAsync(request())).StatusCode == HttpStatusCode.OK ? 1 : 0;
            }

            return allowed;
        }

        // The four pages share one count: whoever is out at the sign-in does not go on at the second factor.
        Assert.Equal(3, await AllowedAsync(() => new HttpRequestMessage(HttpMethod.Post, "/Account/Login")));
        Assert.Equal(0, await AllowedAsync(() => new HttpRequestMessage(HttpMethod.Post, "/Account/TwoFactor")));
        Assert.Equal(0, await AllowedAsync(() => new HttpRequestMessage(HttpMethod.Post, "/Account/Setup")));
        Assert.Equal(0, await AllowedAsync(() => new HttpRequestMessage(HttpMethod.Post, "/Account/Reset")));
        Assert.Equal(10, await AllowedAsync(() => new HttpRequestMessage(HttpMethod.Get, "/Account/Login")));

        Assert.Equal(4, await AllowedAsync(() => new HttpRequestMessage(HttpMethod.Get, "/s/11111111-1111-1111-1111-111111111111")));
        Assert.Equal(10, await AllowedAsync(() => new HttpRequestMessage(HttpMethod.Get, "/s/11111111-1111-1111-1111-111111111111/page/abc/1"))); // the pictures of a long document do not use it up
        Assert.Equal(5, await AllowedAsync(() => new HttpRequestMessage(HttpMethod.Get, "/api/v1/invoices")));
        Assert.Equal(10, await AllowedAsync(() => new HttpRequestMessage(HttpMethod.Get, "/Invoices")));

        var refused = await client.GetAsync("/api/v1/invoices");
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.Equal("60", refused.Headers.GetValues("Retry-After").Single());
        Assert.Contains("\"error\"", await refused.Content.ReadAsStringAsync());
    }

    private static async Task<WebApplication> LimitedAsync(int signIns, int shares, int api)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddRequestLimits(signIns, shares, api);
        var app = builder.Build();
        app.UseRateLimiter();
        app.Run(http => http.Response.WriteAsync("ok"));
        await app.StartAsync();
        return app;
    }
}
