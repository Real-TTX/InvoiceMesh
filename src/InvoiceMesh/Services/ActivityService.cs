using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace InvoiceMesh.Services;

/// <summary>Reading the operational log that <see cref="ActivityLogger"/> writes: the list, its search, and the areas a person asks for.</summary>
public sealed class ActivityService(ImDbContext db)
{
    /// <summary>The areas of the filter, in the order of the menu.</summary>
    public static readonly IReadOnlyList<(string Key, string Label)> Areas =
        [("login", "Anmeldungen"), ("user", "Benutzer"), ("work", "Belege und Regeln"), ("share", "Freigaben und Automatik"), ("backup", "Sicherung"), ("settings", "Einstellungen")];

    private static readonly string[] SignIn = ["Anmeldung", "Anmeldung mit zweitem Faktor", "Anmeldung über MatIdentity", "Abmeldung"];

    private static readonly string[] Work = ["Invoice", nameof(InvoiceDocument), nameof(TargetSchema), nameof(MappingSet), nameof(ExportProfile), nameof(Supplier)];

    private static readonly string[] Automation = [nameof(ShareLink), nameof(IntakeSource), nameof(ExportPlan), nameof(ApiKey)];

    private static readonly string[] Settings = ["Settings", "Storage", "Security", "System"];

    public IQueryable<ActivityLog> Query() => db.ActivityLog.AsNoTracking();

    public static IQueryable<ActivityLog> Search(IQueryable<ActivityLog> query, string text)
    {
        var like = Like.Contains(text);
        return query.Where(a => EF.Functions.ILike(a.Action, like) || EF.Functions.ILike(a.UserName ?? "", like) || EF.Functions.ILike(a.Summary ?? "", like));
    }

    public static IQueryable<ActivityLog> OfArea(IQueryable<ActivityLog> query, string area) => area switch
    {
        "login" => query.Where(a => SignIn.Contains(a.Action)),
        "user" => query.Where(a => a.EntityType == nameof(User) && !SignIn.Contains(a.Action)),
        "work" => query.Where(a => Work.Contains(a.EntityType)),
        "share" => query.Where(a => Automation.Contains(a.EntityType)),
        "backup" => query.Where(a => a.EntityType != null && a.EntityType.StartsWith("Backup")),
        _ => query.Where(a => Settings.Contains(a.EntityType)),
    };
}
