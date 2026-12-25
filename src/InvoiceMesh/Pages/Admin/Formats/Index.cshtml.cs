using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Admin.Formats;

/// <summary>The own formats stand in the list of all formats now; this address leads there.</summary>
public sealed class IndexModel : PageModelBase
{
    public IActionResult OnGet() => LocalRedirect("/Formats");
}
