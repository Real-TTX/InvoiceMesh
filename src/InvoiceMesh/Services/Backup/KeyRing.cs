using System.IO.Compression;
using InvoiceMesh.Configuration;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.Extensions.Options;

namespace InvoiceMesh.Services.Backup;

/// <summary>The keys of the installation as files in the data folder. They protect the cookies, the second factors and every saved password.</summary>
public sealed class KeyRing(ConfigStore config, IKeyManager manager, IOptions<KeyManagementOptions> options, ILogger<KeyRing> logger)
{
    private string Folder => Path.Combine(config.DataDir, "keys");

    public IReadOnlyList<string> Files() => Directory.Exists(Folder) ? Directory.GetFiles(Folder, "*.xml") : [];

    /// <summary>Those of the named keys that are not here.</summary>
    public List<string> Missing(IEnumerable<string> names) => [.. names.Where(n => !File.Exists(PathOf(n)))];

    /// <summary>Adds the keys that are not here yet, and lets them work at once.</summary>
    public void Add(IEnumerable<ZipArchiveEntry> entries)
    {
        var added = false;
        foreach (var entry in entries.Where(e => !File.Exists(PathOf(e.Name))))
        {
            Directory.CreateDirectory(Folder);
            var partial = PathOf(entry.Name) + ".partial";
            entry.ExtractToFile(partial, overwrite: true);
            File.Move(partial, PathOf(entry.Name));
            added = true;
        }

        if (added)
        {
            // The framework reads the folder once a day, and at once when it has made a key itself. One more key does no harm: it makes one every three months anyway.
            var now = DateTimeOffset.UtcNow;
            manager.CreateNewKey(now, now + options.Value.NewKeyLifetime);
            logger.LogInformation("Keys of a backup were added.");
        }
    }

    private string PathOf(string name) => Path.Combine(Folder, Path.GetFileName(name));
}
