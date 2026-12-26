using InvoiceMesh.Configuration;
using InvoiceMesh.Core.Validation;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services.Automation;
using InvoiceMesh.Services.Backup;
using InvoiceMesh.Services.Processing;
using InvoiceMesh.Storage;
using InvoiceMesh.UiKit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace InvoiceMesh.Services;

public enum CheckLevel
{
    Ok,
    /// <summary>It works, and somebody should know about it.</summary>
    Warning,
    /// <summary>Something that InvoiceMesh needs does not work.</summary>
    Error,
}

/// <summary>One line of the state of the installation: what was looked at, how it is, in one sentence, and where it is set right.</summary>
public sealed record SystemCheck(string Id, string Title, CheckLevel Level, string Text, string? Url = null);

/// <summary>The place of the documents: whether a file can be written there now, and how much room is left (null when the place does not say).</summary>
public sealed record StorageState(bool OnNas, bool Writable, string? Problem, long? FreeBytes);

/// <summary>The installation at a glance. <see cref="Checks"/> is what a person reads; the rest are the figures behind it.</summary>
/// <param name="LastReceipt">When the last document came in.</param>
/// <param name="Invalid">Documents that were read and break a rule of their format.</param>
public sealed record SystemStatus(IReadOnlyList<SystemCheck> Checks, StorageState Storage, BackupSummary Backup, bool OcrAvailable, DateTime? LastReceipt, int Invalid)
{
    public CheckLevel Worst => Checks.Max(c => c.Level);
}

/// <summary>
/// How the installation is doing, asked in one place: the system page, the tiles and the health check of the platform say the same. Every line is tried, not
/// assumed: a file is written to the storage, the queue is measured by its oldest document, the last backup by what became of it.
/// </summary>
public sealed class SystemStatusService(ImDbContext db, ConfigStore config, FileStoreService files, BackupCatalog backups, AutomationStatus automation, TesseractOcr ocr, IMemoryCache cache, TimeProvider clock,
    ILogger<SystemStatusService> logger)
{
    internal const string StorageKey = "storage-state";

    /// <summary>Less room than this is worth a warning.</summary>
    public const long LowSpace = 1024L * 1024 * 1024;

    private static readonly TimeSpan Late = TimeSpan.FromMinutes(30);

    /// <summary>A NAS that is switched off must not keep the health check waiting.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(4);

    public async Task<SystemStatus> GetAsync(CancellationToken ct = default)
    {
        var storage = await StorageAsync(ct);
        var backup = await backups.SummaryAsync(ct);
        return new SystemStatus(
            [
                await QueueAsync(ct),
                Storage(storage),
                Backup(backup),
                .. await automation.ChecksAsync(ct),
                ocr.IsAvailable
                    ? new SystemCheck("ocr", "Texterkennung", CheckLevel.Ok, "Scans und Fotos werden gelesen.", "/Admin/Processing")
                    : new SystemCheck("ocr", "Texterkennung", CheckLevel.Error, "Sie fehlt auf diesem System: Scans und Fotos bleiben ungelesen."),
                await db.User.AnyAsync(u => u.Role == UserRole.Admin && u.IsActive, ct)
                    ? new SystemCheck("administrator", "Administrator", CheckLevel.Ok, "Mindestens einer ist aktiv.", "/Admin/Users")
                    : new SystemCheck("administrator", "Administrator", CheckLevel.Error, "Niemand kann die Einstellungen ändern."),
            ],
            storage, backup, ocr.IsAvailable,
            await db.Invoice.MaxAsync(i => (DateTime?)i.ReceivedDate, ct),
            await db.Invoice.CountAsync(i => i.ProcessingStatus == ProcessingStatus.Processed && i.ValidationStatus == ValidationStatus.Invalid, ct));
    }

    private async Task<SystemCheck> QueueAsync(CancellationToken ct)
    {
        var waiting = await db.Invoice.CountAsync(DocumentViews.Waiting, ct);
        var failed = await db.Invoice.CountAsync(DocumentViews.Failed, ct);
        var oldest = await db.Invoice.Where(DocumentViews.Waiting).MinAsync(i => (DateTime?)i.ReceivedDate, ct);
        if (oldest is { } since && clock.GetUtcNow().UtcDateTime - since > Late)
        {
            return new SystemCheck("queue", "Verarbeitung", CheckLevel.Warning, $"{Ui.CountNoun(waiting, "Belege")} in Arbeit, der älteste seit {Fmt.Moment(since)}.", "/Invoices");
        }

        return failed > 0 ? new SystemCheck("queue", "Verarbeitung", CheckLevel.Warning, $"{Ui.CountNoun(failed, "Belege")} nicht lesbar.", "/Invoices?view=failed")
            : new SystemCheck("queue", "Verarbeitung", CheckLevel.Ok, waiting == 0 ? "Alles ist verarbeitet." : $"{Ui.CountNoun(waiting, "Belege")} in Arbeit.", "/Invoices");
    }

    private static SystemCheck Storage(StorageState s)
    {
        var place = s.OnNas ? "Auf dem NAS" : "Im Datenordner";
        return !s.Writable ? new SystemCheck("storage", "Speicher", CheckLevel.Error, s.Problem ?? "Dateien können nicht gespeichert werden.", "/Admin/Storage")
            : s.FreeBytes is { } free && free < LowSpace ? new SystemCheck("storage", "Speicher", CheckLevel.Warning, $"{place} sind nur noch {Fmt.FileSize(free)} frei.", "/Admin/Storage")
            : new SystemCheck("storage", "Speicher", CheckLevel.Ok, s.FreeBytes is { } room ? $"{place}, {Fmt.FileSize(room)} frei." : place + ".", "/Admin/Storage");
    }

    private static SystemCheck Backup(BackupSummary b) => b.State switch
    {
        BackupState.NotSetUp => new("backup", "Sicherung", CheckLevel.Warning, "Deine Belege werden noch nicht gesichert.", "/Admin/Backup"),
        BackupState.Paused => new("backup", "Sicherung", CheckLevel.Warning, "Die Pläne sind angehalten.", "/Admin/Backup"),
        BackupState.Waiting => new("backup", "Sicherung", CheckLevel.Ok, $"Die erste läuft am {Fmt.Moment(b.NextRun)}.", "/Admin/Backup"),
        BackupState.Failed => new("backup", "Sicherung", CheckLevel.Error, "Die letzte ist fehlgeschlagen.", $"/Admin/Backup/Run?id={b.LastRun!.Id}"),
        BackupState.Incomplete => new("backup", "Sicherung", CheckLevel.Warning, "In der letzten fehlen Dateien.", $"/Admin/Backup/Run?id={b.LastRun!.Id}"),
        _ => new("backup", "Sicherung", CheckLevel.Ok, $"Zuletzt {Fmt.Moment(b.LastGood)}.", "/Admin/Backup"),
    };

    /// <summary>Writes a small file to the place of the documents and removes it. The answer is kept for a minute: a health check comes every half minute.</summary>
    private async Task<StorageState> StorageAsync(CancellationToken ct)
        => (await cache.GetOrCreateAsync(StorageKey, async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(1);
            return await TryStorageAsync(ct);
        }))!;

    private async Task<StorageState> TryStorageAsync(CancellationToken ct)
    {
        if (config.Current.Storage.Mode == StorageMode.Smb)
        {
            try
            {
                var share = files.ConfiguredShare() ?? throw new StorageException("Das NAS ist nicht eingerichtet.");
                var check = await Task.Run(() => share.CheckAsync(ct), ct).WaitAsync(Patience, ct);
                return new StorageState(true, check.Ok, check.Ok ? null : check.Message, check.FreeBytes);
            }
            catch (Exception ex) when (ex is StorageException or IOException or TimeoutException)
            {
                return new StorageState(true, false, ex is TimeoutException ? "Das NAS antwortet nicht." : ex.Message, null);
            }
        }

        var folder = Path.Combine(config.DataDir, "files");
        try
        {
            Directory.CreateDirectory(folder);
            var probe = Path.Combine(folder, ".im-probe-" + Guid.NewGuid().ToString("N")[..8]);
            await File.WriteAllTextAsync(probe, "probe", ct);
            File.Delete(probe);
            return new StorageState(false, true, null, new DriveInfo(Path.GetFullPath(folder)).AvailableFreeSpace);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "The data folder does not take files.");
            return new StorageState(false, false, ex switch
            {
                UnauthorizedAccessException => "InvoiceMesh darf im Datenordner nicht schreiben.",
                IOException io when DiskProblem.IsFull(io) => "Der Datenordner ist voll.",
                IOException io when DiskProblem.IsReadOnly(io) => "Der Datenordner ist nur lesbar.",
                _ => "Der Datenordner nimmt keine Dateien an.",
            }, null);
        }
    }
}
