using InvoiceMesh.Core.Mapping;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.UiKit;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Schemas;

/// <summary>One state of the fields that was in force: what it changed, all its fields with their sources, and the way to bring it back as a draft.</summary>
public sealed class VersionModel(DefinitionEditor editor, DefinitionPreview preview, ActivityLogger log, NavCounts counts) : SchemaPage(editor, preview)
{
    /// <summary>The moment the state was put in force, as ticks.</summary>
    [BindProperty(SupportsGet = true, Name = "stand")]
    public long Stand { get; set; }

    public DefinitionState State { get; private set; } = null!;

    public DefinitionPair Definitions { get; private set; } = null!;

    protected override string TabKey => "versions";

    private async Task<bool> PrepareAsync()
    {
        if (!await LoadAsync("Version") || (await Editor.StatesAsync(Id, Aborted)).FirstOrDefault(s => s.Date.Ticks == Stand) is not { } state)
        {
            return false;
        }

        State = state;
        Definitions = DefinitionEditor.PairOf(state);
        var title = $"Version vom {Fmt.Moment(state.Date)}";
        Head(title, string.Join(" · ", new[] { state.By, state.Note }.Where(s => !string.IsNullOrWhiteSpace(s))), ("Meine Felder", "/Schemas"), (Work.Schema.Name, EditUrl), ("Versionen", $"/Schemas/Versions?id={Id}"), (title, null));
        ViewData["ActiveHref"] = "/Schemas";
        ViewData["TitlePill"] = state.IsCurrent ? Labels.Pill(VersionState.Active) : null;
        return true;
    }

    public async Task<IActionResult> OnGetAsync() => await PrepareAsync() ? Page() : NotFound();

    public async Task<IActionResult> OnPostAsync()
    {
        if (!await PrepareAsync())
        {
            return NotFound();
        }

        var differs = false;
        if (await TryAsync(async () => differs = await Editor.RestoreAsync(Id, State.Date, Aborted)) is { } error)
        {
            FlashError(error);
            return Redirect($"/Schemas/Version?id={Id}&stand={Stand}");
        }

        await log.LogAsync("Version als Entwurf übernommen", nameof(TargetSchema), Id, Fmt.Moment(State.Date));
        counts.Invalidate();
        Flash(differs ? "Die alte Version ist jetzt dein Entwurf." : "Diese Version ist gleich der aktiven.");
        return Redirect(EditUrl);
    }
}
