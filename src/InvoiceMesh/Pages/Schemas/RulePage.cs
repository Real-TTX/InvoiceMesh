using InvoiceMesh.Core.Mapping;
using InvoiceMesh.Core.Schemas;
using InvoiceMesh.Services;
using InvoiceMesh.UiKit;
using MatUi.Razor;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Schemas;

/// <summary>What a field gets in the sample document: one value, or one per item of its list.</summary>
public sealed record ResultRow(int? Item, string? Text, FieldStatus Status, string? Message);

public sealed record ResultView(IReadOnlyList<ResultRow> Rows, int More, string? Document, IReadOnlyList<Choice> Samples, long? SampleId);

/// <summary>
/// A page with a rule: the sources of a value, what is done with it, and beside that what comes out in a real document. The form is sent with every change and drawn again from what it
/// holds; nothing is stored before "Speichern".
/// </summary>
public abstract class RulePage(DefinitionEditor editor, DefinitionPreview preview) : SchemaPage(editor, preview)
{
    /// <summary>So many items of a list are shown as the result.</summary>
    private const int ResultLimit = 6;

    [BindProperty(SupportsGet = true, Name = "group")]
    public string? GroupKey { get; set; }

    [BindProperty(SupportsGet = true, Name = "field")]
    public string? FieldKey { get; set; }

    [BindProperty]
    public RuleInput Rule { get; set; } = new();

    public RuleView View { get; private set; } = null!;

    public ResultView Result { get; private set; } = null!;

    public IReadOnlyList<SourceOption> Options { get; private set; } = [];

    protected override string TabKey => "fields";

    /// <summary>The sources a field of this group can have, with the values of the sample.</summary>
    protected void LoadOptions(SchemaGroup? group)
    {
        var mapping = Work.Mapping.Definition;
        Options = group is { Repeating: true }
            ? SourceCatalog.Item(SampleInput, mapping.CollectionOf(group.Key), group.Parent is { Length: > 0 } parent ? mapping.CollectionOf(parent) : null)
            : SourceCatalog.Document(SampleInput);
    }

    /// <summary>
    /// Takes in what was chosen last and checks the changes, before saving. If the page is shown again, its fields are drawn from the rule and not from what was sent: a source that has
    /// joined the list would otherwise stand in its picker as well, by its reference, and be added once more.
    /// </summary>
    protected void TakeRule()
    {
        Rule.Apply(null);
        foreach (var sent in ModelState.Where(e => e.Key.StartsWith(nameof(Rule) + ".", StringComparison.OrdinalIgnoreCase) && e.Value?.Errors.Count is null or 0).Select(e => e.Key).ToList())
        {
            ModelState.Remove(sent);
        }

        Rule.Check(ModelState);
    }

    /// <summary>What the page shows of the rule: the form and its result with the definitions as they would be after saving.</summary>
    protected void Show(string target, FieldType? type, SchemaEdit edit)
    {
        var outcomes = TryOut(edit.Schema, edit.Mapping)?.Report.Fields.Where(f => string.Equals(f.Target, target, StringComparison.OrdinalIgnoreCase)).ToList() ?? [];
        Result = new ResultView([.. outcomes.Take(ResultLimit).Select(o => new ResultRow(o.Item, o.Value is null ? null : SchemaUi.ValueText(type, o.Value, o.Source), o.Status, o.Message))], Math.Max(0, outcomes.Count - ResultLimit),
            Sample?.Doc.DisplayName, SampleChoices, Sample?.Doc.Id);
        View = new RuleView(Rule, Options, type, ValueOf(outcomes.FirstOrDefault()?.Candidates ?? []));
    }

    private Func<string, string?> ValueOf(IReadOnlyList<SourceCandidate> candidates) => source =>
    {
        var value = candidates.FirstOrDefault(c => string.Equals(c.Source, source, StringComparison.OrdinalIgnoreCase))?.Value
                    ?? Options.FirstOrDefault(o => string.Equals(o.Reference, source, StringComparison.OrdinalIgnoreCase))?.Sample
                    ?? (SourceName.Split(source) is { Kind: "const" } fixedValue ? fixedValue.Name : null);
        return SchemaUi.SourceText(source, value);
    };
}
