using InvoiceMesh.Core.Mapping;
using InvoiceMesh.Core.Schemas;
using InvoiceMesh.Services;
using InvoiceMesh.UiKit;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Schemas;

/// <summary>A real document with these fields: what the draft changes in it, every value, and what the document says that no field takes. Nothing is stored.</summary>
public sealed class TestModel(DefinitionEditor editor, DefinitionPreview preview) : SchemaPage(editor, preview)
{
    public sealed record Difference(string Field, string? Before, string? After, bool IsWorse);

    public sealed record ValueRow(string Label, string? Value, string? Problem, bool IsBad);

    public sealed record ValueGroup(string Title, IReadOnlyList<ValueRow> Rows);

    public DraftResult? Outcome { get; private set; }

    public IReadOnlyList<Difference> Differences { get; private set; } = [];

    public IReadOnlyList<ValueGroup> Values { get; private set; } = [];

    /// <summary>What the document says and no field takes, each with the page that makes a field of it.</summary>
    public IReadOnlyList<UnusedSource> Unused { get; private set; } = [];

    /// <summary>The mapping the document gets, when it is not the one for every format.</summary>
    public string? VariantName { get; private set; }

    protected override string TabKey => "test";

    public async Task<IActionResult> OnGetAsync()
    {
        if (!await LoadAsync())
        {
            return NotFound();
        }

        await LoadSampleAsync();
        if (Sample is null)
        {
            return Page();
        }

        Outcome = DefinitionPreview.Compare(Work, Sample);
        VariantName = Outcome.Mapping == Work.Mappings.FirstOrDefault() ? null : Outcome.Mapping.Set.Name;
        string? Text(FieldOutcome? outcome, string? value) => value is null ? null : SchemaUi.ValueText(outcome is null ? null : (Work.Definition.Find(outcome.Target) ?? Work.ActiveDefinition?.Find(outcome.Target))?.Field.Type, value, outcome?.Source);
        Differences = [.. Outcome.Changes.Select(c => new Difference(Name(c.New ?? c.Old!), Text(c.Old, c.Before), Text(c.New, c.After), c.IsWorse))];
        Values = [.. Outcome.After.Report.Fields.GroupBy(f => (f.GroupLabel, f.Item)).Select(g => new ValueGroup(g.Key.Item is { } n ? $"{g.Key.GroupLabel} {n}" : g.Key.GroupLabel,
            [.. g.Select(f => new ValueRow(f.FieldLabel, Text(f, f.Value), f.Message, f.Status == FieldStatus.Invalid || (f.Required && f.Value is null)))]))];
        Unused = Outcome.After.Report.Unused;
        return Page();
    }

    private static string Name(FieldOutcome f) => $"{f.GroupLabel}{(f.Item is { } n ? $" {n}" : "")}: {f.FieldLabel}";
}
