using System.Security.Cryptography;
using System.Text;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace InvoiceMesh.Services.Auth;

/// <summary>A person as MatIdentity names it: the subject (<c>sub</c>), the address (and whether it is proven), the names and the role claim of this app (or null).</summary>
public sealed record ExternalIdentity(string Subject, string? Email, bool EmailVerified, string? Name, string? PreferredUserName, string? Role);

/// <summary>
/// The outcome of <see cref="ExternalSignInService.FindOrCreateAsync"/>: the account to sign in, or the account that has the address and has to prove itself with its
/// password before it is linked (<see cref="LinkUserId"/>), or the reason for a refusal.
/// </summary>
public sealed record ExternalSignInResult(User? User, long? LinkUserId, string? Error)
{
    public static ExternalSignInResult SignedIn(User user) => new(user, null, null);

    public static ExternalSignInResult LinkRequired(long userId) => new(null, userId, null);

    public static ExternalSignInResult Refused(string error) => new(null, null, error);
}

/// <summary>
/// How a person signed in by MatIdentity becomes an account of InvoiceMesh (MatDesign docs/PLATFORM.md, "Sign-in with MatIdentity"): found by
/// <see cref="User.ExternalSubject"/>; else, when an account has the same address, that account is <b>not</b> entered: it is linked only after its own sign-in with
/// its password (<see cref="LinkAsync"/>); else a new account is made. The claim <c>role</c> (<c>admin</c> or <c>user</c>) sets the role at every sign-in, except
/// that the last active administrator is never demoted; without the claim InvoiceMesh keeps its own roles. The first person of a new installation is the
/// administrator; with a setup code (<see cref="SetupService.NeedsCode"/>) only when MatIdentity says so, else the setup page still asks for the code.
/// </summary>
public sealed class ExternalSignInService(ImDbContext db, SessionCache cache, SetupState setup, ILogger<ExternalSignInService> logger)
{
    /// <summary>The domain of the address of an account whose person has no address InvoiceMesh may use.</summary>
    public const string PlaceholderDomain = "matidentity.invalid";

    public async Task<ExternalSignInResult> FindOrCreateAsync(ExternalIdentity identity, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(identity.Subject))
        {
            return ExternalSignInResult.Refused("MatIdentity did not send a subject (sub).");
        }

        var subject = identity.Subject.Trim();
        var user = await db.User.Include(u => u.Totp).FirstOrDefaultAsync(u => u.ExternalSubject == subject, ct);
        if (user is not null)
        {
            if (!user.IsActive)
            {
                return ExternalSignInResult.Refused("The account is disabled in InvoiceMesh.");
            }

            await ApplyRoleAsync(user, identity.Role, ct);
            await db.SaveChangesAsync(ct);
            return ExternalSignInResult.SignedIn(user);
        }

        var email = SignInService.NormalizeEmail(identity.Email);
        if (email.Length > 0 && await db.User.AsNoTracking().FirstOrDefaultAsync(u => u.Email == email, ct) is { } match)
        {
            if (match.ExternalSubject is not null || !match.IsActive || !identity.EmailVerified || string.IsNullOrEmpty(match.PasswordHash))
            {
                logger.LogWarning("MatIdentity subject {Subject} has the address of user {UserId} and cannot be linked with it; refused", subject, match.Id);
                return ExternalSignInResult.Refused("There is an account with this address that cannot be linked.");
            }

            // Not linked by the address alone: the person proves the account with its password first.
            logger.LogInformation("MatIdentity subject {Subject} matches user {UserId} by address; the link waits for its password", subject, match.Id);
            return ExternalSignInResult.LinkRequired(match.Id);
        }

        return ExternalSignInResult.SignedIn(await CreateAsync(subject, email, identity, ct));
    }

    /// <summary>
    /// Links an account with a person of MatIdentity after the account proved itself with its password (and its second factor). False when the account is disabled
    /// or linked meanwhile, or when another account has the subject by now.
    /// </summary>
    public async Task<bool> LinkAsync(User user, ExternalIdentity identity, CancellationToken ct = default)
    {
        var subject = identity.Subject.Trim();
        if (subject.Length == 0 || !user.IsActive || user.ExternalSubject is not null || await db.User.AnyAsync(u => u.ExternalSubject == subject, ct))
        {
            logger.LogWarning("User {UserId} was not linked with MatIdentity subject {Subject}: one of them is linked already", user.Id, subject);
            return false;
        }

        user.ExternalSubject = subject;
        await ApplyRoleAsync(user, identity.Role, ct);
        await db.SaveChangesAsync(ct);
        cache.InvalidateUser(user.Id);
        return true;
    }

    private async Task<User> CreateAsync(string subject, string email, ExternalIdentity identity, CancellationToken ct)
    {
        var name = new[] { identity.Name, identity.PreferredUserName, email.Split('@')[0] }.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim() ?? "MatIdentity";
        await using var tx = await SetupService.LockAsync(db, ct);
        var user = new User
        {
            Email = email.Length > 0 ? email : PlaceholderEmail(subject),
            DisplayName = name.Length > 120 ? name[..120] : name,
            // No password: this person signs in through MatIdentity.
            PasswordHash = null,
            Role = SetupService.NeedsCode || await db.User.AnyAsync(u => u.Role == UserRole.Admin, ct) ? UserRole.User : UserRole.Admin,
            ExternalSubject = subject,
        };
        if (user.Role != UserRole.Admin)
        {
            await ApplyRoleAsync(user, identity.Role, ct);
        }

        db.User.Add(user);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        if (user.Role == UserRole.Admin)
        {
            setup.MarkDone();
        }

        logger.LogInformation("User {UserId} created at the first sign-in through MatIdentity (subject {Subject})", user.Id, subject);
        return user;
    }

    /// <summary>The claim <c>role</c>: <c>admin</c> or <c>user</c> sets the role (never demoting the last active administrator); anything else, or none, leaves it.</summary>
    private async Task ApplyRoleAsync(User user, string? claim, CancellationToken ct)
    {
        UserRole? wanted = claim?.Trim().ToLowerInvariant() switch
        {
            "admin" => UserRole.Admin,
            "user" => UserRole.User,
            _ => null,
        };
        if (wanted is not { } role || user.Role == role)
        {
            return;
        }

        if (user.Id != 0 && user.Role == UserRole.Admin && !await db.User.AnyAsync(u => u.Id != user.Id && u.Role == UserRole.Admin && u.IsActive, ct))
        {
            logger.LogWarning("MatIdentity asks for role {Role} for user {UserId}, the last active administrator; the role stays", role, user.Id);
            return;
        }

        user.Role = role;
        cache.InvalidateUser(user.Id);
    }

    /// <summary>The address of an account made for a person without one: unique, and no mail could ever go there.</summary>
    private static string PlaceholderEmail(string subject)
        => "id-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(subject)))[..24].ToLowerInvariant() + "@" + PlaceholderDomain;
}
