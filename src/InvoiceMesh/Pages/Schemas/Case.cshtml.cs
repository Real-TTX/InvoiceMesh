using InvoiceMesh.Core.Mapping;
using InvoiceMesh.Core.Schemas;
using InvoiceMesh.Services;
using InvoiceMesh.UiKit;
using MatUi.Razor;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Schemas;

/// <summary>An exception of a field: for the documents a condition holds for, the value comes from somewhere else.</summary>
public sealed class CaseModel(DefinitionEditor editor, DefinitionPreview preview, NavCounts counts) : RulePage(editor, preview)
{
    public sealed class ConditionInput
    {
        public string? Source { get; set; }

        public ConditionOperator Operator { get; set; }

        public string? Value { get; set; }
    }

    [BindProperty]
    public ConditionInput When { get; set; } = new();

    /// <summary>Which of the exceptions of the field; none for a new one.</summary>
    [BindProperty(SupportsGet = true, Name = "fall")]
    public int? Number { get; set; }

    public SchemaGroup Group { get; private set; } = null!;

    public SchemaField Field { get; private set; } = null!;

    public IReadOnlyList<Choice> ConditionSources { get; private set; } = [];

    /// <summary>Whether the condition holds for the sample document; without a sample or a source nobody knows.</summary>
    public string? SampleValue { get; private set; }

    public static readonly IReadOnlyList<Choice> Operators =
        [.. new[] { ConditionOperator.Equals, ConditionOperator.NotEquals, ConditionOperator.Contains, ConditionOperator.StartsWith, ConditionOperator.IsEmpty, ConditionOperator.IsNotEmpty, ConditionOperator.Matches }
            .Select(o => new Choice(o.ToString(), RuleText.OperatorLabel(o)))];

    public string BackUrl => $"/Schemas/Field?id={Id}&group={GroupKey}&field={FieldKey}{ForQuery}";

    private string Target => SchemaDefinition.Target(Group.Key, Field.Key);

    private async Task<IActionResult?> PrepareAsync()
    {
        if (!await LoadAsync("Ausnahme") || Work.Definition.Find(SchemaDefinition.Target(GroupKey ?? "", FieldKey ?? "")) is not { } found
            || (Number is { } n && (n < 0 || n >= Exceptions(Work.Mapping.Definition, SchemaDefinition.Target(found.Group.Key, found.Field.Key)).Count)))
        {
            return NotFound();
        }

        (Group, Field) = found;
        Head(Number is null ? "Neue Ausnahme" : "Ausnahme", Field.Label, ("Meine Felder", "/Schemas"), (Work.Schema.Name, EditUrl), (Field.Label, BackUrl), ("Ausnahme", null));
        ViewData["ActiveHref"] = "/Schemas";
        await LoadSampleAsync();
        LoadOptions(Group);
        ConditionSources = [.. Options.OrderBy(o => o.Reference.StartsWith("meta:", StringComparison.Ordinal) ? 0 : 1).DistinctBy(o => o.Reference, StringComparer.OrdinalIgnoreCase)
            .Select(o => new Choice(o.Reference, o.Label, SchemaUi.SourceText(o.Reference, o.Sample) ?? o.Section))];
        return null;
    }

    private static List<MappingRule> Exceptions(MappingDefinition mapping, string target) => [.. mapping.RulesFor(target).Where(r => r.Condition is not null)];

    public async Task<IActionResult> OnGetAsync()
    {
        if (await PrepareAsync() is { } stop)
        {
            return stop;
        }

        if (Number is { } n)
        {
            var rule = Exceptions(Work.Mapping.Definition, Target)[n];
            Rule = RuleInput.Of(rule, null);
            When = new ConditionInput { Source = rule.Condition!.Source, Operator = rule.Condition.Operator, Value = rule.Condition.Value };
        }

        ShowForm();
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(string? schritt)
    {
        if (await PrepareAsync() is { } stop)
        {
            return stop;
        }

        if (schritt is not null)
        {
            Rule.Apply(schritt);
            ModelState.Clear();
            ShowForm();
            return Page();
        }

        Rule.Apply(null);
        Rule.Check(ModelState);
        if (string.IsNullOrWhiteSpace(When.Source))
        {
            ModelState.AddModelError("When.Source", "Wähle, woran du diese Rechnungen erkennst.");
        }
        else if (RuleText.NeedsValue(When.Operator) && string.IsNullOrWhiteSpace(When.Value))
        {
            ModelState.AddModelError("When.Value", "Bitte gib den Wert zum Vergleichen ein.");
        }

        if (Rule.Sources.Count == 0 && string.IsNullOrEmpty(Rule.Fixed))
        {
            ModelState.AddModelError("Rule.NewSource", "Wähle eine Quelle oder gib unten einen festen Wert ein.");
        }

        if (!string.IsNullOrEmpty(Rule.Fixed) && !FieldValues.TryConvert(Field, Rule.Fixed, out _, out var message))
        {
            ModelState.AddModelError("Rule.Fixed", message!);
        }

        if (!ModelState.IsValid)
        {
            ShowForm();
            return Page();
        }

        return await SaveAsync(Write, "Die Ausnahme ist gespeichert.");
    }

    public async Task<IActionResult> OnPostDeleteAsync()
    {
        if (await PrepareAsync() is { } stop)
        {
            return stop;
        }

        return await SaveAsync(edit =>
        {
            var rules = edit.Mapping.RulesFor(Target).ToList();
            var gone = Exceptions(edit.Mapping, Target).ElementAtOrDefault(Number ?? -1);
            edit.Mapping.SetRules(Target, [.. rules.Where(r => r != gone)]);
        }, "Die Ausnahme ist gelöscht.");
    }

    private async Task<IActionResult> SaveAsync(Action<SchemaEdit> change, string done)
    {
        if (await TryAsync(() => Editor.EditAsync(Id, For, change, Aborted)) is { } error)
        {
            FlashError(error);
        }
        else
        {
            Flash(done);
        }

        counts.Invalidate();
        return Redirect(BackUrl);
    }

    private void ShowForm()
    {
        var edit = new SchemaEdit(Work.Definition.Clone(), Work.Mapping.Definition.Clone());
        if (!string.IsNullOrWhiteSpace(When.Source))
        {
            Write(edit);
            SampleValue = Sample is null ? null : SchemaUi.SourceText(When.Source, Options.FirstOrDefault(o => string.Equals(o.Reference, When.Source, StringComparison.OrdinalIgnoreCase))?.Sample) ?? "leer";
        }

        Show(Target, Field.Type, edit);
    }

    private void Write(SchemaEdit edit)
    {
        var exceptions = Exceptions(edit.Mapping, Target);
        var before = Number is { } n ? exceptions.ElementAtOrDefault(n) : null;
        var rule = Rule.ToRule(Target, before);
        rule.DefaultValue = string.IsNullOrEmpty(Rule.Fixed) ? null : Rule.Fixed.Trim();
        rule.Condition = new RuleCondition { Source = When.Source!, Operator = When.Operator, Value = RuleText.NeedsValue(When.Operator) ? When.Value?.Trim() : null };
        if (before is null)
        {
            exceptions.Add(rule);
        }
        else
        {
            exceptions[exceptions.IndexOf(before)] = rule;
        }

        edit.Mapping.SetRules(Target, [.. exceptions, .. edit.Mapping.RulesFor(Target).Where(r => r.Condition is null)]);
    }
}
