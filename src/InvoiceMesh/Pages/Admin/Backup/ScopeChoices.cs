using InvoiceMesh.Data.Entities;
using MatUi.Razor;

namespace InvoiceMesh.Pages.Admin.Backup;

/// <summary>What a backup can hold, as the choice of a form: everything first, it is what a person means by a backup.</summary>
public static class ScopeChoices
{
    public static readonly IReadOnlyList<Choice> All =
    [
        new(nameof(BackupScope.SystemAndFiles), "Alles", "Datenbank, Einstellungen und alle Belegdateien"),
        new(nameof(BackupScope.SystemOnly), "Ohne Belegdateien", "Kleiner, aber die Originale fehlen"),
    ];
}
