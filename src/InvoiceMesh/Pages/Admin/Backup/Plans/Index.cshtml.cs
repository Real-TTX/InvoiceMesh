using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Backup;
using InvoiceMesh.UiKit;
using MatUi.Razor;

namespace InvoiceMesh.Pages.Admin.Backup.Plans;

/// <summary>The backup plans: what is saved, where to and when.</summary>
public sealed class IndexModel(BackupCatalog catalog) : BackupPage
{
    public ToolbarModel Toolbar { get; private set; } = null!;

    public PagerModel Pager { get; private set; } = null!;

    public TableModel Table { get; private set; } = null!;

    public async Task OnGetAsync()
    {
        BackupHead("Pläne", ("Pläne", "/Admin/Backup/Plans"));
        var spec = new ListSpec<BackupPlan>
        {
            Id = "plans",
            Action = "/Admin/Backup/Plans",
            Label = "Pläne",
            Noun = "Pläne",
            SearchPlaceholder = "Name",
            Search = BackupCatalog.SearchPlans,
            Filters = [new FilterSpec<BackupPlan>("status", "Status", [new("aktiv", "Aktiv"), new("aus", "Aus")], (q, v) => v == "aus" ? q.Where(p => !p.IsEnabled) : q.Where(p => p.IsEnabled))],
            Sorts = new Dictionary<string, (string, Func<IQueryable<BackupPlan>, bool, IOrderedQueryable<BackupPlan>>)>
            {
                ["name"] = ("Name", (q, d) => d ? q.OrderByDescending(p => p.Name) : q.OrderBy(p => p.Name)),
                ["next"] = ("Nächste Sicherung", (q, d) => d ? q.OrderByDescending(p => p.NextRunDate) : q.OrderBy(p => p.NextRunDate)),
            },
            DefaultSort = "name",
        };

        var result = await ListBuilder.RunAsync(catalog.Plans(), Request, spec, HttpContext.RequestAborted);
        Toolbar = result.Toolbar;
        Pager = result.Pager;
        Table = TableModel.Of("plan-table", "Sicherungspläne", result.Items,
        [
            (new TableColumn("Name"), p => Ui.NameWithSub(p.Name, $"/Admin/Backup/Plans/Edit?id={p.Id}", BackupSchedule.Describe(p))),
            (new TableColumn("Ziel", HideOnPhone: true), p => Ui.Text(p.Target?.Name)),
            (new TableColumn("Inhalt", HideOnPhone: true), p => Ui.Text(BackupCatalog.Of(p.Scope))),
            (new TableColumn("Nächste", HideOnPhone: true), p => Ui.Text(p.IsEnabled ? Fmt.Moment(p.NextRunDate) : "")),
            (new TableColumn("Status"), Status),
        ],
        p => [new RowAction("edit", $"{p.Name} bearbeiten", $"/Admin/Backup/Plans/Edit?id={p.Id}")]);
        if (Toolbar.Total == 0)
        {
            Table = Table with { EmptyTitle = "Noch kein Plan", EmptyText = "Ein Plan sichert deine Belege jede Nacht von selbst.", EmptyIcon = "calendar" };
        }
    }

    private static Microsoft.AspNetCore.Html.IHtmlContent Status(BackupPlan plan)
        => !plan.IsEnabled ? Ui.Pill("Aus", "plain")
            : plan.LastStatus?.StartsWith("Fehl", StringComparison.Ordinal) == true ? Ui.Pill("Fehlgeschlagen", "error", "alert")
            : plan.LastStatus?.StartsWith("Mit Fehlern", StringComparison.Ordinal) == true ? Ui.Pill("Mit Fehlern", "warn", "alert")
            : Ui.Pill("Aktiv", "ok");
}
