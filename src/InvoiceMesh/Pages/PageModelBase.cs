using InvoiceMesh.UiKit;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace InvoiceMesh.Pages;

/// <summary>What every page of the application needs: the title and the breadcrumb for the layout, and the messages that survive a redirect.</summary>
public abstract class PageModelBase : PageModel
{
    protected void Head(string title, string? sub = null, params (string Text, string? Url)[] crumbs)
    {
        ViewData["Title"] = title;
        ViewData["PageSub"] = sub;
        ViewData["Crumbs"] = Crumbs.Of(crumbs.Length == 0 ? [(title, null)] : crumbs);
    }

    /// <summary>A message after a save: the page redirects and the layout shows it as a toast.</summary>
    protected void Flash(string message) => TempData["Flash"] = message;

    protected void FlashError(string message) => TempData["Error"] = message;

    /// <summary>An address whose "id" is no number leads to nothing: that is "not there", and not an empty form for something new.</summary>
    public override void OnPageHandlerExecuting(PageHandlerExecutingContext context)
    {
        if (ModelState.TryGetValue("Id", out var id) && id.Errors.Count > 0)
        {
            context.Result = NotFound();
        }
    }

    /// <summary>
    /// A form that is sent in place (data-in-place, exchange.js) stays on the screen until it is stored: a password that was typed is never lost to a check. Its script cannot follow a
    /// redirect without swallowing the message that waits for the next page, so it gets the address and goes there itself.
    /// </summary>
    public override void OnPageHandlerExecuted(PageHandlerExecutedContext context)
    {
        if (context.Result is RedirectToPageResult to && Request.Headers.ContainsKey("X-In-Place"))
        {
            Response.Headers["X-Go-To"] = Url.Page(to.PageName, to.PageHandler, to.RouteValues, null, null, to.Fragment);
            context.Result = new NoContentResult();
        }
    }

    /// <summary>A local address only: a "return to" that comes from the outside must never send the user to another site.</summary>
    protected string SafeReturn(string? returnUrl, string fallback = "/")
        => !string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl) ? returnUrl : fallback;
}
