using InvoiceMesh.Configuration;
using InvoiceMesh.Storage;
using Microsoft.Extensions.Caching.Memory;

namespace InvoiceMesh.Services;

/// <param name="Password">Null or empty: the one that is saved.</param>
public sealed record NasAccess(string Host, string Share, string Folder, string? Domain, string? UserName, string? Password);

/// <summary>Where new files are kept: the data folder or a NAS. The NAS is tried before it is saved, so that no document meets a place that does not work.</summary>
public sealed class StorageSettings(ConfigStore config, SecretProtector secrets, IMemoryCache cache, FileStoreService files)
{
    public const string DefaultFolder = "InvoiceMesh";

    public StorageConfig Current => config.Current.Storage;

    public bool HasPassword => secrets.Holds(Current.PasswordProtected);

    private string PasswordOf(NasAccess nas) => string.IsNullOrEmpty(nas.Password) ? secrets.Require(Current.PasswordProtected, FileStoreService.UnreadablePassword) : nas.Password;

    /// <summary>
    /// Tries a NAS: connects, writes a small file and removes it. Without the name of a share the answer names the ones there are, so that nobody has to guess.
    /// </summary>
    public async Task<(bool Ok, string Message)> CheckAsync(NasAccess nas, CancellationToken ct = default)
    {
        try
        {
            if (nas.Share.Length == 0)
            {
                var shares = await SmbShare.ListSharesAsync(nas.Host, nas.Domain, nas.UserName, PasswordOf(nas), ct);
                return (false, shares.Count == 0 ? "Verbunden. Das NAS zeigt keine Freigaben: Trage den Namen ein." : $"Verbunden. Trage eine Freigabe ein: {string.Join(", ", shares)}.");
            }

            var share = new SmbShare(new SmbOptions(nas.Host, nas.Share, FolderOf(nas), nas.Domain, nas.UserName, PasswordOf(nas)));
            var check = await share.CheckAsync(ct);
            if (check.Ok && IsElsewhere(nas) && await files.OutOfReachAsync(share, ct) is > 0 and var count)
            {
                return (false, $"Dort {(count == 1 ? "fehlt eine Datei" : $"fehlen {count} Dateien")} vom bisherigen Ort. Kopiere sie zuerst dorthin, oder wähle „Im Datenordner“ und hole sie zurück.");
            }

            return (check.Ok, check.Ok && check.FreeBytes is { } free ? $"{check.Message} {Fmt.FileSize(free)} sind frei." : check.Message);
        }
        catch (StorageException ex)
        {
            return (false, ex.Message);
        }
    }

    private bool IsElsewhere(NasAccess nas) => !string.Equals(nas.Host, Current.Host, StringComparison.OrdinalIgnoreCase) || !string.Equals(nas.Share, Current.Share, StringComparison.OrdinalIgnoreCase)
        || !string.Equals(FolderOf(nas).Replace('\\', '/'), Current.Path.Trim('/', '\\').Replace('\\', '/'), StringComparison.OrdinalIgnoreCase);

    public void UseDataFolder() => Save(s => s.Mode = StorageMode.Local);

    public void UseNas(NasAccess nas) => Save(s =>
    {
        s.Mode = StorageMode.Smb;
        s.Host = nas.Host;
        s.Share = nas.Share;
        s.Path = FolderOf(nas);
        s.Domain = nas.Domain ?? "";
        s.UserName = nas.UserName ?? "";
        if (!string.IsNullOrEmpty(nas.Password))
        {
            s.PasswordProtected = secrets.Protect(nas.Password);
        }
    });

    private void Save(Action<StorageConfig> change)
    {
        config.Update(c => change(c.Storage));

        // The state of the storage is kept for a minute (SystemStatusService): after a change it is looked at anew.
        cache.Remove(SystemStatusService.StorageKey);
    }

    private static string FolderOf(NasAccess nas) => nas.Folder.Trim('/', '\\') is { Length: > 0 } folder ? folder : DefaultFolder;
}
