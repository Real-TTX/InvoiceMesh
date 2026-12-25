using InvoiceMesh.Core.Mapping;
using InvoiceMesh.Core.Schemas;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.UiKit;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Schemas;

/// <summary>Before the draft is put in force: what it changes, and what that does to the documents there are.</summary>
public sealed class ActivateModel(DefinitionEditor editor, DefinitionPreview preview, ActivityLogger log, NavCounts counts) : SchemaPage(editor, preview)
{
    public IReadOnlyList<DefinitionChange> Changes { get; private set; } = [];

    public DraftImpact Impact { get; private set; } = null!;

    /// <summary>What cannot be put in force like this.</summary>
    public IReadOnlyList<string> Problems { get; private set; } = [];

    /// <summary>Fields nothing fills, by name: they stay empty in every document.</summary>
    public IReadOnlyList<string> WithoutSource { get; private set; } = [];

    /// <summary>The exports that name something the draft no longer has.</summary>
    public IReadOnlyList<ExportLoss> Exports { get; private set; } = [];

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
        WithoutSource = [.. Work.Definition.AllFields().Where(f => string.IsNullOrEmpty(f.Field.DefaultValue) && !Work.Mappings.Any(m => m.Definition.RulesFor(SchemaDefinition.Target(f.Group.Key, f.Field.Key)).Any()))
            .Select(f => $"{f.Group.Label}: {f.Field.Label}")];
        return Page();
    }

    /// <summary>A value of the impact in the way people read it.</summary>
    public string? Text(ImpactField field, string? value)
        => value is null ? null : SchemaUi.ValueText(Work.Definition.AllFields().Where(f => f.Group.Label == field.Group && f.Field.Label == field.Field).Select(f => (FieldType?)f.Field.Type).FirstOrDefault(), value);

    public async Task<IActionResult> OnPostAsync(string? note)
    {
        if (await TryAsync(() => Editor.ActivateAsync(Id, note is { Length: > 500 } ? note[..500] : note, Aborted)) is { } error)
        {
            FlashError(error);
            return Redirect($"/Schemas/Activate?id={Id}");
        }

        await log.LogAsync("Felder aktiviert", nameof(TargetSchema), Id, note);
        counts.Invalidate();
        Flash("Die Felder sind aktiv.");
        return Redirect(EditUrl);
    }
}
