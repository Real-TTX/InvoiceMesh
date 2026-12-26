using System.Net;
using System.Security.Claims;
using InvoiceMesh.Configuration;
using InvoiceMesh.Core.Security;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;

namespace InvoiceMesh.Services.Auth;

public enum SignInOutcome
{
    /// <summary>The credentials are right and nothing else is needed.</summary>
    Success,
    /// <summary>The credentials are right; a code of the authenticator app is still needed.</summary>
    SecondFactor,
    Invalid,
    LockedOut,
    Inactive,
}

public sealed record SignInResult(SignInOutcome Outcome, User? User = null);

/// <summary>
/// Credentials and sessions; how often a password may be tried is <see cref="SignInGuard"/>'s. A session is a row of <see cref="UserSession"/>; the cookie only names it.
/// <b>Nothing but the sign-in pages decides that the second step happened</b> (<see cref="StartSessionAsync"/> does not check it):
/// every new way to open a session has to go through <see cref="NeedsSecondFactor"/>.
/// </summary>
public sealed class SignInService(ImDbContext db, ConfigStore config, TimeProvider clock, SessionCache cache, SecretProtector secrets, SignInGuard guard)
{
    public const string CookieScheme = "im";

    /// <summary>The hash that is compared when a user does not exist, so that a wrong address costs as much time as a wrong password.</summary>
    private static readonly string DummyHash = PasswordHasher.Hash("not-a-password");

    public static string NormalizeEmail(string? email) => (email ?? string.Empty).Trim().ToLowerInvariant();

    public Task<User?> FindByEmailAsync(string? email, CancellationToken ct = default)
    {
        var normalized = NormalizeEmail(email);
        return db.User.Include(u => u.Totp).FirstOrDefaultAsync(u => u.Email == normalized, ct);
    }

    /// <summary>
    /// Checks a password. The attempt counts first (<see cref="SignInGuard"/>), also for an address nobody has: an unknown account and one that is tried too often
    /// answer the same as a known one.
    /// </summary>
    public async Task<SignInResult> CheckPasswordAsync(string? email, string? password, IPAddress? address, CancellationToken ct = default)
    {
        if (!await guard.TryEnterAsync(email, address, ct))
        {
            return new SignInResult(SignInOutcome.LockedOut);
        }

        var user = await FindByEmailAsync(email, ct);
        if (user?.PasswordHash is null)
        {
            PasswordHasher.Verify(password ?? string.Empty, DummyHash);
            return new SignInResult(SignInOutcome.Invalid);
        }

        if (!PasswordHasher.Verify(password ?? string.Empty, user.PasswordHash))
        {
            return new SignInResult(SignInOutcome.Invalid);
        }

        await guard.ClearAsync(email, address, ct);
        if (!user.IsActive)
        {
            return new SignInResult(SignInOutcome.Inactive, user);
        }

        if (PasswordHasher.NeedsRehash(user.PasswordHash))
        {
            user.PasswordHash = PasswordHasher.Hash(password!);
            await db.SaveChangesAsync(ct);
        }

        return new SignInResult(NeedsSecondFactor(user) ? SignInOutcome.SecondFactor : SignInOutcome.Success, user);
    }

    /// <summary>Checks the password of the person who is signed in, before something about the security of the account changes. It counts like a sign-in.</summary>
    public async Task<CodeOutcome> ConfirmPasswordAsync(User user, string? password, IPAddress? address, CancellationToken ct = default)
    {
        if (!await guard.TryEnterAsync(user.Email, address, ct))
        {
            return CodeOutcome.Locked;
        }

        if (!PasswordHasher.Verify(password ?? string.Empty, user.PasswordHash ?? DummyHash))
        {
            return CodeOutcome.Wrong;
        }

        await guard.ClearAsync(user.Email, address, ct);
        return CodeOutcome.Accepted;
    }

    public static bool NeedsSecondFactor(User user) => user.Totp is { IsConfirmed: true };

    /// <summary>
    /// Counts a code of the second factor before it is checked, in one statement: after five wrong ones no code is checked for 15 minutes, from no address (whoever
    /// gets here knows the password). False: this code must not be checked. A right code sets the count back (<see cref="CodeAcceptedAsync"/>).
    /// </summary>
    public async Task<bool> TryEnterCodeAsync(User user, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var until = now + SignInGuard.LockTime;
        var max = config.Current.Security.MaxFailedLogins;
        return await db.User.Where(u => u.Id == user.Id && (u.LockoutEndDate == null || u.LockoutEndDate <= now)).ExecuteUpdateAsync(s => s
            .SetProperty(u => u.LockoutEndDate, u => u.FailedLogins + 1 >= max ? until : null)
            .SetProperty(u => u.FailedLogins, u => u.FailedLogins + 1 >= max ? 0 : u.FailedLogins + 1), ct) > 0;
    }

    public Task CodeAcceptedAsync(User user, CancellationToken ct = default)
        => db.User.Where(u => u.Id == user.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.FailedLogins, 0).SetProperty(u => u.LockoutEndDate, (DateTime?)null), ct);

    /// <summary>Opens a session and signs the browser in; after a sign-in at MatIdentity the session keeps its ID token and its session there.</summary>
    public async Task<UserSession> StartSessionAsync(HttpContext http, User user, CancellationToken ct = default, string? identityToken = null, string? identitySessionId = null)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var session = new UserSession
        {
            UserId = user.Id,
            CreateUserId = user.Id,
            ExpiresDate = now.AddDays(Math.Max(1, config.Current.Security.SessionDays)),
            LastSeenDate = now,
            IpAddress = CurrentUser.TextOf(http.Connection.RemoteIpAddress),
            UserAgent = Truncate(http.Request.Headers.UserAgent.ToString(), 300),
            IdentityToken = identityToken is null ? null : secrets.Protect(identityToken),
            IdentitySessionId = identitySessionId,
        };
        db.UserSession.Add(session);
        user.LastLoginDate = now;
        await db.SaveChangesAsync(ct);

        var snapshot = new SessionSnapshot(user.Id, user.DisplayName, user.Email, user.Role, user.Theme, NeedsSecondFactor(user), identityToken is not null);
        await http.SignInAsync(CookieScheme, BuildPrincipal(snapshot, session.Token), new AuthenticationProperties
        {
            IsPersistent = true,
            ExpiresUtc = session.ExpiresDate,
        });
        return session;
    }

    /// <summary>
    /// Ends the session of this browser: the row is revoked, so the cookie is worthless even if somebody kept a copy. Returns the ID token of MatIdentity when the
    /// session came from there.
    /// </summary>
    public async Task<string?> EndSessionAsync(HttpContext http, CancellationToken ct = default)
    {
        string? identityToken = null;
        if (Guid.TryParse(http.User.FindFirstValue(AppClaims.Session), out var token))
        {
            var session = await db.UserSession.FirstOrDefaultAsync(s => s.Token == token, ct);
            if (session is not null)
            {
                identityToken = secrets.Unprotect(session.IdentityToken) is { Length: > 0 } kept ? kept : null;
                session.RevokedDate = clock.GetUtcNow().UtcDateTime;
                await db.SaveChangesAsync(ct);
                cache.InvalidateUser(session.UserId);
            }
        }

        await http.SignOutAsync(CookieScheme);
        return identityToken;
    }

    /// <summary>MatIdentity signed a person out: ends the session that belongs to that session there, or every session of the person when it names none.</summary>
    public async Task<int> EndIdentitySessionsAsync(string? subject, string? identitySessionId, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(subject) && string.IsNullOrEmpty(identitySessionId))
        {
            return 0;
        }

        var sessions = await db.UserSession.Where(s => s.RevokedDate == null && s.IdentityToken != null
            && (string.IsNullOrEmpty(identitySessionId) || s.IdentitySessionId == identitySessionId)
            && (string.IsNullOrEmpty(subject) || s.User!.ExternalSubject == subject)).ToListAsync(ct);
        foreach (var session in sessions)
        {
            session.RevokedDate = clock.GetUtcNow().UtcDateTime;
        }

        await db.SaveChangesAsync(ct);
        foreach (var userId in sessions.Select(s => s.UserId).Distinct())
        {
            cache.InvalidateUser(userId);
        }

        return sessions.Count;
    }

    /// <summary>Ends every session of a user (password changed, user switched off).</summary>
    public async Task EndAllSessionsAsync(long userId, Guid? except = null, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var sessions = await db.UserSession.Where(s => s.UserId == userId && s.RevokedDate == null && s.Token != except).ToListAsync(ct);
        foreach (var session in sessions)
        {
            session.RevokedDate = now;
        }

        await db.SaveChangesAsync(ct);
        cache.InvalidateUser(userId);
    }

    /// <summary>Writes the claims again (the display name or the theme changed) without a new session.</summary>
    public async Task RefreshAsync(HttpContext http, User user)
    {
        if (!Guid.TryParse(http.User.FindFirstValue(AppClaims.Session), out var token))
        {
            return;
        }

        cache.InvalidateUser(user.Id);
        var viaIdentity = await db.UserSession.AnyAsync(s => s.Token == token && s.IdentityToken != null);
        var snapshot = new SessionSnapshot(user.Id, user.DisplayName, user.Email, user.Role, user.Theme, NeedsSecondFactor(user), viaIdentity);
        var current = await http.AuthenticateAsync(CookieScheme);
        await http.SignInAsync(CookieScheme, BuildPrincipal(snapshot, token), current.Properties);
    }

    public static ClaimsPrincipal BuildPrincipal(SessionSnapshot s, Guid token)
    {
        var identity = new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, s.UserId.ToString()),
                new Claim(ClaimTypes.Name, s.DisplayName),
                new Claim(ClaimTypes.Email, s.Email),
                new Claim(ClaimTypes.Role, s.Role.ToString()),
                new Claim(AppClaims.Session, token.ToString()),
                new Claim(AppClaims.Theme, s.Theme),
            ],
            CookieScheme);
        return new ClaimsPrincipal(identity);
    }

    private static string? Truncate(string? value, int max)
        => string.IsNullOrEmpty(value) ? null : value.Length <= max ? value : value[..max];
}
