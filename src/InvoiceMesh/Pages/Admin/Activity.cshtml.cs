using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.UiKit;
using MatUi.Razor;

namespace InvoiceMesh.Pages.Admin;

/// <summary>Who did what, and when: sign-ins, changed settings, documents, exports.</summary>
public sealed class ActivityModel(ActivityService activity, TimeProvider clock) : PageModelBase
{
    public ToolbarModel Toolbar { get; private set; } = null!;

    public PagerModel Pager { get; private set; } = null!;

    public TableModel Table { get; private set; } = null!;

    public async Task OnGetAsync()
    {
        Head("Aktivität", null, ("Einstellungen", null), ("Aktivität", null));
        var now = clock.GetUtcNow().UtcDateTime;
        var spec = new ListSpec<ActivityLog>
        {
            Id = "activity",
            Action = "/Admin/Activity",
            Label = "Aktivität",
            Noun = "Einträge",
            SearchPlaceholder = "Aktion, Person oder Inhalt",
            Search = ActivityService.Search,
            Filters =
            [
                new FilterSpec<ActivityLog>("zeit", "Zeitraum", [new("heute", "Letzte 24 Stunden"), new("woche", "Letzte 7 Tage"), new("monat", "Letzte 30 Tage")],
                    (q, v) =>
                    {
                        var from = now.AddDays(v switch { "heute" => -1, "woche" => -7, _ => -30 });
                        return q.Where(a => a.OccurredDate >= from);
                    }),
                new FilterSpec<ActivityLog>("art", "Bereich", [.. ActivityService.Areas.Select(a => new FilterOption(a.Key, a.Label))], ActivityService.OfArea),
            ],
            Sorts = new Dictionary<string, (string, Func<IQueryable<ActivityLog>, bool, IOrderedQueryable<ActivityLog>>)>
            {
                ["date"] = ("Zeit", (q, d) => d ? q.OrderByDescending(a => a.OccurredDate).ThenByDescending(a => a.Id) : q.OrderBy(a => a.OccurredDate).ThenBy(a => a.Id)),
                ["user"] = ("Person", (q, d) => d ? q.OrderByDescending(a => a.UserName) : q.OrderBy(a => a.UserName)),
                ["action"] = ("Aktion", (q, d) => d ? q.OrderByDescending(a => a.Action) : q.OrderBy(a => a.Action)),
            },
            DefaultSort = "date",
            DefaultDescending = true,
            PageSize = 30,
        };

        var result = await ListBuilder.RunAsync(activity.Query(), Request, spec, HttpContext.RequestAborted);
        Toolbar = result.Toolbar;
        Pager = result.Pager;
        Table = TableModel.Of("activity-table", "Aktivität", result.Items,
        [
            (new TableColumn("Aktion", Primary: true), a => Ui.NameWithSub(a.Action, null, a.Summary)),
            (new TableColumn("Person"), a => Ui.Text(a.UserName ?? "InvoiceMesh")),
            (new TableColumn("Zeit"), a => Ui.Text(Fmt.Moment(a.OccurredDate))),
            (new TableColumn("Adresse", HideOnPhone: true, Mono: true), a => Ui.Text(a.IpAddress)),
        ]) with { EmptyIcon = "activity" };
    }
}
