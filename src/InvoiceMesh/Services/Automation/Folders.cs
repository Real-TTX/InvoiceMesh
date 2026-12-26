using InvoiceMesh.Configuration;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Storage;

namespace InvoiceMesh.Services.Automation;

public sealed record FolderFile(string Name, long Size, DateTime ModifiedUtc);

/// <summary>
/// A folder documents are picked up from or exports are put into: on the machine (or mounted into the container), or on a share of a NAS. It knows the files
/// directly in it, nothing below.
/// </summary>
public interface IFileFolder
{
    /// <summary>Where it is, for people ("\\nas\scans\eingang", "/data/eingang").</summary>
    string Describe { get; }

    Task<IReadOnlyList<FolderFile>> ListAsync(CancellationToken ct = default);

    Task<byte[]> ReadAsync(string name, CancellationToken ct = default);

    /// <summary>Writes a new file and returns its name. A file that is there already is never replaced: then the new one is called "export-2.csv" (<see cref="FreeName"/>).</summary>
    Task<string> WriteAsync(string name, byte[] bytes, CancellationToken ct = default);

    /// <summary>Moves a file into a folder below this one (made when missing).</summary>
    Task MoveAsync(string name, string subFolder, string newName, CancellationToken ct = default);

    Task DeleteAsync(string name, CancellationToken ct = default);

    /// <summary>Is it there, can a file be written? The message says what is wrong in words.</summary>
    Task<(bool Ok, string Message)> CheckAsync(CancellationToken ct = default);
}

/// <param name="path">The folder.</param>
/// <param name="own">It is inside the data volume: it is made when it is missing. Any other folder that is missing is an error (a mount that is not there).</param>
public sealed class LocalFolder(string path, bool own = false) : IFileFolder
{
    public string Describe => path;

    private void Ensure()
    {
        if (own)
        {
            Directory.CreateDirectory(path);
        }
        else if (!Directory.Exists(path))
        {
            throw new StorageException($"Den Ordner „{path}“ gibt es nicht. Prüfe den Pfad.");
        }
    }

    public Task<IReadOnlyList<FolderFile>> ListAsync(CancellationToken ct = default)
    {
        Ensure();
        IReadOnlyList<FolderFile> files = [.. new DirectoryInfo(path).EnumerateFiles()
            .Where(f => !f.Name.StartsWith('.') && !f.Name.EndsWith(".partial", StringComparison.OrdinalIgnoreCase))
            .Select(f => new FolderFile(f.Name, f.Length, f.LastWriteTimeUtc))];
        return Task.FromResult(files);
    }

    public Task<byte[]> ReadAsync(string name, CancellationToken ct = default) => File.ReadAllBytesAsync(PathOf(name), ct);

    public async Task<string> WriteAsync(string name, byte[] bytes, CancellationToken ct = default)
    {
        Ensure();
        var partial = $"{PathOf(name)}.{Guid.NewGuid().ToString("N")[..8]}.partial";
        try
        {
            await File.WriteAllBytesAsync(partial, bytes, ct);
            foreach (var free in FreeName.Of(name))
            {
                var target = PathOf(free);
                try
                {
                    File.Move(partial, target, overwrite: false);
                    return free;
                }
                catch (IOException) when (File.Exists(target) || Directory.Exists(target))
                {
                    // taken: the next name
                }
            }
        }
        catch
        {
            LocalFileStore.RemoveQuietly(partial);
            throw;
        }

        LocalFileStore.RemoveQuietly(partial);
        throw new StorageException($"Unter „{name}“ liegen dort schon zu viele Dateien.");
    }

    public Task MoveAsync(string name, string subFolder, string newName, CancellationToken ct = default)
    {
        var folder = Path.Combine(path, Checked(subFolder));
        Directory.CreateDirectory(folder);
        File.Move(PathOf(name), Path.Combine(folder, Checked(newName)));
        return Task.CompletedTask;
    }

    public Task DeleteAsync(string name, CancellationToken ct = default)
    {
        File.Delete(PathOf(name));
        return Task.CompletedTask;
    }

    public async Task<(bool Ok, string Message)> CheckAsync(CancellationToken ct = default)
    {
        try
        {
            Ensure();
            var probe = Path.Combine(path, ".im-probe-" + Guid.NewGuid().ToString("N")[..8]);
            await File.WriteAllTextAsync(probe, "probe", ct);
            File.Delete(probe);
            return (true, FolderFactory.Found((await ListAsync(ct)).Count));
        }
        catch (StorageException ex)
        {
            return (false, ex.Message);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException)
        {
            return (false, $"InvoiceMesh darf im Ordner „{path}“ nicht schreiben. Gib dem Benutzer des Containers (UID 1654) das Recht dazu.");
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException)
        {
            return (false, $"Den Ordner „{path}“ kann InvoiceMesh nicht benutzen. Prüfe den Pfad.");
        }
    }

    private string PathOf(string name) => Path.Combine(path, Checked(name));

    /// <summary>Names come from a listing or are made by the program; a path in them would leave the folder.</summary>
    private static string Checked(string name)
        => name.Length > 0 && name == Path.GetFileName(name) && name is not ("." or "..") ? name : throw new StorageException($"„{name}“ ist kein gültiger Dateiname.");
}

public sealed class SmbFolder(SmbShare share, string description) : IFileFolder
{
    public string Describe => description;

    public async Task<IReadOnlyList<FolderFile>> ListAsync(CancellationToken ct = default)
        => [.. (await share.ListAsync(string.Empty, ct)).Where(f => !f.Name.StartsWith('.')).Select(f => new FolderFile(f.Name, f.Size, f.ModifiedUtc))];

    public async Task<byte[]> ReadAsync(string name, CancellationToken ct = default)
    {
        await using var stream = await share.OpenReadAsync(Checked(name), ct);
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, ct);
        return buffer.ToArray();
    }

    public Task<string> WriteAsync(string name, byte[] bytes, CancellationToken ct = default) => share.WriteNewAsync(Checked(name), new MemoryStream(bytes), ct);

    public Task MoveAsync(string name, string subFolder, string newName, CancellationToken ct = default)
        => share.MoveAsync(Checked(name), $"{Checked(subFolder)}/{Checked(newName)}", ct);

    public Task DeleteAsync(string name, CancellationToken ct = default) => share.DeleteAsync(Checked(name), ct);

    public async Task<(bool Ok, string Message)> CheckAsync(CancellationToken ct = default)
    {
        var check = await share.CheckAsync(ct);
        return check.Ok ? (true, FolderFactory.Found((await ListAsync(ct)).Count)) : (false, check.Message);
    }

    private static string Checked(string name)
        => name.Length > 0 && !name.Contains('/') && !name.Contains('\\') && name is not ("." or "..") ? name : throw new StorageException($"„{name}“ ist kein gültiger Dateiname.");
}

/// <summary>Makes the folder of an intake source or of a planned export from its settings.</summary>
public sealed class FolderFactory(ConfigStore config, SecretProtector secrets)
{
    public IFileFolder For(IntakeSource s) => s.Kind == IntakeKind.Smb
        ? Smb(s.Host, s.Share, s.Path, s.Domain, s.UserName, secrets.Require(s.PasswordProtected, "Das Passwort für das NAS ist nicht mehr lesbar. Gib es im Eingang neu ein."))
        : Local(s.Path, "eingang");

    public IFileFolder For(ExportPlan p) => p.Delivery == DeliveryKind.Smb
        ? Smb(p.Host, p.Share, p.Path, p.Domain, p.UserName, secrets.Require(p.PasswordProtected, "Das Passwort für das NAS ist nicht mehr lesbar. Gib es im Plan neu ein."))
        : Local(p.Path, "exporte");

    /// <summary>The answer to "Prüfen" for a folder that can be used.</summary>
    internal static string Found(int files) => files == 0 ? "Verbunden, der Ordner ist leer." : $"Verbunden, {UiKit.Ui.CountNoun(files, "Dateien")} gefunden.";

    /// <summary>"\\host\share\folder" or the folder, for lists.</summary>
    public static string Where(IntakeKind kind, string path, string? host, string? share) => kind switch
    {
        IntakeKind.Smb => $"\\\\{host}\\{share}\\{path}".TrimEnd('\\'),
        _ => string.IsNullOrWhiteSpace(path) ? "eingang" : path,
    };

    private static SmbFolder Smb(string? host, string? share, string path, string? domain, string? user, string password)
        => new(new SmbShare(new SmbOptions(host ?? "", share ?? "", path, domain, user, password)), $"\\\\{host}\\{share}\\{path}".TrimEnd('\\'));

    /// <summary>A relative folder is inside the data volume.</summary>
    private LocalFolder Local(string path, string fallback)
    {
        var full = Path.GetFullPath(Path.Combine(config.DataDir, string.IsNullOrWhiteSpace(path) ? fallback : path));
        var data = Path.TrimEndingDirectorySeparator(Path.GetFullPath(config.DataDir)) + Path.DirectorySeparatorChar;
        return new LocalFolder(full, full.StartsWith(data, StringComparison.Ordinal));
    }
}
