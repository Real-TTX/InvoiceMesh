using System.Text.Json;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Backup;
using InvoiceMesh.UiKit;
using MatPlatform;

namespace InvoiceMesh.Platform;

/// <summary>
/// InvoiceMesh as an app of the platform contract (MatDesign docs/PLATFORM.md, contract 2) on the shared package MatPlatform (the folder <c>MatPlatform/</c>, a copy):
/// how a consumer such as Mattiverse shows InvoiceMesh (<see cref="Describe"/>), what it consumes (the sign-in through MatIdentity), what it adds to a home screen,
/// its values and what its buttons do. The values come from the services: no DbContext here, this is the web layer.
/// </summary>
public sealed class InvoiceMeshPlatform(OverviewService overview, InstanceSettings instance, ILogger<InvoiceMeshPlatform> log)
    : IMatPlatformState, IMatPlatformConfiguration, IMatPlatformActions, IMatPlatformHealth
{
    /// <summary>The id of InvoiceMesh in the platform (and the default client id at MatIdentity).</summary>
    public const string AppId = "invoicemesh";

    /// <summary>The accent of InvoiceMesh (see <c>wwwroot/css/app.css</c>).</summary>
    public const string Accent = "#1a73c8";

    public const string Mark = "/logo.svg";

    /// <summary>The MatApiDefinition (<c>GET /api</c>). <paramref name="publicUrl"/> is the value of <c>MAT_PUBLIC_URL</c>: while it is set, that field is fixed.</summary>
    public static void Describe(MatPlatformBuilder o, string? publicUrl)
    {
        var T = o.T;

        o.App(AppId, "InvoiceMesh", T("Rechnungen jedes Formats einlesen, vereinheitlichen, prüfen und als XRechnung ausgeben",
            "Reads invoices of every format, brings them into one schema, checks them and writes XRechnung"), AppVersion.Current, Mark, Accent, "/");

        o.Consumes(MatCapabilities.IdentityOidc, optional: true);

        o.Launcher("documents", "InvoiceMesh", Mark, "/");
        o.QuickAction("documents", T("Belege hochladen", "Upload documents"), "upload", url: "/Invoices/Upload");
        o.QuickAction("documents", T("Zu prüfen", "To review"), "eye", url: "/Invoices?view=review");
        o.QuickAction("documents", T("Alle Belege", "All documents"), "list", url: "/Invoices");
        o.Widget(new MatWidget("documents", T("Belege", "Documents"), MatWidgetKinds.Tiles, "medium")
        {
            Items = ["review", "failed", "documentsLast7Days", "documents"],
            Icon = "file-text",
            Url = "/Invoices",
            Audience = MatAudience.Admin,
        });

        o.Page("overview", T("Übersicht", "Overview"), "dashboard",
            MatSection.Tiles("documents", "documentsLast7Days", "review", "failed", "waiting", "users", "lastBackup"),
            MatSection.Actions("openApp", "openUsers", "openConnections", "openSystem", "maintain"));
        o.Page("settings", T("Einstellungen", "Settings"), "settings",
            MatSection.Form(T("Allgemein", "General"), "publicUrl"));

        o.Tile("documents", T("Belege", "Documents"), icon: "file-text");
        o.Tile("documentsLast7Days", T("Belege in 7 Tagen", "Documents in 7 days"), icon: "activity");
        o.Tile("review", T("Zu prüfen", "To review"), icon: "eye");
        o.Tile("failed", T("Nicht lesbar", "Not readable"), icon: "alert");
        o.Tile("waiting", T("In Verarbeitung", "In processing"), icon: "clock");
        o.Tile("users", T("Aktive Benutzer", "Active users"), icon: "users");
        o.Tile("lastBackup", T("Letztes Backup", "Last backup"), "time", icon: "archive");

        var address = new MatField("publicUrl", T("Öffentliche Adresse", "Public address"), "url")
        {
            Max = 300,
            Placeholder = "https://invoice.example.com",
            Hint = T("Für geteilte Links; leer: die Adresse des Aufrufs.", "For shared links; empty: the address of the request."),
        };
        o.Field(publicUrl is null ? address : address with
        {
            Fixed = true,
            Hint = T("Festgelegt durch MAT_PUBLIC_URL.", "Set by MAT_PUBLIC_URL."),
        });

        o.LinkAction("openApp", T("Öffnen", "Open"), "external", "/");
        o.LinkAction("openUsers", T("Benutzer", "Users"), "users", "/Admin/Users");
        o.LinkAction("openConnections", T("Verbindungen", "Connections"), "plug", "/Admin/Connections");
        o.LinkAction("openSystem", T("System", "System"), "settings", "/Admin/System");
        o.PostAction("maintain", T("Aufräumen", "Clean up"), "broom",
            T("Beendete Sitzungen, abgelaufene Links und alte Protokolle jetzt entfernen?", "Remove ended sessions, expired links and old logs now?"));

        o.Role("admin", T("Administrator", "Administrator"));
        o.Role("user", T("Benutzer", "User"));
    }

    public async Task<IReadOnlyList<MatHealthCheck>> CheckHealthAsync(MatPlatformCall call, CancellationToken ct)
        => await overview.CanConnectAsync(ct)
            ? [new MatHealthCheck("database", "ok")]
            : [new MatHealthCheck("database", "down", call.T("Die Datenbank ist nicht erreichbar.", "The database cannot be reached."))];

    public async Task<IReadOnlyDictionary<string, MatStateValue>> GetStateAsync(MatPlatformCall call, CancellationToken ct)
    {
        var s = await overview.FiguresAsync(ct);
        return new Dictionary<string, MatStateValue>
        {
            ["documents"] = new(s.Documents),
            ["documentsLast7Days"] = new(s.DocumentsLast7Days),
            ["review"] = new(s.Review),
            ["failed"] = new(s.Failed),
            ["waiting"] = new(s.Waiting),
            ["users"] = new(s.Users),
            ["lastBackup"] = new(s.LastBackup is { } last ? new DateTimeOffset(DateTime.SpecifyKind(last, DateTimeKind.Utc)) : null),
        };
    }

    public Task<IReadOnlyDictionary<string, object?>> GetConfigurationAsync(MatPlatformCall call, CancellationToken ct)
        => Task.FromResult<IReadOnlyDictionary<string, object?>>(new Dictionary<string, object?> { ["publicUrl"] = instance.PublicUrl ?? "" });

    public Task<IReadOnlyDictionary<string, string>> ConfigureAsync(IReadOnlyDictionary<string, JsonElement> values, MatPlatformCall call, CancellationToken ct)
    {
        var errors = new Dictionary<string, string>();
        foreach (var (key, value) in values)
        {
            if (key != "publicUrl" || value.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
            {
                errors[key] = call.T("Dieser Wert passt nicht.", "This value does not fit.");
            }
            else if (instance.PublicUrlFixed)
            {
                errors[key] = call.T("Festgelegt durch MAT_PUBLIC_URL.", "Set by MAT_PUBLIC_URL.");
            }
            else if (!instance.SetPublicUrl(value.GetString()))
            {
                errors[key] = call.T("Eine vollständige Adresse mit http:// oder https://.", "A complete address with http:// or https://.");
            }
        }

        log.LogInformation("Settings changed through the platform API by {Caller}: {Keys}", call.Caller, string.Join(", ", values.Keys.Except(errors.Keys)));
        return Task.FromResult<IReadOnlyDictionary<string, string>>(errors);
    }

    public async Task<MatActionResult?> RunActionAsync(string id, MatPlatformCall call, CancellationToken ct)
    {
        if (id != "maintain")
        {
            return null;
        }

        await overview.MaintainAsync(ct);
        log.LogInformation("Maintenance through the platform API by {Caller}", call.Caller);
        return new MatActionResult(true, call.T("Aufgeräumt.", "Cleaned up."));
    }
}
