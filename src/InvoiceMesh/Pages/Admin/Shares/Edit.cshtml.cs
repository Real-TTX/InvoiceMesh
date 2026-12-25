using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Admin.Shares;

/// <summary>One link: its address, its limits and what it showed. It can be called back, and it can be deleted.</summary>
public sealed class EditModel(ShareService shares, TimeProvider clock) : PageModelBase
{
    [BindProperty(SupportsGet = true)]
    public long Id { get; set; }

    public ShareLink Link { get; private set; } = null!;

    public string LinkUrl => shares.LinkOf(Link);

    public bool Active => Link.IsActive(clock.GetUtcNow().UtcDateTime);

    public async Task<IActionResult> OnGetAsync() => await LoadAsync() ? Page() : NotFound();

    public async Task<IActionResult> OnPostRevokeAsync()
    {
        if (await shares.RevokeAsync(Id, HttpContext.RequestAborted) is null)
        {
            return NotFound();
        }

        Flash("Widerrufen. Wer den Link hat, sieht nichts mehr.");
        return RedirectToPage(new { id = Id });
    }

    public async Task<IActionResult> OnPostDeleteAsync()
    {
        if (await shares.DeleteAsync(Id, HttpContext.RequestAborted) is { } link)
        {
            Flash($"„{link.Title}“ ist gelöscht.");
        }

        return RedirectToPage("/Admin/Shares/Index");
    }

    private async Task<bool> LoadAsync()
    {
        if (await shares.FindAsync(Id, HttpContext.RequestAborted) is not { } link)
        {
            return false;
        }

        Link = link;
        Head(link.Title, null, ("Einstellungen", null), ("Freigaben", "/Admin/Shares"), (link.Title, null));
        ViewData["Width"] = "narrow";
        ViewData["ActiveHref"] = "/Admin/Shares";
        return true;
    }
}
