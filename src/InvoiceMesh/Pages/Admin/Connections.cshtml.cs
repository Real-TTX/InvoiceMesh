namespace InvoiceMesh.Pages.Admin;

/// <summary>
/// The connections of InvoiceMesh to other apps (the Mat app model): the area every app shows (<c>&lt;mat-connections /&gt;</c> of MatPlatform). Mattiverse makes
/// them by itself; without it the variables of the compose file set them.
/// </summary>
public sealed class ConnectionsModel : PageModelBase
{
    public void OnGet()
    {
        Head("Verbindungen", null, ("Einstellungen", null), ("Verbindungen", null));
        ViewData["Width"] = "narrow";
    }
}
