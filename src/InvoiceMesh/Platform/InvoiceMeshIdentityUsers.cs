using System.Globalization;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Auth;
using MatPlatform;

namespace InvoiceMesh.Platform;

/// <summary>
/// InvoiceMesh's side of the sign-in through MatIdentity (MatPlatform <see cref="IMatIdentityUsers"/>): the person becomes an account through
/// <see cref="ExternalSignInService"/> and gets a session of InvoiceMesh like after a local sign-in. MatIdentity asks for its own second factor, so the one of
/// InvoiceMesh is not asked again. When MatIdentity signs the person out (<see cref="IMatIdentitySessions"/>), their sessions here end too.
/// </summary>
public sealed class InvoiceMeshIdentityUsers(ExternalSignInService external, SignInService signIn, ActivityLogger log, ILogger<InvoiceMeshIdentityUsers> logger)
    : IMatIdentityUsers, IMatIdentitySessions
{
    public async Task<MatIdentitySignInResult> SignInAsync(MatIdentityPerson person, HttpContext http, CancellationToken ct)
    {
        var result = await external.FindOrCreateAsync(
            new ExternalIdentity(person.Subject, person.Email, person.EmailVerified, person.Name, person.PreferredUserName, person.Role), ct);
        if (result.LinkUserId is { } linkUserId)
        {
            return MatIdentitySignInResult.LinkRequired(linkUserId.ToString(CultureInfo.InvariantCulture));
        }

        if (result.User is not { } user)
        {
            return MatIdentitySignInResult.Refused(result.Error ?? "refused");
        }

        await signIn.StartSessionAsync(http, user, ct, person.IdToken, person.SessionId);
        await log.LogAsync("Anmeldung über MatIdentity", nameof(User), user.Id, user.Email, user);
        return MatIdentitySignInResult.Success();
    }

    public async Task EndSessionsAsync(string? subject, string? sessionId, CancellationToken ct)
    {
        var ended = await signIn.EndIdentitySessionsAsync(subject, sessionId, ct);
        logger.LogInformation("MatIdentity signed out {Subject}: {Count} session(s) ended", subject, ended);
    }
}

/// <summary>
/// The last step of a sign-in with the password (after the second factor, when there is one): links the account with the person MatIdentity sent here to prove it
/// (<see cref="MatIdentityPendingLink"/>, only ever for the account that matched), then opens the session.
/// </summary>
public sealed class PasswordSignIn(SignInService signIn, ExternalSignInService external)
{
    /// <summary>True when the account was linked with MatIdentity by this sign-in.</summary>
    public async Task<bool> FinishAsync(HttpContext http, User user, CancellationToken ct)
    {
        var pending = MatIdentityPendingLink.TakeFor(http, user.Id.ToString(CultureInfo.InvariantCulture));
        var linked = pending is not null
            && await external.LinkAsync(user, new ExternalIdentity(pending.Subject, pending.Email, true, pending.Name, pending.PreferredUserName, pending.Role), ct);
        await signIn.StartSessionAsync(http, user, ct, linked ? pending!.IdToken : null, linked ? pending!.SessionId : null);
        return linked;
    }
}
