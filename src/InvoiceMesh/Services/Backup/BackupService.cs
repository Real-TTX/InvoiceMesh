using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using InvoiceMesh.Configuration;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services.Auth;
using InvoiceMesh.Storage;
using InvoiceMesh.UiKit;
using Microsoft.EntityFrameworkCore;

namespace InvoiceMesh.Services.Backup;

/// <param name="Sha256">The checksum of the bytes that are in the backup.</param>
/// <param name="Name">The name of the file; null in a backup made before 26 December 2026.</param>
public sealed record BackupFileEntry(long Id, string StorageKey, string Entry, string Sha256, long Size, string? Name = null);

/// <summary>What is inside a backup: the version of the application, the tables with their columns and the files with their checksums.</summary>
/// <param name="Keys">The names of the keys the passwords in this backup are protected with. The keys themselves are only in a backup with a passphrase.</param>
public sealed record BackupManifest(
    int Format, string App, DateTime CreatedUtc, BackupScope Scope, string? Migration, List<TableInfo> Tables, List<BackupFileEntry> Files, bool HasSettings, List<string> Problems, List<string>? Keys = null);

/// <summary>A backup that was just made: the file (the caller deletes it) and what is in it.</summary>
public sealed record BackupFile(string Path, BackupManifest Manifest);

/// <summary>What the check of a backup found: the files in it that are missing or changed. The database of a backup that passes the check is whole.</summary>
public sealed record BackupCheck(BackupManifest Manifest, IReadOnlyList<BackupFileEntry> Damaged);

/// <param name="Files">The originals and the made files too.</param>
/// <param name="Settings">The settings and the keys too.</param>
/// <param name="WithoutDamaged">Go on although files in the backup are damaged or cannot be stored: they are left out. Without it nothing is replaced then.</param>
public sealed record RestoreOptions(bool Files, bool Settings, bool WithoutDamaged = false);

public sealed record RestoreResult(int Tables, long Rows, int Files, bool SettingsRestored, string? SafetyCopy, IReadOnlyList<string> Notes);

public sealed class BackupException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Makes backups and restores them. A backup is one zip: the tables of the database (binary COPY), the settings (without the database password) and, when the
/// plan says so, every stored file (pictures of pages are made again when they are needed). It can be encrypted with a passphrase. Only then it holds the key ring
/// too, which opens every stored password and signs the cookies: in a file anybody can open it would be the key to the installation. A restore reads the whole backup first (<see cref="CheckAsync"/>), makes a safety copy of the current system in the volume, brings
/// the files back, and only then replaces the database in one transaction: until that moment nothing has changed.
/// </summary>
public sealed class BackupService(
    ConfigStore config, SecretProtector secrets, BackupStoreFactory stores, FileStoreService files, ImDbContext db, DatabaseArchive database,
    TimeProvider clock, SessionCache sessions, ActivityLogger log, ILogger<BackupService> logger)
{
    public const int FormatVersion = 1;

    private static readonly SemaphoreSlim Busy = new(1, 1);

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static bool IsBusy => Busy.CurrentCount == 0;

    private TimeZoneInfo Zone => Fmt.Zone;

    private string TempDirectory
    {
        get
        {
            var configured = config.Current.Backup.TempDirectory;
            var dir = string.IsNullOrWhiteSpace(configured) ? Path.Combine(config.DataDir, "tmp") : configured;
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    // ------------------------------------------------------------------------------------------------ making a backup

    /// <summary>Writes the backup to a file in the temporary folder (encrypted when there is a passphrase). The caller deletes the file.</summary>
    public async Task<BackupFile> CreateFileAsync(BackupScope scope, string? passphrase, CancellationToken ct = default)
    {
        var zipPath = Path.Combine(TempDirectory, $"{MadePrefix}{Guid.NewGuid():N}.zip");
        string? encryptedPath = null;
        try
        {
            var manifest = await WriteArchiveAsync(zipPath, scope, withKeys: !string.IsNullOrEmpty(passphrase), ct);
            if (string.IsNullOrEmpty(passphrase))
            {
                return new BackupFile(zipPath, manifest);
            }

            encryptedPath = zipPath + ".enc";
            await using (var input = File.OpenRead(zipPath))
            await using (var output = File.Create(encryptedPath))
            {
                await BackupCrypto.EncryptAsync(input, output, passphrase, ct);
            }

            File.Delete(zipPath);
            return new BackupFile(encryptedPath, manifest);
        }
        catch
        {
            TryDelete(zipPath);
            if (encryptedPath is not null)
            {
                TryDelete(encryptedPath);
            }

            throw;
        }
    }

    private async Task<BackupManifest> WriteArchiveAsync(string path, BackupScope scope, bool withKeys, CancellationToken ct)
    {
        var problems = new List<string>();
        List<TableInfo> tables;
        var fileEntries = new List<BackupFileEntry>();
        var hasSettings = false;

        await using (var stream = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 81920, useAsync: true))
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            tables = await database.ExportAsync(zip, ct);
            hasSettings = AddSettings(zip, withKeys, out var keys);
            if (scope == BackupScope.SystemAndFiles)
            {
                await AddFilesAsync(zip, fileEntries, problems, ct);
            }

            var manifest = new BackupManifest(FormatVersion, AppVersion.Current, clock.GetUtcNow().UtcDateTime, scope, await database.LatestMigrationAsync(ct), tables, fileEntries, hasSettings, problems, keys);
            var entry = zip.CreateEntry("manifest.json", CompressionLevel.Optimal);
            await using var writer = entry.Open();
            await JsonSerializer.SerializeAsync(writer, manifest, Json, ct);
            return manifest;
        }
    }

    /// <summary>The settings without the section of the database (its password must not end up in a backup in clear text), and the key ring when nobody can open the backup without a passphrase.</summary>
    private bool AddSettings(ZipArchive zip, bool withKeys, out List<string> names)
    {
        var configPath = Path.Combine(config.DataDir, "config", "app.json");
        var any = false;
        if (File.Exists(configPath))
        {
            var node = JsonNode.Parse(File.ReadAllText(configPath)) as JsonObject;
            node?.Remove("Database");
            node?.Remove("database");
            var entry = zip.CreateEntry("settings/app.json", CompressionLevel.Optimal);
            using var writer = new StreamWriter(entry.Open());
            writer.Write(node?.ToJsonString(Json));
            any = true;
        }

        names = [];
        var keys = Path.Combine(config.DataDir, "keys");
        foreach (var file in Directory.Exists(keys) ? Directory.EnumerateFiles(keys) : [])
        {
            names.Add(Path.GetFileName(file));
            if (withKeys)
            {
                zip.CreateEntryFromFile(file, "settings/keys/" + Path.GetFileName(file), CompressionLevel.Optimal);
                any = true;
            }
        }

        return any;
    }

    private async Task AddFilesAsync(ZipArchive zip, List<BackupFileEntry> entries, List<string> problems, CancellationToken ct)
    {
        var stored = await db.StoredFile.AsNoTracking().OrderBy(f => f.Id).ToListAsync(ct);
        foreach (var file in stored)
        {
            try
            {
                await using var source = await files.OpenAsync(file, ct);
                var entry = zip.CreateEntry($"files/{file.Id}", CompressionLevel.Optimal);
                await using var target = entry.Open();
                var (size, sha256) = await Checksum.CopyAsync(source, target, ct);
                entries.Add(new BackupFileEntry(file.Id, file.StorageKey, entry.FullName, sha256, size, file.FileName));
                if (!sha256.Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    problems.Add($"{file.FileName}: Die Datei im Speicher ist beschädigt.");
                    logger.LogWarning("The file {File} is not the one that was stored: its checksum differs.", file.FileName);
                }
            }
            catch (Exception ex) when (ex is StorageException or IOException)
            {
                // A document that was deleted while the backup runs takes its files along: that is no gap.
                if (await db.StoredFile.AnyAsync(f => f.Id == file.Id, ct))
                {
                    problems.Add($"{file.FileName}: {ex.Message}");
                    logger.LogWarning(ex, "The file {File} could not be added to the backup.", file.FileName);
                }
            }
        }
    }

    // ------------------------------------------------------------------------------------------------ plans

    /// <summary>
    /// Runs a plan: makes the file, writes it to the target, applies the rules of retention and writes the run. A failure is a run too, and a backup in which
    /// files are missing says so (<see cref="BackupRunStatus.Warning"/>); only a whole one removes older ones.
    /// </summary>
    public async Task<BackupRun> RunPlanAsync(BackupPlan plan, bool manual, CancellationToken ct = default)
    {
        var started = clock.GetUtcNow().UtcDateTime;
        var target = plan.Target ?? await db.BackupTarget.FirstOrDefaultAsync(t => t.Id == plan.TargetId, ct) ?? throw new BackupException("Das Ziel des Plans gibt es nicht mehr.");
        if (!await Busy.WaitAsync(0, ct))
        {
            throw new BackupException("Es läuft gerade schon eine Sicherung oder Wiederherstellung.");
        }

        var run = new BackupRun { PlanId = plan.Id, PlanName = plan.Name, TargetName = target.Name, StartDate = started, IsManual = manual, Scope = plan.Scope };
        BackupFile? file = null;
        try
        {
            var passphrase = secrets.Unprotect(plan.PassphraseProtected);
            if (passphrase.Length == 0 && !string.IsNullOrEmpty(plan.PassphraseProtected))
            {
                throw new BackupException("Das Passwort des Plans ist nicht mehr lesbar. Gib es im Plan neu ein.");
            }

            file = await CreateFileAsync(plan.Scope, passphrase, ct);
            var store = stores.Create(target);
            var name = await FreeNameAsync(store, plan.Name, started, passphrase.Length > 0, ct);
            await using (var input = File.OpenRead(file.Path))
            {
                run.SizeBytes = input.Length;
                await store.WriteAsync(name, input, ct);
            }

            run.FileName = name;
            var problems = file.Manifest.Problems;
            run.Status = problems.Count == 0 ? BackupRunStatus.Success : BackupRunStatus.Warning;
            var removed = problems.Count == 0 ? await ApplyRetentionAsync(plan, store, name, ct) : 0;
            run.Message = problems.Count > 0 ? MissingText(problems) : removed > 0 ? Ui.Plural(removed, "ältere Sicherung", "ältere Sicherungen") + " entfernt" : null;
            plan.FailedAttempts = 0;
            plan.LastStatus = problems.Count == 0 ? "Erfolgreich" : "Mit Fehlern: " + run.Message;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "The backup {Plan} failed.", plan.Name);
            run.Status = BackupRunStatus.Failed;
            run.Message = ex.Message;
            plan.FailedAttempts++;
            plan.LastStatus = "Fehlgeschlagen: " + ex.Message;
        }
        finally
        {
            if (file is not null)
            {
                TryDelete(file.Path);
            }

            Busy.Release();
        }

        run.EndDate = clock.GetUtcNow().UtcDateTime;
        plan.LastRunDate = run.EndDate;
        plan.NextRunDate = NextRunAfterRun(plan, run);
        db.BackupRun.Add(run);
        db.BackupPlan.Update(plan);
        await db.SaveChangesAsync(ct);
        await log.LogAsync(run.Status switch { BackupRunStatus.Success => "Sicherung erstellt", BackupRunStatus.Warning => "Sicherung mit Fehlern", _ => "Sicherung fehlgeschlagen" },
            "Backup", run.Id, $"{plan.Name} → {target.Name}");
        return run;
    }

    /// <summary>"2 Dateien fehlen, zuerst rechnung.pdf": how many files are not (or not whole) in a backup, and the first of them.</summary>
    public static string MissingText(IReadOnlyList<string> problems)
        => (problems.Count == 1 ? "1 Datei fehlt oder ist beschädigt: " : $"{problems.Count} Dateien fehlen oder sind beschädigt, zuerst ") + problems[0];

    /// <summary>A failed run is tried again soon (three times); after that, or after a success, the plan goes on with its schedule.</summary>
    private DateTime NextRunAfterRun(BackupPlan plan, BackupRun run)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        return run.Status == BackupRunStatus.Failed && plan.FailedAttempts <= 3 ? now.AddMinutes(15 * plan.FailedAttempts) : BackupSchedule.Next(plan, now, Zone);
    }

    /// <summary>Runs every plan that is due. Called by the scheduler every half minute.</summary>
    public async Task RunDueAsync(CancellationToken ct = default)
    {
        if (!config.Current.Backup.Enabled || IsBusy)
        {
            return;
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var plans = await db.BackupPlan.Include(p => p.Target).Where(p => p.IsEnabled).ToListAsync(ct);
        foreach (var plan in plans)
        {
            if (plan.NextRunDate is null)
            {
                plan.NextRunDate = BackupSchedule.Next(plan, now, Zone);
                await db.SaveChangesAsync(ct);
                continue;
            }

            if (plan.NextRunDate <= now)
            {
                await RunPlanAsync(plan, manual: false, ct);
            }
        }
    }

    /// <summary>A name nobody has used at this target: a backup never replaces another one.</summary>
    private static async Task<string> FreeNameAsync(IBackupStore store, string label, DateTime started, bool encrypted, CancellationToken ct)
    {
        var taken = (await store.ListAsync(ct)).Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var at = started;
        string name;
        while (taken.Contains(name = BackupNames.Make(label, at, encrypted)))
        {
            at = at.AddSeconds(1);
        }

        return name;
    }

    /// <summary>
    /// Removes the backups the rules of the plan no longer keep. Only files this plan wrote itself count, as its runs name them: another plan, or another installation that writes to the same
    /// folder, may use the same name.
    /// </summary>
    private async Task<int> ApplyRetentionAsync(BackupPlan plan, IBackupStore store, string latest, CancellationToken ct)
    {
        var written = await db.BackupRun.Where(r => r.PlanId == plan.Id && r.FileName != null).Select(r => r.FileName!).ToListAsync(ct);
        var mine = (await store.ListAsync(ct)).Where(f => f.Name == latest || written.Contains(f.Name)).ToList();
        var delete = BackupRetention.ToDelete(mine, plan.KeepLast, plan.KeepDaily, plan.KeepWeekly, plan.KeepMonthly, Zone);
        foreach (var f in delete)
        {
            try
            {
                await store.DeleteAsync(f.Name, ct);
                await db.BackupRun.Where(r => r.PlanId == plan.Id && r.FileName == f.Name).ExecuteUpdateAsync(r => r.SetProperty(x => x.FileName, (string?)null), ct);
            }
            catch (Exception ex) when (ex is StorageException or IOException)
            {
                logger.LogWarning(ex, "The old backup {Name} could not be removed.", f.Name);
            }
        }

        return delete.Count;
    }

    // ------------------------------------------------------------------------------------------------ restoring

    /// <summary>
    /// Reads a whole backup without changing anything: is it from a version this one understands, is the database in it complete, and is every file there with the
    /// checksum it was saved with. Throws when it cannot be restored at all.
    /// </summary>
    public async Task<BackupCheck> CheckAsync(string zipPath, CancellationToken ct = default)
    {
        try
        {
            await using var stream = File.OpenRead(zipPath);
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
            var manifest = await ReadManifestAsync(zip, ct);
            var latest = await database.LatestMigrationAsync(ct);
            if (manifest.Migration is not null && latest is not null && string.CompareOrdinal(manifest.Migration, latest) > 0)
            {
                throw new BackupException("Diese Sicherung stammt aus einer neueren Version von InvoiceMesh. Aktualisiere InvoiceMesh zuerst.");
            }

            if (await database.FindDamageAsync(zip, manifest.Tables, ct) is { } table)
            {
                throw new BackupException($"Die Sicherung ist beschädigt: Die Daten von „{table}“ sind nicht vollständig. Nimm eine andere.");
            }

            var damaged = new List<BackupFileEntry>();
            foreach (var file in manifest.Files)
            {
                if (!await IsWholeAsync(zip, file, ct))
                {
                    damaged.Add(file);
                }
            }

            return new BackupCheck(manifest, damaged);
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException or EndOfStreamException)
        {
            throw new BackupException("Diese Datei ist keine gültige Sicherung von InvoiceMesh.", ex);
        }
    }

    private static async Task<bool> IsWholeAsync(ZipArchive zip, BackupFileEntry file, CancellationToken ct)
    {
        if (zip.GetEntry(file.Entry) is not { } entry)
        {
            return false;
        }

        try
        {
            await using var source = entry.Open();
            var (size, sha256) = await Checksum.CopyAsync(source, Stream.Null, ct);
            return size == file.Size && sha256.Equals(file.Sha256, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            return false;
        }
    }

    private static async Task<BackupManifest> ReadManifestAsync(ZipArchive zip, CancellationToken ct)
    {
        var entry = zip.GetEntry("manifest.json") ?? throw new BackupException("Diese Datei ist keine Sicherung von InvoiceMesh.");
        await using var reader = entry.Open();
        var manifest = await JsonSerializer.DeserializeAsync<BackupManifest>(reader, Json, ct) ?? throw new BackupException("Diese Datei ist keine Sicherung von InvoiceMesh.");
        return manifest.Format > FormatVersion ? throw new BackupException("Diese Sicherung stammt aus einer neueren Version von InvoiceMesh. Aktualisiere InvoiceMesh zuerst.") : manifest;
    }

    /// <summary>
    /// Brings the file of a backup (plain or encrypted, from an upload or from a target) into a plain zip in the temporary folder: first the bytes are kept as they
    /// came (a share cannot be read twice), then decrypted when they are encrypted. The caller deletes the result. Returns the name of the staged file.
    /// </summary>
    public async Task<string> StageAsync(Stream source, string? passphrase, CancellationToken ct = default)
    {
        var raw = Path.Combine(TempDirectory, $"{RawPrefix}{Guid.NewGuid():N}.tmp");
        var plain = Path.Combine(TempDirectory, $"{StagedPrefix}{Guid.NewGuid():N}.zip");
        try
        {
            await using (var output = File.Create(raw))
            {
                await source.CopyToAsync(output, ct);
            }

            await using var input = File.OpenRead(raw);
            await using var result = File.Create(plain);
            if (await BackupCrypto.IsEncryptedAsync(input, ct))
            {
                if (string.IsNullOrEmpty(passphrase))
                {
                    throw new BackupException("Diese Sicherung ist verschlüsselt. Bitte gib das Passwort ein.");
                }

                try
                {
                    await BackupCrypto.DecryptAsync(input, result, passphrase, ct);
                }
                catch (System.Security.Cryptography.CryptographicException ex)
                {
                    throw new BackupException(ex.Message, ex);
                }
            }
            else
            {
                await input.CopyToAsync(result, ct);
            }

            return Path.GetFileName(plain);
        }
        catch
        {
            TryDelete(plain);
            throw;
        }
        finally
        {
            TryDelete(raw);
        }
    }

    public const string StagedPrefix = "im-restore-";

    private const string MadePrefix = "im-backup-";

    private const string RawPrefix = "im-raw-";

    private static readonly string[] TemporaryPrefixes = [StagedPrefix, MadePrefix, RawPrefix];

    /// <summary>The folder of the copies that are made before a restore, inside the backups of the volume.</summary>
    public const string SafetyFolderName = "vor-wiederherstellung";

    /// <summary>The path of a staged file, from the name that was given out; null when the name is not one of ours (it comes from a request).</summary>
    public string? StagedPath(string? name)
    {
        if (name is null || !name.StartsWith(StagedPrefix, StringComparison.Ordinal) || !name.EndsWith(".zip", StringComparison.Ordinal) || name != Path.GetFileName(name))
        {
            return null;
        }

        var path = Path.Combine(TempDirectory, name);
        return File.Exists(path) ? path : null;
    }

    /// <summary>
    /// Removes temporary files that nobody comes back to: a restore nobody went on with, and what an end in the middle of a backup left behind (that one is readable by everybody, even when the
    /// backup was to get a password). Without <paramref name="before"/> it is what has not changed for two hours, and nothing while a backup is made or restored: that may take longer.
    /// </summary>
    public void CleanTemporary(DateTime? before = null)
    {
        if (IsBusy)
        {
            return;
        }

        var limit = before ?? clock.GetUtcNow().UtcDateTime.AddHours(-2);
        foreach (var f in new DirectoryInfo(TempDirectory).GetFiles("im-*").Where(f => TemporaryPrefixes.Any(p => f.Name.StartsWith(p, StringComparison.Ordinal)) && f.LastWriteTimeUtc < limit))
        {
            TryDelete(f.FullName);
        }
    }

    public void DeleteStaged(string path) => TryDelete(path);

    /// <summary>
    /// Replaces the database (and, on request, the files and the settings) with the content of the backup at <paramref name="zipPath"/>. Everything that can go
    /// wrong comes before the database is replaced: the check, the safety copy, and storing the files (they get in beside the ones that are there).
    /// </summary>
    public async Task<RestoreResult> RestoreAsync(string zipPath, RestoreOptions options, CancellationToken ct = default)
    {
        if (!await Busy.WaitAsync(0, ct))
        {
            throw new BackupException("Es läuft gerade schon eine Sicherung oder Wiederherstellung.");
        }

        try
        {
            var (manifest, damaged) = await CheckAsync(zipPath, ct);
            if (options.Files && damaged.Count > 0 && !options.WithoutDamaged)
            {
                throw new BackupException($"In der Sicherung {(damaged.Count == 1 ? "ist 1 Datei" : $"sind {damaged.Count} Dateien")} beschädigt. Es wurde nichts verändert.");
            }

            var safety = await MakeSafetyCopyAsync(ct);
            var notes = new List<string>();
            await using var stream = File.OpenRead(zipPath);
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
            var stored = options.Files ? await RestoreFilesAsync(zip, manifest, damaged, options.WithoutDamaged, notes, ct) : [];
            try
            {
                await database.RestoreAsync(zip, manifest.Tables, ct);
            }
            catch (Exception ex) when (DatabaseArchive.IsBusy(ex))
            {
                throw new BackupException("InvoiceMesh verarbeitet gerade noch Belege. Es wurde nichts verändert: Versuche es gleich noch einmal.", ex);
            }
            catch (Exception ex) when (ex is Npgsql.NpgsqlException or InvalidOperationException)
            {
                throw new BackupException("Die Sicherung passt nicht zu dieser Installation. Es wurde nichts verändert: " + ex.Message, ex);
            }

            sessions.InvalidateAll();
            foreach (var (file, key) in stored.Where(s => s.Key != s.File.StorageKey))
            {
                await db.StoredFile.Where(x => x.Id == file.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.StorageKey, key), ct);
            }

            if (options.Files && manifest.Scope == BackupScope.SystemOnly)
            {
                notes.Add("Diese Sicherung enthält keine Belegdateien. Originale, die nicht mehr im Speicher liegen, fehlen.");
            }

            var settings = options.Settings && manifest.HasSettings && RestoreSettings(zip, notes);
            if (manifest.Keys?.Exists(k => !File.Exists(Path.Combine(config.DataDir, "keys", Path.GetFileName(k)))) == true)
            {
                notes.Add("Gespeicherte Passwörter (NAS, Postfächer) und zweite Faktoren sind nicht dabei: Richte sie neu ein.");
            }

            await log.LogAsync("Sicherung wiederhergestellt", "Backup", null, $"Stand {Fmt.Moment(manifest.CreatedUtc)}, Version {manifest.App}");
            return new RestoreResult(manifest.Tables.Count, manifest.Tables.Sum(t => t.Rows), stored.Count, settings, safety, notes);
        }
        finally
        {
            Busy.Release();
        }
    }

    /// <summary>
    /// Stores the files of the backup and returns where each of them is now. A key is used by one file for ever, so this only adds what is missing. When the store
    /// does not take a file, nothing goes on (the database is still the old one), unless the person chose to go on without the files that do not work.
    /// </summary>
    private async Task<List<(BackupFileEntry File, string Key)>> RestoreFilesAsync(
        ZipArchive zip, BackupManifest manifest, IReadOnlyList<BackupFileEntry> damaged, bool leaveOut, List<string> notes, CancellationToken ct)
    {
        var stored = new List<(BackupFileEntry, string)>();
        var left = damaged.Select(f => f.Name ?? $"Datei {f.Id}").ToList();
        foreach (var file in manifest.Files.Except(damaged))
        {
            try
            {
                await using var source = zip.GetEntry(file.Entry)!.Open();
                stored.Add((file, await files.RestoreAsync(file.StorageKey, source, ct)));
            }
            catch (Exception ex) when (ex is StorageException or IOException or UnauthorizedAccessException)
            {
                if (!leaveOut)
                {
                    throw new BackupException($"„{file.Name ?? file.Id.ToString()}“ konnte nicht gespeichert werden: {ex.Message} An der Datenbank wurde nichts verändert.", ex);
                }

                logger.LogWarning(ex, "The file {Id} of the backup could not be stored.", file.Id);
                left.Add(file.Name ?? $"Datei {file.Id}");
            }
        }

        if (left.Count > 0)
        {
            notes.Add((left.Count == 1 ? "1 Datei wurde ausgelassen: " : $"{left.Count} Dateien wurden ausgelassen, zuerst ") + left[0]);
        }

        if (manifest.Problems.Count > 0)
        {
            notes.Add("Schon beim Sichern: " + MissingText(manifest.Problems));
        }

        return stored;
    }

    /// <summary>
    /// The settings of the backup replace those of this installation (the database connection and the address stay), and the keys of the key ring that
    /// are not here yet are added. The key ring is only read at start-up: the secrets in the settings work after a restart.
    /// </summary>
    private bool RestoreSettings(ZipArchive zip, List<string> notes)
    {
        var restored = false;
        foreach (var entry in zip.Entries.Where(e => e.FullName.StartsWith("settings/keys/", StringComparison.Ordinal) && e.Name.Length > 0))
        {
            var target = Path.Combine(config.DataDir, "keys", Path.GetFileName(entry.Name));
            if (File.Exists(target))
            {
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target);
            restored = true;
        }

        if (zip.GetEntry("settings/app.json") is { } settings)
        {
            using var reader = new StreamReader(settings.Open());
            AppConfig? restoredConfig = null;
            try
            {
                restoredConfig = JsonSerializer.Deserialize<AppConfig>(reader.ReadToEnd(), new JsonSerializerOptions(JsonSerializerDefaults.Web) { PropertyNameCaseInsensitive = true });
            }
            catch (JsonException ex)
            {
                logger.LogWarning(ex, "The settings in the backup cannot be read.");
                notes.Add("Die Einstellungen in der Sicherung sind nicht lesbar. Deine bisherigen gelten weiter.");
            }

            if (restoredConfig is not null)
            {
                config.Update(c =>
                {
                    c.Processing = restoredConfig.Processing;
                    c.Formats = restoredConfig.Formats;
                    c.Storage = restoredConfig.Storage;
                    c.Security = restoredConfig.Security;
                    c.Backup = restoredConfig.Backup;
                });
                restored = true;
            }
        }

        if (restored)
        {
            notes.Add("Starte InvoiceMesh neu, damit auch die gespeicherten Passwörter wieder gelten.");
        }

        return restored;
    }

    /// <summary>Before a restore the current system is saved into the volume, so that a restore of the wrong file can be taken back. The newest three are kept.</summary>
    private async Task<string?> MakeSafetyCopyAsync(CancellationToken ct)
    {
        var folder = Path.Combine(config.DataDir, "backups", SafetyFolderName);
        try
        {
            var file = await CreateFileAsync(BackupScope.SystemOnly, null, ct);
            Directory.CreateDirectory(folder);
            var target = Path.Combine(folder, BackupNames.Make(SafetyFolderName, clock.GetUtcNow().UtcDateTime, false));
            File.Move(file.Path, target, overwrite: true);
            foreach (var old in new DirectoryInfo(folder).GetFiles().Where(f => BackupNames.IsBackup(f.Name)).OrderByDescending(f => f.LastWriteTimeUtc).Skip(3))
            {
                old.Delete();
            }

            return target;
        }
        catch (Exception ex) when (ex is IOException or Npgsql.NpgsqlException or UnauthorizedAccessException)
        {
            throw new BackupException("Vor der Wiederherstellung konnte keine Sicherheitskopie des aktuellen Stands angelegt werden: " + ex.Message, ex);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
    }
}
