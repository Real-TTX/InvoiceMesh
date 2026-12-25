using InvoiceMesh.Core.Formats;
using InvoiceMesh.Core.Semantics;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Documents;
using InvoiceMesh.UiKit;
using MatUi.Razor;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Invoices;

/// <summary>
/// A document at work: the original on the left, what was read from it on the right, and above the values what is to do. A value opens for a change with <c>?wert=BT-9</c>;
/// what a person changes or confirms is laid over the reading, which stays as it was.
/// </summary>
public sealed class DetailsModel(InvoiceService invoices, PreviewService previews, OverviewService overview, ActivityLogger log, NavCounts counts) : InvoicePage(invoices)
{
    protected override string TabKey => "document";

    /// <summary>The key of the value that is open ("BT-9"), or "neu" to add one the reading did not find.</summary>
    [BindProperty(SupportsGet = true, Name = "wert")]
    public string? OpenKey { get; set; }

    public Preview Preview { get; private set; } = Preview.None;

    public DocumentReview Review { get; private set; } = null!;

    public ReviewValue? Open { get; private set; }

    public bool IsAdding { get; private set; }

    /// <summary>The next document somebody should look at: confirming this one goes on with it.</summary>
    public long? NextId { get; private set; }

    /// <summary>What to ask before an XRechnung is made that would leave something out; null when it has everything.</summary>
    public string? XRechnungWarning => Ctx.XRechnungLoss(Invoices.DefaultSyntax(Ctx.Format)) is { } loss ? $"{loss} Trotzdem erstellen?" : null;

    /// <summary>The XRechnung of the data as they are now; one that was written before a correction does not count.</summary>
    public GeneratedFile? XRechnung => Ctx.Files.FirstOrDefault(f => f.RevisionId == Doc.CurrentRevisionId && f.Kind is GeneratedKind.XRechnungUbl or GeneratedKind.XRechnungCii);

    public async Task<IActionResult> OnGetAsync()
    {
        if (!await LoadAsync())
        {
            return NotFound();
        }

        ViewData["Width"] = "wide";
        ViewData["PageClass"] = "im-workpage";
        Preview = IsPending ? Preview.None : await previews.GetAsync(Ctx, HttpContext.RequestAborted);
        Review = new DocumentReview(Ctx, Preview.Lines);
        if (Ctx.Extraction is not null && !IsPending)
        {
            IsAdding = OpenKey == "neu";
            ModelState.Remove("wert"); // the field of the same name starts empty
            Open = !IsAdding && OpenKey is not null && IsHeaderTerm(OpenKey) ? Review.Value(SemanticCatalog.Field(OpenKey)!.Id) : null;
        }

        NextId = IsOpen ? await overview.NextToReviewAsync(Id, HttpContext.RequestAborted) : null;
        return Page();
    }

    private static bool IsHeaderTerm(string key) => SemanticCatalog.Field(key) is { Group: null };

    /// <summary>The options of a value that has a list of codes; the code the document has is always among them.</summary>
    public static IReadOnlyList<Choice>? ChoicesOf(string id, string? current) => FieldChoices.Of(id, current);

    private async Task<IActionResult> RunAsync(Func<InvoiceDocument, Task<string?>> action, object? route = null)
    {
        if (await TrackedAsync() is not { } doc)
        {
            return NotFound();
        }

        try
        {
            if (await action(doc) is { } done)
            {
                Flash(done);
            }

            counts.Invalidate();
        }
        catch (Exception ex) when (ex is InvoiceException or DefinitionException)
        {
            FlashError(ex.Message);
        }

        return route is null ? Back() : RedirectToPage(route);
    }

    /// <summary>Saves the value that is open. A text that does not have the form of its type is refused, and the field stays open.</summary>
    public async Task<IActionResult> OnPostValueAsync(string? key, string? value, string? reason)
    {
        if (key is null || !IsHeaderTerm(key))
        {
            return BadRequest();
        }

        var parsed = ValueText.Parse(key, value, out var problem);
        if (problem is not null)
        {
            FlashError(problem);
            return RedirectToPage(new { id = Id, wert = key });
        }

        return await RunAsync(async doc =>
        {
            await Invoices.CorrectAsync(doc, CorrectionScope.Source, new Dictionary<string, string?> { [key] = parsed }, reason, null);
            return null; // the page shows the new value
        });
    }

    /// <summary>A person says that the values are right as they were read: one that is open, or all doubtful ones of a section.</summary>
    public Task<IActionResult> OnPostConfirmAsync(string[] key) => RunAsync(async doc =>
    {
        await Invoices.ConfirmAsync(doc, key);
        return null;
    });

    public Task<IActionResult> OnPostRevertAsync(long correctionId) => RunAsync(async doc =>
    {
        await Invoices.RevertCorrectionAsync(doc, correctionId);
        return null;
    });

    /// <summary>The document is right as it stands: it leaves the queue, and the next one comes up.</summary>
    public async Task<IActionResult> OnPostReviewedAsync()
    {
        var next = await overview.NextToReviewAsync(Id, HttpContext.RequestAborted);
        var result = await RunAsync(async doc =>
        {
            await Invoices.MarkReviewedAsync(doc);
            return next is null ? $"{doc.DisplayName} ist bestätigt. Es wartet kein weiterer Beleg." : $"{doc.DisplayName} ist bestätigt. Hier ist der nächste.";
        });
        return next is { } id && result is RedirectToPageResult ? RedirectToPage(new { id }) : result;
    }

    public Task<IActionResult> OnPostReprocessAsync() => RunAsync(async doc =>
    {
        await Invoices.ReprocessAsync(doc);
        return null;
    });

    public Task<IActionResult> OnPostXRechnungAsync() => RunAsync(async doc =>
    {
        await Invoices.GenerateXRechnungAsync(doc, null);
        return "Die XRechnung ist fertig und geprüft.";
    });

    public async Task<IActionResult> OnPostDeleteAsync()
    {
        if (await TrackedAsync() is not { } doc)
        {
            return RedirectToPage("/Invoices/Index");
        }

        await Invoices.DeleteAsync(doc);
        await log.LogAsync("Beleg gelöscht", nameof(InvoiceDocument), doc.Id, doc.DisplayName);
        counts.Invalidate();
        Flash($"{doc.DisplayName} ist gelöscht.");
        return RedirectToPage("/Invoices/Index");
    }

    /// <summary>An image is shown by the browser itself when no pages could be drawn; everything else that is a PDF gets the browser's own view.</summary>
    public bool ShowsInBrowser => Doc.FileKind == nameof(FileKind.Pdf) || (Doc.FileKind == nameof(FileKind.Image) && Doc.ContentType != "image/tiff");
}
