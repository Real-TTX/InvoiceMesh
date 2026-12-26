using System.Net;
using System.Text.RegularExpressions;
using InvoiceMesh.Configuration;
using InvoiceMesh.Core.Security;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Auth;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace InvoiceMesh.Tests.Integration;

/// <summary>Guessing passwords, the forgotten password, and the second factor that the administration demands.</summary>
[Collection(IntegrationCollection.Name)]
public sealed class AccountSafetyTests : IClassFixture<AppFixture>
{
    private static readonly IPAddress Stranger = IPAddress.Parse("203.0.113.50");
    private static readonly IPAddress Home = IPAddress.Parse("198.51.100.4");

    private readonly AppFixture _app;

    public AccountSafetyTests(AppFixture app) => _app = app;

    private Task<SignInOutcome> TryAsync(string email, string password, IPAddress from)
        => _app.WithScopeAsync(async sp => (await sp.GetRequiredService<SignInService>().CheckPasswordAsync(email, password, from)).Outcome);

    [DatabaseFact]
    public async Task Of_forty_passwords_at_the_same_moment_five_are_checked()
    {
        await _app.EnsureAdminAsync();
        await _app.CreateUserAsync("parallel@example.test", "Richtig-Richtig-1", UserRole.User);

        var outcomes = await Task.WhenAll(Enumerable.Range(0, 40).Select(i => TryAsync("parallel@example.test", "falsch" + i, Stranger)));

        Assert.Equal(5, outcomes.Count(o => o == SignInOutcome.Invalid));
        Assert.Equal(35, outcomes.Count(o => o == SignInOutcome.LockedOut));
    }

    [DatabaseFact]
    public async Task A_stranger_who_guesses_does_not_lock_the_owner_out()
    {
        await _app.EnsureAdminAsync();
        await _app.CreateUserAsync("owner@example.test", "Richtig-Richtig-1", UserRole.User);
        for (var i = 0; i < 20; i++)
        {
            await TryAsync("owner@example.test", "falsch" + i, Stranger);
        }

        Assert.Equal(SignInOutcome.LockedOut, await TryAsync("owner@example.test", "Richtig-Richtig-1", Stranger));
        Assert.Equal(SignInOutcome.Success, await TryAsync("owner@example.test", "Richtig-Richtig-1", Home));
    }

    [DatabaseFact]
    public async Task An_address_nobody_has_answers_like_one_that_exists()
    {
        await _app.EnsureAdminAsync();
        await _app.CreateUserAsync("known@example.test", "Richtig-Richtig-1", UserRole.User);

        async Task<List<string>> AnswersAsync(string email)
        {
            using var client = _app.NewClient();
            var texts = new List<string>();
            for (var i = 0; i < 7; i++)
            {
                var html = await AppFixture.TextAsync(await AppFixture.PostFormAsync(client, "/Account/Login", new Dictionary<string, string> { ["Input.Email"] = email, ["Input.Password"] = "falsch" }));
                texts.Add(Regex.Match(html, "<ul class=\"mat-alert__list\">(.*?)</ul>", RegexOptions.Singleline).Groups[1].Value);
            }

            return texts;
        }

        var known = await AnswersAsync("known@example.test");
        Assert.All(known, text => Assert.NotEmpty(text));
        Assert.Equal(known, await AnswersAsync("nobody@example.test"));
    }

    [DatabaseFact]
    public async Task Five_wrong_codes_close_the_second_factor_from_every_address()
    {
        await _app.EnsureAdminAsync();
        var (user, secret) = await WithTotpAsync("codes@example.test");

        async Task<CodeOutcome> CodeAsync(string code) => await _app.WithScopeAsync(async sp =>
            await sp.GetRequiredService<TwoFactorService>().VerifyAsync((await sp.GetRequiredService<UserService>().GetAsync(user.Id))!, code));

        var wrong = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => CodeAsync("000000")));
        Assert.Equal(5, wrong.Count(o => o == CodeOutcome.Wrong));
        Assert.Equal(CodeOutcome.Locked, await CodeAsync(Totp.Code(secret, Totp.StepOf(DateTimeOffset.UtcNow) + 1)));

        // The administration lifts the lock.
        await _app.WithScopeAsync(async sp => await sp.GetRequiredService<UserService>().UnlockAsync(user));
        Assert.Equal(CodeOutcome.Accepted, await CodeAsync(Totp.Code(secret, Totp.StepOf(DateTimeOffset.UtcNow) + 1)));
    }

    /// <summary>Who has no second factor would be locked out of the settings by the own click: the switch says what comes first and is not stored.</summary>
    [DatabaseFact]
    public async Task The_second_factor_becomes_no_duty_before_the_own_account_has_one()
    {
        await _app.EnsureAdminAsync();
        await _app.CreateUserAsync("chef@example.test", "Richtig-Richtig-1", UserRole.Admin);
        using var admin = _app.NewClient();
        await AppFixture.LoginAsync(admin, "chef@example.test", "Richtig-Richtig-1");
        var config = _app.Services.GetRequiredService<ConfigStore>();
        var fields = new Dictionary<string, string> { ["Input.SessionDays"] = "14", ["Input.ShareLinkDays"] = "14", ["Input.RequireTotpForAdmins"] = "true" };
        try
        {
            Assert.Matches("(Administratoren haben noch keinen und müssen|Ein Administrator hat noch keinen und muss)", await AppFixture.TextAsync(admin, "/Admin/Security"));
            var refused = await AppFixture.TextAsync(await AppFixture.PostFormAsync(admin, "/Admin/Security", fields));
            Assert.Contains("Richte zuerst deinen eigenen zweiten Faktor ein.", refused);
            Assert.Contains("Eigenen zweiten Faktor einrichten", refused);
            Assert.False(config.Current.Security.RequireTotpForAdmins);

            var begin = await AppFixture.TextAsync(await AppFixture.PostFormAsync(admin, "/Account/Security", new Dictionary<string, string>(), "/Account/Security?handler=Begin"));
            var secret = Regex.Match(begin, "id=\"totp-secret\">([^<]+)<").Groups[1].Value.Replace(" ", "");
            await AppFixture.PostFormAsync(admin, "/Account/Security", new Dictionary<string, string> { ["Code"] = Totp.Code(secret, Totp.StepOf(DateTimeOffset.UtcNow)) }, "/Account/Security?handler=Confirm");
            Assert.Equal(HttpStatusCode.Redirect, (await AppFixture.PostFormAsync(admin, "/Admin/Security", fields)).StatusCode);
            Assert.True(config.Current.Security.RequireTotpForAdmins);
        }
        finally
        {
            config.Update(c => c.Security.RequireTotpForAdmins = false);
        }
    }

    [DatabaseFact]
    public async Task An_administrator_without_the_demanded_second_factor_gets_only_the_page_that_sets_it_up()
    {
        await _app.EnsureAdminAsync();
        await _app.CreateUserAsync("boss@example.test", "Richtig-Richtig-1", UserRole.Admin);
        await _app.CreateUserAsync("staff@example.test", "Richtig-Richtig-1", UserRole.User);
        using var admin = _app.NewClient();
        using var staff = _app.NewClient();
        await AppFixture.LoginAsync(admin, "boss@example.test", "Richtig-Richtig-1");
        await AppFixture.LoginAsync(staff, "staff@example.test", "Richtig-Richtig-1");
        var config = _app.Services.GetRequiredService<ConfigStore>();
        config.Update(c => c.Security.RequireTotpForAdmins = true);
        try
        {
            foreach (var url in new[] { "/", "/Admin/Users", "/Account/Profile" })
            {
                var response = await admin.GetAsync(url);
                Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
                Assert.Equal("/Account/Security", AppFixture.LocationPath(response));
            }

            Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync("/api/invoices/status?ids=1")).StatusCode);
            Assert.Contains("Administratoren brauchen einen zweiten Faktor", await AppFixture.TextAsync(admin, "/Account/Security"));
            Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/css/app.css")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await staff.GetAsync("/Invoices")).StatusCode);

            // Setting it up opens the rest at once.
            var begin = await AppFixture.TextAsync(await AppFixture.PostFormAsync(admin, "/Account/Security", new Dictionary<string, string>(), "/Account/Security?handler=Begin"));
            var secret = Regex.Match(begin, "id=\"totp-secret\">([^<]+)<").Groups[1].Value.Replace(" ", "");
            var done = await AppFixture.TextAsync(await AppFixture.PostFormAsync(admin, "/Account/Security",
                new Dictionary<string, string> { ["Code"] = Totp.Code(secret, Totp.StepOf(DateTimeOffset.UtcNow)) }, "/Account/Security?handler=Confirm"));
            Assert.Contains("Deine Wiederherstellungscodes", done);
            Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/Admin/Users")).StatusCode);
        }
        finally
        {
            config.Update(c => c.Security.RequireTotpForAdmins = false);
        }
    }

    [DatabaseFact]
    public async Task The_command_for_a_forgotten_password_prints_a_link_that_works_once()
    {
        await _app.EnsureAdminAsync();
        var (user, _) = await WithTotpAsync("forgot@example.test");
        using var signedIn = _app.NewClient();

        var output = new StringWriter();
        var code = await _app.WithScopeAsync(sp => PasswordResetCommand.RunAsync(sp, "Forgot@example.test", removeSecondFactor: true, output, TextWriter.Null));
        Assert.Equal(0, code);
        var path = Regex.Match(output.ToString(), @"/Account/Reset\?token=[0-9a-f]{64}").Value;
        Assert.NotEmpty(path);

        // Only the hash of the link is in the database.
        var stored = await _app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().User.Where(u => u.Id == user.Id).Select(u => u.ResetTokenHash).FirstAsync());
        Assert.DoesNotContain(path[^64..], stored, StringComparison.OrdinalIgnoreCase);

        using var client = _app.NewClient();
        var fields = new Dictionary<string, string> { ["Token"] = path[^64..], ["Password"] = "Ganz-Neu-2026-x", ["PasswordRepeat"] = "Ganz-Neu-2026-x" };
        var set = await AppFixture.PostFormAsync(client, path, fields);
        Assert.Equal(HttpStatusCode.Redirect, set.StatusCode);
        Assert.Equal("/Account/Login", AppFixture.LocationPath(set));

        // The new password signs in, without the authenticator app that was removed.
        await AppFixture.LoginAsync(client, "forgot@example.test", "Ganz-Neu-2026-x");
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/Invoices")).StatusCode);

        // The link is used up.
        using var again = _app.NewClient();
        Assert.Contains("Link abgelaufen", await AppFixture.TextAsync(again, path));
    }

    [DatabaseFact]
    public async Task The_command_says_when_there_is_no_such_account()
    {
        await _app.EnsureAdminAsync();
        var error = new StringWriter();
        Assert.Equal(1, await _app.WithScopeAsync(sp => PasswordResetCommand.RunAsync(sp, "nobody@example.test", removeSecondFactor: false, TextWriter.Null, error)));
        Assert.Contains("nobody@example.test", error.ToString());
    }

    [DatabaseFact]
    public async Task An_administrator_makes_a_link_for_somebody_who_forgot_the_password()
    {
        await _app.EnsureAdminAsync();
        var user = await _app.CreateUserAsync("colleague@example.test", "Richtig-Richtig-1", UserRole.User);
        using var client = _app.NewClient();
        await AppFixture.LoginAsync(client, "admin@example.com", "Start12345");

        var html = await AppFixture.TextAsync(await AppFixture.PostFormAsync(client, $"/Admin/Users/Edit?id={user.Id}", new Dictionary<string, string>(), $"/Admin/Users/Edit?id={user.Id}&handler=Link"));
        Assert.Matches(@"id=""reset-link"">http://localhost/Account/Reset\?token=[0-9a-f]{64}<", html);
    }

    [DatabaseFact]
    public async Task There_is_always_an_active_administrator()
    {
        await _app.EnsureAdminAsync();
        await _app.WithScopeAsync(async sp =>
        {
            var users = sp.GetRequiredService<UserService>();
            var db = sp.GetRequiredService<ImDbContext>();
            await db.User.Where(u => u.Role == UserRole.Admin && u.Email != "admin@example.com").ExecuteUpdateAsync(s => s.SetProperty(u => u.IsActive, false));
            var admin = await db.User.FirstAsync(u => u.Email == "admin@example.com");
            var data = new UserData(admin.DisplayName, admin.Email, null, UserRole.User, true, null);

            Assert.Contains("einzige aktive Administrator", (await users.SaveAsync(admin.Id, data, actingUserId: null)).Problems["Role"]);
            Assert.Contains("nicht selbst", (await users.SaveAsync(admin.Id, data, actingUserId: admin.Id)).Problems["Role"]);
            Assert.NotNull(await users.DeleteAsync(admin, actingUserId: null));
            Assert.True(await users.HasActiveAdminAsync());
        });
    }

    private async Task<(User User, string Secret)> WithTotpAsync(string email)
    {
        var user = await _app.CreateUserAsync(email, "Totp-Passwort-2026", UserRole.User);
        var secret = await _app.WithScopeAsync(async sp =>
        {
            var twoFactor = sp.GetRequiredService<TwoFactorService>();
            var tracked = (await sp.GetRequiredService<UserService>().GetAsync(user.Id))!;
            var enrollment = await twoFactor.BeginEnrollmentAsync(tracked);
            Assert.NotNull(await twoFactor.ConfirmEnrollmentAsync(tracked, Totp.Code(enrollment.Secret.Replace(" ", ""), Totp.StepOf(DateTimeOffset.UtcNow))));
            return enrollment.Secret.Replace(" ", "");
        });
        return (user, secret);
    }
}
