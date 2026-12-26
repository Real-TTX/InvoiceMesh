using MatUi.Razor;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Automation;
using InvoiceMesh.UiKit;
using Microsoft.AspNetCore.Html;
using Microsoft.EntityFrameworkCore;

namespace InvoiceMesh.Pages.Admin.Intake;

/// <summary>The ways documents come in by themselves: folders, shares of a NAS, mailboxes.</summary>
public sealed class IndexModel(IntakeService intake, AutomationStatus automation) : PageModelBase
{
    public ToolbarModel Toolbar { get; private set; } = null!;

    public PagerModel Pager { get; private set; } = null!;

    public TableModel Table { get; private set; } = null!;

    public static string Of(IntakeKind k) => k switch
    {
        IntakeKind.Folder => "Ordner",
        IntakeKind.Smb => "NAS",
        _ => "E-Mail",
    };

    /// <param name="aside">How many of its mails and files are set aside: that counts more than a last run that found nothing new.</param>
    public static IHtmlContent Last(IntakeSource s, int aside) => s.LastRunDate is null ? Ui.None()
        : !s.LastRunOk ? Ui.Pill("fehlgeschlagen", "error", "x-circle") : aside > 0 ? Ui.Pill($"{Fmt.Integer(aside)} beiseitegelegt", "warn", "alert") : s.LastCount > 0 ? Ui.Pill(Ui.CountNoun(s.LastCount, "Belege"), "ok") : Ui.Pill("nichts Neues", "plain");

    public async Task OnGetAsync()
    {
        Head("Eingänge", null, ("Einstellungen", null), ("Eingänge", null));
        ViewData["ActiveHref"] = "/Admin/Intake";

        var spec = new ListSpec<IntakeSource>
        {
            Id = "intake",
            Action = "/Admin/Intake",
            Label = "Eingänge",
            Noun = "Eingänge",
            SearchPlaceholder = "Name, Ordner oder Server ...",
            Search = (q, text) =>
            {
                var like = Like.Contains(text);
                return q.Where(s => EF.Functions.ILike(s.Name, like) || EF.Functions.ILike(s.Path, like) || EF.Functions.ILike(s.Host ?? "", like) || EF.Functions.ILike(s.UserName ?? "", like));
            },
            Filters =
            [
                new FilterSpec<IntakeSource>("art", "Art", ListBuilder.EnumOptions<IntakeKind>(Of), (q, v) => q.Where(s => s.Kind == Enum.Parse<IntakeKind>(v))),
                new FilterSpec<IntakeSource>("status", "Status", [new("aktiv", "Aktiv"), new("aus", "Ausgeschaltet"), new("fehler", "Zuletzt fehlgeschlagen"), new("beiseite", "Etwas beiseitegelegt")],
                    (q, v) => v switch { "aus" => q.Where(s => !s.IsEnabled), "fehler" => q.Where(s => !s.LastRunOk), "beiseite" => automation.WithSetAside(q), _ => q.Where(s => s.IsEnabled) }),
            ],
            Sorts = new Dictionary<string, (string, Func<IQueryable<IntakeSource>, bool, IOrderedQueryable<IntakeSource>>)>
            {
                ["name"] = ("Name", (q, d) => d ? q.OrderByDescending(s => s.Name) : q.OrderBy(s => s.Name)),
                ["zuletzt"] = ("Zuletzt abgeholt", (q, d) => d ? q.OrderByDescending(s => s.LastRunDate) : q.OrderBy(s => s.LastRunDate)),
            },
            DefaultSort = "name",
        };

        var result = await ListBuilder.RunAsync(intake.Sources, Request, spec, HttpContext.RequestAborted);
        var aside = await automation.SetAsideAsync(HttpContext.RequestAborted);
        Toolbar = result.Toolbar;
        Pager = result.Pager;
        Table = TableModel.Of("intake-table", "Eingänge", result.Items,
        [
            (new TableColumn("Name"), s => Ui.NameWithSub(s.Name, $"/Admin/Intake/Edit?id={s.Id}", Of(s.Kind))),
            (new TableColumn("Woher", HideOnPhone: true), s => Ui.Text(IntakeService.Where(s))),
            (new TableColumn("Abholen", HideOnPhone: true), s => Ui.Text(IntakeService.Describe(s.IntervalMinutes))),
            (new TableColumn("Zuletzt", HideOnPhone: true), s => Ui.Text(s.LastRunDate is null ? "noch nie" : Fmt.Moment(s.LastRunDate))),
            (new TableColumn("Ergebnis"), s => Last(s, aside.GetValueOrDefault(s.Id))),
            (new TableColumn("Status"), s => s.IsEnabled ? Ui.Pill("aktiv", "ok") : Ui.Pill("aus", "plain")),
        ],
        s => [new RowAction("edit", "Bearbeiten", $"/Admin/Intake/Edit?id={s.Id}")]);
        Table = Table with
        {
            EmptyTitle = Toolbar.Total == 0 ? "Noch kein Eingang" : "Nichts gefunden",
            EmptyText = Toolbar.Total == 0 ? "Verbinde ein Postfach, das NAS oder einen Ordner." : "Ändere die Suche oder den Filter.",
            EmptyIcon = "folder-open",
        };
    }
}
