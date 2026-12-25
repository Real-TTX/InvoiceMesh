using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services.Backup;
using InvoiceMesh.UiKit;
using MatUi.Razor;

namespace InvoiceMesh.Pages.Admin.Backup.Targets;

/// <summary>The places backups are written to: a share of a NAS, or a folder.</summary>
public sealed class IndexModel(BackupCatalog catalog) : BackupPage
{
    public ToolbarModel Toolbar { get; private set; } = null!;

    public PagerModel Pager { get; private set; } = null!;

    public TableModel Table { get; private set; } = null!;

    public async Task OnGetAsync()
    {
        BackupHead("Ziele", ("Ziele", "/Admin/Backup/Targets"));
        var spec = new ListSpec<BackupTarget>
        {
            Id = "targets",
            Action = "/Admin/Backup/Targets",
            Label = "Ziele",
            Noun = "Ziele",
            SearchPlaceholder = "Name oder Ort",
            Search = BackupCatalog.SearchTargets,
            Sorts = new Dictionary<string, (string, Func<IQueryable<BackupTarget>, bool, IOrderedQueryable<BackupTarget>>)>
            {
                ["name"] = ("Name", (q, d) => d ? q.OrderByDescending(t => t.Name) : q.OrderBy(t => t.Name)),
            },
            DefaultSort = "name",
        };

        var result = await ListBuilder.RunAsync(catalog.Targets(), Request, spec, HttpContext.RequestAborted);
        Toolbar = result.Toolbar;
        Pager = result.Pager;
        Table = TableModel.Of("target-table", "Sicherungsziele", result.Items,
        [
            (new TableColumn("Name"), t => Ui.NameWithSub(t.Name, $"/Admin/Backup/Targets/Edit?id={t.Id}", BackupCatalog.PlaceOf(t))),
            (new TableColumn("Art"), t => Ui.Text(t.Kind == BackupTargetKind.Local ? "Ordner" : "NAS")),
        ],
        t => [new RowAction("edit", $"{t.Name} bearbeiten", $"/Admin/Backup/Targets/Edit?id={t.Id}")]);
        if (Toolbar.Total == 0)
        {
            Table = Table with { EmptyTitle = "Noch kein Ziel", EmptyText = "Lege dein NAS oder einen Ordner an.", EmptyIcon = "hard-drive" };
        }
    }
}
