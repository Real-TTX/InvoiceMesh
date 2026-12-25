using System.ComponentModel.DataAnnotations;
using InvoiceMesh.Core.Mapping;
using InvoiceMesh.Core.Schemas;
using InvoiceMesh.Core.Semantics;
using InvoiceMesh.Services;
using InvoiceMesh.UiKit;
using MatUi.Razor;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Schemas;

/// <summary>
/// One field: what it is called, what kind of value it holds and where the value comes from. A schema and its mapping are one thing for the person who makes them, so both are changed here
/// in one step.
/// </summary>
public sealed class FieldModel(DefinitionEditor editor, DefinitionPreview preview, NavCounts counts) : RulePage(editor, preview)
{
    public sealed class InputModel
    {
        [StringLength(120, ErrorMessage = "Der Name ist zu lang.")]
        public string? Label { get; set; }

        public FieldType Type { get; set; }

        public bool Required { get; set; }

        /// <summary>The key of the group; another one moves the field.</summary>
        public string? Group { get; set; }

        [StringLength(64)]
        public string? Key { get; set; }

        [StringLength(500)]
        public string? Description { get; set; }

        /// <summary>One per line.</summary>
        [StringLength(8000)]
        public string? AllowedValues { get; set; }
    }

    [BindProperty]
    public InputModel Input { get; set; } = new();

    /// <summary>A source chosen on another page ("Als Feld übernehmen").</summary>
    [BindProperty(SupportsGet = true, Name = "quelle")]
    public string? Source { get; set; }

    /// <summary>The list that source stands in ("bg:BG-25"): the field goes into the group filled from it.</summary>
    [BindProperty(SupportsGet = true, Name = "liste")]
    public string? SourceList { get; set; }

    public SchemaGroup? Group { get; private set; }

    public SchemaField? Field { get; private set; }

    public bool IsNew => Field is null;

    /// <summary>The groups the field can stand in; empty when there is nothing to choose.</summary>
    public IReadOnlyList<Choice> Groups { get; private set; } = [];

    /// <summary>The rules with a condition, in words.</summary>
    public IReadOnlyList<string> Cases { get; private set; } = [];

    /// <summary>Whether the mapping for some formats has other sources here than the one for every format.</summary>
    public bool DiffersFromStandard { get; private set; }

    /// <summary>Whether something beyond the plain source is set, so that this part of the page is open.</summary>
    public bool HasMore => Rule.Steps.Count > 0 || !string.IsNullOrEmpty(Rule.Fixed) || Rule.ReportDifferences;

    private string Target => SchemaDefinition.Target(Group!.Key, Field!.Key);

    private async Task<IActionResult?> PrepareAsync()
    {
        if (!await LoadAsync("Feld"))
        {
            return NotFound();
        }

        // The group chosen in the form wins over the one in the address: a new field may be put somewhere else.
        var known = FieldKey is null && GroupKey is null && Source is not null && KnownFields.Find(Plain(Source)) is { } found && (SourceList is null || string.Equals(found.Group.List, SourceList, StringComparison.OrdinalIgnoreCase))
            ? found : ((KnownGroup Group, KnownField Field)?)null;
        Group = Work.Definition.Group(GroupKey ?? "") ?? (known is { } k ? KnownFields.GroupIn(Work.Definition, Work.Mapping.Definition, k.Group) : null)
                ?? (SourceList is null ? null : Work.Definition.Groups.FirstOrDefault(g => string.Equals(Work.Mapping.Definition.CollectionOf(g.Key), SourceList, StringComparison.OrdinalIgnoreCase)));
        if (Group is null && FieldKey is null && known is { Group.List: not null })
        {
            // Its list is not there yet either: the page for many fields adds both.
            return Redirect($"/Schemas/Add?id={Id}&quelle={Uri.EscapeDataString(Source!)}");
        }

        if (Group is null && FieldKey is null && SourceList is not null && string.IsNullOrEmpty(Input.Group) && !Work.IsVariant)
        {
            // A list nobody suggests (the second bank account): first the list, then its field.
            return Redirect($"/Schemas/Group?id={Id}&liste={Uri.EscapeDataString(SourceList)}&quelle={Uri.EscapeDataString(Source ?? "")}");
        }

        if (FieldKey is null)
        {
            Group = Work.Definition.Group(Input.Group ?? "") ?? Group ?? Work.Definition.Groups.FirstOrDefault(g => !g.Repeating) ?? Work.Definition.Groups.FirstOrDefault();
            if (Group is null)
            {
                return Redirect($"/Schemas/Add?id={Id}");
            }

            if (Work.IsVariant)
            {
                return Redirect($"/Schemas/Field?id={Id}&group={Group.Key}");
            }
        }
        else if (Group is null || (Field = Group.Fields.FirstOrDefault(f => string.Equals(f.Key, FieldKey, StringComparison.OrdinalIgnoreCase))) is null)
        {
            return NotFound();
        }

        Head(Field?.Label ?? "Neues Feld", Work.IsVariant ? $"Quelle für „{Work.Mapping.Set.Name}“" : null, ("Meine Felder", "/Schemas"), (Work.Schema.Name, EditUrl), (Field?.Label ?? "Neues Feld", null));
        ViewData["ActiveHref"] = "/Schemas";
        Groups = [.. Work.Definition.Groups.Where(g => Field is null || (!g.Repeating && !Group.Repeating)).Select(g => new Choice(g.Key, g.Label))];
        Cases = Field is null ? [] : [.. Work.Mapping.Definition.RulesFor(Target).Where(r => r.Condition is not null).Select(RuleText.Of)];
        DiffersFromStandard = Work.IsVariant && RuleText.Of(Work.Mapping.Definition.RulesFor(Target)) != RuleText.Of(Work.Mappings[0].Definition.RulesFor(Target));
        await LoadSampleAsync();
        LoadOptions(Group);
        return null;
    }

    public async Task<IActionResult> OnGetAsync()
    {
        if (await PrepareAsync() is { } stop)
        {
            return stop;
        }

        if (Field is not null)
        {
            Input = new InputModel
            {
                Label = Field.Label, Type = Field.Type, Required = Field.Required, Group = Group!.Key, Key = Field.Key, Description = Field.Description, AllowedValues = string.Join('\n', Field.AllowedValues),
            };
            Rule = RuleInput.Of(Work.Mapping.Definition.RulesFor(Target).FirstOrDefault(r => r.Condition is null), Field.DefaultValue);
        }
        else
        {
            Input.Group = Group!.Key;
            if (Source is { Length: > 0 })
            {
                Rule.NewSource = InGroup(Source);
                Rule.Apply(null);
                NameAfterSource();
            }
        }

        ShowForm();
        return Page();
    }

    /// <summary>Stores the field, or, with a step of the form, only draws the page again.</summary>
    public async Task<IActionResult> OnPostAsync(string? schritt, bool next)
    {
        if (await PrepareAsync() is { } stop)
        {
            return stop;
        }

        if (schritt is not null)
        {
            Rule.Apply(schritt);
            NameAfterSource();
            ModelState.Clear();
            ShowForm();
            return Page();
        }

        Rule.Apply(null);
        Rule.Check(ModelState);
        if (!Work.IsVariant)
        {
            // The sources for one format have no name of their own: that is why the attribute does not ask for it.
            if (string.IsNullOrWhiteSpace(Input.Label))
            {
                ModelState.AddModelError("Input.Label", "Bitte gib dem Feld einen Namen.");
            }

            if (Taken(Input.Key) is { } problem)
            {
                ModelState.AddModelError("Input.Key", problem);
            }
        }

        if (!string.IsNullOrEmpty(Rule.Fixed) && !FieldValues.TryConvert(new SchemaField { Label = Input.Label ?? "", Type = Work.IsVariant ? Field!.Type : Input.Type, AllowedValues = Allowed() }, Rule.Fixed, out _, out var message))
        {
            ModelState.AddModelError("Rule.Fixed", message!);
        }

        if (!ModelState.IsValid)
        {
            ShowForm();
            return Page();
        }

        var target = "";
        if (await TryAsync(() => Editor.EditAsync(Id, For, edit => target = Write(edit), Aborted)) is { } error)
        {
            ModelState.AddModelError(string.Empty, error);
            ShowForm();
            return Page();
        }

        counts.Invalidate();
        Flash($"„{(Work.IsVariant ? Field!.Label : Input.Label)}“ ist gespeichert.");
        var parts = target.Split('.');
        return Redirect(next ? $"/Schemas/Field?id={Id}&group={parts[0]}" : $"{EditUrl}#f-{parts[0]}-{parts[1]}");
    }

    public async Task<IActionResult> OnPostDeleteAsync()
    {
        if (await PrepareAsync() is { } stop)
        {
            return stop;
        }

        if (await TryAsync(() => Editor.EditAsync(Id, null, edit => edit.Schema.Group(Group!.Key)?.Fields.RemoveAll(f => f.Key == Field!.Key), Aborted)) is { } error)
        {
            FlashError(error);
        }
        else
        {
            Flash($"„{Field!.Label}“ ist gelöscht.");
        }

        counts.Invalidate();
        return Redirect($"{EditUrl}#g-{Group!.Key}");
    }

    /// <summary>Takes the source of the mapping for every format again.</summary>
    public async Task<IActionResult> OnPostResetAsync()
    {
        if (await PrepareAsync() is { } stop)
        {
            return stop;
        }

        var target = Target;
        if (await TryAsync(() => Editor.EditAsync(Id, For, edit => edit.Mapping.SetRules(target, [.. Work.Mappings[0].Definition.Clone().RulesFor(target)]), Aborted)) is { } error)
        {
            FlashError(error);
        }

        counts.Invalidate();
        return Redirect($"{EditUrl}#f-{Group!.Key}-{Field!.Key}");
    }

    private void ShowForm()
    {
        var edit = new SchemaEdit(Work.Definition.Clone(), Work.Mapping.Definition.Clone());
        var target = Write(edit);
        Show(target, Work.IsVariant ? Field!.Type : Input.Type, edit);
    }

    /// <summary>Writes the form into the definitions and says under which address the field stands then. The preview and the saving do the same.</summary>
    private string Write(SchemaEdit edit)
    {
        var group = edit.Schema.Group(Group!.Key) ?? throw new DefinitionException("Diese Gruppe gibt es nicht mehr.");
        SchemaField field;
        if (IsNew)
        {
            field = new SchemaField { Key = SchemaDefinition.IsValidKey(Input.Key) ? Input.Key! : KeyNames.From(Input.Label, TakenIn(edit.Schema, group)) };
            group.Fields.Add(field);
        }
        else
        {
            field = group.Fields.FirstOrDefault(f => f.Key == Field!.Key) ?? throw new DefinitionException("Dieses Feld gibt es nicht mehr.");
        }

        if (!Work.IsVariant)
        {
            field.Label = string.IsNullOrWhiteSpace(Input.Label) ? "Neues Feld" : Input.Label.Trim();
            (field.Type, field.Required, field.Description) = (Input.Type, Input.Required, string.IsNullOrWhiteSpace(Input.Description) ? null : Input.Description.Trim());
            field.AllowedValues = Allowed();
            field.DefaultValue = string.IsNullOrEmpty(Rule.Fixed) ? null : Rule.Fixed.Trim();
            if (!IsNew && SchemaDefinition.IsValidKey(Input.Key) && Input.Key != field.Key)
            {
                edit.RenameField(group, field, Input.Key!);
            }

            if (!IsNew && Input.Group is { Length: > 0 } wanted && edit.Schema.Group(wanted) is { Repeating: false } other && other != group && !group.Repeating)
            {
                edit.MoveField(group, field, other);
                group = other;
            }
        }

        var target = SchemaDefinition.Target(group.Key, field.Key);
        var before = edit.Mapping.RulesFor(target).ToList();
        var rule = Rule.ToRule(target, before.FirstOrDefault(r => r.Condition is null));
        if (Work.IsVariant && !string.IsNullOrEmpty(Rule.Fixed) && Rule.Fixed != field.DefaultValue)
        {
            rule.DefaultValue = Rule.Fixed.Trim();
        }

        // Without a source there is no rule: the field then has its fixed value, or none.
        edit.Mapping.SetRules(target, [.. before.Where(r => r.Condition is not null), .. rule.Sources.Count == 0 && rule.DefaultValue is null ? Array.Empty<MappingRule>() : [rule]]);
        return target;
    }

    private IEnumerable<string> TakenIn(SchemaDefinition schema, SchemaGroup group) => group.Fields.Where(f => IsNew || f.Key != Field!.Key).Select(f => f.Key).Concat(schema.ChildrenOf(group).Select(c => c.Key));

    private string? Taken(string? key)
        => string.IsNullOrWhiteSpace(key) ? null
            : !SchemaDefinition.IsValidKey(key) ? "Nur Buchstaben, Ziffern und Unterstrich, zuerst ein Buchstabe."
            : TakenIn(Work.Definition, Work.Definition.Group(IsNew ? Group!.Key : Input.Group ?? "") ?? Group!).Contains(key, StringComparer.OrdinalIgnoreCase) ? "Diesen Namen hat schon ein anderes Feld der Gruppe." : null;

    private List<string> Allowed() => [.. (Input.AllowedValues ?? "").ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>A new field without a name takes the name and the type of its source: most of the time that is what is wanted.</summary>
    private void NameAfterSource()
    {
        if (!IsNew || !string.IsNullOrWhiteSpace(Input.Label) || Rule.Sources.Count == 0)
        {
            return;
        }

        var known = KnownFields.Find(Plain(Rule.Sources[0]));
        Input.Label = known?.Field.Field.Label ?? SourceName.Of(Rule.Sources[0]).Split(" › ")[^1];
        Input.Type = known?.Field.Field.Type ?? KnownFields.TypeOf(SourceName.TypeOf(Rule.Sources[0]));
    }

    private static string Plain(string source) => source.StartsWith("head:", StringComparison.OrdinalIgnoreCase) ? "bt:" + source[5..] : source;

    // A value of the document has another reference inside a list, where "bt:" means the item.
    private string InGroup(string source)
        => Group!.Repeating && SourceName.Split(source) is { Kind: "bt" } term && SemanticCatalog.Field(term.Name) is { Group: null }
           && !SemanticCatalog.FieldsOf(SourceName.Split(Work.Mapping.Definition.CollectionOf(Group.Key) ?? "").Name).Any(f => string.Equals(f.Id, term.Name, StringComparison.OrdinalIgnoreCase)) ? "head:" + term.Name : source;
}
