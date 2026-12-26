using InvoiceMesh.Core.Mapping;
using InvoiceMesh.Core.Schemas;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.UiKit;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Schemas;

/// <summary>Before the draft is put in force: what it changes, and what that does to the documents there are.</summary>
public sealed class ActivateModel(DefinitionEditor editor, DefinitionPreview preview, DefinitionService definitions, ActivityLogger log, NavCounts counts) : SchemaPage(editor, preview)
{
    public IReadOnlyList<DefinitionChange> Changes { get; private set; } = [];

    public DraftImpact Impact { get; private set; } = null!;

    /// <summary>What cannot be put in force like this.</summary>
    public IReadOnlyList<string> Problems { get; private set; } = [];

    /// <summary>Fields nothing fills, by name: they stay empty in every document.</summary>
    public IReadOnlyList<string> WithoutSource { get; private set; } = [];

    /// <summary>The exports that name something the draft no longer has.</summary>
    public IReadOnlyList<ExportLoss> Exports { get; private set; } = [];

    /// <summary>The fields new documents get, when they are not these: then the page offers to change that right here. Null when nothing is to be asked.</summary>
    public string? InUse { get; private set; }

    protected override string TabKey => "fields";

    public async Task<IActionResult> OnGetAsync()
    {
        if (!await LoadAsync("Aktivieren"))
        {
            return NotFound();
        }

        if (!Work.HasDraft)
        {
            return Redirect(EditUrl);
        }

        Changes = Work.Changes();
        Impact = await Preview.ImpactAsync(Work, Aborted);
        Exports = await Preview.ExportsAsync(Work, Aborted);
        Problems = Work.Definition.Problems();
        InUse = Work.Schema.IsDefault ? null : await definitions.DefaultNameAsync(Aborted);
        WithoutSource = [.. Work.Definition.AllFields().Where(f => string.IsNullOrEmpty(f.Field.DefaultValue) && !Work.Mappings.Any(m => m.Definition.RulesFor(SchemaDefinition.Target(f.Group.Key, f.Field.Key)).Any()))
            .Select(f => $"{f.Group.Label}: {f.Field.Label}")];
        return Page();
    }

    /// <summary>A value of the impact in the way people read it.</summary>
    public string? Text(ImpactField field, string? value)
        => value is null ? null : SchemaUi.ValueText(Work.Definition.AllFields().Where(f => f.Group.Label == field.Group && f.Field.Label == field.Field).Select(f => (FieldType?)f.Field.Type).FirstOrDefault(), value);

    public async Task<IActionResult> OnPostAsync(string? note, bool forNew = false)
    {
        if (!await LoadAsync())
        {
            return NotFound();
        }

        if (await TryAsync(() => Editor.ActivateAsync(Id, note is { Length: > 500 } ? note[..500] : note, forNew, Aborted)) is { } error)
        {
            FlashError(error);
            return Redirect($"/Schemas/Activate?id={Id}");
        }

        await log.LogAsync("Felder aktiviert", nameof(TargetSchema), Id, note);
        counts.Invalidate();
        var inUse = forNew || Work.Schema.IsDefault ? null : await definitions.DefaultNameAsync(Aborted);
        Flash(forNew ? "Aktiv. Neue Belege bekommen ab jetzt diese Felder." : inUse is null || inUse == Work.Schema.Name ? "Die Felder sind aktiv." : $"Aktiv. Neue Belege bekommen weiter „{inUse}“.");
        return Redirect(EditUrl);
    }
}
