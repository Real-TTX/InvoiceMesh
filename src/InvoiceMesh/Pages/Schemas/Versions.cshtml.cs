using System.Globalization;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.UiKit;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Schemas;

/// <summary>Every state of the fields that was in force, the newest first. Each can be opened and brought back.</summary>
public sealed class VersionsModel(DefinitionEditor editor, DefinitionPreview preview) : SchemaPage(editor, preview)
{
    public TableModel Table { get; private set; } = null!;

    protected override string TabKey => "versions";

    public async Task<IActionResult> OnGetAsync()
    {
        if (!await LoadAsync())
        {
            return NotFound();
        }

        var states = await Editor.StatesAsync(Id, Aborted);
        Table = TableModel.Of("versions", "Versionen", states,
        [
            (new TableColumn("Seit", Primary: true), s => Ui.NameWithSub(Fmt.Moment(s.Date), $"/Schemas/Version?id={Id}&stand={s.Date.Ticks.ToString(CultureInfo.InvariantCulture)}", s.Note)),
            (new TableColumn("Was sich änderte"), s => Summary(s) == s.Note ? Ui.None() : Ui.Text(Summary(s))),
            (new TableColumn("Von", HideOnPhone: true), s => s.By is null ? Ui.None() : Ui.Text(s.By)),
            (new TableColumn("Status"), s => s.IsCurrent ? Labels.Pill(VersionState.Active) : Ui.None()),
        ]) with { EmptyTitle = "Noch keine Version", EmptyText = "Eine Version entsteht, wenn du die Felder aktivierst.", EmptyIcon = "history" };
        return Page();
    }

    private static string Summary(DefinitionState state)
        => state.Changes.Count == 0 ? "Erste Version" : state.Changes[0].Text + (state.Changes.Count == 1 ? "" : $" Und {Ui.Plural(state.Changes.Count - 1, "weitere Änderung", "weitere Änderungen")}.");
}
