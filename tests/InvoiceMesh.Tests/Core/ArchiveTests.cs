using System.IO.Compression;
using System.Text;
using InvoiceMesh.Core.Extraction;

namespace InvoiceMesh.Tests.Core;

public class ArchiveTests
{
    public static byte[] Zip(params (string Name, byte[] Bytes)[] entries)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, bytes) in entries)
            {
                using var stream = zip.CreateEntry(name).Open();
                stream.Write(bytes);
            }
        }

        return buffer.ToArray();
    }

    private static (List<ArchiveEntry> Files, List<string> Skipped) Expand(byte[] zip, long maxFileBytes, long maxTotalBytes)
    {
        var skipped = new List<string>();
        return ([.. Archives.Unpack(new MemoryStream(zip), maxFileBytes, maxTotalBytes, skipped)], skipped);
    }

    [Fact]
    public void Only_a_file_called_zip_that_is_a_zip_is_an_archive()
    {
        var zip = Zip(("a.xml", "<a/>"u8.ToArray()));

        Assert.True(Archives.IsZip("rechnungen.ZIP", zip));
        Assert.False(Archives.IsZip("angebot.docx", zip));
        Assert.False(Archives.IsZip("kaputt.zip", "PDF"u8.ToArray()));
    }

    [Fact]
    public void Files_folders_and_a_zip_inside_are_unpacked_and_what_systems_leave_behind_is_not()
    {
        var inner = Zip(("c.xml", "<c/>"u8.ToArray()));
        var zip = Zip(
            ("a.xml", "<a/>"u8.ToArray()),
            ("Oktober/b.pdf", "%PDF-1.7"u8.ToArray()),
            ("__MACOSX/Oktober/._b.pdf", [1, 2, 3]),
            (".DS_Store", [0]),
            ("Oktober/Thumbs.db", [0]),
            ("Oktober/", []),
            ("mehr.zip", inner));

        var content = Expand(zip, 1024 * 1024, 10 * 1024 * 1024);

        Assert.Equal(["a.xml", "Oktober/b.pdf", "mehr.zip/c.xml"], content.Files.Select(f => f.Name));
        Assert.Equal("<c/>", Encoding.UTF8.GetString(content.Files[2].Bytes));
        Assert.Empty(content.Skipped);
    }

    [Fact]
    public void A_file_beyond_the_limit_is_left_out_whatever_the_archive_claims()
    {
        var zip = Zip(("klein.xml", "<a/>"u8.ToArray()), ("gross.pdf", new byte[5000]));

        var content = Expand(zip, maxFileBytes: 1000, maxTotalBytes: 1_000_000);

        Assert.Equal(["klein.xml"], content.Files.Select(f => f.Name));
        Assert.Contains(content.Skipped, s => s.Contains("gross.pdf", StringComparison.Ordinal));
    }

    [Fact]
    public void The_total_is_limited_as_well()
    {
        var zip = Zip(("1.pdf", new byte[600]), ("2.pdf", new byte[600]), ("3.pdf", new byte[600]));

        var content = Expand(zip, maxFileBytes: 1000, maxTotalBytes: 1300);

        Assert.Equal(2, content.Files.Count);
        Assert.Contains(content.Skipped, s => s.Contains("größer", StringComparison.Ordinal));
    }

    [Fact]
    public void A_broken_zip_is_reported()
    {
        var content = Expand([0x50, 0x4B, 0x03, 0x04, 1, 2, 3], 1000, 1000);

        Assert.Empty(content.Files);
        Assert.Single(content.Skipped);
    }

    [Fact]
    public void A_damaged_or_encrypted_file_is_named_and_the_others_are_taken()
    {
        var zip = Zip(("gut.xml", "<a/>"u8.ToArray()), ("kaputt.xml", Encoding.UTF8.GetBytes(string.Concat(Enumerable.Range(0, 2000).Select(i => $"<b>{i}</b>")))), ("geheim.xml", "<c/>"u8.ToArray()));
        // The packed bytes of the second file are overwritten, the flag "encrypted" is set in both heads of the third.
        var at = zip.AsSpan().IndexOf("kaputt.xml"u8) + "kaputt.xml".Length;
        zip.AsSpan(at + 20, 400).Fill(0xFF);
        foreach (var (signature, flag) in new[] { (new byte[] { 0x50, 0x4B, 3, 4 }, 6), (new byte[] { 0x50, 0x4B, 1, 2 }, 8) })
        {
            zip[zip.AsSpan().LastIndexOf(signature) + flag] |= 1;
        }

        var (files, skipped) = Expand(zip, 1024 * 1024, 10 * 1024 * 1024);

        Assert.Equal(["gut.xml"], files.Select(f => f.Name));
        Assert.Contains(skipped, s => s == "„kaputt.xml“ ist im ZIP beschädigt.");
        Assert.Contains(skipped, s => s == "„geheim.xml“ ist mit einem Passwort geschützt.");
    }

    [Fact]
    public void Files_that_are_too_large_count_as_unpacked_so_a_bomb_of_many_ends()
    {
        var zip = Zip([.. Enumerable.Range(1, 50).Select(i => ($"{i}.pdf", new byte[5000]))]);

        var (files, skipped) = Expand(zip, maxFileBytes: 1000, maxTotalBytes: 20_000);

        Assert.Empty(files);
        Assert.InRange(skipped.Count, 2, 10);
        Assert.Contains("ausgepackt größer", skipped[^1], StringComparison.Ordinal);
    }

    [Fact]
    public void One_file_after_the_other_is_unpacked_not_all_at_once()
    {
        var skipped = new List<string>();
        using var stream = new MemoryStream(Zip(("1.xml", new byte[100]), ("2.xml", new byte[5000])));

        // Nothing of the second file is looked at before it is asked for: its size is not reported yet.
        var first = Archives.Unpack(stream, 1000, 100_000, skipped).First();

        Assert.Equal("1.xml", first.Name);
        Assert.Empty(skipped);
    }
}
