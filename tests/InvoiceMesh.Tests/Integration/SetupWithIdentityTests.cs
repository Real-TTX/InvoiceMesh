using System.Net;
using InvoiceMesh.Data.Entities;

namespace InvoiceMesh.Tests.Integration;

/// <summary>A new installation with MatIdentity connected (as from the store of MatOS): no page may lead to the setup page before the person has signed in there.</summary>
[Collection(IntegrationCollection.Name)]
public sealed class SetupWithIdentityTests : IClassFixture<AppFixture>
{
    private const string Authority = "MATIDENTITY_AUTHORITY";
    private readonly AppFixture _app;

    public SetupWithIdentityTests(AppFixture app) => _app = app;

    [DatabaseFact]
    public async Task With_MatIdentity_the_first_visit_leads_to_its_sign_in_and_not_to_the_setup()
    {
        // Nobody answers there: what the pages do before MatIdentity is asked is enough here.
        Environment.SetEnvironmentVariable(Authority, "http://127.0.0.1:9/identity");
        try
        {
            using var client = _app.NewClient();
            foreach (var (page, back) in new[] { ("/", "/"), ("/Invoices/Upload", "/Invoices/Upload"), ("/Invoices?view=waiting", "/Invoices?view=waiting") })
            {
                var answer = await client.GetAsync(page);
                Assert.Equal(HttpStatusCode.Redirect, answer.StatusCode);
                Assert.Equal("/Account/Login?returnUrl=" + Uri.EscapeDataString(back), answer.Headers.Location!.OriginalString);
                // Signing out goes on to MatIdentity: the browser must be allowed to follow (the origin, without the path).
                Assert.Contains("form-action 'self' http://127.0.0.1:9;", string.Join(' ', answer.Headers.GetValues("Content-Security-Policy")));
            }

            // It does not answer: the setup page is the way in.
            var unreachable = await client.GetAsync("/Account/Login?returnUrl=%2F");
            Assert.Equal("/Account/Setup", AppFixture.LocationPath(unreachable));

            // Somebody who is signed in and is no administrator: the setup page, and no circle between the two.
            await _app.CreateUserAsync("ben@example.com", "Start12345", UserRole.User);
            var signIn = await AppFixture.PostFormAsync(client, "/Account/Setup", new Dictionary<string, string> { ["Input.Email"] = "ben@example.com", ["Input.Password"] = "Start12345" }, "/Account/Login");
            Assert.Equal("/", AppFixture.LocationPath(signIn));
            Assert.Equal("/Account/Setup", AppFixture.LocationPath(await client.GetAsync("/")));
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/Account/Setup")).StatusCode);
        }
        finally
        {
            Environment.SetEnvironmentVariable(Authority, null);
        }
    }
}
