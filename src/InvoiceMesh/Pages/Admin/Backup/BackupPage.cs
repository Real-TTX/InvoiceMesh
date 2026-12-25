namespace InvoiceMesh.Pages.Admin.Backup;

/// <summary>The head of the pages about backups: the same trail everywhere, and which entry of the menu is open.</summary>
public abstract class BackupPage : PageModelBase
{
    protected const string Busy = "Es läuft gerade eine Sicherung oder Wiederherstellung. Versuche es gleich noch einmal.";

    /// <param name="section">The page of the menu this one belongs to, or null for the overview.</param>
    protected void BackupHead(string title, (string Text, string Url)? section = null, bool narrow = false)
    {
        List<(string Text, string? Url)> crumbs = [("Einstellungen", null), ("Sicherung", "/Admin/Backup")];
        if (section is { } s)
        {
            crumbs.Add((s.Text, s.Url));
        }

        crumbs.Add((title, null));
        Head(title, null, [.. crumbs.DistinctBy(c => c.Text)]);
        ViewData["ActiveHref"] = section?.Url ?? "/Admin/Backup";
        if (narrow)
        {
            ViewData["Width"] = "narrow";
        }
    }
}
