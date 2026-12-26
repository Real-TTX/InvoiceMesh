using System.Text.RegularExpressions;

namespace InvoiceMesh.Services.Processing;

/// <summary>A folder of its own for one job, removed afterwards. One that stays behind because the process was killed is removed at the next start.</summary>
public sealed partial class TempFolder : IDisposable
{
    private static readonly string[] Prefixes = ["im-ocr-", "im-read-", "im-draw-"];

    public TempFolder(string prefix)
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public void Dispose() => Remove(Path);

    /// <summary>Removes the folders that nobody has touched for an hour, and what versions without <see cref="CoreFiles"/> left there: images of the memory, with invoices in them.</summary>
    public static void RemoveForgotten()
    {
        foreach (var folder in Prefixes.SelectMany(p => Directory.EnumerateDirectories(System.IO.Path.GetTempPath(), p + "*")).Where(f => Directory.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddHours(-1)).ToList())
        {
            Remove(folder);
        }

        foreach (var file in Directory.EnumerateFiles(System.IO.Path.GetTempPath(), "core.*").Where(f => CoreFile().IsMatch(System.IO.Path.GetFileName(f)) && File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddHours(-1)).ToList())
        {
            try
            {
                File.Delete(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Of another user of the machine.
            }
        }
    }

    [GeneratedRegex(@"^core\.\d+$")]
    private static partial Regex CoreFile();

    private static void Remove(string path)
    {
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A file still open (a virus scanner on Windows): the next start removes it.
        }
    }
}
