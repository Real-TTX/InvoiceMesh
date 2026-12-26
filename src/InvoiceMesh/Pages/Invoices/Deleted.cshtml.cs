using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.UiKit;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace InvoiceMesh.Pages.Invoices;

/// <summary>A deleted document: which one it was, what does not work while it is gone, and the button that brings it back.</summary>
public sealed class DeletedModel(InvoiceService invoices, NavCounts counts) : PageModelBase
{
    [BindProperty(SupportsGet = true)]
    public long Id { get; set; }

    public InvoiceDocument Doc { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync()
    {
        if (await invoices.Deleted.FirstOrDefaultAsync(i => i.Id == Id, HttpContext.RequestAborted) is not { } doc)
        {
            return RedirectToPage("Details", new { id = Id });
        }

        Doc = doc;
        Head(doc.DisplayName, "Gelöscht", ("Belege", "/Invoices"), ("Gelöscht", "/Invoices?view=deleted"), (doc.DisplayName, null));
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (await invoices.RestoreAsync(Id, HttpContext.RequestAborted) is { } doc)
        {
            counts.Invalidate();
            Flash($"{doc.DisplayName} ist wieder da.");
        }

        return RedirectToPage("Details", new { id = Id });
    }
}
