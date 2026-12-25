using System.Security.Cryptography;
using System.Text;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace InvoiceMesh.Services.Auth;

/// <summary>Whether the first administrator exists: the question is asked on every request until the answer is yes, then never again.</summary>
public sealed class SetupState
{
    private volatile bool _done;

    public async Task<bool> HasAdminAsync(IServiceProvider services)
    {
        if (_done)
        {
            return true;
        }

        var db = services.GetRequiredService<ImDbContext>();
        _done = await db.User.AnyAsync(u => u.Role == UserRole.Admin);
        return _done;
    }

    public void MarkDone() => _done = true;
}

/// <summary>
/// The first administrator. Whoever opens a new installation first becomes it; where the address is public before the owner gets there, the variable
/// <c>INVOICEMESH_SETUP_CODE</c> makes the page ask for that code. Looking whether there is an administrator and writing the first one is one step under a lock of
/// PostgreSQL: two visitors at the same moment make one administrator, not two.
/// </summary>
public sealed class SetupService(ImDbContext db, UserService users, SetupState state)
{
    public const string CodeVariable = "INVOICEMESH_SETUP_CODE";

    /// <summary>The number of the lock (any number the application uses for nothing else).</summary>
    private const long LockKey = 0x494D_5345_5455_5031;

    private static string? Code => Environment.GetEnvironmentVariable(CodeVariable) is { } code && !string.IsNullOrWhiteSpace(code) ? code.Trim() : null;

    /// <summary>The setup asks for the code of the environment.</summary>
    public static bool NeedsCode => Code is not null;

    /// <summary>Compared as hashes, so the time of the answer says nothing about the code.</summary>
    public static bool CodeMatches(string? entered)
        => Code is not { } code || CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(code)), SHA256.HashData(Encoding.UTF8.GetBytes((entered ?? "").Trim())));

    public Task<bool> HasAdminAsync(CancellationToken ct = default) => db.User.AnyAsync(u => u.Role == UserRole.Admin, ct);

    /// <summary>Creates the first administrator; null when there is one already.</summary>
    public async Task<User?> CreateAdminAsync(string email, string displayName, string password, CancellationToken ct = default)
    {
        await using var tx = await LockAsync(db, ct);
        if (await HasAdminAsync(ct))
        {
            return null;
        }

        var admin = await users.CreateAsync(email, displayName, UserRole.Admin, password, ct);
        await tx.CommitAsync(ct);
        state.MarkDone();
        return admin;
    }

    /// <summary>Opens a transaction that holds the lock of the setup until it ends (also the first sign-in through MatIdentity takes it).</summary>
    public static async Task<IDbContextTransaction> LockAsync(ImDbContext db, CancellationToken ct = default)
    {
        var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({LockKey})", ct);
        return tx;
    }
}
