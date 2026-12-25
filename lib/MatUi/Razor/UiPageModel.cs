// MatUi's Razor helpers (MatUi.Razor): the markup of the toolkit for the .NET apps, drawn on the server. Generic: no app, no host in it.
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MatUi.Razor;

/// <summary>
/// A base for the page models of a Mat app: the message after a redirect (<see cref="Flash"/>, <see cref="FlashError"/> – the layout shows
/// <c>TempData["Flash"]</c> and <c>TempData["FlashError"]</c> as the toolkit's toast), the way back to a local address, the error of a field, the request's
/// cancellation. What the page needs of its app (who acts, the business layer) the app's own subclass adds.
/// </summary>
public abstract class UiPageModel : PageModel
{
    /// <summary>The key of the success message in TempData (the layout reads it).</summary>
    public const string FlashKey = "Flash";

    /// <summary>The key of the error message in TempData (the layout reads it).</summary>
    public const string FlashErrorKey = "FlashError";

    /// <summary>The request's cancellation, to hand to the business layer.</summary>
    protected CancellationToken Ct => HttpContext.RequestAborted;

    /// <summary>A message that the next page shows (after a redirect).</summary>
    protected void Flash(string message) => TempData[FlashKey] = message;

    /// <summary>An error that the next page shows (after a redirect).</summary>
    protected void FlashError(string message) => TempData[FlashErrorKey] = message;

    /// <summary>Back to where the person came from, only to an address of this app (else <paramref name="fallback"/>).</summary>
    protected IActionResult Back(string? returnUrl, string fallback)
        => !string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl) ? LocalRedirect(returnUrl) : LocalRedirect(fallback);

    /// <summary>Writes an error at its field (null: at the top of the form, in <c>_MatFormSummary</c>).</summary>
    protected void AddError(string? field, string? message) => ModelState.AddModelError(field ?? string.Empty, message ?? UiTexts.Get("Page.Failed"));
}
