using InvoiceMesh.Core.Mapping;
using InvoiceMesh.Core.Schemas;
using InvoiceMesh.Services;
using InvoiceMesh.UiKit;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Schemas;

/// <summary>
/// The fields of a schema in their groups: what each is called, where its value comes from and what that is in a real document. Fields are put in order here; everything else about one is
/// on its own page. Changes go into the draft.
/// </summary>
public sealed class EditModel(DefinitionEditor editor, DefinitionPreview preview, DefinitionUpdates updates, ActivityLogger log, NavCounts counts) : SchemaPage(editor, preview)
{
    /// <summary>A field in the list: where it comes from in words, its value in the sample, and what is wrong with its source.</summary>
    public sealed record FieldRow(SchemaField Field, string Sources, string? Value, string? Problem);

    public sealed record GroupRows(SchemaGroup Group, SchemaGroup? Outer, string? Source, int? Items, string? Problem, IReadOnlyList<FieldRow> Fields);

    public IReadOnlyList<GroupRows> Groups { get; private set; } = [];

    public int ChangeCount { get; private set; }

    public DefinitionUpdates.Progress Progress => updates.Current;

    protected override string TabKey => "fields";

    public async Task<IActionResult> OnGetAsync()
    {
        if (Id == 0)
        {
            return RedirectToPage("/Schemas/New");
        }

        if (!await LoadAsync())
        {
            return NotFound();
        }

        ChangeCount = Work.Changes().Count;
        await LoadSampleAsync();
        var outcomes = TryOut()?.Report.Fields.ToLookup(f => f.Target, StringComparer.OrdinalIgnoreCase);
        var mapping = Work.Mapping.Definition;
        var problems = MappingCheck.Problems(Work.Definition, mapping).Where(p => p.Kind == MappingProblemKind.Mistake).ToLookup(p => p.Target, p => p.Text, StringComparer.OrdinalIgnoreCase);
        Groups = [.. Work.Definition.Groups.Select(g => new GroupRows(
            g,
            g.Parent is { Length: > 0 } parent ? Work.Definition.Group(parent) : null,
            mapping.CollectionOf(g.Key) is { } source ? SourceName.List(source) : null,
            !g.Repeating || outcomes is null || g.Fields.Count == 0 ? null : outcomes[SchemaDefinition.Target(g.Key, g.Fields[0].Key)].Count(o => o.Item is not null),
            problems[g.Key].FirstOrDefault(),
            [.. g.Fields.Select(f =>
            {
                var target = SchemaDefinition.Target(g.Key, f.Key);
                var sources = RuleText.Of(mapping.RulesFor(target));
                var found = outcomes?[target].FirstOrDefault(o => o.Value is not null);
                return new FieldRow(f, sources.Length > 0 ? sources : f.DefaultValue is { Length: > 0 } standard ? $"Fester Wert „{standard}“" : "", found is null ? null : SchemaUi.ValueText(f.Type, found.Value, found.Source), Short(problems[target].FirstOrDefault(), g, f));
            })]))];
        return Page();
    }

    // "Rechnung: Bestellnummer: es ist keine Quelle gewählt." stands in the row of the field, which says the name already.
    private static string? Short(string? problem, SchemaGroup group, SchemaField field)
        => problem is null ? null : problem.StartsWith($"{group.Label}: {field.Label}: ", StringComparison.Ordinal) && problem[$"{group.Label}: {field.Label}: ".Length..] is { Length: > 0 } text ? char.ToUpper(text[0], Fmt.Culture) + text[1..] : problem;

    /// <summary>Puts the fields of a group into the order they have on the page.</summary>
    public async Task<IActionResult> OnPostOrderAsync(string group, string[] key)
        => await ChangeAsync(edit =>
        {
            if (edit.Schema.Group(group) is { } g)
            {
                InOrder(g.Fields, f => f.Key, key);
            }
        });

    /// <summary>Puts the groups into the order of the dialog.</summary>
    public async Task<IActionResult> OnPostGroupsAsync(string[] key) => await ChangeAsync(edit => InOrder(edit.Schema.Groups, g => g.Key, key));

    // What is not in the list (another tab added it in the meantime) keeps its place at the end.
    private static void InOrder<T>(List<T> items, Func<T, string> keyOf, string[] keys)
    {
        var sorted = items.OrderBy(i => Array.FindIndex(keys, k => string.Equals(k, keyOf(i), StringComparison.OrdinalIgnoreCase)) is var at && at < 0 ? int.MaxValue : at).ToList();
        items.Clear();
        items.AddRange(sorted);
    }

    private async Task<IActionResult> ChangeAsync(Action<SchemaEdit> change)
    {
        if (await TryAsync(() => Editor.EditAsync(Id, For, change, Aborted)) is { } error)
        {
            // The script that stores an order reads the status; a message for the next page would be lost in the answer it throws away.
            if (Request.Headers.XRequestedWith == "fetch")
            {
                return StatusCode(StatusCodes.Status409Conflict);
            }

            FlashError(error);
        }

        counts.Invalidate();
        return Redirect(EditUrl);
    }

    public async Task<IActionResult> OnPostDiscardAsync()
    {
        if (await TryAsync(() => Editor.DiscardAsync(Id, Aborted)) is { } error)
        {
            FlashError(error);
        }
        else
        {
            await log.LogAsync("Entwurf verworfen", nameof(Data.Entities.TargetSchema), Id);
            Flash("Der Entwurf ist verworfen.");
        }

        counts.Invalidate();
        return Redirect(EditUrl);
    }

    /// <summary>How far the documents are, for the bar that shows it.</summary>
    public IActionResult OnGetProgress() => new JsonResult(new { running = updates.Current.IsRunning, done = updates.Current.Done + updates.Current.Failed, total = updates.Current.Total, failed = updates.Current.Failed });
}
