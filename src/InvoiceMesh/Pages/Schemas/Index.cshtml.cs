using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.UiKit;
using MatUi.Razor;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Schemas;

/// <summary>The lists of fields: which one new documents get, how many documents have it, and whether a draft waits.</summary>
public sealed class IndexModel(DefinitionLists lists, DefinitionUpdates updates, OutdatedDocuments outdated) : PageModelBase
{
    public ToolbarModel Toolbar { get; private set; } = null!;

    public PagerModel Pager { get; private set; } = null!;

    public TableModel Table { get; private set; } = null!;

    public DefinitionUpdates.Progress Progress => updates.Current;

    /// <summary>Documents that still have an older state of their fields. Normally none: they are brought up to date by themselves.</summary>
    public int Outdated { get; private set; }

    public async Task OnGetAsync()
    {
        Head("Meine Felder", "Welche Angaben du aus deinen Rechnungen bekommst.", ("Meine Felder", null));
        var spec = new ListSpec<TargetSchema>
        {
            Id = "schemas",
            Action = "/Schemas",
            Label = "Feldlisten",
            Noun = "Feldlisten",
            SearchPlaceholder = "Name oder Beschreibung ...",
            Search = DefinitionLists.Search,
            Filters = [new FilterSpec<TargetSchema>("entwurf", "Entwurf", [new("ja", "Mit Entwurf"), new("nein", "Ohne Entwurf")], (q, v) => lists.WithDraft(q, v == "ja"))],
            Sorts = new Dictionary<string, (string, Func<IQueryable<TargetSchema>, bool, IOrderedQueryable<TargetSchema>>)>
            {
                ["name"] = ("Name", (q, d) => d ? q.OrderByDescending(s => s.Name) : q.OrderBy(s => s.Name)),
                ["neu"] = ("Angelegt", (q, d) => d ? q.OrderBy(s => s.CreateDate) : q.OrderByDescending(s => s.CreateDate)),
            },
            DefaultSort = "name",
        };

        Outdated = Progress.IsRunning ? 0 : (await outdated.IdsAsync(ct: HttpContext.RequestAborted)).Count;
        var result = await ListBuilder.RunAsync(lists.Schemas(), Request, spec, HttpContext.RequestAborted);
        (Toolbar, Pager) = (result.Toolbar, result.Pager);
        Table = TableModel.Of("schema-table", "Feldlisten", await lists.RowsAsync(result.Items, HttpContext.RequestAborted),
        [
            (new TableColumn("Name"), r => Ui.NameWithSub(r.Schema.Name, $"/Schemas/Edit?id={r.Schema.Id}", r.Schema.Description)),
            (new TableColumn("Stand"), r => !r.IsActive ? Ui.Pill("Noch nicht aktiv", "warn", "clock") : r.HasDraft ? Ui.Pill("Entwurf", "info", "edit") : Ui.Pill("Aktiv", "ok", "check")),
            (new TableColumn("Neue Belege"), r => r.Schema.IsDefault ? Ui.Text("bekommen diese Felder") : Ui.None()),
            (new TableColumn("Felder", Numeric: true, HideOnPhone: true), r => Ui.Text(Fmt.Integer(r.Fields))),
            (new TableColumn("Belege", Numeric: true), r => Ui.Text(Fmt.Integer(r.Documents))),
        ],
        r => [new RowAction("edit", "Bearbeiten", $"/Schemas/Edit?id={r.Schema.Id}")]) with { EmptyTitle = "Keine Feldliste", EmptyText = "Lege eine an oder ändere die Suche.", EmptyIcon = "columns" };
    }

    /// <summary>Brings the documents that were left behind up to date.</summary>
    public IActionResult OnPostUpdate()
    {
        updates.Signal();
        Flash("Die Belege werden jetzt angepasst.");
        return RedirectToPage();
    }
}
