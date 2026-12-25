using InvoiceMesh.Core.Output;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.UiKit;
using MatUi.Razor;
using Microsoft.EntityFrameworkCore;

namespace InvoiceMesh.Pages.Exports;

/// <summary>The profiles: how the files of an export look. Each has a page of its own.</summary>
public sealed class ProfilesModel(ExportService exports) : PageModelBase
{
    public ToolbarModel Toolbar { get; private set; } = null!;

    public PagerModel Pager { get; private set; } = null!;

    public TableModel Table { get; private set; } = null!;

    public async Task OnGetAsync()
    {
        Head("Exporte", null, ("Exporte", "/Exports"), ("Profile", null));
        ViewData["Tabs"] = ExportTabs.Of("profiles", User.IsInRole(nameof(UserRole.Admin)));
        ViewData["ActiveHref"] = "/Exports";
        var spec = new ListSpec<ExportProfile>
        {
            Id = "exports",
            Action = "/Exports/Profiles",
            Label = "Profile",
            Noun = "Profile",
            SearchPlaceholder = "Name ...",
            Search = (q, text) => q.Where(e => EF.Functions.ILike(e.Name, Like.Contains(text)) || EF.Functions.ILike(e.Description ?? "", Like.Contains(text))),
            Sorts = new Dictionary<string, (string, Func<IQueryable<ExportProfile>, bool, IOrderedQueryable<ExportProfile>>)>
            {
                ["name"] = ("Name", (q, d) => d ? q.OrderByDescending(e => e.Name) : q.OrderBy(e => e.Name)),
                ["zuletzt"] = ("Zuletzt exportiert", (q, d) => d ? q.OrderBy(e => e.LastExportDate) : q.OrderByDescending(e => e.LastExportDate.HasValue).ThenByDescending(e => e.LastExportDate)),
            },
            DefaultSort = "name",
        };
        var result = await ListBuilder.RunAsync(exports.Profiles, Request, spec, HttpContext.RequestAborted);
        Toolbar = result.Toolbar;
        Pager = result.Pager;
        Table = TableModel.Of("export-table", "Profile", result.Items,
        [
            (new TableColumn("Profil"), e => Ui.NameWithSub(e.Name, $"/Exports/Edit?id={e.Id}", e.Description)),
            (new TableColumn("Format"), e => Ui.Format(ExportService.Options(e).Format.ToString().ToUpperInvariant())),
            (new TableColumn("Inhalt", HideOnPhone: true), e => Ui.Text(Describe(ExportService.Options(e)))),
            (new TableColumn("Zuletzt exportiert", HideOnPhone: true), e => e.LastExportDate is null ? Ui.None() : Ui.Text(Fmt.Moment(e.LastExportDate))),
        ],
        e => [new RowAction("download", "Exportieren", $"/Exports?profile={e.Id}"), new RowAction("edit", "Bearbeiten", $"/Exports/Edit?id={e.Id}")])
        with { EmptyTitle = Toolbar.Total == 0 ? "Noch kein Profil" : "Nichts gefunden", EmptyText = Toolbar.Total == 0 ? "Lege fest, welche Felder in die Datei kommen." : "Ändere die Suche.", EmptyIcon = "download" };
    }

    public static string Describe(ExportOptions o)
    {
        var fields = o.Columns.Count > 0 ? Ui.CountNoun(o.Columns.Count, "Felder") : o.Groups.Count + o.Exclude.Count > 0 ? "ausgewählte Felder" : "alle Felder";
        return o.Format == ExportFormat.Csv ? $"{Rows(o)}, {fields}" : fields;
    }

    private static string Rows(ExportOptions o) => (o.CsvLayout, o.RowGroup) switch
    {
        (CsvLayout.InvoicePerRow, _) => "eine Zeile je Beleg",
        (_, "lines") => "eine Zeile je Position",
        _ => "mehrere Zeilen je Beleg",
    };
}
