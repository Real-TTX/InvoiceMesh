using InvoiceMesh.Services;
using InvoiceMesh.UiKit;

namespace InvoiceMesh.Pages.Admin.Formats;

/// <summary>The standards InvoiceMesh recognises, one line each; an administrator can add more (a national format, a new version).</summary>
public sealed class IndexModel(FormatService formats) : PageModelBase
{
    public TableModel Table { get; private set; } = null!;

    public async Task OnGetAsync()
    {
        Head("Formate", null, ("Einstellungen", null), ("Formate", null));
        Table = TableModel.Of("format-table", "Formate", await formats.ListAsync(HttpContext.RequestAborted),
        [
            (new TableColumn("Standard"), f => Ui.NameWithSub(f.Name, UrlOf(f), string.Join(", ", f.Profiles))),
            (new TableColumn("Versionen", HideOnPhone: true), f => Ui.Text(string.Join(", ", f.Versions))),
            (new TableColumn("Geprüft nach", HideOnPhone: true), f => Ui.Text(FormatService.RulesText(f.Rules))),
            (new TableColumn("Belege", Numeric: true), f => Ui.Text(Fmt.Integer(f.Documents))),
            (new TableColumn("Herkunft", HideOnPhone: true), f => f.CustomIndex is null ? Ui.Pill("Eingebaut", "plain") : Ui.Pill("Eigenes", "accent")),
        ],
        f => UrlOf(f) is { } url ? [new RowAction("edit", $"{f.Name} bearbeiten", url)] : []);
    }

    private static string? UrlOf(KnownStandard f) => f.CustomIndex is { } index ? $"/Admin/Formats/Edit?index={index}" : null;
}
