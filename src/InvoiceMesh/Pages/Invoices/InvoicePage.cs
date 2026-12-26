using System.Text.Json;
using InvoiceMesh.Core.Formats;
using InvoiceMesh.Core.Mapping;
using InvoiceMesh.Core.Validation;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Documents;
using InvoiceMesh.UiKit;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;

namespace InvoiceMesh.Pages.Invoices;

/// <summary>The field of one value of a document in a form.</summary>
/// <param name="Id">The business term ("BT-9"): it says whether the field is a calendar, a list, a number or a text.</param>
/// <param name="Name">The name the field posts.</param>
/// <param name="Label">Set when the field is called otherwise than in the document (a field of the user).</param>
public sealed record ValueField(string Id, string Name, string? Value, bool Autofocus = false, string? Label = null, string? Hint = null);

/// <summary>What was just done, and the button that takes it back. It survives one redirect.</summary>
/// <param name="Url">The handler the button posts to.</param>
public sealed record UndoNotice(string Text, string Button, string Url)
{
    private const string Key = "Undo";

    public void Offer(ITempDataDictionary data) => data[Key] = JsonSerializer.Serialize(this);

    public static UndoNotice? Take(ITempDataDictionary data) => data[Key] is string json ? JsonSerializer.Deserialize<UndoNotice>(json) : null;
}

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
    public bool IsOpen => DocumentViews.IsInReview(Doc);

    /// <summary>True when an XRechnung is not possible yet and a person can enter what it needs.</summary>
    public bool CanPrepareXRechnung => !IsPending && !IsFailed && !Doc.XRechnungReady && Ctx.XRechnungProblems.Any();

    /// <summary>A PDF and a picture are shown by the browser itself when no pages could be drawn.</summary>
    public bool ShowsInBrowser => Doc.FileKind == nameof(FileKind.Pdf) || (Doc.FileKind == nameof(FileKind.Image) && Doc.ContentType != "image/tiff");

    /// <summary>What there is to put right, one row for each thing, without the mere remarks.</summary>
    public IReadOnlyList<Finding> ToDo { get; private set; } = [];

    /// <summary>Which values of the document its fields show; only there when a finding needs it.</summary>
    protected FieldSources? Sources { get; private set; }

    /// <summary>The state a form of this page is opened with; it goes with the form (<see cref="FormState"/>).</summary>
    public string Opened => FormState.Of(Ctx).ToString();

    /// <summary>What was done on the page before, with the way back.</summary>
    public UndoNotice? Notice { get; private set; }

    /// <summary>Loads the document; with a number, the data as they were in that earlier state.</summary>
    protected async Task<bool> LoadAsync(int? state = null)
    {
        var ctx = await invoices.LoadAsync(Id, HttpContext.RequestAborted, state);
        if (ctx is null || (state is not null && ctx.Revision is null))
        {
            return false;
        }

        Ctx = ctx;
        Notice ??= UndoNotice.Take(TempData);
        var findings = (Ctx.ValidationReport?.Findings ?? []).Where(f => f.Severity != Severity.Info).ToList();
        Sources = findings.Any(f => f.Scope == CheckScope.Schema) ? await invoices.SourcesAsync(Ctx, HttpContext.RequestAborted) : null;
        ToDo = DocumentFindings.ToDo(Ctx, findings, Sources);
        var amount = Doc.GrossTotal is { } gross ? Fmt.Money(gross, Doc.Currency ?? "") : null;
        Head(Title, string.Join(" · ", new[] { Doc.SellerName, amount, Labels.Kind(Ctx.Format) ?? Doc.FormatSummary }.Where(s => !string.IsNullOrWhiteSpace(s))), ("Belege", "/Invoices"), (Title, null));
        ViewData["ActiveHref"] = "/Invoices";
        ViewData["TitlePill"] = Labels.Pill(Doc);
        var files = Ctx.Files.Count(Ctx.IsCurrent);
        Tabs = new LinkTabsModel("Bereiche des Belegs",
        [
            new("document", "Beleg", $"/Invoices/Details?id={Id}", "file-text"),
            new("validation", "Prüfung", $"/Invoices/Validation?id={Id}", "shield", ToDo.Count > 0 ? ToDo.Count : null),
            new("data", "Daten", $"/Invoices/Data?id={Id}", "columns"),
            new("files", "Ausgaben", $"/Invoices/Files?id={Id}", "download", files > 0 ? files : null),
            new("history", "Verlauf", $"/Invoices/History?id={Id}", "history"),
        ], TabKey);
        ViewData["Tabs"] = Tabs;
        return true;
    }

    /// <summary>Loads the document for a handler that changes it; null when it is not there.</summary>
    protected async Task<InvoiceDocument?> TrackedAsync() => (await invoices.LoadAsync(Id, HttpContext.RequestAborted))?.Doc;

    protected IActionResult Back(string page = "/Invoices/Details") => RedirectToPage(page, new { id = Id });

    /// <summary>Says on the next page what was done, with a button that takes it back.</summary>
    protected void Offer(UndoNotice notice) => notice.Offer(TempData);

    /// <summary>The way back from an action on the values of this document.</summary>
    protected void OfferUndo(string text, Guid action) => Offer(new UndoNotice(text, "Rückgängig", $"/Invoices/Details?id={Id}&handler=Undo&done={action}"));

    /// <summary>Added to "Gespeichert." when a value will be there by itself next time.</summary>
    protected static string RememberedText(string? supplier) => supplier is null ? "" : $" Gemerkt für die nächste Rechnung von {supplier}.";

    /// <summary>What a field says when somebody else changed its value after the form was opened. The form comes back with both values; saving it again is a decision.</summary>
    protected static string ConflictText(EditConflict conflict, string now)
        => $"{conflict.By ?? "Jemand"} hat inzwischen {(now.Length == 0 ? "den Wert entfernt" : $"„{now}“ eingetragen")}. „Speichern“ nimmt deinen Wert.";
}
