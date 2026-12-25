using System.Security.Cryptography;
using InvoiceMesh.Configuration;
using InvoiceMesh.Core.Security;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace InvoiceMesh.Services;

public enum ShareState
{
    Active,
    Expired,
    Revoked,
    Unknown,
}

public sealed record ShareResolution(ShareState State, ShareLink? Link);

/// <summary>
/// Anonymous links to one document (the role "Anonym"). The visitor has no account and sees only what the link allows, for as long as it is valid.
/// A link can have a password (checked once, remembered in a signed cookie for a few hours); wrong passwords are counted per link, so a link cannot be
/// guessed at: after ten wrong ones it is shut for fifteen minutes.
/// </summary>
public sealed class ShareService(ImDbContext db, ConfigStore config, TimeProvider clock, IDataProtectionProvider protection, IMemoryCache cache, PublicUrl urls, ActivityLogger log)
{
    public const int MaxWrongPasswords = 10;

    private static readonly TimeSpan GateLifetime = TimeSpan.FromHours(4);

    private static readonly TimeSpan LockTime = TimeSpan.FromMinutes(15);

    private readonly IDataProtector _gate = protection.CreateProtector("InvoiceMesh.ShareGate.v1");

    public string LinkOf(ShareLink link) => urls.Absolute($"/s/{link.Token}");

    public int DefaultDays => config.Current.Security.ShareLinkDays;

    // ------------------------------------------------------------------------------------------------ what a link shows

    /// <summary>The files made from the data as they are now. Those of an earlier state (before a correction) are kept for the history, never handed to a visitor.</summary>
    public static IQueryable<GeneratedFile> Current(IQueryable<GeneratedFile> files, InvoiceDocument invoice)
    {
        var (id, revision) = (invoice.Id, invoice.CurrentRevisionId);
        return files.Where(f => f.InvoiceId == id && f.RevisionId == revision);
    }

    /// <summary>The newest current file of each kind, in the order a visitor wants them.</summary>
    public static IReadOnlyList<GeneratedFile> Offered(InvoiceContext ctx)
        => [.. Current(ctx.Files.AsQueryable(), ctx.Doc).Where(f => f.Kind != GeneratedKind.ValidationReportPdf).GroupBy(f => f.Kind).Select(g => g.OrderByDescending(f => f.Id).First()).OrderBy(f => f.Kind == GeneratedKind.Pdf ? 0 : 1).ThenBy(f => f.Kind)];

    /// <summary>The picture of a page may be shown when the link shares the original; the readable view of an XML invoice ("x…") holds the data the page shows anyway.</summary>
    public static bool MayShowPage(ShareLink link, string version) => link.AllowOriginal || version.StartsWith('x');

    // ------------------------------------------------------------------------------------------------ the links

    public IQueryable<ShareLink> Links => db.ShareLink.AsNoTracking().Include(l => l.Invoice);

    public Task<List<ShareLink>> OfInvoiceAsync(long invoiceId, CancellationToken ct = default) => db.ShareLink.AsNoTracking().Where(l => l.InvoiceId == invoiceId).OrderByDescending(l => l.CreateDate).ToListAsync(ct);

    public Task<ShareLink?> FindAsync(long id, CancellationToken ct = default) => Links.FirstOrDefaultAsync(l => l.Id == id, ct);

    /// <summary>Calls a link back: whoever has it sees nothing from now on. Null when there is no such link.</summary>
    public async Task<ShareLink?> RevokeAsync(long id, CancellationToken ct = default)
    {
        if (await db.ShareLink.FirstOrDefaultAsync(l => l.Id == id, ct) is not { } link)
        {
            return null;
        }

        link.RevokedDate ??= clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
        await log.LogAsync("Freigabe-Link widerrufen", nameof(ShareLink), link.Id, link.Title);
        return link;
    }

    public async Task<ShareLink?> DeleteAsync(long id, CancellationToken ct = default)
    {
        if (await db.ShareLink.FirstOrDefaultAsync(l => l.Id == id, ct) is not { } link)
        {
            return null;
        }

        db.ShareLink.Remove(link);
        await db.SaveChangesAsync(ct);
        await log.LogAsync("Freigabe-Link gelöscht", nameof(ShareLink), link.Id, link.Title);
        return link;
    }

    public async Task<ShareLink> CreateAsync(InvoiceDocument invoice, bool allowOriginal, bool allowGenerated, string title, string? message, int days, string? password, string? recipientName, CancellationToken ct = default)
    {
        var link = new ShareLink
        {
            InvoiceId = invoice.Id,
            AllowOriginal = allowOriginal,
            AllowGenerated = allowGenerated,
            Title = title.Trim(),
            Message = string.IsNullOrWhiteSpace(message) ? null : message.Trim(),
            ExpiresDate = clock.GetUtcNow().UtcDateTime.AddDays(Math.Clamp(days, 1, 365)),
            PasswordHash = string.IsNullOrEmpty(password) ? null : PasswordHasher.Hash(password),
            RecipientName = string.IsNullOrWhiteSpace(recipientName) ? null : recipientName.Trim(),
        };
        db.ShareLink.Add(link);
        await db.SaveChangesAsync(ct);
        return link;
    }

    public async Task<ShareResolution> ResolveAsync(Guid token, CancellationToken ct = default)
    {
        var link = await db.ShareLink.Include(l => l.Invoice)
            .FirstOrDefaultAsync(l => l.Token == token, ct);
        if (link?.Invoice is null)
        {
            return new ShareResolution(ShareState.Unknown, null);
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var state = link.RevokedDate is not null ? ShareState.Revoked : link.ExpiresDate <= now ? ShareState.Expired : ShareState.Active;
        return new ShareResolution(state, link);
    }

    // ------------------------------------------------------------------------------------------------ the password

    public bool NeedsPassword(ShareLink link, HttpContext http) => link.PasswordHash is not null && !HasPassedGate(link, http);

    public bool HasPassedGate(ShareLink link, HttpContext http)
    {
        if (!http.Request.Cookies.TryGetValue(CookieName(link), out var value))
        {
            return false;
        }

        try
        {
            var parts = _gate.Unprotect(value).Split('|');
            return parts.Length == 2 && parts[0] == link.Token.ToString() && long.TryParse(parts[1], out var until) && until > clock.GetUtcNow().ToUnixTimeSeconds();
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    public bool IsLocked(ShareLink link) => cache.TryGetValue(WrongKey(link), out int wrong) && wrong >= MaxWrongPasswords;

    public bool TryPassword(ShareLink link, string? password, HttpContext http)
    {
        if (IsLocked(link))
        {
            return false;
        }

        if (!PasswordHasher.Verify(password ?? string.Empty, link.PasswordHash))
        {
            cache.Set(WrongKey(link), (cache.TryGetValue(WrongKey(link), out int wrong) ? wrong : 0) + 1, LockTime);
            return false;
        }

        var until = clock.GetUtcNow().Add(GateLifetime).ToUnixTimeSeconds();
        http.Response.Cookies.Append(CookieName(link), _gate.Protect($"{link.Token}|{until}"), new CookieOptions
        {
            HttpOnly = true,
            SameSite = SameSiteMode.Lax,
            Secure = http.Request.IsHttps,
            Path = "/s/" + link.Token,
            MaxAge = GateLifetime,
        });
        return true;
    }

    private static string WrongKey(ShareLink link) => "share-wrong-" + link.Token;

    private static string CookieName(ShareLink link) => ".im.share." + link.Token.ToString("N")[..12];

    public async Task CountViewAsync(ShareLink link, CancellationToken ct = default)
    {
        link.ViewCount++;
        link.LastViewDate = clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
    }
}
