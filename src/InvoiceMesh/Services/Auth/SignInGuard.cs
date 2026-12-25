using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using InvoiceMesh.Configuration;
using InvoiceMesh.Data;
using Microsoft.EntityFrameworkCore;

namespace InvoiceMesh.Services.Auth;

/// <summary>
/// How often a password may be tried: five times per account and address, then not for 15 minutes. An attempt is counted <b>before</b> the password is looked
/// at, in one statement, so forty requests at the same moment are still five attempts. A stranger who guesses locks only their own address, never the person.
/// </summary>
public sealed class SignInGuard(ImDbContext db, ConfigStore config, TimeProvider clock)
{
    public static readonly TimeSpan LockTime = TimeSpan.FromMinutes(15);

    /// <summary>Counts an attempt. False: this address tried too often, the password must not be checked.</summary>
    public async Task<bool> TryEnterAsync(string? email, IPAddress? address, CancellationToken ct = default)
    {
        var account = AccountOf(email);
        var from = AddressOf(address);
        var now = clock.GetUtcNow().UtcDateTime;
        var since = now - LockTime;
        var max = config.Current.Security.MaxFailedLogins;

        // The time stays at the attempt that reached the limit: trying on during the lock does not make it longer.
        var counts = await db.Database.SqlQuery<int>($"""
            INSERT INTO "SignInAttempt" ("Account", "Address", "Count", "LastDate", "CreateDate", "UpdateDate")
            VALUES ({account}, {from}, 1, {now}, {now}, {now})
            ON CONFLICT ("Account", "Address") DO UPDATE SET
                "Count" = CASE WHEN "SignInAttempt"."LastDate" < {since} THEN 1 ELSE LEAST("SignInAttempt"."Count", 1000000) + 1 END,
                "LastDate" = CASE WHEN "SignInAttempt"."LastDate" >= {since} AND "SignInAttempt"."Count" >= {max} THEN "SignInAttempt"."LastDate" ELSE {now} END,
                "UpdateDate" = {now}
            RETURNING "Count" AS "Value"
            """).ToListAsync(ct);
        return counts[0] <= max;
    }

    /// <summary>The password was right: the attempts of this address are forgotten.</summary>
    public async Task ClearAsync(string? email, IPAddress? address, CancellationToken ct = default)
    {
        var account = AccountOf(email);
        var from = AddressOf(address);
        await db.SignInAttempt.Where(a => a.Account == account && a.Address == from).ExecuteDeleteAsync(ct);
    }

    /// <summary>Forgets the attempts of every address for an account (a new password, or the administration lifts the lock).</summary>
    public async Task ClearAllAsync(string? email, CancellationToken ct = default)
    {
        var account = AccountOf(email);
        await db.SignInAttempt.Where(a => a.Account == account).ExecuteDeleteAsync(ct);
    }

    /// <summary>The wrong passwords of the last minutes, and until when an address is locked out (null: none is).</summary>
    public async Task<(int Failures, DateTime? LockedUntil)> StateAsync(string email, CancellationToken ct = default)
    {
        var account = AccountOf(email);
        var since = clock.GetUtcNow().UtcDateTime - LockTime;
        var rows = await db.SignInAttempt.AsNoTracking().Where(a => a.Account == account && a.LastDate >= since).ToListAsync(ct);
        var locked = rows.Where(a => a.Count >= config.Current.Security.MaxFailedLogins).ToList();
        return (rows.Sum(a => a.Count), locked.Count == 0 ? null : locked.Max(a => a.LastDate) + LockTime);
    }

    private static string AccountOf(string? email)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(SignInService.NormalizeEmail(email)))).ToLowerInvariant();

    /// <summary>The address as it counts: IPv4 as it is, of IPv6 the /64 network.</summary>
    public static string AddressOf(IPAddress? address)
    {
        if (address is null)
        {
            return "unknown";
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return address.ToString();
        }

        var bytes = address.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return new IPAddress(bytes) + "/64";
    }
}
