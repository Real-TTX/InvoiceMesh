using System.Diagnostics;
using System.Runtime.InteropServices;
using InvoiceMesh.Configuration;
using InvoiceMesh.Services;
using InvoiceMesh.UiKit;
using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Admin;

/// <summary>How the installation is doing: what works, what does not and where it is set right; the technical figures are folded away below.</summary>
public sealed class SystemModel(SystemService system, SystemStatusService status, ConfigStore config, ActivityLogger log, DemoData demo) : PageModelBase
{
    public SystemStatus Status { get; private set; } = null!;

    public TableModel Checks { get; private set; } = null!;

    public DatabaseInfo Database { get; private set; } = null!;

    public StoredFiles Files { get; private set; } = null!;

    /// <summary>The technical figures: the runtime, the folders, the rows of the database.</summary>
    public IReadOnlyList<(string Name, string Value)> Facts { get; private set; } = [];

    public bool CanCreateDemo { get; private set; }

    public async Task OnGetAsync()
    {
        Head("Zustand", null, ("Einstellungen", null), ("Zustand", null));
        var ct = HttpContext.RequestAborted;
        Status = await status.GetAsync(ct);
        Database = await system.GetDatabaseAsync(ct);
        Files = await system.GetFilesAsync(ct);
        CanCreateDemo = await demo.IsEmptyAsync(ct);
        Checks = TableModel.Of("check-table", "Zustand", Status.Checks,
        [
            (new TableColumn("Bereich", Primary: true), c => Ui.NameWithSub(c.Title, c.Url, c.Text)),
            (new TableColumn("Zustand"), c => Pill(c.Level)),
        ]);

        var process = Process.GetCurrentProcess();
        Facts =
        [
            ("Gestartet", Fmt.Moment(process.StartTime.ToUniversalTime())),
            ("Arbeitsspeicher", Fmt.FileSize(process.WorkingSet64)),
            ("Laufzeit", $"{RuntimeInformation.FrameworkDescription}, {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})"),
            ("Datenbank", Database.Version ?? ""),
            ("Zeitzone", Fmt.UnknownZone is { } unknown ? $"{Fmt.Zone.Id} („{unknown}“ gibt es nicht)" : Fmt.Zone.Id),
            ("Datenordner", config.DataDir),
            .. (await system.MeasureFoldersAsync(ct)).Select(f => ("Ordner „" + f.Title + "“", $"{Ui.CountNoun(f.Size.Files, "Dateien")}, {Fmt.FileSize(f.Size.Bytes)}")),
            .. (await system.CountRowsAsync(ct)).Select(c => (c.Key, Fmt.Integer(c.Value))),
        ];
    }

    /// <summary>Removes old sessions, used codes and old logs now (the maintenance does the same once a day).</summary>
    public async Task<IActionResult> OnPostMaintainAsync()
    {
        var result = await system.MaintainAsync(HttpContext.RequestAborted);
        await log.LogAsync("Aufräumen", "System", null, $"{result.Total} Einträge entfernt");
        Flash(result.Total == 0 ? "Es gab nichts aufzuräumen." : $"{Ui.Plural(result.Total, "alter Eintrag", "alte Einträge")} entfernt.");
        return RedirectToPage();
    }

    /// <summary>Writes sample data into an empty installation (for trying the software out).</summary>
    public async Task<IActionResult> OnPostDemoAsync()
    {
        if (!await demo.CreateAsync(HttpContext.RequestAborted))
        {
            FlashError("Beispieldaten gehen nur, solange es noch keine Belege gibt.");
            return RedirectToPage();
        }

        await log.LogAsync("Beispieldaten angelegt", "System");
        Flash("Die Beispieldaten sind da. Sie werden jetzt verarbeitet.");
        return RedirectToPage("/Index");
    }

    private static IHtmlContent Pill(CheckLevel level) => level switch
    {
        CheckLevel.Ok => Ui.Pill("In Ordnung", "ok", "check"),
        CheckLevel.Warning => Ui.Pill("Achtung", "warn", "alert"),
        _ => Ui.Pill("Fehler", "error", "alert"),
    };
}
