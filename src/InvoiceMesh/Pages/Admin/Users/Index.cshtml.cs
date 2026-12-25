using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Auth;
using InvoiceMesh.UiKit;
using MatUi.Razor;

namespace InvoiceMesh.Pages.Admin.Users;

/// <summary>Everybody who can sign in.</summary>
public sealed class IndexModel(UserService users, ICurrentUser current) : PageModelBase
{
    public ToolbarModel Toolbar { get; private set; } = null!;

    public PagerModel Pager { get; private set; } = null!;

    public TableModel Table { get; private set; } = null!;

    public async Task OnGetAsync()
    {
        Head("Benutzer", null, ("Einstellungen", null), ("Benutzer", null));
        var spec = new ListSpec<User>
        {
            Id = "users",
            Action = "/Admin/Users",
            Label = "Benutzer",
            Noun = "Benutzer",
            SearchPlaceholder = "Name oder E-Mail",
            Search = UserService.Search,
            Filters =
            [
                new FilterSpec<User>("rolle", "Rolle", ListBuilder.EnumOptions<UserRole>(Labels.Of), (q, v) => q.Where(u => u.Role == Enum.Parse<UserRole>(v))),
                new FilterSpec<User>("status", "Status", [new("aktiv", "Aktiv"), new("gesperrt", "Gesperrt")], (q, v) => v == "gesperrt" ? q.Where(u => !u.IsActive) : q.Where(u => u.IsActive)),
            ],
            Sorts = new Dictionary<string, (string, Func<IQueryable<User>, bool, IOrderedQueryable<User>>)>
            {
                ["name"] = ("Name", (q, d) => d ? q.OrderByDescending(u => u.DisplayName) : q.OrderBy(u => u.DisplayName)),
                ["email"] = ("E-Mail", (q, d) => d ? q.OrderByDescending(u => u.Email) : q.OrderBy(u => u.Email)),
                ["role"] = ("Rolle", (q, d) => d ? q.OrderByDescending(u => u.Role).ThenBy(u => u.DisplayName) : q.OrderBy(u => u.Role).ThenBy(u => u.DisplayName)),
                ["login"] = ("Letzte Anmeldung", (q, d) => d ? q.OrderByDescending(u => u.LastLoginDate) : q.OrderBy(u => u.LastLoginDate)),
            },
            DefaultSort = "name",
        };

        var result = await ListBuilder.RunAsync(users.Query(), Request, spec, HttpContext.RequestAborted);
        Toolbar = result.Toolbar;
        Pager = result.Pager;
        var me = current.UserId;
        Table = TableModel.Of("user-table", "Benutzer", result.Items,
        [
            (new TableColumn("Name"), u => Ui.NameWithSub(u.Id == me ? $"{u.DisplayName} (du)" : u.DisplayName, $"/Admin/Users/Edit?id={u.Id}", u.Email)),
            (new TableColumn("Rolle"), u => Ui.Text(Labels.Of(u.Role))),
            (new TableColumn("Zweiter Faktor", HideOnPhone: true), u => u.Totp is { IsConfirmed: true } ? Ui.Pill("An", "ok", "check") : Ui.Text("Aus")),
            (new TableColumn("Letzte Anmeldung", HideOnPhone: true), u => Ui.Text(u.LastLoginDate is null ? "Noch nie" : Fmt.Moment(u.LastLoginDate))),
            (new TableColumn("Status"), u => u.IsActive ? Ui.Pill("Aktiv", "ok") : Ui.Pill("Gesperrt", "error")),
        ],
        u => [new RowAction("edit", $"{u.DisplayName} bearbeiten", $"/Admin/Users/Edit?id={u.Id}")]) with { EmptyIcon = "users" };
    }
}
