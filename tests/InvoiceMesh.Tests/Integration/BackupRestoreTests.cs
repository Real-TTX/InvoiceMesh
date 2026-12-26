using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using InvoiceMesh.Configuration;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Backup;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace InvoiceMesh.Tests.Integration;

/// <summary>
/// The way back from a backup: one of an older version goes through the migrations like an installation that is updated, one of another installation brings its keys, and one that does not fit
/// is refused before anything is touched. <c>backup-nightly-23.imbackup</c> was made by the published image of 12 December 2026: four sample documents, three of them delivered by a plan.
/// </summary>
[Collection(IntegrationCollection.Name)]
public sealed class BackupRestoreTests(AppFixture app) : IClassFixture<AppFixture>
{
    private const string Published = "backup-nightly-23.imbackup";

    private string SafetyFolder => Path.Combine(app.DataDir, "backups", BackupService.SafetyFolderName);

    private string PublishedBackup()
    {
        var path = Path.Combine(app.DataDir, Guid.NewGuid().ToString("N") + ".zip");
        File.WriteAllBytes(path, Core.Samples.Bytes(Published));
        return path;
    }

    private Task<string> ArchiveAsync(string? passphrase = null)
        => app.WithScopeAsync(async sp => (await sp.GetRequiredService<BackupService>().CreateFileAsync(BackupScope.SystemOnly, passphrase)).Path);

    private Task<BackupCheck> CheckAsync(string archive) => app.WithScopeAsync(sp => sp.GetRequiredService<BackupService>().CheckAsync(archive));

    private Task<RestoreResult> RestoreAsync(string archive, bool settings = false)
        => app.WithScopeAsync(sp => sp.GetRequiredService<BackupService>().RestoreAsync(archive, new RestoreOptions(Files: true, settings)));

    private Task<bool> ExistsAsync(long id) => app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().Invoice.AnyAsync(i => i.Id == id));

    /// <summary>The schemas a restore builds its tables in: outside of a restore there must be none.</summary>
    private Task<int> SchemasLeftAsync() => app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM pg_namespace WHERE nspname LIKE 'im_restore%'").SingleAsync());

    private static void ChangeManifest(string archive, Action<JsonNode> change)
    {
        using var zip = ZipFile.Open(archive, ZipArchiveMode.Update);
        var entry = zip.GetEntry("manifest.json")!;
        JsonNode manifest;
        using (var input = entry.Open())
        {
            manifest = JsonNode.Parse(input)!;
        }

        entry.Delete();
        change(manifest);
        using var writer = new StreamWriter(zip.CreateEntry("manifest.json").Open());
        writer.Write(manifest.ToJsonString());
    }

    /// <summary>Puts the file where the pages keep a backup that was brought in, and opens the page that checks it.</summary>
    private async Task<string> CheckPageAsync(string archive)
    {
        var client = app.NewClient();
        await AppFixture.LoginAsync(client, "admin@example.com", "Start12345");
        var staged = await app.WithScopeAsync(async sp =>
        {
            await using var input = File.OpenRead(archive);
            return await sp.GetRequiredService<BackupService>().StageAsync(input, null);
        });
        var response = await client.GetAsync("/Admin/Backup/Restore/Confirm?file=" + staged);
        return response.Headers.Location is { } location ? await AppFixture.TextAsync(client, location.ToString()) : await AppFixture.TextAsync(response);
    }

    [DatabaseFact]
    public async Task A_backup_of_the_published_version_is_restored_as_if_that_installation_was_updated()
    {
        await app.EnsureAdminAsync();
        var (later, _) = await app.CreateDocumentAsync("Kommt danach");
        var archive = PublishedBackup();

        Assert.Contains("Die Sicherung ist in Ordnung.", await CheckPageAsync(archive));
        var result = await RestoreAsync(archive);

        Assert.True(File.Exists(result.SafetyCopy));
        await app.WithScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<ImDbContext>();
            Assert.Equal(["RE-2026-0815", "RE-2026-0816", "RE-2026-0817", "RE-2026-0818"], await db.Invoice.Select(i => i.InvoiceNumber).Order().ToListAsync());
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());

            // The migration "Exchange" renames a column of the plan and writes down per document what the plan has delivered: here the three up to its last run.
            var plan = await db.ExportPlan.SingleAsync();
            Assert.True(plan.SinceDate < plan.CreateDate);
            var delivered = await db.ExportDelivery.Where(d => d.ExportPlanId == plan.Id).Join(db.Invoice, d => d.InvoiceId, i => i.Id, (d, i) => i.InvoiceNumber).Order().ToListAsync();
            Assert.Equal(["RE-2026-0815", "RE-2026-0816", "RE-2026-0817"], delivered);
        });

        // Nothing of the way there is left, and new rows get numbers after the ones that came.
        Assert.Equal(0, await SchemasLeftAsync());
        var (next, _) = await app.CreateDocumentAsync("Neu danach");
        Assert.Equal(5, next.Id);

        // Whoever could sign in there can sign in here, and the documents open.
        var client = app.NewClient();
        await AppFixture.LoginAsync(client, "admin@example.com", "Start12345");
        Assert.Contains("RE-2026-0816", await AppFixture.TextAsync(client, "/Invoices/Details?id=2"));

        // And back again, to the state before.
        await RestoreAsync(result.SafetyCopy!);
        Assert.True(await ExistsAsync(later.Id));
        Assert.Equal("RE-Kommt danach", await app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().Invoice.Where(i => i.Id == later.Id).Select(i => i.InvoiceNumber).SingleAsync()));
    }

    [DatabaseFact]
    public async Task The_page_refuses_what_cannot_be_restored_and_says_why()
    {
        await app.EnsureAdminAsync();

        var newer = PublishedBackup();
        ChangeManifest(newer, m => m["migration"] = "99999999999999_Zukunft");
        Assert.Contains("aus einer neueren Version", await CheckPageAsync(newer));

        var unknown = PublishedBackup();
        ChangeManifest(unknown, m => m["migration"] = "20261101000000_Nebenan");
        Assert.Contains("auf die diese nicht aufbaut", await CheckPageAsync(unknown));

        // The tables of the present version, but the backup says that it is an old one: its columns are not those of that version.
        var wrong = await ArchiveAsync();
        ChangeManifest(wrong, m => m["migration"] = "20261022203926_Automation");
        Assert.Contains("hat andere Spalten", await CheckPageAsync(wrong));

        var gap = PublishedBackup();
        ChangeManifest(gap, m => m["tables"]!.AsArray().RemoveAll(t => (string?)t!["name"] == "Invoice"));
        Assert.Contains("Die Tabelle „Invoice“ fehlt", await CheckPageAsync(gap));

        var cut = PublishedBackup();
        await File.WriteAllBytesAsync(cut, (await File.ReadAllBytesAsync(cut))[..9000]);
        Assert.Contains("Die Datei ist nicht vollständig.", await CheckPageAsync(cut));
    }

    [DatabaseFact]
    public async Task An_encrypted_backup_that_is_cut_off_is_no_question_of_the_password()
    {
        await app.EnsureAdminAsync();
        var archive = await ArchiveAsync("Geheim-2026");
        var half = (await File.ReadAllBytesAsync(archive))[..2000];
        var error = await Assert.ThrowsAsync<BackupException>(() => app.WithScopeAsync(sp => sp.GetRequiredService<BackupService>().StageAsync(new MemoryStream(half), "Geheim-2026")));
        Assert.Equal("Die Datei ist nicht vollständig. Lade sie noch einmal herunter, oder nimm eine andere.", error.Message);
        Assert.False(error.IsAboutPassword);

        await using var whole = File.OpenRead(archive);
        Assert.True((await Assert.ThrowsAsync<BackupException>(() => app.WithScopeAsync(sp => sp.GetRequiredService<BackupService>().StageAsync(whole, "falsch")))).IsAboutPassword);
    }

    [DatabaseFact]
    public async Task A_restore_that_fails_leaves_no_copy_and_drives_out_none()
    {
        await app.EnsureAdminAsync();
        Directory.CreateDirectory(SafetyFolder);
        foreach (var old in Directory.GetFiles(SafetyFolder))
        {
            File.Delete(old);
        }

        var good = Enumerable.Range(1, 3).Select(i => Path.Combine(SafetyFolder, BackupNames.Make(BackupService.SafetyFolderName, DateTime.UtcNow.AddDays(-i), false))).Order().ToArray();
        for (var i = 0; i < good.Length; i++)
        {
            await File.WriteAllTextAsync(good[i], "ein guter Stand");
            File.SetLastWriteTimeUtc(good[i], DateTime.UtcNow.AddDays(i - good.Length));
        }

        // A row that is not allowed twice: the check cannot know it, the load beside the present tables does.
        var broken = PublishedBackup();
        using (var zip = ZipFile.Open(broken, ZipArchiveMode.Update))
        {
            var bytes = new MemoryStream();
            using (var input = zip.GetEntry("database/User.bin")!.Open())
            {
                input.CopyTo(bytes);
            }

            zip.GetEntry("database/User.bin")!.Delete();
            var data = bytes.ToArray();
            using var output = zip.CreateEntry("database/User.bin").Open();
            output.Write(data.AsSpan(0, data.Length - 2)); // without the end mark: the header (19 bytes) and the one row ...
            output.Write(data.AsSpan(19)); // ... and that row again
        }

        var (kept, _) = await app.CreateDocumentAsync("Bleibt da");
        var error = await Assert.ThrowsAsync<BackupException>(() => RestoreAsync(broken));
        Assert.StartsWith("Es wurde nichts verändert", error.Message);
        Assert.Equal(good, Directory.GetFiles(SafetyFolder).Order());

        // The last step fails: somebody reads a table and does not let go. The copy made for it goes away again.
        var archive = await ArchiveAsync();
        var wait = DatabaseArchive.LockWait;
        DatabaseArchive.LockWait = TimeSpan.FromMilliseconds(300);
        try
        {
            await app.WithScopeAsync(async sp =>
            {
                var db = sp.GetRequiredService<ImDbContext>();
                await using var tx = await db.Database.BeginTransactionAsync();
                await db.Database.ExecuteSqlRawAsync("LOCK TABLE \"Invoice\" IN ACCESS SHARE MODE");
                Assert.Contains("Versuche es gleich noch einmal", (await Assert.ThrowsAsync<BackupException>(() => RestoreAsync(archive))).Message);
            });
        }
        finally
        {
            DatabaseArchive.LockWait = wait;
        }

        Assert.Equal(good, Directory.GetFiles(SafetyFolder).Order());
        Assert.True(await ExistsAsync(kept.Id));
        Assert.Equal(0, await SchemasLeftAsync());

        // Only a restore that happened takes the place of the oldest.
        var result = await RestoreAsync(archive);
        Assert.Equal([.. good[1..], result.SafetyCopy!], Directory.GetFiles(SafetyFolder).Order());
    }

    [DatabaseFact]
    public async Task A_backup_of_another_installation_brings_its_keys_and_they_work_at_once()
    {
        await app.EnsureAdminAsync();

        // Another installation: its own key ring, and a password it saved with it.
        var elsewhere = Directory.CreateTempSubdirectory("im-keys-");
        var other = new SecretProtector(DataProtectionProvider.Create(elsewhere, b => b.SetApplicationName("InvoiceMesh")));
        var secret = other.Protect("Geheim von dort");
        var key = elsewhere.GetFiles("key-*.xml").Single();
        var targetId = await app.WithScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<ImDbContext>();
            var target = new BackupTarget { Name = "NAS dort", Kind = BackupTargetKind.Smb, Host = "nas.example.com", Share = "backup", PasswordProtected = secret };
            db.BackupTarget.Add(target);
            await db.SaveChangesAsync();
            return target.Id;
        });
        Task<string> ReadAsync() => app.WithScopeAsync(async sp
            => sp.GetRequiredService<SecretProtector>().Unprotect((await sp.GetRequiredService<ImDbContext>().BackupTarget.AsNoTracking().SingleAsync(t => t.Id == targetId)).PasswordProtected));
        Assert.Equal("", await ReadAsync());

        // Without a password the keys are not in it: the page says so before, the result after.
        var plain = await ArchiveAsync();
        ChangeManifest(plain, m => m["keys"] = new JsonArray(key.Name));
        Assert.Equal(BackupKeys.Missing, (await CheckAsync(plain)).Keys);
        Assert.Contains("Gespeicherte Passwörter fehlen in dieser Sicherung", await CheckPageAsync(plain));
        Assert.Contains(await RestoreAndNotesAsync(plain), n => n.StartsWith("Gespeicherte Passwörter gelten nicht mehr.", StringComparison.Ordinal));
        Assert.Equal("", await ReadAsync());

        // With them (as every backup of the published version has them) the passwords work without a restart, also when the settings stay out.
        var whole = await ArchiveAsync();
        ChangeManifest(whole, m => m.AsObject().Remove("keys"));
        using (var zip = ZipFile.Open(whole, ZipArchiveMode.Update))
        {
            zip.CreateEntryFromFile(key.FullName, "settings/keys/" + key.Name);
        }

        Assert.Equal(BackupKeys.InBackup, (await CheckAsync(whole)).Keys);
        Assert.Empty(await RestoreAndNotesAsync(whole));
        Assert.Equal("Geheim von dort", await ReadAsync());
        Assert.Equal(BackupKeys.Here, (await CheckAsync(whole)).Keys);

        async Task<IReadOnlyList<string>> RestoreAndNotesAsync(string archive)
            => (await app.WithScopeAsync(sp => sp.GetRequiredService<BackupService>().RestoreAsync(archive, new RestoreOptions(Files: false, Settings: false)))).Notes;
    }

    [DatabaseFact]
    public async Task While_the_present_state_is_copied_and_replaced_it_can_be_read_and_not_changed()
    {
        await app.EnsureAdminAsync();
        var archive = await ArchiveAsync();
        await using var scope = app.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<DatabaseArchive>();
        var manifest = (await CheckAsync(archive)).Manifest;
        using var zip = ZipFile.OpenRead(archive);
        await using var restore = await database.LoadAsync(zip, manifest.Tables, manifest.Migration, default);
        await restore.HoldAsync(default);

        var db = scope.ServiceProvider.GetRequiredService<ImDbContext>();
        Assert.True(await db.User.AnyAsync());
        await using var tx = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout = 200");
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => db.User.ExecuteUpdateAsync(u => u.SetProperty(x => x.DisplayName, "Anders")));
        Assert.True(DatabaseArchive.IsBusy(refused.InnerException!));
    }

    [DatabaseFact]
    public async Task The_owner_of_the_database_needs_no_other_rights()
    {
        await app.EnsureAdminAsync();
        var name = "im_it_own_" + Guid.NewGuid().ToString("N")[..8];
        var admin = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable(AppFixture.Variable)) { Database = "postgres", Pooling = false };
        await using var server = NpgsqlDataSource.Create(admin);
        await server.CreateCommand($"CREATE ROLE {name} LOGIN PASSWORD 'Start12345'").ExecuteNonQueryAsync();
        await server.CreateCommand($"CREATE DATABASE {name} OWNER {name}").ExecuteNonQueryAsync();
        var folder = Directory.CreateTempSubdirectory("im-own-");
        try
        {
            var config = new ConfigStore(folder.FullName);
            (config.Current.Database.Username, config.Current.Database.Password, config.Current.Database.Database) = (name, "Start12345", name);
            var user = app.Services.GetRequiredService<ICurrentUser>();
            await using var db = new ImDbContext(new DbContextOptionsBuilder<ImDbContext>().UseNpgsql(config.ConnectionString()).Options, user, TimeProvider.System);
            await db.Database.MigrateAsync();

            var archive = PublishedBackup();
            var tables = (await CheckAsync(archive)).Manifest;
            using var zip = ZipFile.OpenRead(archive);
            await using (var restore = await new DatabaseArchive(config, db, user, TimeProvider.System).LoadAsync(zip, tables.Tables, tables.Migration, default))
            {
                await restore.HoldAsync(default);
                await restore.ReplaceAsync(default);
            }

            Assert.Equal(4, await db.Invoice.CountAsync());
            Assert.Equal(3, await db.ExportDelivery.CountAsync());
            NpgsqlConnection.ClearAllPools();
        }
        finally
        {
            await server.CreateCommand($"DROP DATABASE {name} WITH (FORCE)").ExecuteNonQueryAsync();
            await server.CreateCommand($"DROP ROLE {name}").ExecuteNonQueryAsync();
            folder.Delete(recursive: true);
        }
    }
}
