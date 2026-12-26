using System.IO.Compression;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Backup;
using InvoiceMesh.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace InvoiceMesh.Tests.Integration;

/// <summary>What a backup must never do: replace the data with a damaged state, or call itself successful although invoices are missing in it.</summary>
[Collection(IntegrationCollection.Name)]
public sealed class BackupSafetyTests(AppFixture app) : IClassFixture<AppFixture>
{
    private async Task<string> ArchiveAsync(BackupScope scope = BackupScope.SystemAndFiles)
    {
        await using var scoped = app.Services.CreateAsyncScope();
        return (await scoped.ServiceProvider.GetRequiredService<BackupService>().CreateFileAsync(scope, null)).Path;
    }

    private Task<bool> ExistsAsync(long id) => app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().Invoice.AnyAsync(i => i.Id == id));

    private Task<RestoreResult> RestoreAsync(string archive, RestoreOptions options) => app.WithScopeAsync(sp => sp.GetRequiredService<BackupService>().RestoreAsync(archive, options));

    /// <summary>Changes one entry of the archive, as a bad disk would.</summary>
    private static void Damage(string archive, string entryName, Func<byte[], byte[]> change)
    {
        using var zip = ZipFile.Open(archive, ZipArchiveMode.Update);
        var entry = zip.GetEntry(entryName)!;
        using var buffer = new MemoryStream();
        using (var input = entry.Open())
        {
            input.CopyTo(buffer);
        }

        entry.Delete();
        using var output = zip.CreateEntry(entryName).Open();
        output.Write(change(buffer.ToArray()));
    }

    [DatabaseFact]
    public async Task A_damaged_file_stops_the_restore_before_anything_is_replaced()
    {
        await app.EnsureAdminAsync();
        var (kept, original) = await app.CreateDocumentAsync("Im Backup");
        var archive = await ArchiveAsync();
        var (later, _) = await app.CreateDocumentAsync("Danach");
        Damage(archive, $"files/{original.Id}", bytes => [.. bytes.Select(b => (byte)(b ^ 1))]);

        var error = await Assert.ThrowsAsync<BackupException>(() => RestoreAsync(archive, new RestoreOptions(Files: true, Settings: false)));

        Assert.Contains("nichts verändert", error.Message);
        Assert.True(await ExistsAsync(later.Id), "the document that came after the backup is still there: the database was not replaced");

        // The person can decide to go on without the damaged file, and is told which one it is.
        var result = await RestoreAsync(archive, new RestoreOptions(Files: true, Settings: false, WithoutDamaged: true));
        Assert.Contains(result.Notes, n => n.Contains("ausgelassen") && n.Contains(original.FileName));
        Assert.True(await ExistsAsync(kept.Id));
        Assert.False(await ExistsAsync(later.Id));
        File.Delete(archive);
    }

    [DatabaseFact]
    public async Task A_restore_that_others_keep_from_a_table_gives_up_and_says_so()
    {
        await app.EnsureAdminAsync();
        var archive = await ArchiveAsync(BackupScope.SystemOnly);
        var (later, _) = await app.CreateDocumentAsync("In Arbeit");
        var wait = DatabaseArchive.LockWait;
        DatabaseArchive.LockWait = TimeSpan.FromMilliseconds(300);
        try
        {
            await app.WithScopeAsync(async sp =>
            {
                var db = sp.GetRequiredService<ImDbContext>();
                await using var tx = await db.Database.BeginTransactionAsync();
                await db.Database.ExecuteSqlRawAsync("LOCK TABLE \"Invoice\" IN SHARE MODE");
                var error = await Assert.ThrowsAsync<BackupException>(() => RestoreAsync(archive, new RestoreOptions(Files: false, Settings: false)));
                Assert.Contains("Versuche es gleich noch einmal", error.Message);
            });
        }
        finally
        {
            DatabaseArchive.LockWait = wait;
            File.Delete(archive);
        }

        Assert.True(await ExistsAsync(later.Id));
    }

    [DatabaseFact]
    public async Task A_table_that_is_cut_off_stops_the_restore_before_anything_is_replaced()
    {
        await app.EnsureAdminAsync();
        await app.CreateDocumentAsync("Im Backup");
        var archive = await ArchiveAsync(BackupScope.SystemOnly);
        var (later, _) = await app.CreateDocumentAsync("Danach");
        string entry;
        using (var zip = ZipFile.OpenRead(archive))
        {
            entry = zip.Entries.First(e => e.FullName.Contains("Invoice", StringComparison.OrdinalIgnoreCase) && e.Length > 100).FullName;
        }

        Damage(archive, entry, bytes => bytes[..(bytes.Length / 2)]);

        var error = await Assert.ThrowsAsync<BackupException>(() => RestoreAsync(archive, new RestoreOptions(Files: true, Settings: false)));

        Assert.Contains("beschädigt", error.Message);
        Assert.True(await ExistsAsync(later.Id));
        File.Delete(archive);
    }

    [DatabaseFact]
    public async Task A_plan_whose_originals_are_missing_says_so_and_keeps_the_older_backups()
    {
        await app.EnsureAdminAsync();
        var (_, original) = await app.CreateDocumentAsync("Original weg");
        var folder = Path.Combine(app.DataDir, "ziel-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(folder);
        var planId = await app.WithScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<ImDbContext>();
            var target = new BackupTarget { Name = "Ordner", Kind = BackupTargetKind.Local, Path = folder };
            db.BackupTarget.Add(target);
            await db.SaveChangesAsync();
            var plan = new BackupPlan { Name = "Lücke", TargetId = target.Id, KeepLast = 1 };
            db.BackupPlan.Add(plan);
            await db.SaveChangesAsync();
            return plan.Id;
        });
        var older = Path.Combine(folder, BackupNames.Make("Lücke", DateTime.UtcNow.AddDays(-1), encrypted: false));
        await File.WriteAllTextAsync(older, "die Sicherung von gestern");
        await app.WithScopeAsync(sp => sp.GetRequiredService<FileStoreService>().DeleteAsync(original));

        var run = await app.WithScopeAsync(async sp =>
        {
            var plan = await sp.GetRequiredService<BackupCatalog>().GetPlanAsync(planId);
            return await sp.GetRequiredService<BackupService>().RunPlanAsync(plan!, manual: true);
        });

        Assert.Equal(BackupRunStatus.Warning, run.Status);
        Assert.Contains(original.FileName, run.Message);
        Assert.True(File.Exists(older), "a backup with gaps must not push the last whole one out");
        var summary = await app.WithScopeAsync(sp => sp.GetRequiredService<BackupCatalog>().SummaryAsync());
        Assert.Equal(BackupState.Incomplete, summary.State);

        var client = app.NewClient();
        await AppFixture.LoginAsync(client, "admin@example.com", "Start12345");
        Assert.Contains("fehlen Dateien", await AppFixture.TextAsync(client, "/Admin/Backup"));
        Assert.Contains(original.FileName, await AppFixture.TextAsync(client, $"/Admin/Backup/Run?id={run.Id}"));
        Assert.Contains("Mit Fehlern", await AppFixture.TextAsync(client, "/Admin/Backup/Plans"));

    }

    [DatabaseFact]
    public async Task A_new_plan_saves_the_invoices_too_and_the_cache_is_never_part_of_a_backup()
    {
        await app.EnsureAdminAsync();
        Assert.Equal(BackupScope.SystemAndFiles, new BackupPlan().Scope);
        Directory.CreateDirectory(Path.Combine(app.DataDir, "cache"));
        await File.WriteAllTextAsync(Path.Combine(app.DataDir, "cache", "seite-1.png"), "bild");
        await app.CreateDocumentAsync("Mit Datei");

        var archive = await ArchiveAsync();

        using (var zip = ZipFile.OpenRead(archive))
        {
            Assert.Contains(zip.Entries, e => e.FullName.StartsWith("files/", StringComparison.Ordinal));
            Assert.DoesNotContain(zip.Entries, e => e.FullName.Contains("cache", StringComparison.OrdinalIgnoreCase) || e.FullName.Contains("seite-1", StringComparison.Ordinal));
        }

        File.Delete(archive);
    }

    /// <summary>Any other file is refused beside the upload, where the right one can be chosen at once.</summary>
    [DatabaseFact]
    public async Task A_file_that_is_no_backup_is_refused_where_it_was_chosen()
    {
        await app.EnsureAdminAsync();
        using var client = app.NewClient();
        await AppFixture.LoginAsync(client, "admin@example.com", "Start12345");
        using var form = new MultipartFormDataContent
        {
            { new StringContent(await AppFixture.TokenAsync(client, "/Admin/Backup/Restore/Open")), "__RequestVerificationToken" },
            { new ByteArrayContent("Einkaufsliste"u8.ToArray()), "Upload", "liste.txt" },
        };
        var answer = await client.PostAsync("/Admin/Backup/Restore/Open", form);
        Assert.Equal(System.Net.HttpStatusCode.OK, answer.StatusCode);
        Assert.Matches("id=\"Upload-error\"[^>]*>Diese Datei ist keine", await AppFixture.TextAsync(answer));
    }

    [DatabaseFact]
    public async Task The_pages_lead_from_a_backup_to_the_restored_state()
    {
        await app.EnsureAdminAsync();
        await app.CreateDocumentAsync("Seitenweg");
        var client = app.NewClient();
        await AppFixture.LoginAsync(client, "admin@example.com", "Start12345");

        // A backup from the page: everything is chosen, without a password.
        var download = await AppFixture.PostFormAsync(client, "/Admin/Backup/Download", new Dictionary<string, string> { ["Scope"] = "SystemAndFiles" });
        Assert.Equal("application/octet-stream", download.Content.Headers.ContentType?.MediaType);
        var folder = Path.Combine(app.DataDir, "backups", BackupService.SafetyFolderName);
        Directory.CreateDirectory(folder);
        var name = BackupNames.Make("manuell", DateTime.UtcNow, encrypted: false);
        await File.WriteAllBytesAsync(Path.Combine(folder, name), await download.Content.ReadAsByteArrayAsync());

        var (later, _) = await app.CreateDocumentAsync("Kommt danach");
        Assert.Contains(name, await client.GetStringAsync("/Admin/Backup/Restore"));
        var staged = await AppFixture.PostFormAsync(client, $"/Admin/Backup/Restore/Open?name={name}", new Dictionary<string, string> { ["Name"] = name }, "/Admin/Backup/Restore/Open");
        var confirm = staged.Headers.Location!.ToString();
        Assert.Contains("/Restore/Confirm", confirm);
        Assert.Contains("Die Sicherung ist in Ordnung.", await AppFixture.TextAsync(client, confirm));

        // Without the word nothing happens.
        var without = await AppFixture.TextAsync(await AppFixture.PostFormAsync(client, confirm, new Dictionary<string, string> { ["Input.Files"] = "true", ["Input.Confirmation"] = "ja" }));
        Assert.Contains("Bitte tippe WIEDERHERSTELLEN.", without);
        Assert.True(await ExistsAsync(later.Id));

        var done = await AppFixture.TextAsync(await AppFixture.PostFormAsync(client, confirm, new Dictionary<string, string> { ["Input.Files"] = "true", ["Input.Confirmation"] = "wiederherstellen" }));
        Assert.Contains("Die Sicherung ist zurückgespielt.", done);
        Assert.False(await ExistsAsync(later.Id));
    }
}
