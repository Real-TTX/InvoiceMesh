using System.Globalization;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.UiKit;
using MatUi.Razor;

namespace InvoiceMesh.Pages.Mappings;

/// <summary>
/// The sources that apply to some formats only. Every list of fields has sources for all formats, which belong to its fields; only somebody whose documents of one format keep a value in
/// another place needs this list.
/// </summary>
public sealed class IndexModel(DefinitionLists lists) : PageModelBase
{
    public ToolbarModel Toolbar { get; private set; } = null!;

    public PagerModel Pager { get; private set; } = null!;

    public TableModel Table { get; private set; } = null!;

    /// <summary>The list of fields a new entry is for.</summary>
    public long? SchemaId { get; private set; }

    public async Task OnGetAsync()
    {
        var schemas = await lists.NamesAsync(HttpContext.RequestAborted);
        SchemaId = schemas.FirstOrDefault(s => s.Id.ToString(CultureInfo.InvariantCulture) == Request.Query["schema"])?.Id ?? schemas.FirstOrDefault()?.Id;
        Head("Eigene Quellen je Format", "Für Rechnungen, die ihre Werte an anderer Stelle haben.", ("Meine Felder", "/Schemas"), ("Eigene Quellen je Format", null));
        ViewData["ActiveHref"] = "/Schemas";
        var spec = new ListSpec<MappingSet>
        {
            Id = "mappings",
            Action = "/Mappings",
            Label = "Eigene Quellen je Format",
            Noun = "Einträge",
            SearchPlaceholder = "Name oder Format ...",
            Search = DefinitionLists.Search,
            Filters =
            [
                new FilterSpec<MappingSet>("schema", "Felder", [.. schemas.Select(s => new FilterOption(s.Id.ToString(CultureInfo.InvariantCulture), s.Name))], (q, v) => long.TryParse(v, CultureInfo.InvariantCulture, out var id) ? q.Where(m => m.TargetSchemaId == id) : q),
                new FilterSpec<MappingSet>("aktiv", "Zustand", [new("ja", "Eingeschaltet"), new("nein", "Ausgeschaltet")], (q, v) => q.Where(m => m.IsEnabled == (v == "ja"))),
            ],
            Sorts = new Dictionary<string, (string, Func<IQueryable<MappingSet>, bool, IOrderedQueryable<MappingSet>>)>
            {
                ["name"] = ("Name", (q, d) => d ? q.OrderByDescending(m => m.Name) : q.OrderBy(m => m.Name)),
            },
            DefaultSort = "name",
        };

        var result = await ListBuilder.RunAsync(lists.Variants(), Request, spec, HttpContext.RequestAborted);
        (Toolbar, Pager) = (result.Toolbar, result.Pager);
        Table = TableModel.Of("mapping-table", "Eigene Quellen je Format", result.Items,
        [
            (new TableColumn("Name"), m => Ui.NameWithSub(m.Name, $"/Schemas/Edit?id={m.TargetSchemaId}&fuer={m.Id}", DefinitionService.SelectorText(m))),
            (new TableColumn("Felder"), m => Ui.Text(m.TargetSchema!.Name)),
            (new TableColumn("Zustand"), m => m.IsEnabled ? Ui.Pill("Eingeschaltet", "ok", "check") : Ui.Pill("Aus", "neutral")),
        ],
        m => [new RowAction("settings", "Einstellungen", $"/Mappings/Variant?id={m.Id}"), new RowAction("edit", "Quellen bearbeiten", $"/Schemas/Edit?id={m.TargetSchemaId}&fuer={m.Id}")])
        with { EmptyTitle = "Keine eigenen Quellen", EmptyText = "Alle Formate nehmen die Quellen, die bei den Feldern stehen.", EmptyIcon = "shuffle" };
    }
}
