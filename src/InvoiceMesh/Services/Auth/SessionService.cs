using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace InvoiceMesh.Services.Auth;

/// <summary>A signed-in device of a person.</summary>
public sealed record DeviceSession(long Id, string Device, string? Address, DateTime LastSeen, DateTime SignedIn, bool IsThis);

/// <summary>The devices a person is signed in with: what they are, and ending one of them.</summary>
public sealed class SessionService(ImDbContext db, SessionCache cache, TimeProvider clock)
{
    public async Task<IReadOnlyList<DeviceSession>> ListAsync(long userId, Guid? current, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var rows = await db.UserSession.AsNoTracking()
            .Where(s => s.UserId == userId && s.RevokedDate == null && s.ExpiresDate > now)
            .OrderByDescending(s => s.LastSeenDate).ToListAsync(ct);
        return [.. rows.Select(s => new DeviceSession(s.Id, DeviceName(s.UserAgent), s.IpAddress, s.LastSeenDate, s.CreateDate, s.Token == current)).OrderByDescending(s => s.IsThis)];
    }

    /// <summary>Ends one session of the user; false when it is not theirs or over.</summary>
    public async Task<bool> EndAsync(long userId, long sessionId, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var ended = await db.UserSession.Where(s => s.Id == sessionId && s.UserId == userId && s.RevokedDate == null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.RevokedDate, now), ct);
        cache.InvalidateUser(userId);
        return ended > 0;
    }

    /// <summary>A readable name from a user-agent string: "Edge auf Windows".</summary>
    public static string DeviceName(string? agent)
    {
        if (string.IsNullOrWhiteSpace(agent))
        {
            return "Unbekanntes Gerät";
        }

        var browser = agent.Contains("Edg/") ? "Edge" : agent.Contains("OPR/") ? "Opera" : agent.Contains("Firefox/") ? "Firefox"
            : agent.Contains("Chrome/") ? "Chrome" : agent.Contains("Safari/") ? "Safari" : "Browser";
        var os = agent.Contains("Windows") ? "Windows" : agent.Contains("Android") ? "Android" : agent.Contains("iPhone") ? "iPhone" : agent.Contains("iPad") ? "iPad"
            : agent.Contains("Mac OS") ? "Mac" : agent.Contains("Linux") ? "Linux" : null;
        return os is null ? browser : $"{browser} auf {os}";
    }
}
