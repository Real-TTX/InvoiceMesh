using System.ComponentModel.DataAnnotations;
using InvoiceMesh.Core.Mapping;
using InvoiceMesh.Core.Schemas;
using InvoiceMesh.Services;
using InvoiceMesh.UiKit;
using MatUi.Razor;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Schemas;

/// <summary>A group of fields: its name and, for a list, which entries of the invoice fill it.</summary>
public sealed class GroupModel(DefinitionEditor editor, DefinitionPreview preview, NavCounts counts) : SchemaPage(editor, preview)
{
    public sealed class InputModel
    {
        [StringLength(120, ErrorMessage = "Der Name ist zu lang.")]
        public string? Label { get; set; }

        public bool Repeating { get; set; }

        /// <summary>The list of the document that fills the group ("bg:BG-25").</summary>
        public string? List { get; set; }

        [StringLength(64)]
        public string? Key { get; set; }

        [StringLength(500)]
        public string? Description { get; set; }
    }

    [BindProperty(SupportsGet = true, Name = "group")]
    public string? GroupKey { get; set; }

    /// <summary>The list and the value another page sent somebody here for: the new group is filled from it and gets the value as its first field.</summary>
    [BindProperty(SupportsGet = true, Name = "liste")]
    public string? SourceList { get; set; }

    [BindProperty(SupportsGet = true, Name = "quelle")]
    public string? Source { get; set; }

    [BindProperty]
    public InputModel Input { get; set; } = new();

    public SchemaGroup? Group { get; private set; }

    public bool IsNew => Group is null;

    /// <summary>Whether the group can still become a list or stop being one: with fields in it their sources would no longer fit.</summary>
    public bool CanSwitch => Group is null || (Group.Fields.Count == 0 && !Work.Definition.ChildrenOf(Group).Any());

    public IReadOnlyList<Choice> Lists { get; private set; } = [];

    protected override string TabKey => "fields";

    private async Task<IActionResult?> PrepareAsync()
    {
        if (!await LoadAsync("Gruppe"))
        {
            return NotFound();
        }

        if (GroupKey is not null && (Group = Work.Definition.Group(GroupKey)) is null)
        {
            return NotFound();
        }

        if (Group is null && Work.IsVariant)
        {
            return Redirect($"/Schemas/Group?id={Id}");
        }

        Head(Group?.Label ?? "Neue Gruppe", Work.IsVariant ? $"Quelle für „{Work.Mapping.Set.Name}“" : null, ("Meine Felder", "/Schemas"), (Work.Schema.Name, EditUrl), (Group?.Label ?? "Neue Gruppe", null));
        ViewData["ActiveHref"] = "/Schemas";
        await LoadSampleAsync();

        // The lists inside the lines are offered like any other: what they need around them is made with them.
        var current = Group is null ? null : Work.Mapping.Definition.CollectionOf(Group.Key);
        var options = SourceCatalog.Lists(SampleInput).ToList();
        options.InsertRange(options.FindIndex(o => o.Source == "bg:" + Core.Semantics.SemanticCatalog.Lines) + 1, SourceCatalog.Lists(SampleInput, "bg:" + Core.Semantics.SemanticCatalog.Lines));
        if (current is not null && options.All(o => !string.Equals(o.Source, current, StringComparison.OrdinalIgnoreCase)))
        {
            options.Add(new ListOption(current, SourceName.List(current), 0));
        }

        Lists = [.. options.Select(o => new Choice(o.Source, o.Label, Sample is null ? null : o.Count == 1 ? "1 Eintrag" : $"{o.Count} Einträge"))];
        return null;
    }

    public async Task<IActionResult> OnGetAsync()
    {
        if (await PrepareAsync() is { } stop)
        {
            return stop;
        }

        if (Group is not null)
        {
            Input = new InputModel { Label = Group.Label, Repeating = Group.Repeating, List = Work.Mapping.Definition.CollectionOf(Group.Key), Key = Group.Key, Description = Group.Description };
        }
        else if (SourceList is { Length: > 0 })
        {
            Input = new InputModel { Label = SourceName.List(SourceList), Repeating = true, List = SourceList };
        }

        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (await PrepareAsync() is { } stop)
        {
            return stop;
        }

        var repeating = CanSwitch ? Input.Repeating : Group!.Repeating;
        if (!Work.IsVariant && string.IsNullOrWhiteSpace(Input.Label))
        {
            ModelState.AddModelError("Input.Label", "Bitte gib der Gruppe einen Namen.");
        }

        if (!Work.IsVariant && !string.IsNullOrWhiteSpace(Input.Key) && !SchemaDefinition.IsValidKey(Input.Key))
        {
            ModelState.AddModelError("Input.Key", "Nur Buchstaben, Ziffern und Unterstrich, zuerst ein Buchstabe.");
        }
        else if (!Work.IsVariant && Work.Definition.Groups.Any(g => g != Group && string.Equals(g.Key, Input.Key, StringComparison.OrdinalIgnoreCase)))
        {
            ModelState.AddModelError("Input.Key", "Diesen Namen hat schon eine andere Gruppe.");
        }

        if (repeating && string.IsNullOrWhiteSpace(Input.List))
        {
            ModelState.AddModelError("Input.List", "Wähle, woher die Einträge kommen.");
        }

        if (!ModelState.IsValid)
        {
            return Page();
        }

        var key = "";
        if (await TryAsync(() => Editor.EditAsync(Id, For, edit => key = Write(edit, repeating), Aborted)) is { } error)
        {
            ModelState.AddModelError(string.Empty, error);
            return Page();
        }

        counts.Invalidate();
        Flash($"„{(Work.IsVariant ? Group!.Label : Input.Label)}“ ist gespeichert.");
        return Redirect(IsNew ? $"/Schemas/Field?id={Id}&group={key}{(string.IsNullOrEmpty(Source) ? "" : $"&quelle={Uri.EscapeDataString(Source)}")}" : $"{EditUrl}#g-{key}");
    }

    private string Write(SchemaEdit edit, bool repeating)
    {
        var group = Group is null ? null : edit.Schema.Group(Group.Key) ?? throw new DefinitionException("Diese Gruppe gibt es nicht mehr.");
        if (group is null)
        {
            group = new SchemaGroup { Key = string.IsNullOrWhiteSpace(Input.Key) ? KeyNames.From(Input.Label, edit.Schema.Groups.Select(g => g.Key), "gruppe") : Input.Key };
            edit.Schema.Groups.Add(group);
        }
        else if (!Work.IsVariant && !string.IsNullOrWhiteSpace(Input.Key) && Input.Key != group.Key)
        {
            edit.RenameGroup(group, Input.Key);
        }

        if (!Work.IsVariant)
        {
            (group.Label, group.Repeating, group.Description) = (Input.Label!.Trim(), repeating, string.IsNullOrWhiteSpace(Input.Description) ? null : Input.Description.Trim());
        }

        edit.Mapping.Collections.RemoveAll(c => string.Equals(c.Group, group.Key, StringComparison.OrdinalIgnoreCase));
        if (!group.Repeating)
        {
            group.Parent = null;
            return group.Key;
        }

        edit.Mapping.Collections.Add(new CollectionBinding { Group = group.Key, Source = Input.List! });
        if (!Work.IsVariant)
        {
            Place(edit, group);
        }

        return group.Key;
    }

    /// <summary>Puts a list that lies in the lines into them; the lines are added when they are not there.</summary>
    private void Place(SchemaEdit edit, SchemaGroup group)
    {
        group.Parent = null;
        if (SourceName.Split(Input.List!) is not { Kind: "bg", Name: var list } || Core.Semantics.SemanticCatalog.Group(list)?.Parent is not { } around)
        {
            return;
        }

        if (edit.Schema.ChildrenOf(group).Any())
        {
            throw new DefinitionException($"„{group.Label}“ enthält selbst eine Liste und kann nicht in einer anderen liegen.");
        }

        var outer = KnownFields.All.First(g => g.List == "bg:" + around);
        var parent = KnownFields.GroupIn(edit.Schema, edit.Mapping, outer);
        if (parent is null)
        {
            var added = KnownFields.AddTo(edit.Schema, edit.Mapping, outer, outer.Fields[0]);
            parent = edit.Schema.Find(added)!.Value.Group;
        }

        group.Parent = parent.Key;
        edit.Schema.Groups.Remove(group);
        edit.Schema.Groups.Insert(edit.Schema.Groups.IndexOf(parent) + 1, group);
    }

    public async Task<IActionResult> OnPostDeleteAsync()
    {
        if (await PrepareAsync() is { } stop)
        {
            return stop;
        }

        var error = await TryAsync(() => Editor.EditAsync(Id, null, edit => edit.Schema.Groups.RemoveAll(g => string.Equals(g.Key, Group!.Key, StringComparison.OrdinalIgnoreCase) || string.Equals(g.Parent, Group.Key, StringComparison.OrdinalIgnoreCase)), Aborted));
        if (error is null)
        {
            Flash($"„{Group!.Label}“ ist gelöscht.");
        }
        else
        {
            FlashError(error);
        }

        counts.Invalidate();
        return Redirect(EditUrl);
    }
}
