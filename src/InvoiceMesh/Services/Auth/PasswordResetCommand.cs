using InvoiceMesh.Configuration;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using MatPlatform;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace InvoiceMesh.Services.Auth;

/// <summary>
/// The way back in when the only administrator forgot the password or lost the phone: <c>dotnet InvoiceMesh.dll --reset-password name@example.com</c>, run in the
/// container by whoever may run commands there. It prints a link that works once, for one hour. With <c>--remove-second-factor</c> the authenticator app of the
/// account is removed as well. The running application needs no restart.
/// </summary>
public static class PasswordResetCommand
{
    public const string Switch = "--reset-password";

    public const string RemoveSecondFactorSwitch = "--remove-second-factor";

    public static async Task<int> RunAsync(string[] args)
    {
        var at = Array.IndexOf(args, Switch);
        var email = at + 1 < args.Length && !args[at + 1].StartsWith("--", StringComparison.Ordinal) ? args[at + 1] : null;
        if (email is null)
        {
            Console.Error.WriteLine($"Aufruf: dotnet InvoiceMesh.dll {Switch} name@example.com [{RemoveSecondFactorSwitch}]");
            return 2;
        }

        var dataDir = Environment.GetEnvironmentVariable("INVOICEMESH_DATA") is { Length: > 0 } fromEnv ? fromEnv : Path.Combine(Directory.GetCurrentDirectory(), "data");
        var config = new ConfigStore(dataDir);
        var configuration = new ConfigurationBuilder().AddEnvironmentVariables().Build();
        await using var services = new ServiceCollection()
            .AddSingleton(config)
            .AddSingleton(TimeProvider.System)
            .AddHttpContextAccessor()
            .AddMemoryCache()
            .AddLogging()
            .AddSingleton<ICurrentUser, CurrentUser>()
            .AddSingleton<SecretProtector>()
            .AddSingleton<SessionCache>()
            .AddSingleton<ActivityLogger>()
            .AddSingleton(MatPlatformSettings.From(configuration, Platform.InvoiceMeshPlatform.AppId))
            .AddSingleton<InstanceSettings>()
            .AddScoped<PublicUrl>()
            .AddScoped<SignInGuard>()
            .AddScoped<SignInService>()
            .AddScoped<UserService>()
            .AddScoped<TwoFactorService>()
            .AddDbContext<ImDbContext>(o => o.UseNpgsql(config.ConnectionString()))
            .AddDataProtection().SetApplicationName("InvoiceMesh").Services
            .BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        return await RunAsync(scope.ServiceProvider, email, args.Contains(RemoveSecondFactorSwitch), Console.Out, Console.Error);
    }

    /// <summary>The command itself, with the services of a scope: the tests call it without starting a process.</summary>
    public static async Task<int> RunAsync(IServiceProvider services, string email, bool removeSecondFactor, TextWriter output, TextWriter error)
    {
        var users = services.GetRequiredService<UserService>();
        User? user;
        try
        {
            user = await services.GetRequiredService<SignInService>().FindByEmailAsync(email);
        }
        catch (Exception ex) when (ex is Npgsql.NpgsqlException or InvalidOperationException)
        {
            await error.WriteLineAsync("Die Datenbank ist nicht erreichbar: " + ex.Message);
            return 1;
        }

        if (user is null)
        {
            await error.WriteLineAsync($"Es gibt kein Konto mit der Adresse {email}.");
            return 1;
        }

        if (!user.IsActive)
        {
            await error.WriteLineAsync($"Das Konto {user.Email} ist gesperrt. Ein anderer Administrator kann es unter Einstellungen, Benutzer wieder freigeben.");
            return 1;
        }

        if (removeSecondFactor && user.Totp is not null)
        {
            await services.GetRequiredService<TwoFactorService>().DisableAsync(user);
            await output.WriteLineAsync("Der zweite Faktor ist entfernt.");
        }

        var token = await users.CreateResetTokenAsync(user);
        await services.GetRequiredService<ActivityLogger>().LogAsync("Einmal-Link für ein neues Passwort erstellt", nameof(User), user.Id, user.Email);
        await output.WriteLineAsync($"Einmal-Link für {user.Email}, gültig für eine Stunde:");
        await output.WriteLineAsync();
        await output.WriteLineAsync("  " + services.GetRequiredService<PublicUrl>().Absolute("/Account/Reset?token=" + token));
        await output.WriteLineAsync();
        if (services.GetRequiredService<InstanceSettings>().PublicUrl is null)
        {
            await output.WriteLineAsync("Es ist keine öffentliche Adresse eingestellt: Ersetze http://localhost:2308 durch die Adresse, unter der du InvoiceMesh öffnest.");
        }

        return 0;
    }
}
