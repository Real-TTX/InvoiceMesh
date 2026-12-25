using InvoiceMesh.Configuration;
using InvoiceMesh.UiKit;
using MatPlatform;
using Microsoft.AspNetCore.Html;

namespace InvoiceMesh.Pages.Admin;

/// <summary>
/// What InvoiceMesh is connected with, in plain words. The area every app shows (<c>&lt;mat-connections /&gt;</c> of MatPlatform) is folded away below: Mattiverse
/// makes these connections by itself; without it the variables of the compose file set them.
/// </summary>
public sealed class ConnectionsModel(MatPlatformSettings platform, ConfigStore config) : PageModelBase
{
    private sealed record Connection(string Name, string? Url, string Purpose, string? Place);

    public TableModel Connections { get; private set; } = null!;

    public void OnGet()
    {
        Head("Verbindungen", null, ("Einstellungen", null), ("Verbindungen", null));
        ViewData["Width"] = "narrow";

        var storage = config.Current.Storage;
        Connection[] connections =
        [
            new("MatIdentity", null, "Mit einem Konto in allen Apps anmelden.", platform.Authority is { } a ? new Uri(a).Authority : null),
            new("NAS", "/Admin/Storage", "Belegdateien dort ablegen.", storage.Mode == StorageMode.Smb ? $"{storage.Host}/{storage.Share}" : null),
        ];
        Connections = TableModel.Of("connection-table", "Verbindungen", connections,
        [
            (new TableColumn("Verbindung", Primary: true), c => Ui.NameWithSub(c.Name, c.Url, c.Purpose)),
            (new TableColumn("Ort", HideOnPhone: true), c => c.Place is null ? Ui.None() : Ui.Text(c.Place)),
            (new TableColumn("Zustand"), c => State(c.Place is not null)),
        ]);
    }

    // Nobody asks the other side here, so the word promises no more than what is known.
    private static IHtmlContent State(bool isSet) => isSet ? Ui.Pill("Eingerichtet", "ok") : Ui.Pill("Nicht verbunden", "plain");
}
