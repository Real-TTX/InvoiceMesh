using InvoiceMesh.Core.Semantics;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Documents;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Invoices;

/// <summary>What happened to a document, the newest first, and what people changed (each change can be taken back). The runs of the program stand behind "Technische Angaben".</summary>
public sealed class HistoryModel(InvoiceService invoices, DocumentHistoryService history, DefinitionService definitions) : InvoicePage(invoices)
{
    protected override string TabKey => "history";

    public DocumentHistory History { get; private set; } = null!;

    /// <summary>The ids of the corrections that count now: only these can be taken back.</summary>
    public HashSet<long> Active { get; private set; } = [];

    private readonly Dictionary<(long? Schema, string Key), string> _fields = [];

    public async Task<IActionResult> OnGetAsync()
    {
        if (!await LoadAsync())
        {
            return NotFound();
        }

        History = await history.OfAsync(Id, HttpContext.RequestAborted);
        Active = [.. Ctx.ActiveCorrections().Select(c => c.Id)];
        foreach (var list in Ctx.Corrections.Where(c => c.Scope == CorrectionScope.Target).GroupBy(c => c.TargetSchemaId))
        {
            // Also those of fields that were deleted since, under the names they had.
            var keys = list.Select(c => c.Key).Distinct().ToList();
            foreach (var (key, name) in keys.Zip(await definitions.NamesAsync(list.Key ?? 0, keys, HttpContext.RequestAborted)))
            {
                _fields[(list.Key, key)] = name;
            }
        }

        return Page();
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
        "Verarbeitet" or "Geprüft" or "Werte bestätigt" => "check-circle",
        "Verarbeitung fehlgeschlagen" or "XRechnung nicht erzeugt" => "x-circle",
        "XRechnung erzeugt" => "file-code",
        "PDF erzeugt" => "file-text",
        "Korrektur" => "edit",
        "Korrektur zurückgenommen" => "undo",
        "Freigegeben" => "share",
        _ => "refresh",
    };

    public static string Tone(string kind) => kind switch
    {
        "Verarbeitet" or "Geprüft" or "Werte bestätigt" or "XRechnung erzeugt" or "PDF erzeugt" => "ok",
        "Verarbeitung fehlgeschlagen" or "XRechnung nicht erzeugt" => "error",
        _ => "info",
    };

    public async Task<IActionResult> OnPostRevertAsync(long correctionId)
    {
        var doc = await TrackedAsync();
        if (doc is null)
        {
            return NotFound();
        }

        try
        {
            await Invoices.RevertCorrectionAsync(doc, correctionId);
            Flash("Die Änderung ist zurückgenommen.");
        }
        catch (Exception ex) when (ex is InvoiceException or DefinitionException)
        {
            FlashError(ex.Message);
        }

        return Back("/Invoices/History");
    }
}
