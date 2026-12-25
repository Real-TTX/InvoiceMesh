namespace InvoiceMesh.Services.Processing;

/// <summary>A folder of its own for one job, removed afterwards. One that stays behind because the process was killed is removed at the next start.</summary>
public sealed class TempFolder : IDisposable
{
    private static readonly string[] Prefixes = ["im-ocr-", "im-read-", "im-draw-"];

    public TempFolder(string prefix)
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public void Dispose() => Remove(Path);

    /// <summary>Removes the folders that nobody has touched for an hour.</summary>
    public static void RemoveForgotten()
    {
        foreach (var folder in Prefixes.SelectMany(p => Directory.EnumerateDirectories(System.IO.Path.GetTempPath(), p + "*")).Where(f => Directory.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddHours(-1)).ToList())
        {
            Remove(folder);
        }
    }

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
