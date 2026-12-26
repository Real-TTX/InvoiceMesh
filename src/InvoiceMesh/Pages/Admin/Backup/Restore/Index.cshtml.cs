using InvoiceMesh.Services;
using InvoiceMesh.Services.Backup;
using InvoiceMesh.UiKit;
using MatUi.Razor;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Admin.Backup.Restore;

/// <summary>
/// Step one of a restore: every backup there is (at all targets, and the copies made before earlier restores), the newest first. Choosing one opens its page
/// (<see cref="OpenModel"/>); a backup that lies on this computer is uploaded there as well.
/// </summary>
public sealed class IndexModel(BackupCatalog catalog, BackupService backups) : BackupPage
{
    private const int PageSize = 20;

    public TableModel Table { get; private set; } = null!;

    public PagerModel Pager { get; private set; } = null!;

    public IReadOnlyList<(string Place, string Reason)> Unreachable { get; private set; } = [];

    public async Task OnGetAsync()
    {
        BackupHead("Wiederherstellen", ("Wiederherstellen", "/Admin/Backup/Restore"));
        backups.CleanTemporary();
        var shelf = await catalog.ShelfAsync(HttpContext.RequestAborted);
        Unreachable = shelf.Unreachable;
        var total = shelf.Backups.Count;
        var page = Math.Clamp(ListQuery.Page(Request), 1, Math.Max(1, (total + PageSize - 1) / PageSize));
        Pager = new PagerModel { Page = page, PageSize = PageSize, Total = total, Url = p => Url.Page("/Admin/Backup/Restore/Index", new { page = p })! };
        Table = TableModel.Of("restore-table", "Vorhandene Sicherungen", shelf.Backups.Skip((page - 1) * PageSize).Take(PageSize),
        [
            (new TableColumn("Zeit", Primary: true), b => Ui.NameWithSub(Fmt.Moment(b.CreatedUtc), Url.Page("/Admin/Backup/Restore/Open", new { targetId = b.TargetId, name = b.Name }), b.Label)),
            (new TableColumn("Ort"), b => Ui.Text(b.Place)),
            (new TableColumn("Größe", Numeric: true, HideOnPhone: true), b => Ui.Text(Fmt.FileSize(b.Size))),
            (new TableColumn("Schutz", HideOnPhone: true), b => b.IsEncrypted ? Ui.Pill("Mit Passwort", "plain", "lock") : Ui.None()),
        ]) with { EmptyTitle = "Keine Sicherung gefunden", EmptyText = "Du kannst eine Datei von diesem Gerät hochladen.", EmptyIcon = "archive" };
    }
}
