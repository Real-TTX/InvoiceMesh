using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.UiKit;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Invoices;

/// <summary>
/// The pages of one document share this: the id in the address, the loaded context, the head (what it is, from whom, how much) and the tabs, each a page of its own:
/// Beleg (original and values side by side), Prüfung, Daten, Ausgaben, Verlauf.
/// </summary>
public abstract class InvoicePage(InvoiceService invoices) : PageModelBase
{
    [BindProperty(SupportsGet = true)]
    public long Id { get; set; }

    public InvoiceContext Ctx { get; private set; } = null!;

    public InvoiceDocument Doc => Ctx.Doc;

    public LinkTabsModel Tabs { get; private set; } = null!;

    protected InvoiceService Invoices => invoices;

    protected abstract string TabKey { get; }

    /// <summary>What the document is called on its pages: "Rechnung RE-2026-0815", or the name of the file while its number is not known.</summary>
    public string Title => Doc.InvoiceNumber is { } n ? $"{InvoicePdf.TypeLabel(Doc.TypeCode)} {n}" : Doc.FileName;

    public bool IsPending => Doc.ProcessingStatus is ProcessingStatus.Queued or ProcessingStatus.Processing;

    public bool IsFailed => Doc.ProcessingStatus == ProcessingStatus.Failed;

    /// <summary>Whether a person should still look at it (the same condition as the view "Zu prüfen" of the list).</summary>
    public bool IsOpen => Doc.ProcessingStatus == ProcessingStatus.Processed && Doc.ReviewedDate is null && (Doc.NeedsReview || Doc.ValidationStatus == Core.Validation.ValidationStatus.Invalid);

    /// <summary>Loads the document; with a number, the data as they were in that earlier state.</summary>
    protected async Task<bool> LoadAsync(int? state = null)
    {
        var ctx = await invoices.LoadAsync(Id, HttpContext.RequestAborted, state);
        if (ctx is null || (state is not null && ctx.Revision is null))
        {
            return false;
        }

        Ctx = ctx;
        var amount = Doc.GrossTotal is { } gross ? Fmt.Money(gross, Doc.Currency ?? "") : null;
        Head(Title, string.Join(" · ", new[] { Doc.SellerName, amount, Doc.FormatSummary }.Where(s => !string.IsNullOrWhiteSpace(s))), ("Belege", "/Invoices"), (Title, null));
        ViewData["ActiveHref"] = "/Invoices";
        ViewData["TitlePill"] = Labels.Pill(Doc);
        var findings = Ctx.ValidationReport?.Findings.Count(f => f.Severity != Core.Validation.Severity.Info && f.RuleId is not ("PLAUS-UNSURE" or "TEXT-LINES"));
        Tabs = new LinkTabsModel("Bereiche des Belegs",
        [
            new("document", "Beleg", $"/Invoices/Details?id={Id}", "file-text"),
            new("validation", "Prüfung", $"/Invoices/Validation?id={Id}", "shield", findings is > 0 ? findings : null),
            new("data", "Daten", $"/Invoices/Data?id={Id}", "columns"),
            new("files", "Ausgaben", $"/Invoices/Files?id={Id}", "download", Ctx.Files.Count > 0 ? Ctx.Files.Count : null),
            new("history", "Verlauf", $"/Invoices/History?id={Id}", "history"),
        ], TabKey);
        ViewData["Tabs"] = Tabs;
        return true;
    }

    /// <summary>Loads the document for a handler that changes it; null when it is not there.</summary>
    protected async Task<InvoiceDocument?> TrackedAsync() => (await invoices.LoadAsync(Id, HttpContext.RequestAborted))?.Doc;

    protected IActionResult Back(string page = "/Invoices/Details") => RedirectToPage(page, new { id = Id });
}
