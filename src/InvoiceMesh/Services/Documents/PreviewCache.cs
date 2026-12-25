using System.Globalization;
using InvoiceMesh.Configuration;
using InvoiceMesh.Data;
using Microsoft.EntityFrameworkCore;

namespace InvoiceMesh.Services.Documents;

/// <summary>
/// Where the drawn pages are kept: <c>{data}/cache/preview/{document}/{version}</c>. It is a cache and nothing else: it is in no backup, everything in it can be made again from the
/// original, and it may be deleted at any time. It keeps itself small: pages nobody looked at for a month go, those of deleted documents too, and beyond a limit the oldest.
/// </summary>
public sealed class PreviewCache(ConfigStore config, ILogger<PreviewCache> logger)
{
    private static readonly TimeSpan Unused = TimeSpan.FromDays(30);

    private const long MaxBytes = 500L * 1024 * 1024;

    private string Root => Path.Combine(config.DataDir, "cache", "preview");

    public string FolderOf(long invoiceId) => Path.Combine(Root, invoiceId.ToString(CultureInfo.InvariantCulture));

    public string FolderOf(long invoiceId, string version) => Path.Combine(FolderOf(invoiceId), version);

    /// <summary>Notes that somebody looked at the pages, once a day.</summary>
    public static void Touch(string folder)
    {
        try
        {
            if (Directory.GetLastWriteTimeUtc(folder) < DateTime.UtcNow.AddDays(-1))
            {
                Directory.SetLastWriteTimeUtc(folder, DateTime.UtcNow);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Then the pages are drawn again some day.
        }
    }

    /// <summary>Puts a finished folder in its place; the views of earlier states of the document are not needed any more.</summary>
    public void Put(long invoiceId, string version, string from)
    {
        var parent = FolderOf(invoiceId);
        Remove(invoiceId);
        Directory.CreateDirectory(parent);
        var target = Path.Combine(parent, version);
        Directory.CreateDirectory(target);
        // The list of the pages comes last: a folder without it is not complete, and is not read.
        foreach (var file in Directory.EnumerateFiles(from).OrderBy(f => f.EndsWith(".json", StringComparison.Ordinal)))
        {
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
        }
    }

    /// <summary>Removes the pages of a document.</summary>
    public void Remove(long invoiceId) => Remove(FolderOf(invoiceId));

    private bool Remove(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("The preview folder {Folder} could not be removed: {Message}", folder, ex.Message);
            return false;
        }
    }

    /// <summary>The daily clean-up. Returns how many documents lost their pages.</summary>
    public async Task<int> CleanAsync(ImDbContext db, long maxBytes = MaxBytes, CancellationToken ct = default)
    {
        if (!Directory.Exists(Root))
        {
            return 0;
        }

        var folders = Directory.EnumerateDirectories(Root).Select(f => new DirectoryInfo(f)).Select(d =>
        {
            var versions = d.EnumerateDirectories().ToList();
            return (Path: d.FullName, Id: long.TryParse(d.Name, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : 0,
                Used: versions.Count == 0 ? d.LastWriteTimeUtc : versions.Max(v => v.LastWriteTimeUtc), Size: d.EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length));
        }).OrderByDescending(f => f.Used).ToList();
        var ids = folders.Select(f => f.Id).ToList();
        var existing = (await db.Invoice.Where(i => ids.Contains(i.Id)).Select(i => i.Id).ToListAsync(ct)).ToHashSet();
        var removed = 0;
        long total = 0;
        foreach (var folder in folders)
        {
            total += folder.Size;
            if ((!existing.Contains(folder.Id) || folder.Used < DateTime.UtcNow - Unused || total > maxBytes) && Remove(folder.Path))
            {
                total -= folder.Size;
                removed++;
            }
        }

        return removed;
    }
}
