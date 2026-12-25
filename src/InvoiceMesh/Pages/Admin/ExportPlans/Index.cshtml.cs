using MatUi.Razor;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Automation;
using InvoiceMesh.Services.Backup;
using InvoiceMesh.Pages.Exports;
using InvoiceMesh.UiKit;
using Microsoft.EntityFrameworkCore;

namespace InvoiceMesh.Pages.Admin.ExportPlans;

/// <summary>Exports that run by themselves and deliver their file: into a folder, onto a NAS, to an address.</summary>
public sealed class IndexModel(ExportPlanService plans) : PageModelBase
{
    public ToolbarModel Toolbar { get; private set; } = null!;

    public PagerModel Pager { get; private set; } = null!;

    public TableModel Table { get; private set; } = null!;

    public static string Of(DeliveryKind k) => k switch
    {
        DeliveryKind.Folder => "Ordner",
        DeliveryKind.Smb => "NAS",
        _ => "Webadresse",
    };

    public async Task OnGetAsync()
    {
        Head("Exporte", null, ("Exporte", "/Exports"), ("Automatisch", null));
        ViewData["Tabs"] = ExportTabs.Of("plans", admin: true);
        ViewData["ActiveHref"] = "/Exports";

        var spec = new ListSpec<ExportPlan>
        {
            Id = "exportplans",
            Action = "/Admin/ExportPlans",
            Label = "Automatische Exporte",
            Noun = "Pläne",
            SearchPlaceholder = "Name oder Ziel ...",
            Search = (q, text) =>
            {
                var like = Like.Contains(text);
                return q.Where(p => EF.Functions.ILike(p.Name, like) || EF.Functions.ILike(p.Path, like) || EF.Functions.ILike(p.Url ?? "", like) || EF.Functions.ILike(p.Host ?? "", like));
            },
            Filters =
            [
                new FilterSpec<ExportPlan>("ziel", "Ziel", ListBuilder.EnumOptions<DeliveryKind>(Of), (q, v) => q.Where(p => p.Delivery == Enum.Parse<DeliveryKind>(v))),
                new FilterSpec<ExportPlan>("status", "Status", [new("aktiv", "Aktiv"), new("aus", "Ausgeschaltet"), new("fehler", "Zuletzt fehlgeschlagen")],
                    (q, v) => v switch { "aus" => q.Where(p => !p.IsEnabled), "fehler" => q.Where(p => !p.LastRunOk), _ => q.Where(p => p.IsEnabled) }),
            ],
            Sorts = new Dictionary<string, (string, Func<IQueryable<ExportPlan>, bool, IOrderedQueryable<ExportPlan>>)>
            {
                ["name"] = ("Name", (q, d) => d ? q.OrderByDescending(p => p.Name) : q.OrderBy(p => p.Name)),
                ["next"] = ("Nächster Lauf", (q, d) => d ? q.OrderByDescending(p => p.NextRunDate) : q.OrderBy(p => p.NextRunDate)),
            },
            DefaultSort = "name",
        };

        var result = await ListBuilder.RunAsync(plans.Plans, Request, spec, HttpContext.RequestAborted);
        Toolbar = result.Toolbar;
        Pager = result.Pager;
        Table = TableModel.Of("exportplan-table", "Automatische Exporte", result.Items,
        [
            (new TableColumn("Name"), p => Ui.NameWithSub(p.Name, $"/Admin/ExportPlans/Edit?id={p.Id}", $"{p.ExportProfile?.Name} · {ExportPlanService.Describe(p)}")),
            (new TableColumn("Ziel", HideOnPhone: true), p => Ui.Text(ExportPlanService.Where(p))),
            (new TableColumn("Zeitplan", HideOnPhone: true), p => Ui.Text(BackupSchedule.Describe(p))),
            (new TableColumn("Nächster", HideOnPhone: true), p => Ui.Text(p.IsEnabled ? Fmt.Moment(p.NextRunDate) : "")),
            (new TableColumn("Zuletzt", HideOnPhone: true), p => p.LastRunDate is null ? Ui.Text("noch nie") : Ui.Text(Fmt.Moment(p.LastRunDate))),
            (new TableColumn("Ergebnis"), p => p.LastRunDate is null ? Ui.None() : p.LastRunOk ? Ui.Pill(p.LastCount > 0 ? Ui.CountNoun(p.LastCount, "Belege") : "nichts Neues", p.LastCount > 0 ? "ok" : "plain") : Ui.Pill("fehlgeschlagen", "error", "x-circle")),
            (new TableColumn("Status"), p => p.IsEnabled ? Ui.Pill("aktiv", "ok") : Ui.Pill("aus", "plain")),
        ],
        p => [new RowAction("edit", "Bearbeiten", $"/Admin/ExportPlans/Edit?id={p.Id}")]);
        Table = Table with
        {
            EmptyTitle = Toolbar.Total == 0 ? "Noch kein automatischer Export" : "Nichts gefunden",
            EmptyText = Toolbar.Total == 0 ? "Lege fest, was wann wohin geht." : "Ändere die Suche oder den Filter.",
            EmptyIcon = "route",
        };
    }
}
