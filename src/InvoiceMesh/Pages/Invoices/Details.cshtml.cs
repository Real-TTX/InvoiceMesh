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
public sealed class DetailsModel(InvoiceService invoices, PreviewService previews, OverviewService overview, DocumentListService documents, ActivityLogger log, NavCounts counts) : InvoicePage(invoices)
{
    protected override string TabKey => "document";

    /// <summary>The key of the value that is open ("BT-9"), or "neu" to add one the reading did not find.</summary>
    [BindProperty(SupportsGet = true, Name = "wert")]
    public string? OpenKey { get; set; }

    public Preview Preview { get; private set; } = Preview.None;

    public DocumentReview Review { get; private set; } = null!;

    public ReviewValue? Open { get; private set; }

    public bool IsAdding { get; private set; }

    /// <summary>What the person typed was not saved: the field shows it with the reason, and leaving it asks first.</summary>
    public bool IsRefused { get; private set; }

    /// <summary>The next document somebody should look at: confirming this one goes on with it.</summary>
    public long? NextId { get; private set; }

    /// <summary>The document that holds the same file and was there before this one, while nobody has decided about this one.</summary>
    public InvoiceDocument? First { get; private set; }

    /// <summary>"Bestätigt von Anna Müller"; null while nobody confirmed it.</summary>
    public string? ConfirmedText { get; private set; }

    /// <summary>It is done and came out of a mailbox, and its XRechnung cannot go back there yet.</summary>
    public bool MissesForMailbox { get; private set; }

    /// <summary>The document of the same mail whose XRechnung goes into the mailbox instead of this one's: what is changed here does not get there.</summary>
    public FiledInstead? FiledInstead { get; private set; }

    /// <summary>What to ask before the document is deleted: also that a mail with its XRechnung stays where it is.</summary>
    public string DeleteQuestion { get; private set; } = "";

    /// <summary>What to ask before a document is confirmed that has errors; null when it has none.</summary>
    public string? OpenErrorsQuestion => Review.Tasks.Count(t => t.Severity == Core.Validation.Severity.Error) switch { 0 => null, 1 => "1 Fehler ist noch offen. Trotzdem bestätigen?", var n => $"{n} Fehler sind noch offen. Trotzdem bestätigen?" };

    /// <summary>What to ask before an XRechnung is made that would leave something out; null when it has everything.</summary>
    public string? XRechnungWarning => Ctx.XRechnungLoss(Invoices.DefaultSyntax(Ctx.Format)) is { } loss ? $"{loss} Trotzdem erstellen?" : null;

    /// <summary>The XRechnung of the data as they are now; one that was written before a correction does not count.</summary>
    public GeneratedFile? XRechnung => Ctx.Files.FirstOrDefault(f => Ctx.IsCurrent(f) && GeneratedFiles.IsXRechnung(f.Kind));

    public async Task<IActionResult> OnGetAsync()
    {
        if (await LoadAsync())
        {
            return await ShowAsync();
        }

        // A bookmark or the history of the browser may lead to a document that was deleted: it can still be brought back.
        return await Invoices.IsDeletedAsync(Id, HttpContext.RequestAborted) ? RedirectToPage("/Invoices/Deleted", new { id = Id }) : NotFound();
    }

    private async Task<IActionResult> ShowAsync()
    {
        var ct = HttpContext.RequestAborted;
        ViewData["Width"] = "wide";
        ViewData["PageClass"] = "im-workpage";
        Preview = IsPending ? Preview.None : await previews.GetAsync(Ctx, ct);
        Review = new DocumentReview(Ctx, Preview.Lines, Preview.IsRendered, Sources);
        if (Ctx.Extraction is not null && !IsPending)
        {
            IsAdding = OpenKey == "neu";
            ModelState.Remove("wert"); // the field of the same name starts empty
            Open = !IsAdding && OpenKey is not null && IsHeaderTerm(OpenKey) ? Review.Value(SemanticCatalog.Field(OpenKey)!.Id) : null;
        }

        NextId = IsOpen ? await overview.NextToReviewAsync(Id, ct) : null;
        First = DocumentViews.IsOpenDouble(Doc) ? await Invoices.FirstOfAsync(Doc, ct) : null;
        MissesForMailbox = await documents.IsIncompleteForMailboxAsync(Id, ct);
        FiledInstead = await documents.FiledInsteadAsync(Id, ct);
        DeleteQuestion = $"{Doc.DisplayName} löschen? Exporte und Links zeigen ihn dann nicht mehr{(await documents.FiledDateAsync(Id, ct) is null ? "." : ", die E-Mail im Postfach bleibt.")}";
        ConfirmedText = Doc.ReviewedDate is null ? null : await Invoices.ConfirmedByAsync(Doc, ct) is { } name ? $"Bestätigt von {name}" : "Bestätigt";
        return Page();
    }

    private static bool IsHeaderTerm(string key) => SemanticCatalog.Field(key) is { Group: null };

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

    /// <summary>
    /// Saves the value that is open. What was typed stays in the field, with the reason beside it, when it does not have the form of its type or when somebody else changed the value meanwhile.
    /// </summary>
    public async Task<IActionResult> OnPostValueAsync(string? key, string? value, string? reason, string? opened)
    {
        if (key is null || !IsHeaderTerm(key))
        {
            return BadRequest();
        }

        if (!await LoadAsync())
        {
            return NotFound();
        }

        var shown = await Invoices.ShownAsync(Ctx, FormState.Parse(opened), CorrectionScope.Source, HttpContext.RequestAborted);
        var changes = new Dictionary<string, string?>();
        if (!ValueText.IsUntouched(key, shown(key), value))
        {
            changes[key] = ValueText.Parse(key, value, out var problem);
            if (problem is not null)
            {
                return await RefuseAsync(key, problem);
            }
        }

        try
        {
            var result = await Invoices.EditAsync(Doc, new DocumentEdit(CorrectionScope.Source, changes) { Reason = reason, Shown = shown, Looked = [key] }, HttpContext.RequestAborted);
            if (result.Conflicts.Count > 0)
            {
                await LoadAsync(); // the field says what is there now
                return await RefuseAsync(key, ConflictText(result.Conflicts[0], ValueText.Of(key, result.Conflicts[0].Now, Ctx.Corrected.Get("BT-5"))));
            }

            counts.Invalidate();
            if (result.Count > 0)
            {
                Flash("Gespeichert." + RememberedText(result.Remembered));
            }
        }
        catch (Exception ex) when (ex is InvoiceException or DefinitionException)
        {
            FlashError(ex.Message);
        }

        return Back();
    }

    private Task<IActionResult> RefuseAsync(string key, string message)
    {
        ModelState.AddModelError("value", message);
        (OpenKey, IsRefused) = (key, true);
        return ShowAsync();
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

    /// <summary>What was filled in from earlier invoices goes again.</summary>
    public Task<IActionResult> OnPostTakeBackCompletionAsync() => RunAsync(async doc =>
    {
        await Invoices.TakeBackCompletionAsync(doc);
        return "Die ergänzten Angaben sind wieder leer.";
    });

    /// <summary>Takes back what was done in one go: a deleted line is there again with all its values.</summary>
    public Task<IActionResult> OnPostUndoAsync(Guid done) => RunAsync(async doc => await Invoices.UndoAsync(doc, done) is { } item ? $"{item} ist wieder da." : "Es ist wieder wie vorher.");

    /// <summary>The document is right as it stands: it leaves the queue, and the next one comes up.</summary>
    public async Task<IActionResult> OnPostReviewedAsync()
    {
        var next = await overview.NextToReviewAsync(Id, HttpContext.RequestAborted);
        var isDone = false;
        var result = await RunAsync(async doc =>
        {
            await Invoices.MarkReviewedAsync(doc);
            isDone = true;
            if (next is null)
            {
                return $"{doc.DisplayName} ist bestätigt. Es wartet kein weiterer Beleg.";
            }

            Offer(new UndoNotice($"{doc.DisplayName} ist bestätigt. Hier ist der nächste.", "Zurücknehmen", $"/Invoices/Details?id={doc.Id}&handler=TakeBack"));
            return null;
        });
        return isDone && next is { } id ? RedirectToPage(new { id }) : result;
    }

    /// <summary>The confirmation was a mistake: the document is to be looked at again.</summary>
    public Task<IActionResult> OnPostTakeBackAsync() => RunAsync(async doc =>
    {
        await Invoices.TakeBackReviewAsync(doc);
        return $"{doc.DisplayName} ist nicht mehr bestätigt.";
    });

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
        Offer(new UndoNotice($"{doc.DisplayName} ist gelöscht.", "Rückgängig", $"/Invoices?handler=Undelete&ids={doc.Id}"));
        return RedirectToPage("/Invoices/Index");
    }
}
