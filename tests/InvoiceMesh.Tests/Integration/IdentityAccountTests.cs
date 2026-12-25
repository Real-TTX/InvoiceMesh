using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services.Auth;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace InvoiceMesh.Tests.Integration;

/// <summary>The first person who comes through MatIdentity to an installation without an administrator (needs a database of its own).</summary>
[Collection(IntegrationCollection.Name)]
public sealed class IdentityFirstPersonTests(AppFixture app) : IClassFixture<AppFixture>
{
    [DatabaseFact]
    public async Task The_first_person_is_administrator_but_not_while_a_setup_code_is_demanded()
    {
        Environment.SetEnvironmentVariable(SetupService.CodeVariable, "code-from-the-owner");
        try
        {
            Assert.Equal(UserRole.User, (await SignInAsync("early")).User!.Role);
        }
        finally
        {
            Environment.SetEnvironmentVariable(SetupService.CodeVariable, null);
        }

        Assert.Equal(UserRole.Admin, (await SignInAsync("first")).User!.Role);
        Assert.Equal(UserRole.User, (await SignInAsync("second")).User!.Role);
    }

    private Task<ExternalSignInResult> SignInAsync(string subject) => app.WithScopeAsync(sp =>
        sp.GetRequiredService<ExternalSignInService>().FindOrCreateAsync(new ExternalIdentity(subject, $"{subject}@example.test", true, subject, null, null)));
}

/// <summary>Which account a person of MatIdentity gets: their own, never one that only has the same address.</summary>
[Collection(IntegrationCollection.Name)]
public sealed class IdentityAccountTests(AppFixture app) : IClassFixture<AppFixture>
{
    private static ExternalIdentity Person(string subject, string email, bool verified = true, string? role = null) => new(subject, email, verified, "Miriam Test", null, role);

    private Task<ExternalSignInResult> SignInAsync(ExternalIdentity person)
        => app.WithScopeAsync(sp => sp.GetRequiredService<ExternalSignInService>().FindOrCreateAsync(person));

    [DatabaseFact]
    public async Task An_account_with_the_same_address_is_entered_only_after_it_proved_itself()
    {
        await app.EnsureAdminAsync();
        var local = await app.CreateUserAsync("same@example.test", "Projekte-2026-Test", UserRole.User);

        var unproven = await SignInAsync(Person("sub-same", "same@example.test", verified: false));
        Assert.Null(unproven.User);
        Assert.Null(unproven.LinkUserId);

        var proven = await SignInAsync(Person("sub-same", "same@example.test"));
        Assert.Null(proven.User);
        Assert.Equal(local.Id, proven.LinkUserId);

        // What the sign-in with the password does afterwards.
        await app.WithScopeAsync(async sp =>
        {
            var user = await sp.GetRequiredService<ImDbContext>().User.Include(u => u.Totp).FirstAsync(u => u.Id == local.Id);
            Assert.True(await sp.GetRequiredService<ExternalSignInService>().LinkAsync(user, Person("sub-same", "same@example.test")));
        });
        Assert.Equal(local.Id, (await SignInAsync(Person("sub-same", "moved@example.test"))).User!.Id);

        // Somebody else with the same address cannot take the linked account over.
        var other = await SignInAsync(Person("sub-other", "same@example.test"));
        Assert.Null(other.User);
        Assert.Null(other.LinkUserId);
    }

    [DatabaseFact]
    public async Task A_disabled_account_stays_closed()
    {
        await app.EnsureAdminAsync();
        var user = (await SignInAsync(Person("sub-off", "off@example.test"))).User!;
        await app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().User.Where(u => u.Id == user.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsActive, false)));

        Assert.Null((await SignInAsync(Person("sub-off", "off@example.test"))).User);
    }

    [DatabaseFact]
    public async Task The_role_follows_matidentity_except_for_the_last_administrator()
    {
        await app.EnsureAdminAsync();
        Assert.Equal(UserRole.Admin, (await SignInAsync(Person("sub-role", "role@example.test", role: "admin"))).User!.Role);
        Assert.Equal(UserRole.Admin, (await SignInAsync(Person("sub-role", "role@example.test"))).User!.Role);
        Assert.Equal(UserRole.User, (await SignInAsync(Person("sub-role", "role@example.test", role: "user"))).User!.Role);

        await SignInAsync(Person("sub-role", "role@example.test", role: "admin"));
        await app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().User.Where(u => u.ExternalSubject != "sub-role").ExecuteUpdateAsync(s => s.SetProperty(u => u.IsActive, false)));
        try
        {
            Assert.Equal(UserRole.Admin, (await SignInAsync(Person("sub-role", "role@example.test", role: "user"))).User!.Role);
        }
        finally
        {
            await app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().User.ExecuteUpdateAsync(s => s.SetProperty(u => u.IsActive, true)));
        }
    }
}
