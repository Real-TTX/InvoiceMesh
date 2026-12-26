using System.IO.Compression;

namespace InvoiceMesh.Core.Extraction;

/// <summary>One file taken out of an archive: its name (with the folders inside the archive) and its bytes.</summary>
public sealed record ArchiveEntry(string Name, byte[] Bytes);

/// <summary>
/// ZIP files that hold many documents. A file is only treated as an archive when it is called *.zip and is a ZIP: an Office document is a ZIP as well and
/// stays a document. Limits keep a "zip bomb" out: the number of files, the size of each file and the total are checked while unpacking, not trusted
/// from the archive's own directory. A ZIP inside the ZIP is unpacked as well (one level).
/// </summary>
public static class Archives
{
    public const int MaxEntries = 500;

    public static bool IsZip(string fileName, ReadOnlySpan<byte> bytes)
        => fileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && bytes.Length >= 4 && bytes[0] == 0x50 && bytes[1] == 0x4B && (bytes[2] is 0x03 or 0x05) && (bytes[3] is 0x04 or 0x06);

    /// <summary>
    /// Unpacks the files of a ZIP one after the other: only one is in memory at a time. <paramref name="maxFileBytes"/> is the limit of one file, <paramref name="maxTotalBytes"/> of
    /// everything that is unpacked, taken or not. What is left out is written into <paramref name="skipped"/>, in words.
    /// </summary>
    /// <param name="zip">The archive; it must be able to seek, because the directory of a ZIP stands at its end.</param>
    public static IEnumerable<ArchiveEntry> Unpack(Stream zip, long maxFileBytes, long maxTotalBytes, ICollection<string> skipped) => Unpack(zip, new Budget(maxFileBytes, maxTotalBytes, skipped), prefix: "");

    /// <summary>What may still be unpacked. A ZIP inside the ZIP draws from the same budget.</summary>
    private sealed class Budget(long maxFileBytes, long maxTotalBytes, ICollection<string> skipped)
    {
        public long MaxFile => maxFileBytes;

        public long Total { get; set; }

        public int Files { get; set; }

        public bool IsOver { get; private set; }

        public ICollection<string> Skipped => skipped;

        /// <summary>Whether another file may be unpacked; the first time it may not, that is written down.</summary>
        public bool Allows()
        {
            var reason = Files >= MaxEntries ? $"Das ZIP enthält mehr als {MaxEntries} Dateien; der Rest wurde nicht ausgepackt."
                : Total > maxTotalBytes ? $"Das ZIP ist ausgepackt größer als {maxTotalBytes / 1024 / 1024} MB; der Rest wurde nicht ausgepackt."
                : null;
            if (reason is not null && !IsOver)
            {
                IsOver = true;
                skipped.Add(reason);
            }

            return reason is null;
        }
    }

    private static IEnumerable<ArchiveEntry> Unpack(Stream zip, Budget budget, string prefix)
    {
        ZipArchive archive;
        IReadOnlyList<ZipArchiveEntry> entries;
        try
        {
            archive = new ZipArchive(zip, ZipArchiveMode.Read, leaveOpen: true);
            entries = archive.Entries;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException) // a file of a few bytes ends in the last one
        {
            budget.Skipped.Add($"{(prefix.Length == 0 ? "Das ZIP" : $"„{prefix.TrimEnd('/')}“")} ist beschädigt und lässt sich nicht öffnen.");
            yield break;
        }

        using (archive)
        {
            foreach (var entry in entries)
            {
                var name = entry.FullName.Replace('\\', '/');
                if (name.EndsWith('/') || IsNoise(name))
                {
                    continue;
                }

                if (!budget.Allows())
                {
                    yield break;
                }

                var bytes = Read(entry, name, budget);
                if (bytes is null || !budget.Allows())
                {
                    continue;
                }

                if (!IsZip(name, bytes))
                {
                    budget.Files++;
                    yield return new ArchiveEntry(prefix + name, bytes);
                }
                else if (prefix.Length == 0)
                {
                    foreach (var inner in Unpack(new MemoryStream(bytes, writable: false), budget, name + "/"))
                    {
                        yield return inner;
                    }
                }
                else
                {
                    budget.Skipped.Add($"„{name}“ ist ein ZIP in einem ZIP in einem ZIP; das wird nicht ausgepackt.");
                }
            }
        }
    }

    /// <summary>What an operating system leaves in archives: the resource forks of macOS, thumbnails and hidden files.</summary>
    private static bool IsNoise(string name)
    {
        var file = name[(name.LastIndexOf('/') + 1)..];
        return name.StartsWith("__MACOSX/", StringComparison.Ordinal) || file.StartsWith('.') || file.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase) || file.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Reads at most the limit; null when there is more (whatever the archive claims the size to be), or when the entry cannot be read. Says so in words.</summary>
    private static byte[]? Read(ZipArchiveEntry entry, string name, Budget budget)
    {
        if (entry.IsEncrypted)
        {
            budget.Files++;
            budget.Skipped.Add($"„{name}“ ist mit einem Passwort geschützt.");
            return null;
        }

        try
        {
            using var source = entry.Open();
            using var target = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
            {
                budget.Total += read;
                if (target.Length + read > budget.MaxFile)
                {
                    budget.Files++;
                    budget.Skipped.Add($"„{name}“ ist größer als {budget.MaxFile / 1024 / 1024} MB.");
                    return null;
                }

                target.Write(buffer, 0, read);
            }

            return target.ToArray();
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            budget.Files++;
            budget.Skipped.Add($"„{name}“ ist im ZIP beschädigt.");
            return null;
        }
    }
}
