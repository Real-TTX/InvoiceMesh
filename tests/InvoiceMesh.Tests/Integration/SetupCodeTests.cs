using System.Net;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services.Auth;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace InvoiceMesh.Tests.Integration;

[Collection(IntegrationCollection.Name)]
public sealed class SetupCodeTests : IClassFixture<AppFixture>
{
    private readonly AppFixture _app;

    public SetupCodeTests(AppFixture app) => _app = app;

    private static Dictionary<string, string> Form(string code, string email) => new()
    {
        ["Input.Code"] = code, ["Input.DisplayName"] = "Miriam Test", ["Input.Email"] = email, ["Input.Password"] = "Projekte-2026-Test", ["Input.PasswordRepeat"] = "Projekte-2026-Test",
    };

    [DatabaseFact]
    public async Task The_setup_asks_for_the_code_of_the_environment_and_makes_exactly_one_administrator()
    {
        Environment.SetEnvironmentVariable(SetupService.CodeVariable, "code-from-the-owner");
        try
        {
            using var client = _app.NewClient();
            Assert.Contains("Einrichtungscode", await AppFixture.TextAsync(client, "/Account/Setup"));

            var refused = await AppFixture.PostFormAsync(client, "/Account/Setup", Form("guess", "stranger@example.test"));
            Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
            Assert.Contains("Der Einrichtungscode stimmt nicht.", await AppFixture.TextAsync(refused));
            Assert.Equal(0, await AdminsAsync());

            // Several visitors with the right code at the same moment: one of them becomes the administrator.
            var clients = Enumerable.Range(0, 6).Select(_ => _app.NewClient()).ToList();
            var tokens = await Task.WhenAll(clients.Select(c => AppFixture.TokenAsync(c, "/Account/Setup")));
            var answers = await Task.WhenAll(clients.Select((c, i) => c.PostAsync("/Account/Setup",
                new FormUrlEncodedContent(new Dictionary<string, string>(Form("code-from-the-owner", $"visitor{i}@example.test")) { ["__RequestVerificationToken"] = tokens[i] }))));

            Assert.All(answers, a => Assert.Equal(HttpStatusCode.Redirect, a.StatusCode));
            Assert.Single(answers, a => AppFixture.LocationPath(a) == "/");
            Assert.Equal(1, await AdminsAsync());
        }
        finally
        {
            Environment.SetEnvironmentVariable(SetupService.CodeVariable, null);
        }
    }

    private Task<int> AdminsAsync() => _app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().User.CountAsync(u => u.Role == UserRole.Admin));
}
