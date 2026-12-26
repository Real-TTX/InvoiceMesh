using InvoiceMesh.Configuration;
using System.IO.Compression;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Backup;
using InvoiceMesh.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace InvoiceMesh.Tests.Integration;

/// <summary>A clock the test moves by hand, so that backups made one after the other have different names.</summary>
public sealed class ManualClock(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start;

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}

[Collection(IntegrationCollection.Name)]
public sealed class BackupIntegrationTests : IClassFixture<AppFixture>
{
    private readonly AppFixture _app;

    public BackupIntegrationTests(AppFixture app) => _app = app;

    private static BackupService ServiceOf(IServiceProvider sp, TimeProvider clock) => ActivatorUtilities.CreateInstance<BackupService>(sp, clock);

    private static string NewFolder()
    {
        var folder = Path.Combine(Path.GetTempPath(), "im-backup-it-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        return folder;
    }

    private async Task<(BackupTarget Target, BackupPlan Plan)> NewPlanAsync(string folder, int keepLast, BackupScope scope = BackupScope.SystemOnly, string? passphrase = null)
        => await _app.WithScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<ImDbContext>();
            var target = new BackupTarget { Name = "Test " + Guid.NewGuid().ToString("N")[..4], Kind = BackupTargetKind.Local, Path = folder };
            db.BackupTarget.Add(target);
            await db.SaveChangesAsync();
            var plan = new BackupPlan
            {
                Name = "Plan " + Guid.NewGuid().ToString("N")[..4], TargetId = target.Id, Scope = scope, Schedule = ScheduleKind.Daily, KeepLast = keepLast,
                PassphraseProtected = passphrase is null ? null : sp.GetRequiredService<Configuration.SecretProtector>().Protect(passphrase),
            };
            db.BackupPlan.Add(plan);
            await db.SaveChangesAsync();
            return (target, plan);
        });

    [DatabaseFact]
    public async Task A_plan_writes_to_its_target_and_removes_the_backups_it_no_longer_keeps()
    {
        await _app.EnsureAdminAsync();
        var folder = NewFolder();
        var (_, plan) = await NewPlanAsync(folder, keepLast: 2);
        var clock = new ManualClock(new DateTimeOffset(2026, 10, 12, 1, 0, 0, TimeSpan.Zero));

        for (var i = 0; i < 4; i++)
        {
            var run = await _app.WithScopeAsync(async sp =>
            {
                var db = sp.GetRequiredService<ImDbContext>();
                var current = await db.BackupPlan.Include(p => p.Target).FirstAsync(p => p.Id == plan.Id);
                return await ServiceOf(sp, clock).RunPlanAsync(current, manual: true);
            });
            Assert.Equal(BackupRunStatus.Success, run.Status);
            Assert.True(run.SizeBytes > 0);
            clock.Advance(TimeSpan.FromMinutes(5));
        }

        var files = new DirectoryInfo(folder).GetFiles("*.imbackup").Select(f => f.Name).OrderBy(n => n).ToList();
        Assert.Equal(2, files.Count);
        Assert.Contains("20261012-011000", files[0]);
        Assert.Contains("20261012-011500", files[1]);

        var runs = await _app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().BackupRun.AsNoTracking().Where(r => r.PlanId == plan.Id).CountAsync());
        Assert.Equal(4, runs);
        Directory.Delete(folder, recursive: true);
    }

    [DatabaseFact]
    public async Task Two_plans_with_the_same_name_leave_each_other_alone()
    {
        await _app.EnsureAdminAsync();
        var folder = NewFolder();
        var (target, full) = await NewPlanAsync(folder, keepLast: 1);
        var small = await _app.WithScopeAsync(async sp =>
        {
            // The pages refuse this name now; an installation may have such plans from before, and another installation may write to the same folder.
            var plan = new BackupPlan { Name = full.Name, TargetId = target.Id, Scope = BackupScope.SystemOnly, KeepLast = 1 };
            sp.GetRequiredService<ImDbContext>().BackupPlan.Add(plan);
            await sp.GetRequiredService<ImDbContext>().SaveChangesAsync();
            return plan;
        });
        var foreign = Path.Combine(folder, BackupNames.Make(full.Name, new DateTime(2026, 9, 1, 2, 30, 0, DateTimeKind.Utc), encrypted: false));
        await File.WriteAllTextAsync(foreign, "von einer anderen Installation");
        var clock = new ManualClock(new DateTimeOffset(2026, 10, 12, 1, 0, 0, TimeSpan.Zero));
        async Task<string> RunAsync(long id) => (await _app.WithScopeAsync(async sp
            => await ServiceOf(sp, clock).RunPlanAsync(await sp.GetRequiredService<ImDbContext>().BackupPlan.Include(p => p.Target).FirstAsync(p => p.Id == id), manual: true))).FileName!;

        var first = await RunAsync(full.Id);
        var second = await RunAsync(small.Id); // in the same second: not the same file
        Assert.NotEqual(first, second);
        Assert.Equal(new[] { Path.GetFileName(foreign), first, second }.Order(), new DirectoryInfo(folder).GetFiles().Select(f => f.Name).Order());

        clock.Advance(TimeSpan.FromMinutes(5));
        var third = await RunAsync(full.Id);
        Assert.Equal(new[] { Path.GetFileName(foreign), second, third }.Order(), new DirectoryInfo(folder).GetFiles().Select(f => f.Name).Order());

        // A run whose file is gone does not name it any more, and one whose file is still there survives the maintenance, however old it is.
        await _app.WithScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<ImDbContext>();
            await db.BackupRun.Where(r => r.PlanId == full.Id).ExecuteUpdateAsync(r => r.SetProperty(x => x.EndDate, DateTime.UtcNow.AddYears(-2)));
            await MaintenanceService.RunAsync(db, TimeProvider.System);
            Assert.Equal([third], await db.BackupRun.Where(r => r.PlanId == full.Id).Select(r => r.FileName!).ToListAsync());
        });
        Directory.Delete(folder, recursive: true);
    }

    [DatabaseFact]
    public async Task What_a_killed_backup_left_behind_is_removed()
    {
        await _app.EnsureAdminAsync();
        var temp = Path.Combine(_app.DataDir, "tmp");
        Directory.CreateDirectory(temp);
        string[] names = ["im-backup-1.zip", "im-backup-1.zip.enc", "im-raw-1.tmp", "im-restore-1.zip", "fremd.zip"];
        foreach (var name in names)
        {
            await File.WriteAllTextAsync(Path.Combine(temp, name), "x");
            File.SetLastWriteTimeUtc(Path.Combine(temp, name), DateTime.UtcNow.AddHours(-3));
        }

        await File.WriteAllTextAsync(Path.Combine(temp, "im-backup-2.zip"), "wird gerade geschrieben");
        await _app.WithScopeAsync(sp => { sp.GetRequiredService<BackupService>().CleanTemporary(); return Task.CompletedTask; });

        Assert.Equal(["fremd.zip", "im-backup-2.zip"], Directory.GetFiles(temp).Select(Path.GetFileName).Order());

        // At the start of the application everything from before it goes, however new it is.
        await _app.WithScopeAsync(sp => { sp.GetRequiredService<BackupService>().CleanTemporary(DateTime.UtcNow.AddMinutes(1)); return Task.CompletedTask; });
        Assert.Equal(["fremd.zip"], Directory.GetFiles(temp).Select(Path.GetFileName));
        File.Delete(Path.Combine(temp, "fremd.zip"));
    }

    [DatabaseFact]
    public async Task A_plan_that_is_due_runs_by_itself_and_is_planned_again()
    {
        await _app.EnsureAdminAsync();
        var folder = NewFolder();
        var (_, plan) = await NewPlanAsync(folder, keepLast: 3);
        await _app.WithScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<ImDbContext>();
            (await db.BackupPlan.FirstAsync(p => p.Id == plan.Id)).NextRunDate = DateTime.UtcNow.AddMinutes(-1);
            await db.SaveChangesAsync();
        });

        await _app.WithScopeAsync(sp => sp.GetRequiredService<BackupService>().RunDueAsync());

        var after = await _app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().BackupPlan.AsNoTracking().FirstAsync(p => p.Id == plan.Id));
        Assert.NotNull(after.LastRunDate);
        Assert.True(after.NextRunDate > DateTime.UtcNow, "the next run is in the future");
        Assert.Single(new DirectoryInfo(folder).GetFiles("*.imbackup"));
        Directory.Delete(folder, recursive: true);
    }

    [DatabaseFact]
    public async Task A_restore_brings_back_data_and_files_and_the_numbers_go_on()
    {
        await _app.EnsureAdminAsync();
        var (kept, keptFile) = await _app.CreateDocumentAsync("Behalten");
        var storedBefore = new List<StoredFile> { keptFile };
        Assert.NotEmpty(storedBefore);

        // the backup: encrypted, with the files
        string archive;
        await using (var scope = _app.Services.CreateAsyncScope())
        {
            archive = (await ServiceOf(scope.ServiceProvider, TimeProvider.System).CreateFileAsync(BackupScope.SystemAndFiles, "Geheim-2026")).Path;
        }

        await using (var stream = File.OpenRead(archive))
        {
            Assert.True(await BackupCrypto.IsEncryptedAsync(stream));
        }

        // afterwards: one more document, and the stored files are gone
        var (lost, _) = await _app.CreateDocumentAsync("Verloren");
        foreach (var f in Directory.EnumerateFiles(Path.Combine(_app.DataDir, "files"), "*", SearchOption.AllDirectories))
        {
            File.Delete(f);
        }

        string staged;
        RestoreResult result;
        await using (var scope = _app.Services.CreateAsyncScope())
        {
            var backups = ServiceOf(scope.ServiceProvider, TimeProvider.System);

            // a wrong passphrase is refused before anything is touched
            await using (var wrong = File.OpenRead(archive))
            {
                await Assert.ThrowsAsync<BackupException>(() => backups.StageAsync(wrong, "falsch"));
            }

            await using (var noPassphrase = File.OpenRead(archive))
            {
                await Assert.ThrowsAsync<BackupException>(() => backups.StageAsync(noPassphrase, null));
            }

            await using var input = File.OpenRead(archive);
            staged = await backups.StageAsync(input, "Geheim-2026");
            var path = backups.StagedPath(staged)!;
            var (manifest, damaged, _) = await backups.CheckAsync(path);
            Assert.Empty(damaged);
            Assert.Equal(BackupScope.SystemAndFiles, manifest.Scope);
            Assert.True(manifest.Tables.Sum(t => t.Rows) > 0);
            Assert.NotEmpty(manifest.Files);

            result = await backups.RestoreAsync(path, new RestoreOptions(Files: true, Settings: false));
            backups.DeleteStaged(path);
        }

        File.Delete(archive);
        Assert.True(result.Tables > 10);
        Assert.True(result.Files >= 1);
        Assert.NotNull(result.SafetyCopy);
        Assert.True(File.Exists(result.SafetyCopy));

        await _app.WithScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<ImDbContext>();
            Assert.True(await db.Invoice.AnyAsync(c => c.Id == kept.Id));
            Assert.False(await db.Invoice.AnyAsync(c => c.Id == lost.Id));

            // the file is readable again, byte for byte
            var stored = await db.StoredFile.AsNoTracking().FirstAsync(f => f.Id == storedBefore[0].Id);
            var bytes = await sp.GetRequiredService<FileStoreService>().ReadAllAsync(stored);
            Assert.Equal(storedBefore[0].Sha256, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant());

        });

        // new rows get numbers after the restored ones: the sequences were set
        var (next, _) = await _app.CreateDocumentAsync("Nach-der-Wiederherstellung");
        Assert.True(next.Id > kept.Id);
    }

    [DatabaseFact]
    public async Task A_backup_from_a_newer_version_or_a_damaged_file_is_refused_and_changes_nothing()
    {
        await _app.EnsureAdminAsync();
        var (kept, _) = await _app.CreateDocumentAsync("Unveraendert");

        string archive;
        await using (var scope = _app.Services.CreateAsyncScope())
        {
            archive = (await ServiceOf(scope.ServiceProvider, TimeProvider.System).CreateFileAsync(BackupScope.SystemOnly, null)).Path;
        }

        // from the future: the manifest names a migration this version does not know
        string manifestText;
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Update))
        {
            var entry = zip.GetEntry("manifest.json")!;
            using (var reader = new StreamReader(entry.Open()))
            {
                manifestText = await reader.ReadToEndAsync();
            }

            entry.Delete();
            var changed = System.Text.RegularExpressions.Regex.Replace(manifestText, "\"migration\": \"[^\"]+\"", "\"migration\": \"99999999999999_Zukunft\"");
            await using var writer = new StreamWriter(zip.CreateEntry("manifest.json").Open());
            await writer.WriteAsync(changed);
        }

        await using (var scope = _app.Services.CreateAsyncScope())
        {
            var backups = ServiceOf(scope.ServiceProvider, TimeProvider.System);
            var error = await Assert.ThrowsAsync<BackupException>(() => backups.RestoreAsync(archive, new RestoreOptions(true, false)));
            Assert.Contains("neueren Version", error.Message);

            var notAZip = Path.Combine(Path.GetTempPath(), "im-not-a-zip-" + Guid.NewGuid().ToString("N")[..6] + ".zip");
            await File.WriteAllTextAsync(notAZip, "das ist keine Sicherung");
            await Assert.ThrowsAsync<BackupException>(() => backups.RestoreAsync(notAZip, new RestoreOptions(true, false)));
            File.Delete(notAZip);
        }

        File.Delete(archive);
        Assert.True(await _app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().Invoice.AnyAsync(c => c.Id == kept.Id)));
    }

    [DatabaseFact]
    public async Task The_keys_of_the_installation_are_only_in_a_backup_with_a_passphrase()
    {
        await _app.EnsureAdminAsync();
        await using var scope = _app.Services.CreateAsyncScope();
        _ = scope.ServiceProvider.GetRequiredService<SecretProtector>().Protect("Geheim"); // makes the key ring
        var backups = ServiceOf(scope.ServiceProvider, TimeProvider.System);
        var open = await backups.CreateFileAsync(BackupScope.SystemOnly, null);
        var closed = await backups.CreateFileAsync(BackupScope.SystemOnly, "Geheim-2026");
        await using var input = File.OpenRead(closed.Path);
        var staged = await backups.StageAsync(input, "Geheim-2026");
        using (var plain = ZipFile.OpenRead(open.Path))
        using (var secret = ZipFile.OpenRead(backups.StagedPath(staged)!))
        {
            Assert.DoesNotContain(plain.Entries, e => e.FullName.Contains("keys/", StringComparison.Ordinal));
            Assert.Contains(secret.Entries, e => e.FullName.StartsWith("settings/keys/", StringComparison.Ordinal));
        }

        // Both say which keys they need; brought back where one is missing, the result says what has to be entered again.
        Assert.NotEmpty(open.Manifest.Keys!);
        Assert.Equal(open.Manifest.Keys, closed.Manifest.Keys);
        input.Close();
        File.Delete(open.Path);
        File.Delete(closed.Path);
        backups.DeleteStaged(backups.StagedPath(staged)!);
    }

    [DatabaseFact]
    public async Task The_settings_in_a_backup_have_no_database_password()
    {
        await _app.EnsureAdminAsync();
        await using var scope = _app.Services.CreateAsyncScope();
        var archive = (await ServiceOf(scope.ServiceProvider, TimeProvider.System).CreateFileAsync(BackupScope.SystemOnly, null)).Path;

        using var zip = ZipFile.OpenRead(archive);
        var settings = zip.GetEntry("settings/app.json");
        if (settings is not null)
        {
            using var reader = new StreamReader(settings.Open());
            var text = await reader.ReadToEndAsync();
            Assert.DoesNotContain("\"Database\"", text);
            Assert.DoesNotContain(Environment.GetEnvironmentVariable(AppFixture.Variable)!.Split("Password=")[^1].Split(';')[0], text);
        }

        zip.Dispose();
        File.Delete(archive);
    }
}
