using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using InvoiceMesh.Configuration;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;

namespace InvoiceMesh.Storage;

/// <summary>Where the bytes of the files are kept. A store knows keys, nothing else.</summary>
public interface IFileStore
{
    Task SaveAsync(string key, Stream content, CancellationToken ct = default);

    Task<Stream> OpenReadAsync(string key, CancellationToken ct = default);

    Task DeleteAsync(string key, CancellationToken ct = default);

    Task<bool> ExistsAsync(string key, CancellationToken ct = default);
}

/// <summary>Files in the data volume (<c>{data}/files</c>).</summary>
public sealed class LocalFileStore(string root) : IFileStore
{
    private string PathOf(string key)
    {
        var full = Path.GetFullPath(Path.Combine(root, key.Replace('/', Path.DirectorySeparatorChar)));
        if (!full.StartsWith(Path.GetFullPath(root) + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new StorageException("Ungültiger Dateischlüssel.");
        }

        return full;
    }

    public async Task SaveAsync(string key, Stream content, CancellationToken ct = default)
    {
        var path = PathOf(key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".partial";
        try
        {
            await using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                await content.CopyToAsync(output, ct);
            }

            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            RemoveQuietly(temp);
            throw;
        }
    }

    /// <summary>Removes a file that was not finished: on a full disk it would take the room that is missing. The failure that led here is the one that counts, not one of this.</summary>
    internal static void RemoveQuietly(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // it stays, under a name that nothing reads
        }
    }

    public Task<Stream> OpenReadAsync(string key, CancellationToken ct = default)
    {
        var path = PathOf(key);
        if (!File.Exists(path))
        {
            throw new StorageException("Die Datei fehlt im Speicher.");
        }

        return Task.FromResult<Stream>(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true));
    }

    public Task DeleteAsync(string key, CancellationToken ct = default)
    {
        var path = PathOf(key);
        if (File.Exists(path))
        {
            File.Delete(path);
        }

        return Task.CompletedTask;
    }

    public Task<bool> ExistsAsync(string key, CancellationToken ct = default) => Task.FromResult(File.Exists(PathOf(key)));
}

/// <summary>Files on a share of a NAS.</summary>
public sealed class SmbFileStore(SmbShare share) : IFileStore
{
    public Task SaveAsync(string key, Stream content, CancellationToken ct = default) => share.WriteAsync(key, content, ct);

    public Task<Stream> OpenReadAsync(string key, CancellationToken ct = default) => share.OpenReadAsync(key, ct);

    public Task DeleteAsync(string key, CancellationToken ct = default) => share.DeleteAsync(key, ct);

    public Task<bool> ExistsAsync(string key, CancellationToken ct = default) => share.ExistsAsync(key, ct);
}

/// <summary>
/// The files of the application: the documents that came in (unchanged) and the files made of them. The key of a file names its store (<c>local:2026/10/…</c>,
/// <c>smb:2026/10/…</c>), so switching the setting from the volume to a NAS does not strand the files that were written before.
/// </summary>
public sealed class FileStoreService(ConfigStore config, SecretProtector secrets, ImDbContext db, TimeProvider clock)
{
    public const string LocalScheme = "local";

    public const string SmbScheme = "smb";

    private string LocalRoot => Path.Combine(config.DataDir, "files");

    public IFileStore Local => new LocalFileStore(LocalRoot);

    /// <summary>A share with the settings of the configuration (the NAS for attachments), or null when it is not set up.</summary>
    public SmbShare? ConfiguredShare()
    {
        var s = config.Current.Storage;
        return string.IsNullOrWhiteSpace(s.Host) || string.IsNullOrWhiteSpace(s.Share)
            ? null
            : new SmbShare(new SmbOptions(s.Host, s.Share, s.Path, s.Domain, s.UserName, secrets.Require(s.PasswordProtected, UnreadablePassword)));
    }

    /// <summary>Said when the password of the NAS cannot be read any more.</summary>
    public const string UnreadablePassword = "Das Passwort für den Speicher auf dem NAS ist nicht mehr lesbar. Gib es unter Einstellungen › Speicher neu ein.";

    private IFileStore StoreFor(string scheme) => scheme switch
    {
        LocalScheme => Local,
        SmbScheme => new SmbFileStore(ConfiguredShare() ?? throw new StorageException("Der NAS-Speicher ist nicht eingerichtet, aber diese Datei liegt dort.")),
        _ => throw new StorageException("Unbekannter Speicher.")
    };

    /// <summary>Where new files go.</summary>
    private string SchemeInUse() => config.Current.Storage.Mode == StorageMode.Smb && ConfiguredShare() is not null ? SmbScheme : LocalScheme;

    /// <summary>Whether a file lies where new ones go as well. Without it nothing works; one that lies elsewhere is alone with that.</summary>
    public bool IsInUse(StoredFile file)
    {
        try
        {
            return Split(file.StorageKey).Scheme == SchemeInUse();
        }
        catch (StorageException)
        {
            return true; // the password of the NAS cannot be read any more
        }
    }

    private static (string Scheme, string Path) Split(string key)
    {
        var colon = key.IndexOf(':');
        return colon < 0 ? (LocalScheme, key) : (key[..colon], key[(colon + 1)..]);
    }

    /// <summary>Stores the bytes and writes the row of the file (saved with the next SaveChanges of the caller's context).</summary>
    /// <exception cref="StorageFaultException">The storage takes no file at the moment: that has nothing to do with this one.</exception>
    public async Task<StoredFile> SaveAsync(byte[] bytes, string fileName, string contentType, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var path = $"{now:yyyy}/{now:MM}/{Guid.NewGuid():N}";
        string scheme;
        try
        {
            scheme = SchemeInUse();
            using var stream = new MemoryStream(bytes, writable: false);
            await StoreFor(scheme).SaveAsync(path, stream, ct);
        }
        catch (Exception ex) when (ex is StorageException or IOException or UnauthorizedAccessException)
        {
            throw StorageFaultException.Of(ex);
        }

        var file = new StoredFile
        {
            StorageKey = $"{scheme}:{path}",
            FileName = SafeFileName(fileName),
            ContentType = contentType,
            SizeBytes = bytes.LongLength,
            Sha256 = HashOf(bytes),
        };
        db.StoredFile.Add(file);
        return file;
    }

    /// <summary>
    /// Writes content under a key that is already known (a restore): into the store of its scheme, or, when that store is not set up here
    /// (a backup restored on another machine), into the volume. Returns the key the file is under now.
    /// </summary>
    public async Task<string> RestoreAsync(string storageKey, Stream content, CancellationToken ct = default)
    {
        var (scheme, path) = Split(storageKey);
        IFileStore store;
        try
        {
            store = StoreFor(scheme);
        }
        catch (StorageException)
        {
            store = Local;
            scheme = LocalScheme;
        }

        await store.SaveAsync(path, content, ct);
        return $"{scheme}:{path}";
    }

    public Task<Stream> OpenAsync(StoredFile file, CancellationToken ct = default)
    {
        var (scheme, path) = Split(file.StorageKey);
        return StoreFor(scheme).OpenReadAsync(path, ct);
    }

    /// <exception cref="StorageException">It is not there, or not all of it could be read.</exception>
    public async Task<byte[]> ReadAllAsync(StoredFile file, CancellationToken ct = default)
    {
        await using var stream = await OpenAsync(file, ct);
        using var buffer = new MemoryStream(file.SizeBytes > 0 && file.SizeBytes < int.MaxValue ? (int)file.SizeBytes : 0);
        await stream.CopyToAsync(buffer, ct);
        return file.SizeBytes <= 0 || buffer.Length == file.SizeBytes ? buffer.ToArray() : throw new StorageException("Die Datei ließ sich nicht ganz lesen.");
    }

    /// <summary>Whether the file is there. It throws when the store itself cannot be asked.</summary>
    public Task<bool> ExistsAsync(StoredFile file, CancellationToken ct = default)
    {
        var (scheme, path) = Split(file.StorageKey);
        if (scheme != SmbScheme && !Directory.Exists(LocalRoot))
        {
            throw new StorageException("Der Ordner der Belege ist nicht da.");
        }

        return StoreFor(scheme).ExistsAsync(path, ct);
    }

    public async Task DeleteAsync(StoredFile file, CancellationToken ct = default)
    {
        var (scheme, path) = Split(file.StorageKey);
        await StoreFor(scheme).DeleteAsync(path, ct);
    }

    /// <summary>
    /// How many files that lie on the NAS nobody would find any more if this were the NAS: none when the newest of them is there as well, because then they were copied. A key names the path only,
    /// not the NAS.
    /// </summary>
    public async Task<int> OutOfReachAsync(SmbShare other, CancellationToken ct = default)
    {
        var onNas = db.StoredFile.Where(f => f.StorageKey.StartsWith(SmbScheme + ":"));
        var newest = await onNas.OrderByDescending(f => f.Id).Select(f => f.StorageKey).FirstOrDefaultAsync(ct);
        return newest is null || await other.ExistsAsync(Split(newest).Path, ct) ? 0 : await onNas.CountAsync(ct);
    }

    public sealed record MoveResult(int Moved, int Failed, string? FirstError);

    /// <summary>
    /// Moves every file that is not in the store of <paramref name="toScheme"/> into it: read all of it, copy, write the new key, only then remove the old file.
    /// A file that cannot be moved stays where it is and works as before.
    /// </summary>
    public async Task<MoveResult> MoveAllAsync(string toScheme, CancellationToken ct = default)
    {
        var target = StoreFor(toScheme);
        var moved = 0;
        var failed = 0;
        string? firstError = null;
        var files = (await db.StoredFile.ToListAsync(ct)).Where(f => Split(f.StorageKey).Scheme != toScheme).ToList();
        foreach (var file in files)
        {
            var (scheme, path) = Split(file.StorageKey);
            try
            {
                using (var whole = new MemoryStream(await ReadAllAsync(file, ct), writable: false))
                {
                    await target.SaveAsync(path, whole, ct);
                }

                file.StorageKey = $"{toScheme}:{path}";
                await db.SaveChangesAsync(ct);
                await StoreFor(scheme).DeleteAsync(path, ct);
                moved++;
            }
            catch (Exception ex) when (ex is StorageException or IOException)
            {
                failed++;
                firstError ??= $"{file.FileName}: {ex.Message}";
            }
        }

        return new MoveResult(moved, failed, firstError);
    }

    /// <summary>How the content of a file is recognised again.</summary>
    public static string HashOf(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    /// <summary>A file name that is safe in a download header and on any file system: no path, no control characters.</summary>
    public static string SafeFileName(string name)
    {
        var clean = Path.GetFileName(name.Replace('\\', '/'));
        foreach (var c in Path.GetInvalidFileNameChars().Concat(['"', ';']))
        {
            clean = clean.Replace(c, '_');
        }

        clean = new string(clean.Where(c => !char.IsControl(c)).ToArray()).Trim();
        return clean.Length == 0 ? "datei" : clean.Length > 150 ? clean[^150..] : clean;
    }
}
