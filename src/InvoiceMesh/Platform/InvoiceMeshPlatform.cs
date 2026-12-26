using System.Globalization;
using System.Text.Json;
using InvoiceMesh.Configuration;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Backup;
using InvoiceMesh.UiKit;
using MatPlatform;

namespace InvoiceMesh.Platform;

/// <summary>
/// InvoiceMesh as an app of the platform contract (MatDesign docs/PLATFORM.md, contract 2) on the shared package MatPlatform (the folder <c>MatPlatform/</c>, a copy):
/// how a consumer such as Mattiverse shows InvoiceMesh (<see cref="Describe"/>), what it consumes (the sign-in through MatIdentity), what it adds to a home screen,
/// its values, its settings and what its buttons do. The values come from the services: no DbContext here, this is the web layer.
/// </summary>
public sealed class InvoiceMeshPlatform(
    OverviewService overview, SystemStatusService status, SystemService system, ConfigStore config, InstanceSettings instance, ActivityLogger activity, ILogger<InvoiceMeshPlatform> log)
    : IMatPlatformState, IMatPlatformConfiguration, IMatPlatformActions, IMatPlatformHealth, IMatPlatformWidgets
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
        o.Widget(new MatWidget("review", T("Zu prüfen", "To review"), MatWidgetKinds.List, "medium")
        {
            Icon = "eye",
            Url = "/Invoices?view=review",
            Audience = MatAudience.Admin,
        });

        o.Page("overview", T("Übersicht", "Overview"), "dashboard",
            MatSection.Tiles("documents", "documentsLast7Days", "lastReceipt", "review", "failed", "invalid", "waiting", "users", "storage", "ocr", "backup", "lastBackup"),
            MatSection.Actions("openApp", "openUsers", "openConnections", "openSystem", "runIntake", "runBackup", "maintain"));
        o.Page("settings", T("Einstellungen", "Settings"), "settings",
            MatSection.Form(T("Allgemein", "General"), "publicUrl"),
            MatSection.Form(T("Verarbeitung", "Processing"), "maxUploadMb", "ocrLanguages", "autoXRechnung", "xRechnungSyntax", "autoPdf"),
            MatSection.Form(T("Sicherheit", "Security"), "requireTotpForAdmins", "sessionDays", "shareLinkDays"));

        o.Tile("documents", T("Belege", "Documents"), icon: "file-text");
        o.Tile("documentsLast7Days", T("Belege in 7 Tagen", "Documents in 7 days"), icon: "activity");
        o.Tile("lastReceipt", T("Letzter Eingang", "Last receipt"), "time", icon: "clock");
        o.Tile("review", T("Zu prüfen", "To review"), icon: "eye");
        o.Tile(new MatStateItem("failed", T("Nicht lesbar", "Not readable")) { Icon = "alert", WarnAbove = 0 });
        o.Tile("invalid", T("Ungültig", "Invalid"), icon: "x-circle");
        o.Tile("waiting", T("In Verarbeitung", "In processing"), icon: "clock");
        o.Tile("users", T("Aktive Benutzer", "Active users"), icon: "users");
        o.Tile("storage", T("Belegdateien", "Document files"), icon: "hard-drive", unit: "bytes");
        o.Tile("ocr", T("Texterkennung", "Text recognition"), "status", icon: "eye");
        o.Tile("backup", T("Sicherung", "Backup"), "status", icon: "archive");
        o.Tile("lastBackup", T("Letzte vollständige Sicherung", "Last whole backup"), "time", icon: "archive");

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
        o.Field(new MatField("maxUploadMb", T("Größte Datei (MB)", "Largest file (MB)"), "number") { Required = true, Min = 1, Max = 200 });
        o.Field(new MatField("ocrLanguages", T("Sprachen der Texterkennung", "Languages of the text recognition"), "text")
        {
            Required = true, Max = 200, Pattern = "[a-z_]+(\\+[a-z_]+)*", Placeholder = "deu+eng",
        });
        o.Field(new MatField("autoXRechnung", T("XRechnung von selbst erzeugen", "Make the XRechnung by itself"), "bool"));
        o.Field(new MatField("xRechnungSyntax", T("Format der XRechnung", "Format of the XRechnung"), "select")
        {
            Options = [new("Auto", T("Wie das Original", "Like the original")), new("Ubl", "UBL"), new("Cii", "CII")],
            ShowIf = MatField.When(("autoXRechnung", true)),
        });
        o.Field(new MatField("autoPdf", T("Lesbares PDF erzeugen", "Make a readable PDF"), "bool"));
        o.Field(new MatField("requireTotpForAdmins", T("Administratoren brauchen einen zweiten Faktor", "Administrators need a second factor"), "bool"));
        o.Field(new MatField("sessionDays", T("Angemeldet bleiben (Tage)", "Stay signed in (days)"), "number") { Required = true, Min = 1, Max = 365 });
        o.Field(new MatField("shareLinkDays", T("Freigabe-Links gelten (Tage)", "Share links live (days)"), "number") { Required = true, Min = 1, Max = 365 });

        o.LinkAction("openApp", T("Öffnen", "Open"), "external", "/");
        o.LinkAction("openUsers", T("Benutzer", "Users"), "users", "/Admin/Users");
        o.LinkAction("openConnections", T("Verbindungen", "Connections"), "plug", "/Admin/Connections");
        o.LinkAction("openSystem", T("System", "System"), "settings", "/Admin/System");
        o.PostAction("runIntake", T("Eingänge abholen", "Fetch the intakes"), "download");
        o.PostAction("runBackup", T("Jetzt sichern", "Back up now"), "archive");
        o.PostAction("maintain", T("Aufräumen", "Clean up"), "broom",
            T("Beendete Sitzungen, abgelaufene Links und alte Protokolle jetzt entfernen?", "Remove ended sessions, expired links and old logs now?"));

        o.Role("admin", T("Administrator", "Administrator"));
        o.Role("user", T("Benutzer", "User"));
    }

    public async Task<IReadOnlyList<MatHealthCheck>> CheckHealthAsync(MatPlatformCall call, CancellationToken ct)
    {
        if (!await overview.CanConnectAsync(ct))
        {
            return [new MatHealthCheck("database", "down", call.T("Die Datenbank ist nicht erreichbar.", "The database cannot be reached."))];
        }

        // Everybody can ask this: it says what does not work, and never where the files are (that stands under Einstellungen › System and in /api/state).
        // What only somebody should know about (no backup is set up yet) is no fault of the app; what does not work makes it "degraded".
        return
        [
            new MatHealthCheck("database", "ok"),
            .. (await status.GetAsync(ct)).Checks.Select(c => c.Level == CheckLevel.Error
                ? new MatHealthCheck(c.Id, "degraded", Fault(call, c.Id))
                : new MatHealthCheck(c.Id, "ok")),
        ];
    }

    private static string Fault(MatPlatformCall call, string check) => check switch
    {
        "storage" => call.T("Im Speicher lässt sich keine Datei ablegen.", "No file can be written to the storage."),
        "intake" => call.T("Ein Eingang ist fehlgeschlagen.", "An intake failed."),
        "filing" => call.T("Fertige XRechnungen kommen nicht ins Postfach.", "Finished XRechnungen do not reach the mailbox."),
        "exports" => call.T("Ein geplanter Export ist fehlgeschlagen.", "A planned export failed."),
        "ocr" => call.T("Die Texterkennung fehlt: Scans bleiben ungelesen.", "Text recognition is missing: scans stay unread."),
        "backup" => call.T("Die letzte Sicherung ist fehlgeschlagen.", "The last backup failed."),
        "administrator" => call.T("Es gibt keinen aktiven Administrator.", "There is no active administrator."),
        _ => call.T("Diese Prüfung ist fehlgeschlagen.", "This check failed."),
    };

    public async Task<IReadOnlyDictionary<string, MatStateValue>> GetStateAsync(MatPlatformCall call, CancellationToken ct)
    {
        var f = await overview.FiguresAsync(ct);
        var s = await status.GetAsync(ct);
        var backup = s.Backup;
        return new Dictionary<string, MatStateValue>
        {
            ["documents"] = new(f.Documents),
            ["documentsLast7Days"] = new(f.DocumentsLast7Days),
            ["lastReceipt"] = Time(s.LastReceipt),
            ["review"] = new(f.Review),
            ["failed"] = new(f.Failed),
            ["invalid"] = new(s.Invalid),
            ["waiting"] = new(f.Waiting),
            ["users"] = new(f.Users),
            ["storage"] = new((await system.GetFilesAsync(ct)).Bytes, s.Storage.Writable ? null : "error"),
            ["ocr"] = s.OcrAvailable ? new("ok", Text: call.T("Bereit", "Ready")) : new("error", Text: call.T("Fehlt", "Missing")),
            ["backup"] = backup.State switch
            {
                BackupState.Good => new("ok", Text: call.T("In Ordnung", "Fine")),
                BackupState.Failed => new("error", Text: call.T("Fehlgeschlagen", "Failed")),
                BackupState.Incomplete => new("warn", Text: call.T("Mit Fehlern", "With gaps")),
                BackupState.Paused => new("warn", Text: call.T("Angehalten", "Paused")),
                BackupState.Waiting => new("info", Text: call.T("Noch nicht gelaufen", "Not run yet")),
                _ => new("warn", Text: call.T("Nicht eingerichtet", "Not set up")),
            },
            ["lastBackup"] = Time(backup.LastGood),
        };
    }

    private static MatStateValue Time(DateTime? utc) => new(utc is { } time ? new DateTimeOffset(DateTime.SpecifyKind(time, DateTimeKind.Utc)) : null);

    public async Task<IReadOnlyList<MatWidgetItem>?> GetWidgetAsync(string id, MatPlatformCall call, CancellationToken ct)
        => id != "review" ? null : [.. (await overview.ToDoAsync(8, ct)).Select(i => new MatWidgetItem(i.InvoiceNumber ?? i.FileName)
        {
            Subtitle = i.SellerName,
            Icon = "file-text",
            Url = $"/Invoices/Details?id={i.Id.ToString(CultureInfo.InvariantCulture)}",
            Time = new DateTimeOffset(DateTime.SpecifyKind(i.ReceivedDate, DateTimeKind.Utc)),
            Level = i.ProcessingStatus == ProcessingStatus.Failed ? "error" : "warn",
        })];

    public Task<IReadOnlyDictionary<string, object?>> GetConfigurationAsync(MatPlatformCall call, CancellationToken ct)
    {
        var (p, s) = (config.Current.Processing, config.Current.Security);
        return Task.FromResult<IReadOnlyDictionary<string, object?>>(new Dictionary<string, object?>
        {
            ["publicUrl"] = instance.PublicUrl ?? "",
            ["maxUploadMb"] = p.MaxUploadMb,
            ["ocrLanguages"] = p.OcrLanguages,
            ["autoXRechnung"] = p.AutoXRechnung,
            ["xRechnungSyntax"] = p.XRechnungSyntax.ToString(),
            ["autoPdf"] = p.AutoPdf,
            ["requireTotpForAdmins"] = s.RequireTotpForAdmins,
            ["sessionDays"] = s.SessionDays,
            ["shareLinkDays"] = s.ShareLinkDays,
        });
    }

    /// <summary>The package has checked the kind and the range of every value against the description before it comes here.</summary>
    public async Task<IReadOnlyDictionary<string, string>> ConfigureAsync(IReadOnlyDictionary<string, JsonElement> values, MatPlatformCall call, CancellationToken ct)
    {
        var errors = new Dictionary<string, string>();
        if (values.TryGetValue("publicUrl", out var url))
        {
            if (instance.PublicUrlVariable is { } variable)
            {
                errors["publicUrl"] = call.T($"Festgelegt durch {variable}.", $"Set by {variable}.");
            }
            else if (!instance.SetPublicUrl(url.ValueKind == JsonValueKind.Null ? null : url.GetString()))
            {
                errors["publicUrl"] = call.T("Eine vollständige Adresse mit http:// oder https://.", "A complete address with http:// or https://.");
            }
        }

        config.Update(c =>
        {
            foreach (var (key, value) in values)
            {
                switch (key)
                {
                    case "maxUploadMb": c.Processing.MaxUploadMb = Whole(value); break;
                    case "ocrLanguages": c.Processing.OcrLanguages = value.GetString()!; break;
                    case "autoXRechnung": c.Processing.AutoXRechnung = value.ValueKind == JsonValueKind.True; break;
                    case "xRechnungSyntax": c.Processing.XRechnungSyntax = Enum.TryParse<XRechnungSyntaxChoice>(value.GetString(), out var syntax) ? syntax : XRechnungSyntaxChoice.Auto; break;
                    case "autoPdf": c.Processing.AutoPdf = value.ValueKind == JsonValueKind.True; break;
                    case "requireTotpForAdmins": c.Security.RequireTotpForAdmins = value.ValueKind == JsonValueKind.True; break;
                    case "sessionDays": c.Security.SessionDays = Whole(value); break;
                    case "shareLinkDays": c.Security.ShareLinkDays = Whole(value); break;
                }
            }
        });

        var changed = string.Join(", ", values.Keys.Except(errors.Keys));
        await activity.LogAsync("Einstellungen über eine verbundene App geändert", "Settings", null, changed);
        log.LogInformation("Settings changed through the platform API by {Caller}: {Keys}", call.Caller, changed);
        return errors;
    }

    /// <summary>A whole number, also from "25.0".</summary>
    private static int Whole(JsonElement value) => (int)Math.Round(value.GetDouble());

    public async Task<MatActionResult?> RunActionAsync(string id, MatPlatformCall call, CancellationToken ct)
    {
        MatActionResult? result = id switch
        {
            "runIntake" => await system.RunIntakesSoonAsync(ct) is > 0 and var intakes
                ? new(true, call.T($"{Ui.Plural(intakes, "Eingang wird", "Eingänge werden")} abgeholt.", $"{intakes} intakes are being fetched."))
                : new(false, call.T("Es ist kein Eingang eingeschaltet.", "No intake is switched on.")),
            "runBackup" => await system.RunBackupsSoonAsync(ct) > 0
                ? new(true, call.T("Die Sicherung startet.", "The backup starts."))
                : new(false, call.T("Es läuft kein Plan: Richte unter „Sicherung“ einen ein.", "No plan is active: set one up under Backup.")),
            "maintain" => await system.MaintainAsync(ct) is { } cleaned ? new(true, call.T($"{Ui.Plural(cleaned.Total, "alter Eintrag", "alte Einträge")} entfernt.", $"{cleaned.Total} old rows removed.")) : null,
            _ => null,
        };
        if (result is { Ok: true })
        {
            log.LogInformation("{Action} through the platform API by {Caller}", id, call.Caller);
        }

        return result;
    }
}
