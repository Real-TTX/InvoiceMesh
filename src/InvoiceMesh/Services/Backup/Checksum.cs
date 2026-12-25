using System.Buffers;
using System.Security.Cryptography;

namespace InvoiceMesh.Services.Backup;

/// <summary>Copying with the checksum of what went through: a backup knows what it wrote, and a check knows what it read.</summary>
public static class Checksum
{
    public static async Task<(long Size, string Sha256)> CopyAsync(Stream source, Stream target, CancellationToken ct = default)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(81920);
        try
        {
            long size = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, ct)) > 0)
            {
                hash.AppendData(buffer, 0, read);
                await target.WriteAsync(buffer.AsMemory(0, read), ct);
                size += read;
            }

            return (size, Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant());
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
