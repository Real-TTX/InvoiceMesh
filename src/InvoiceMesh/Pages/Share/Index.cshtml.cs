using InvoiceMesh.Core.Semantics;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Documents;
using InvoiceMesh.UiKit;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Share;

/// <summary>
/// The page behind a share link (the role "Anonym"): one invoice to read, its main data and the current files the link allows, nothing else of the application.
/// It says in words why it cannot show it (a link that has run out is no secret).
/// </summary>
[AllowAnonymous]
public sealed class IndexModel(ShareService shares, InvoiceService invoices, PreviewService previews) : PageModelBase
{
    [BindProperty(SupportsGet = true)]
    public Guid Token { get; set; }

    [BindProperty]
    public string? Password { get; set; }

    public ShareLink Link { get; private set; } = null!;

    public ShareState State { get; private set; } = ShareState.Unknown;

    public bool NeedsPassword { get; private set; }

    public bool Locked { get; private set; }

    public bool CanShow => State == ShareState.Active && !NeedsPassword && Ctx is not null;

    public InvoiceContext? Ctx { get; private set; }

    /// <summary>The pages the visitor may see; none when the link does not share the original.</summary>
    public Preview Preview { get; private set; } = Preview.None;

    public List<(string Label, string Note, string Icon, string Href)> Downloads { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync()
    {
        if (await InitAsync())
        {
            await shares.CountViewAsync(Link, HttpContext.RequestAborted);
            Ctx = await invoices.LoadAsync(Link.InvoiceId, HttpContext.RequestAborted);
            if (Ctx is not null)
            {
                await ShowAsync(Ctx);
            }
        }

        return Page();
    }

    public async Task<IActionResult> OnPostPasswordAsync()
    {
        await InitAsync();
        if (State != ShareState.Active)
        {
            return Page();
        }

        if (!NeedsPassword || shares.TryPassword(Link, Password, HttpContext))
        {
            return RedirectToPage(new { token = Token });
        }

        Locked = shares.IsLocked(Link);
        ModelState.AddModelError(nameof(Password), Locked ? "Zu viele falsche Versuche. Warte eine Viertelstunde." : "Das Passwort stimmt nicht.");
        return Page();
    }

    private async Task ShowAsync(InvoiceContext ctx)
    {
        ViewData["Wide"] = true;
        ViewData["PagesBase"] = $"/s/{Token}";
        var preview = await previews.GetAsync(ctx, HttpContext.RequestAborted);
        Preview = preview.Pages.Count > 0 && ShareService.MayShowPage(Link, preview.Version) ? preview : Preview.None;
        if (Link.AllowOriginal && ctx.Doc.OriginalFile is { } original)
        {
            Downloads.Add(("Original", $"{ctx.Doc.FileKind.ToUpperInvariant()}, {Fmt.FileSize(original.SizeBytes)}", "file", $"/s/{Token}/file/original"));

            // The files inside of the invoice are part of the original, so the link gives them only with it.
            foreach (var (item, number) in ctx.Extracted.Items(SemanticCatalog.Attachments).Select((a, i) => (a, i + 1)).Where(a => a.a.Get(SemanticCatalog.AttachmentSize) is not null))
            {
                Downloads.Add((item.Get("BT-125") ?? item.Get("BT-122") ?? "Anhang", long.TryParse(item.Get(SemanticCatalog.AttachmentSize), out var size) ? Fmt.FileSize(size) : "Anhang", "paperclip", $"/s/{Token}/file/attachment?fileId={number}"));
            }
        }

        if (Link.AllowGenerated)
        {
            foreach (var f in ShareService.Offered(ctx))
            {
                Downloads.Add((Labels.Of(f.Kind), Fmt.FileSize(f.StoredFile?.SizeBytes ?? 0), f.Kind == GeneratedKind.Pdf ? "file-text" : "file-code", $"/s/{Token}/file/generated?fileId={f.Id}"));
            }

            if (ctx.Validation is not null)
            {
                Downloads.Add(("Prüfbericht", "PDF", "shield", $"/s/{Token}/file/report"));
            }
        }
    }

    private async Task<bool> InitAsync()
    {
        Response.Headers["X-Robots-Tag"] = "noindex, nofollow";
        ViewData["Title"] = "Beleg";
        var resolution = await shares.ResolveAsync(Token, HttpContext.RequestAborted);
        State = resolution.State;
        if (resolution.Link is null)
        {
            Response.StatusCode = StatusCodes.Status404NotFound;
            return false;
        }

        Link = resolution.Link;
        if (State != ShareState.Active)
        {
            Response.StatusCode = StatusCodes.Status410Gone;
            return false;
        }

        NeedsPassword = shares.NeedsPassword(Link, HttpContext);
        Locked = NeedsPassword && shares.IsLocked(Link);
        ViewData["Title"] = NeedsPassword ? "Beleg" : Link.Title;
        return !NeedsPassword;
    }
}
