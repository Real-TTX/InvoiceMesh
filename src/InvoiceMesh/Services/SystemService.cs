using InvoiceMesh.Configuration;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services.Backup;
using InvoiceMesh.Storage;
using Microsoft.EntityFrameworkCore;

namespace InvoiceMesh.Services;

/// <summary>What the database says about itself: server version and size.</summary>
public sealed record DatabaseInfo(string? Version, long Bytes);

/// <summary>How many files are in one place and how much room they take.</summary>
public sealed record FileCount(int Files, long Bytes);

/// <summary>Where the files of the documents are: in the data folder and on the NAS.</summary>
public sealed record StoredFiles(FileCount Local, FileCount Nas)
{
    public long Bytes => Local.Bytes + Nas.Bytes;
}

/// <summary>The technical figures of the installation, and what can be started by hand. The pages never touch the database for them.</summary>
public sealed class SystemService(ImDbContext db, ConfigStore config, TimeProvider clock)
{
    private static readonly (string Folder, string Title)[] Folders =
    [
        ("files", "Belegdateien"), ("cache", "Vorschaubilder"), ("backups", "Sicherungen"), ("tmp", "Zwischenablage"), ("config", "Einstellungen"), ("keys", "Schlüssel"),
    ];

    public async Task<DatabaseInfo> GetDatabaseAsync(CancellationToken ct)
    {
        var connection = db.Database.GetDbConnection();
        await connection.OpenAsync(ct);
        try
        {
            await using var version = connection.CreateCommand();
            version.CommandText = "SELECT version()";
            var text = System.Text.RegularExpressions.Regex.Match((string?)await version.ExecuteScalarAsync(ct) ?? "", @"^PostgreSQL [\d.]+").Value;
            await using var size = connection.CreateCommand();
            size.CommandText = "SELECT pg_database_size(current_database())";
            return new DatabaseInfo(text, Convert.ToInt64(await size.ExecuteScalarAsync(ct)));
        }
        finally
        {
            await connection.CloseAsync();
        }
    }

    /// <summary>The files of the documents, counted per place (the key of a file names its place).</summary>
    public async Task<StoredFiles> GetFilesAsync(CancellationToken ct = default)
    {
        var places = await db.StoredFile.GroupBy(f => f.StorageKey.StartsWith(FileStoreService.SmbScheme + ":"))
            .Select(g => new { OnNas = g.Key, Files = g.Count(), Bytes = g.Sum(f => f.SizeBytes) }).ToListAsync(ct);
        FileCount Of(bool onNas) => places.FirstOrDefault(p => p.OnNas == onNas) is { } p ? new FileCount(p.Files, p.Bytes) : new FileCount(0, 0);
        return new StoredFiles(Of(false), Of(true));
    }

    /// <summary>How many rows the main tables hold, in the order the page lists them.</summary>
    public async Task<Dictionary<string, int>> CountRowsAsync(CancellationToken ct) => new()
    {
        ["Benutzer"] = await db.User.CountAsync(ct),
        ["Belege"] = await db.Invoice.CountAsync(ct),
        ["Erzeugte Dateien"] = await db.GeneratedFile.CountAsync(ct),
        ["Zielschemas"] = await db.TargetSchema.CountAsync(ct),
        ["Mappings"] = await db.MappingSet.CountAsync(ct),
        ["Freigabe-Links"] = await db.ShareLink.CountAsync(ct),
        ["Protokoll"] = await db.ActivityLog.CountAsync(ct),
    };

    /// <summary>The folders of the data volume with their size; those that are not there are left out.</summary>
    public Task<IReadOnlyList<(string Title, FileCount Size)>> MeasureFoldersAsync(CancellationToken ct) => Task.Run<IReadOnlyList<(string, FileCount)>>(() =>
    [
        .. Folders.Select(f => (f.Title, Path: Path.Combine(config.DataDir, f.Folder))).Where(f => Directory.Exists(f.Path)).Select(f =>
        {
            var files = 0;
            long bytes = 0;
            foreach (var file in new DirectoryInfo(f.Path).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
            {
                ct.ThrowIfCancellationRequested();
                files++;
                bytes += file.Length;
            }

            return (f.Title, new FileCount(files, bytes));
        }),
    ], ct);

    /// <summary>Removes old sessions, run-out links and old logs now (the daily maintenance does the same).</summary>
    public Task<MaintenanceResult> MaintainAsync(CancellationToken ct) => MaintenanceService.RunAsync(db, clock, ct);

    /// <summary>Lets every active intake (folder, mailbox) be looked at within the next half minute. Returns how many there are.</summary>
    public Task<int> RunIntakesSoonAsync(CancellationToken ct = default)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        return db.IntakeSource.Where(s => s.IsEnabled).ExecuteUpdateAsync(s => s.SetProperty(x => x.NextRunDate, now), ct);
    }

    /// <summary>Lets every active backup plan run within the next half minute. Returns how many there are; none while the plans are paused.</summary>
    public Task<int> RunBackupsSoonAsync(CancellationToken ct = default)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        return config.Current.Backup.Enabled
            ? db.BackupPlan.Where(p => p.IsEnabled).ExecuteUpdateAsync(s => s.SetProperty(x => x.NextRunDate, now), ct)
            : Task.FromResult(0);
    }
}
