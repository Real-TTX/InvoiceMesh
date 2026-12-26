using InvoiceMesh.Core.Semantics;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Automation;
using InvoiceMesh.Services.Documents;
using InvoiceMesh.UiKit;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Invoices;

/// <summary>What happened to a document, the newest first, and what people changed (each change can be taken back). The runs of the program stand behind "Technische Angaben".</summary>
public sealed class HistoryModel(InvoiceService invoices, DocumentHistoryService history, DefinitionService definitions) : InvoicePage(invoices)
{
    protected override string TabKey => "history";

    public DocumentHistory History { get; private set; } = null!;

    /// <summary>One thing a person did: a value that changed, or a line that was deleted with everything in it.</summary>
    /// <param name="Correction">Set for a single value that can be taken back.</param>
    /// <param name="Action">Set for a deleted line that can be brought back as a whole.</param>
    /// <param name="Past">What is said of a change that does not count any more.</param>
    /// <param name="IsFilledIn">Set for what InvoiceMesh filled in: it is taken back as a whole.</param>
    public sealed record Change(string Title, string? Detail, string Meta, long? Correction = null, Guid? Action = null, string? Past = null, bool IsFilledIn = false);

    /// <summary>What people changed, the newest first. A confirmed value is no change: it stands in the history.</summary>
    public IReadOnlyList<Change> Changes { get; private set; } = [];

    private readonly Dictionary<(long? Schema, string Key), string> _fields = [];

    public async Task<IActionResult> OnGetAsync()
    {
        if (!await LoadAsync())
        {
            return NotFound();
        }

        History = await history.OfAsync(Id, HttpContext.RequestAborted);
        foreach (var list in Ctx.Corrections.Where(c => c.Scope == CorrectionScope.Target).GroupBy(c => c.TargetSchemaId))
        {
            // Also those of fields that were deleted since, under the names they had.
            var keys = list.Select(c => c.Key).Distinct().ToList();
            foreach (var (key, name) in keys.Zip(await definitions.NamesAsync(list.Key ?? 0, keys, HttpContext.RequestAborted)))
            {
                _fields[(list.Key, key)] = name;
            }
        }

        HashSet<long> active = [.. Ctx.ActiveCorrections().Select(c => c.Id)];
        Changes = [.. FilledIn(), .. Ctx.Corrections.Where(c => (c.PreviousValue != c.Value || c.Reverted) && !IsOfCompletion(c) && c.Reason != InvoiceService.CompletionTakenBack).GroupBy(c => c.ActionId ?? Guid.NewGuid()).OrderByDescending(g => g.Max(c => c.Id)).SelectMany(g => ChangesOf([.. g.OrderByDescending(c => c.Id)], active))];
        return Page();
    }

    /// <summary>Also a value that a person only brought back stands in the entry of the others that were filled in.</summary>
    private static bool IsOfCompletion(InvoiceCorrection c) => c.FilledFor is not null && (c.UserName == InvoiceService.ByItself || !c.Reverted);

    /// <summary>What was filled in and still counts is one entry: value by value it would hide what people did.</summary>
    private IEnumerable<Change> FilledIn()
    {
        var filled = Ctx.ActiveCorrections(CorrectionScope.Source).Where(c => c.FilledFor is not null).ToList();
        return filled.Count == 0 ? [] : [new Change($"{Ui.CountNoun(filled.Count, "Angaben")} ergänzt", string.Join(", ", filled.Select(NameOf).Distinct()), $"{InvoiceService.ByItself} · {Fmt.Moment(filled.Max(c => c.CreateDate))}", IsFilledIn: true)];
    }

    private IEnumerable<Change> ChangesOf(IReadOnlyList<InvoiceCorrection> done, HashSet<long> active)
    {
        static string Meta(InvoiceCorrection c, string? reason) => string.Join(" · ", new[] { c.UserName, Fmt.Moment(c.CreateDate), reason }.Where(t => !string.IsNullOrWhiteSpace(t)));
        var item = InvoiceService.ItemOf(done);
        if (item is not null && done[0].Reason == InvoiceService.DeletedReason(item))
        {
            // Its values one by one would be a line that comes back in pieces.
            var counts = done.Any(c => active.Contains(c.Id));
            var what = done.Select(c => (Id: c.Key[(c.Key.LastIndexOf('/') + 1)..], c.PreviousValue)).FirstOrDefault(v => v.Id is "BT-153" or "BT-97" or "BT-104").PreviousValue;
            yield return new Change(done[0].Reason!, what, Meta(done[0], null), Action: counts ? done[0].ActionId : null, Past: counts ? null : "zurückgenommen");
            yield break;
        }

        var isRestored = item is not null && done[0].Reason == InvoiceService.RestoredReason(item);
        if (isRestored)
        {
            yield return new Change(done[0].Reason!, null, Meta(done[0], null));
        }

        foreach (var c in done.Where(c => !isRestored || active.Contains(c.Id)))
        {
            var counts = active.Contains(c.Id);
            if (c is { Ended: true, Reverted: true })
            {
                yield return new Change(NameOf(c), TextOf(c, c.PreviousValue), Meta(c, null), Past: "Feld gelöscht");
                continue;
            }

            yield return new Change(NameOf(c), $"{TextOf(c, c.PreviousValue)} → {(c.Reverted ? "wie ausgelesen" : TextOf(c, c.Value))}", Meta(c, isRestored ? null : c.Reason), Correction: counts ? c.Id : null, Past: counts ? null : c.Reverted ? "zurückgenommen" : "überholt");
        }
    }

    /// <summary>The field a correction belongs to in words: "Position 2: Menge", or the name of a field of the target data.</summary>
    public string NameOf(InvoiceCorrection c)
        => c.Scope == CorrectionScope.Source ? SemanticCatalog.LabelOfKey(c.Key) : _fields.GetValueOrDefault((c.TargetSchemaId, c.Key), c.Key);

    public string TextOf(InvoiceCorrection c, string? value)
        => value is null ? "leer" : c.Scope == CorrectionScope.Target ? value
            : ValueText.Of(SemanticDocument.TryParseItemKey(c.Key, out _, out _, out var field) ? field : c.Key, value, Ctx.Corrected.Get("BT-5"));

    public static string Icon(string kind) => kind switch
    {
        "Eingang" => "upload",
        "Verarbeitet" or "Geprüft" or InvoiceService.Confirmed or "Werte bestätigt" => "check-circle",
        "Verarbeitung fehlgeschlagen" or "XRechnung nicht erzeugt" => "x-circle",
        "XRechnung erzeugt" => "file-code",
        "PDF erzeugt" => "file-text",
        "Korrektur" => "edit",
        InvoiceService.Completed => "sparkles",
        "Korrektur zurückgenommen" or InvoiceService.CompletionTakenBack or "Bestätigung zurückgenommen" or "Wiederhergestellt" => "undo",
        "Freigegeben" => "share",
        MailFilingService.Filed => "mail",
        _ => "refresh",
    };

    public static string Tone(string kind) => kind switch
    {
        "Verarbeitet" or "Geprüft" or InvoiceService.Confirmed or "Werte bestätigt" or "XRechnung erzeugt" or "PDF erzeugt" or MailFilingService.Filed => "ok",
        "Verarbeitung fehlgeschlagen" or "XRechnung nicht erzeugt" => "error",
        _ => "info",
    };

    public Task<IActionResult> OnPostRevertAsync(long correctionId) => RunAsync(async doc =>
    {
        await Invoices.RevertCorrectionAsync(doc, correctionId);
        return "Die Änderung ist zurückgenommen.";
    });

    public Task<IActionResult> OnPostTakeBackCompletionAsync() => RunAsync(async doc =>
    {
        await Invoices.TakeBackCompletionAsync(doc);
        return "Die ergänzten Angaben sind wieder leer.";
    });

    /// <summary>A deleted line is there again with all its values.</summary>
    public Task<IActionResult> OnPostUndoAsync(Guid done) => RunAsync(async doc => await Invoices.UndoAsync(doc, done) is { } item ? $"{item} ist wieder da." : "Die Änderung ist zurückgenommen.");

    private async Task<IActionResult> RunAsync(Func<InvoiceDocument, Task<string>> action)
    {
        var doc = await TrackedAsync();
        if (doc is null)
        {
            return NotFound();
        }

        try
        {
            Flash(await action(doc));
        }
        catch (Exception ex) when (ex is InvoiceException or DefinitionException)
        {
            FlashError(ex.Message);
        }

        return Back("/Invoices/History");
    }
}
