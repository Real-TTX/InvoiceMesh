using System.Security.Cryptography;
using InvoiceMesh.Core.Security;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace InvoiceMesh.Services.Auth;

/// <summary>What the page of a user holds. An empty password keeps the old one.</summary>
public sealed record UserData(string DisplayName, string Email, string? Phone, UserRole Role, bool IsActive, string? Password);

/// <summary>The outcome of a save: the user, or what is wrong with which field (by its name in <see cref="UserData"/>).</summary>
public sealed record UserSaved(User? User, IReadOnlyDictionary<string, string> Problems);

/// <summary>The facts about the sign-in of a user that the administration sees.</summary>
public sealed record UserSignInState(int Sessions, int Failures, DateTime? LockedUntil);

/// <summary>Creating, changing and deleting users: the one place that knows the rules (unique address, length of a password, there is always an administrator).</summary>
public sealed class UserService(ImDbContext db, SignInService signIn, SignInGuard guard, SessionCache cache, TimeProvider clock)
{
    public const int MinPasswordLength = 10;

    /// <summary>How long the one-time link for a new password is valid.</summary>
    public static readonly TimeSpan ResetLifetime = TimeSpan.FromHours(1);

    private static readonly SemaphoreSlim AdminGate = new(1, 1);

    /// <summary>Null when the password is acceptable, otherwise what is wrong with it.</summary>
    public static string? CheckPassword(string? password, string? email = null)
    {
        if (string.IsNullOrEmpty(password) || password.Length < MinPasswordLength)
        {
            return $"Das Passwort braucht mindestens {MinPasswordLength} Zeichen.";
        }

        if (email is not null && password.Equals(email, StringComparison.OrdinalIgnoreCase))
        {
            return "Das Passwort darf nicht die E-Mail-Adresse sein.";
        }

        return null;
    }

    /// <summary>Everybody, for the list; the search looks at the name and the address.</summary>
    public IQueryable<User> Query() => db.User.AsNoTracking().Include(u => u.Totp);

    public static IQueryable<User> Search(IQueryable<User> query, string text)
    {
        var like = Like.Contains(text);
        return query.Where(u => EF.Functions.ILike(u.DisplayName, like) || EF.Functions.ILike(u.Email, like));
    }

    public Task<User?> GetAsync(long id, CancellationToken ct = default) => db.User.Include(u => u.Totp).FirstOrDefaultAsync(u => u.Id == id, ct);

    public async Task<UserSignInState> SignInStateAsync(User user, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var (failures, lockedUntil) = await guard.StateAsync(user.Email, ct);
        if (user.LockoutEndDate > now && (lockedUntil is null || user.LockoutEndDate > lockedUntil))
        {
            lockedUntil = user.LockoutEndDate;
        }

        return new UserSignInState(
            await db.UserSession.CountAsync(s => s.UserId == user.Id && s.RevokedDate == null && s.ExpiresDate > now, ct), failures + user.FailedLogins, lockedUntil);
    }

    public async Task<bool> EmailTakenAsync(string email, long? exceptUserId = null, CancellationToken ct = default)
    {
        var normalized = SignInService.NormalizeEmail(email);
        return await db.User.AnyAsync(u => u.Email == normalized && u.Id != exceptUserId, ct);
    }

    /// <summary>Creates a user.</summary>
    public async Task<User> CreateAsync(string email, string displayName, UserRole role, string password, CancellationToken ct = default)
    {
        var normalized = SignInService.NormalizeEmail(email);
        if (await EmailTakenAsync(normalized, null, ct))
        {
            throw new InvalidOperationException("Diese E-Mail-Adresse gehört schon zu einem Konto.");
        }

        var user = new User
        {
            Email = normalized,
            DisplayName = displayName.Trim(),
            Role = role,
            PasswordHash = PasswordHasher.Hash(password),
            PasswordChangedDate = clock.GetUtcNow().UtcDateTime,
        };
        db.User.Add(user);
        await db.SaveChangesAsync(ct);
        return user;
    }

    /// <summary>
    /// Creates (<paramref name="id"/> null) or changes a user. Nobody takes the rights from themselves, and the last active administrator stays one; the check and the
    /// save wait for each other, so that two administrators cannot demote one another at the same moment.
    /// </summary>
    public async Task<UserSaved> SaveAsync(long? id, UserData data, long? actingUserId, CancellationToken ct = default)
    {
        await AdminGate.WaitAsync(ct);
        try
        {
            var user = id is { } known ? await GetAsync(known, ct) : null;
            var email = SignInService.NormalizeEmail(data.Email);
            var problems = new Dictionary<string, string>();
            if (await EmailTakenAsync(email, id, ct))
            {
                problems[nameof(data.Email)] = "Zu dieser E-Mail-Adresse gibt es schon ein Konto.";
            }

            if (user is null && string.IsNullOrEmpty(data.Password))
            {
                problems[nameof(data.Password)] = "Bitte vergib ein Passwort.";
            }
            else if (!string.IsNullOrEmpty(data.Password) && CheckPassword(data.Password, email) is { } weak)
            {
                problems[nameof(data.Password)] = weak;
            }

            var losesRights = data.Role != UserRole.Admin || !data.IsActive;
            if (user is { Role: UserRole.Admin, IsActive: true } && losesRights)
            {
                if (user.Id == actingUserId)
                {
                    problems[nameof(data.Role)] = "Du kannst dir nicht selbst die Rechte nehmen oder dich sperren.";
                }
                else if (!await OtherAdminAsync(user.Id, ct))
                {
                    problems[nameof(data.Role)] = "Das ist der einzige aktive Administrator. Es muss immer einen geben.";
                }
            }

            if (problems.Count > 0)
            {
                return new UserSaved(null, problems);
            }

            if (user is null)
            {
                user = await CreateAsync(email, data.DisplayName, data.Role, data.Password!, ct);
                user.Phone = Clean(data.Phone);
                user.IsActive = data.IsActive;
                await db.SaveChangesAsync(ct);
                return new UserSaved(user, problems);
            }

            user.DisplayName = data.DisplayName.Trim();
            user.Email = email;
            user.Phone = Clean(data.Phone);
            user.Role = data.Role;
            var switchedOff = user.IsActive && !data.IsActive;
            user.IsActive = data.IsActive;
            await db.SaveChangesAsync(ct);
            if (!string.IsNullOrEmpty(data.Password))
            {
                await ChangePasswordAsync(user, data.Password, null, ct);
            }
            else if (switchedOff)
            {
                await signIn.EndAllSessionsAsync(user.Id, null, ct);
            }

            cache.InvalidateUser(user.Id);
            return new UserSaved(user, problems);
        }
        finally
        {
            AdminGate.Release();
        }
    }

    /// <summary>Deletes a user (their entries stay). Returns why not, or null.</summary>
    public async Task<string?> DeleteAsync(User user, long? actingUserId, CancellationToken ct = default)
    {
        await AdminGate.WaitAsync(ct);
        try
        {
            if (user.Id == actingUserId)
            {
                return "Du kannst dich nicht selbst löschen.";
            }

            if (user is { Role: UserRole.Admin, IsActive: true } && !await OtherAdminAsync(user.Id, ct))
            {
                return "Das ist der einzige aktive Administrator.";
            }

            await signIn.EndAllSessionsAsync(user.Id, null, ct);
            db.User.Remove(user);
            await db.SaveChangesAsync(ct);
            cache.InvalidateUser(user.Id);
            return null;
        }
        finally
        {
            AdminGate.Release();
        }
    }

    /// <summary>How many administrators have no second factor yet: they are asked for it when it becomes a duty.</summary>
    public Task<int> AdminsWithoutSecondFactorAsync(CancellationToken ct = default) => db.User.CountAsync(u => u.Role == UserRole.Admin && u.IsActive && (u.Totp == null || !u.Totp.IsConfirmed), ct);

    public Task<bool> HasActiveAdminAsync(CancellationToken ct = default) => db.User.AnyAsync(u => u.Role == UserRole.Admin && u.IsActive, ct);

    private Task<bool> OtherAdminAsync(long id, CancellationToken ct) => db.User.AnyAsync(u => u.Id != id && u.Role == UserRole.Admin && u.IsActive, ct);

    /// <summary>What a person changes on their own account.</summary>
    public async Task SaveProfileAsync(User user, string displayName, string? phone, string theme, CancellationToken ct = default)
    {
        user.DisplayName = displayName.Trim();
        user.Phone = Clean(phone);
        user.Theme = theme is "light" or "dark" ? theme : "system";
        await db.SaveChangesAsync(ct);
        cache.InvalidateUser(user.Id);
    }

    /// <summary>Sets a new password and ends every other session of the user: whoever knew the old password is out. An open one-time link is worth nothing any more.</summary>
    public async Task ChangePasswordAsync(User user, string newPassword, Guid? keepSession = null, CancellationToken ct = default)
    {
        user.PasswordHash = PasswordHasher.Hash(newPassword);
        user.PasswordChangedDate = clock.GetUtcNow().UtcDateTime;
        user.ResetTokenHash = null;
        user.ResetExpiresDate = null;
        await db.SaveChangesAsync(ct);
        await UnlockAsync(user, ct);
        await signIn.EndAllSessionsAsync(user.Id, keepSession, ct);
    }

    /// <summary>Lifts the lock after wrong passwords and wrong codes, from every address.</summary>
    public async Task UnlockAsync(User user, CancellationToken ct = default)
    {
        await guard.ClearAllAsync(user.Email, ct);
        await db.User.Where(u => u.Id == user.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.FailedLogins, 0).SetProperty(u => u.LockoutEndDate, (DateTime?)null), ct);
    }

    // ------------------------------------------------------------------------------------------------ the one-time link for a new password

    /// <summary>Makes the secret of a one-time link (<c>/Account/Reset?token=…</c>). Only its hash is kept; an older link of the user is worth nothing any more.</summary>
    public async Task<string> CreateResetTokenAsync(User user, CancellationToken ct = default)
    {
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        user.ResetTokenHash = PasswordHasher.HashToken(token, ResetContext);
        user.ResetExpiresDate = clock.GetUtcNow().UtcDateTime + ResetLifetime;
        await db.SaveChangesAsync(ct);
        return token;
    }

    /// <summary>The user of a link that is still valid.</summary>
    public async Task<User?> FindByResetTokenAsync(string? token, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 200)
        {
            return null;
        }

        var hash = PasswordHasher.HashToken(token.Trim(), ResetContext);
        var now = clock.GetUtcNow().UtcDateTime;
        return await db.User.Include(u => u.Totp).FirstOrDefaultAsync(u => u.ResetTokenHash == hash && u.ResetExpiresDate > now && u.IsActive, ct);
    }

    /// <summary>Uses a link up and sets the password. False when somebody used it in the meantime: taking the link is one statement, so it works once.</summary>
    public async Task<bool> UseResetTokenAsync(User user, string token, string newPassword, CancellationToken ct = default)
    {
        var hash = PasswordHasher.HashToken(token.Trim(), ResetContext);
        var taken = await db.User.Where(u => u.Id == user.Id && u.ResetTokenHash == hash).ExecuteUpdateAsync(s => s.SetProperty(u => u.ResetTokenHash, (string?)null), ct);
        if (taken == 0)
        {
            return false;
        }

        await ChangePasswordAsync(user, newPassword, null, ct);
        return true;
    }

    private const string ResetContext = "reset-password";

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
