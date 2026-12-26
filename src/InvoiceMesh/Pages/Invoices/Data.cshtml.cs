using System.Globalization;
using InvoiceMesh.Core.Extraction;
using InvoiceMesh.Core.Mapping;
using InvoiceMesh.Core.Schemas;
using InvoiceMesh.Core.Semantics;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Documents;
using InvoiceMesh.UiKit;
using MatUi.Razor;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Invoices;

/// <summary>
/// The data of a document in the user's schema: every field with its value, and on a click (<c>?feld=invoice.number</c>) the sources it was made from and a field to set it by hand.
/// Beside that the business terms as they were read and as they are after the corrections, and the raw fields.
/// </summary>
public sealed class DataModel(InvoiceService invoices, DefinitionService definitions, NavCounts counts) : InvoicePage(invoices)
{
    /// <summary>One item of a group of the schema (a group that does not repeat has one) with the outcome of its fields.</summary>
    public sealed record SchemaPart(string Group, string Label, int? Item, IReadOnlyList<FieldOutcome> Fields);

    public const int MaxRaw = 400;

    public sealed record TermRow(string Key, string Label, SemanticValue? Extracted, SemanticValue? Current, InvoiceCorrection? Correction);

    protected override string TabKey => "data";

    [BindProperty(SupportsGet = true, Name = "q")]
    public string? RawSearch { get; set; }

    /// <summary>The address of the field that is open ("line[2].quantity").</summary>
    [BindProperty(SupportsGet = true, Name = "feld")]
    public string? OpenField { get; set; }

    /// <summary>Fields without a value are shown too.</summary>
    [BindProperty(SupportsGet = true, Name = "leer")]
    public bool ShowEmpty { get; set; }

    /// <summary>The number of an earlier state of the data to look at; without one the page shows what is current.</summary>
    [BindProperty(SupportsGet = true, Name = "stand")]
    public int? State { get; set; }

    public IReadOnlyList<EarlierState> EarlierStates { get; private set; } = [];

    public FieldOutcome? Open { get; private set; }

    public SchemaField? OpenDefinition { get; private set; }

    /// <summary>The value of the document the open field shows as it is: a correction belongs there. Null for a field that is computed, joined or set by hand; its correction is one of its own.</summary>
    public string? OpenSource { get; private set; }

    /// <summary>What the field of the form holds: every decimal of the value, or what the person typed.</summary>
    public string? OpenValue { get; private set; }

    /// <summary>The correction of the open field that can be taken back.</summary>
    public long? OpenCorrection { get; private set; }

    /// <summary>What the person typed was not saved: the field shows it with the reason.</summary>
    public bool IsRefused { get; private set; }

    public IReadOnlyList<SchemaPart> Parts { get; private set; } = [];

    public int EmptyCount { get; private set; }

    public IReadOnlyList<Choice> SchemaChoices { get; private set; } = [];

    public List<(string Section, List<TermRow> Rows)> Header { get; private set; } = [];

    public List<(string Group, string Label, List<List<TermRow>> Items)> Groups { get; private set; } = [];

    public List<SourceField> Raw { get; private set; } = [];

    public int RawTotal { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        return await LoadAsync(State) ? await ShowAsync() : NotFound();
    }

    private async Task<IActionResult> ShowAsync(string? typed = null)
    {
        EarlierStates = await Invoices.EarlierStatesAsync(Doc, HttpContext.RequestAborted);
        var corrections = Ctx.ActiveCorrections(CorrectionScope.Source).ToDictionary(c => c.Key, StringComparer.OrdinalIgnoreCase);
        TermRow Row(string key, string label) => new(key, label, Ctx.Extracted.Lookup(key), Ctx.Corrected.Lookup(key), corrections.GetValueOrDefault(key));

        // Every term the catalog knows that has a value before or after the corrections, in the order of the catalog; then terms outside the catalog.
        var headerIds = SemanticCatalog.FieldsOf(null).Select(f => f.Id).Concat(Ctx.Extracted.Fields.Keys).Concat(Ctx.Corrected.Fields.Keys).Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(id => Ctx.Extracted.Has(id) || Ctx.Corrected.Has(id) || corrections.ContainsKey(id)).ToList();
        Header = [.. headerIds.GroupBy(id => SemanticCatalog.Field(id)?.Section ?? "Weitere")
            .Select(g => (g.Key, g.Select(id => Row(id, SemanticCatalog.LabelOf(id))).ToList()))];

        foreach (var group in SemanticCatalog.Groups)
        {
            var count = Math.Max(Ctx.Extracted.Items(group.Id).Count, Ctx.Corrected.Items(group.Id).Count);
            if (count == 0)
            {
                continue;
            }

            var items = new List<List<TermRow>>();
            for (var i = 0; i < count; i++)
            {
                // With what is inside of the item: the allowances of a line, the properties of its article, the lines below it.
                var item = $"{group.Id}[{i + 1}]";
                IEnumerable<string> KeysOf(IReadOnlyList<SemanticItem> list) => i < list.Count ? list[i].All(item).Select(v => v.Key) : [];
                items.Add([.. KeysOf(Ctx.Extracted.Items(group.Id)).Union(KeysOf(Ctx.Corrected.Items(group.Id)), StringComparer.OrdinalIgnoreCase).Select(key => Row(key, LabelIn(item, key)))]);
            }

            Groups.Add((group.Id, group.Label, items));
        }

        var raw = Ctx.Raw.AsEnumerable();
        if (!string.IsNullOrWhiteSpace(RawSearch))
        {
            raw = raw.Where(f => f.Path.Contains(RawSearch, StringComparison.OrdinalIgnoreCase) || f.Value.Contains(RawSearch, StringComparison.OrdinalIgnoreCase));
        }

        var all = raw.ToList();
        RawTotal = all.Count;
        Raw = [.. all.Take(MaxRaw)];
        await LoadPartsAsync(typed);
        return Page();
    }

    /// <summary>The label of a value without the item its table is about: "Nachlass 1: Betrag" in the table of a line.</summary>
    private static string LabelIn(string item, string key)
    {
        var inner = key[(item.Length + 1)..];
        return inner.Contains('/', StringComparison.Ordinal) ? SemanticCatalog.LabelOfKey(inner) : SemanticCatalog.LabelOf(inner);
    }

    private async Task LoadPartsAsync(string? typed)
    {
        SchemaChoices = [.. (await definitions.SchemasAsync(HttpContext.RequestAborted)).Select(s => new Choice(s.Id.ToString(CultureInfo.InvariantCulture), s.Name))];
        if (Ctx.Report is not { } report)
        {
            return;
        }

        static bool IsShown(FieldOutcome f) => f.Value is not null || f.Required || f.Status is FieldStatus.Invalid or FieldStatus.Conflict;
        EmptyCount = report.Fields.Count(f => !IsShown(f));
        Parts = [.. report.Fields.GroupBy(f => (Group: f.Target.Split('.')[0], f.Item)).Select(g => new SchemaPart(g.Key.Group, g.First().GroupLabel, g.Key.Item, [.. g.Where(f => ShowEmpty || IsShown(f))])).Where(p => p.Fields.Count > 0)];
        Open = OpenField is null || Ctx.IsOldRevision ? null : report.Fields.FirstOrDefault(f => string.Equals(f.Address, OpenField, StringComparison.OrdinalIgnoreCase));
        if (Open is not null)
        {
            OpenDefinition = Ctx.Schema?.Find(Open.Target)?.Field;
            OpenSource = await SourceOfAsync(Open);
            OpenValue = typed ?? (OpenSource is null ? InputOf(OpenDefinition?.Type, Open.Value) : Ctx.Corrected.Lookup(OpenSource)?.Value);
            OpenCorrection = (OpenSource is null ? Ctx.CorrectionOf(Open) : Ctx.ActiveCorrections(CorrectionScope.Source).FirstOrDefault(c => string.Equals(c.Key, OpenSource, StringComparison.OrdinalIgnoreCase)))?.Id;
        }
    }

    private async Task<string?> SourceOfAsync(FieldOutcome field) => (Sources ?? await Invoices.SourcesAsync(Ctx, HttpContext.RequestAborted))?.Only(field);

    /// <summary>A value of the schema as it stands in the field of a form: with every decimal it has, so that saving it unchanged is no change.</summary>
    private static string InputOf(FieldType? type, string? value) => type switch
    {
        FieldType.Money when SemanticDocument.ParseDecimal(value) is { } n => n.ToString("0.00##########", Fmt.Culture),
        FieldType.Integer or FieldType.Decimal or FieldType.Percent when SemanticDocument.ParseDecimal(value) is { } n => n.ToString("0.############", Fmt.Culture),
        _ => (value ?? "").ReplaceLineEndings("\n"),
    };

    /// <summary>A value of the schema as a person reads it: the date and the number in the German way.</summary>
    public string TextOf(FieldOutcome f) => TextOf(Ctx.Schema?.Find(f.Target)?.Field?.Type, f.Value);

    private static string TextOf(FieldType? type, string? value) => value is null ? "" : type switch
    {
        FieldType.Date when SemanticDocument.ParseDate(value) is { } d => Fmt.Date(d),
        FieldType.Money when SemanticDocument.ParseDecimal(value) is { } n => n.ToString("#,##0.00##", Fmt.Culture),
        FieldType.Decimal or FieldType.Percent when SemanticDocument.ParseDecimal(value) is { } n => n.ToString("#,##0.####", Fmt.Culture),
        FieldType.Boolean => value is "true" ? "ja" : "nein",
        _ => value,
    };

    private async Task<IActionResult> RunAsync(Func<InvoiceDocument, Task> action, object? route = null)
    {
        if (await TrackedAsync() is not { } doc)
        {
            return NotFound();
        }

        try
        {
            await action(doc);
            counts.Invalidate();
        }
        catch (Exception ex) when (ex is InvoiceException or DefinitionException)
        {
            FlashError(ex.Message);
        }

        return RedirectToPage(route ?? new { id = Id });
    }

    /// <summary>
    /// Saves the open field. One that shows a value of the document as it is corrects the document, so that the page, the list, the XRechnung and every export say the same; any other is set by
    /// hand and counts for the user's fields and exports only.
    /// </summary>
    /// <param name="place">For an entry of a list the item of the document it stands for: its number in <paramref name="feld"/> is another one when somebody deleted a line meanwhile.</param>
    public async Task<IActionResult> OnPostFieldAsync(string? feld, string? place, string? value, string? reason, string? opened)
    {
        if (feld is null || !await LoadAsync() || Ctx.Report is null)
        {
            return NotFound();
        }

        var target = SchemaDefinition.TargetOf(feld);
        var outcome = Ctx.Report.Fields.Find(f => place is null ? string.Equals(f.Address, feld, StringComparison.OrdinalIgnoreCase)
            : string.Equals(f.Place, place, StringComparison.OrdinalIgnoreCase) && string.Equals(f.Target, target, StringComparison.OrdinalIgnoreCase));
        if (outcome is null || Ctx.Schema?.Find(outcome.Target)?.Field is not { } field)
        {
            FlashError("Diesen Eintrag gibt es nicht mehr. Es wurde nichts gespeichert.");
            return RedirectToPage(new { id = Id });
        }

        var ct = HttpContext.RequestAborted;
        var source = await SourceOfAsync(outcome);
        var (scope, key) = source is null ? (CorrectionScope.Target, feld) : (CorrectionScope.Source, source);
        var shown = await Invoices.ShownAsync(Ctx, FormState.Parse(opened), scope, ct);
        var term = source?[(source.LastIndexOf('/') + 1)..];
        var isUntouched = term is not null ? ValueText.IsUntouched(term, shown(key), value) : string.Equals(InputOf(field.Type, shown(key)).Trim(), (value ?? "").ReplaceLineEndings("\n").Trim(), StringComparison.Ordinal);
        var changes = new Dictionary<string, string?>();
        if (!isUntouched)
        {
            string? problem = null;
            if (term is not null)
            {
                changes[key] = ValueText.Parse(term, value, out problem);
            }
            else if (string.IsNullOrWhiteSpace(value))
            {
                changes[key] = null;
            }
            else
            {
                changes[key] = FieldValues.TryConvert(field, value, Notation.Form, out var typed, out problem) ? typed?.ToString() : null;
                problem ??= typed is null ? "Der Wert passt nicht zum Feld." : null;
            }

            if (problem is not null)
            {
                return await RefuseAsync(outcome.Address, value, problem);
            }
        }

        try
        {
            var edit = new DocumentEdit(scope, changes) { Reason = reason, SchemaId = source is null ? Ctx.Report.TargetSchemaId : null, Place = source is null ? place : null, Shown = shown, Looked = source is null ? [] : [key] };
            var result = await Invoices.EditAsync(Doc, edit, ct);
            if (result.Conflicts.Count > 0)
            {
                await LoadAsync();
                var now = result.Conflicts[0].Now;
                return await RefuseAsync(outcome.Address, value, ConflictText(result.Conflicts[0], term is null ? TextOf(field.Type, now) : ValueText.Of(term, now, Ctx.Corrected.Get("BT-5"))));
            }

            counts.Invalidate();
            if (result.Count > 0)
            {
                Flash("Gespeichert.");
            }
        }
        catch (Exception ex) when (ex is InvoiceException or DefinitionException)
        {
            FlashError(ex.Message);
        }

        return RedirectToPage(new { id = Id });
    }

    private Task<IActionResult> RefuseAsync(string field, string? typed, string message)
    {
        ModelState.AddModelError("value", message);
        (OpenField, IsRefused) = (field, true);
        return ShowAsync(typed ?? "");
    }

    public Task<IActionResult> OnPostRevertAsync(long correctionId) => RunAsync(doc => Invoices.RevertCorrectionAsync(doc, correctionId));

    /// <summary>Makes the data new in another schema, or in the current versions of schema and mapping.</summary>
    public Task<IActionResult> OnPostSchemaAsync(long? schema) => RunAsync(doc => Invoices.RenormalizeAsync(doc, schema));
}
