using System.Data;
using System.IO.Compression;
using InvoiceMesh.Configuration;
using InvoiceMesh.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace InvoiceMesh.Services.Backup;

/// <summary>
/// A table in a backup: its columns (the order of the data), how many rows, where its data is in the archive, and the checksum of that data (null in a backup made
/// before 26 December 2026).
/// </summary>
public sealed record TableInfo(string Name, string[] Columns, long Rows, string Entry, string? Sha256 = null);

/// <summary>
/// The database as a set of files in a zip: for every table the raw binary COPY of Postgres (fast, exact, keeps every type), read in one
/// repeatable-read transaction so that all tables are from the same moment. The way back is <see cref="DatabaseRestore"/>.
/// </summary>
public sealed class DatabaseArchive(ConfigStore config, ImDbContext db, ICurrentUser user, TimeProvider clock)
{
    internal const string History = "__EFMigrationsHistory";

    /// <summary>How long a restore waits for others that are just using a table (a document that is being processed). After that it gives up; nothing has changed then.</summary>
    public static TimeSpan LockWait { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>The error means that others were using the database, so that trying again helps: they held a table for too long, or both waited for each other.</summary>
    public static bool IsBusy(Exception ex) => ex is PostgresException { SqlState: PostgresErrorCodes.LockNotAvailable or PostgresErrorCodes.DeadlockDetected };

    public static string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    public async Task<List<TableInfo>> ExportAsync(ZipArchive zip, CancellationToken ct)
    {
        await using var conn = new NpgsqlConnection(config.ConnectionString());
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var result = new List<TableInfo>();
        foreach (var (name, columns) in await ListTablesAsync(conn, tx, "public", ct))
        {
            var list = string.Join(", ", columns.Select(Quote));
            long rows;
            await using (var count = new NpgsqlCommand($"SELECT count(*) FROM {Quote(name)}", conn, tx))
            {
                rows = (long)(await count.ExecuteScalarAsync(ct))!;
            }

            var entryName = $"database/{name}.bin";
            var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
            string sha256;
            await using (var target = entry.Open())
            await using (var copy = await conn.BeginRawBinaryCopyAsync($"COPY (SELECT {list} FROM {Quote(name)} ORDER BY {Quote("Id")}) TO STDOUT (FORMAT BINARY)", ct))
            {
                (_, sha256) = await Checksum.CopyAsync(copy, target, ct);
            }

            result.Add(new TableInfo(name, columns, rows, entryName, sha256));
        }

        await tx.CommitAsync(ct);
        return result;
    }

    /// <summary>Reads the data of every table to its end: the name of the first one that is missing, cut off or changed, or null when all of it is whole.</summary>
    public async Task<string?> FindDamageAsync(ZipArchive zip, IReadOnlyList<TableInfo> tables, CancellationToken ct)
    {
        foreach (var table in tables)
        {
            if (zip.GetEntry(table.Entry) is not { } entry)
            {
                return table.Name;
            }

            try
            {
                await using var source = entry.Open();
                var (size, sha256) = await Checksum.CopyAsync(source, Stream.Null, ct);
                if (size == 0 || (table.Sha256 is not null && !sha256.Equals(table.Sha256, StringComparison.OrdinalIgnoreCase)))
                {
                    return table.Name;
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException)
            {
                return table.Name;
            }
        }

        return null;
    }

    /// <summary>The newest migration the database has applied: a backup names it, because its tables look as they did after that one.</summary>
    public async Task<string?> LatestMigrationAsync(CancellationToken ct)
    {
        await using var conn = new NpgsqlConnection(config.ConnectionString());
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand($"SELECT max(\"MigrationId\") FROM {Quote(History)}", conn);
        return await cmd.ExecuteScalarAsync(ct) as string;
    }

    /// <summary>
    /// Can the tables of a backup be brought back here? The tables of its version are made beside those in use, compared and taken away again. Throws a <see cref="BackupException"/> that says why not.
    /// </summary>
    public async Task CheckFitAsync(IReadOnlyList<TableInfo> tables, string? migration, CancellationToken ct)
    {
        await using var restore = await OpenAsync(tables, migration, ct);
    }

    /// <summary>Brings the database of a backup in beside the one in use, in the present version. Nothing is replaced before <see cref="DatabaseRestore.ReplaceAsync"/>.</summary>
    public async Task<DatabaseRestore> LoadAsync(ZipArchive zip, IReadOnlyList<TableInfo> tables, string? migration, CancellationToken ct)
    {
        var restore = await OpenAsync(tables, migration, ct);
        try
        {
            await restore.LoadAsync(zip, tables, ct);
            return restore;
        }
        catch
        {
            await restore.DisposeAsync();
            throw;
        }
    }

    private Task<DatabaseRestore> OpenAsync(IReadOnlyList<TableInfo> tables, string? migration, CancellationToken ct)
    {
        var known = db.Database.GetMigrations().ToList();
        if (migration is null)
        {
            throw new BackupException("Diese Datei ist keine gültige Sicherung von InvoiceMesh.");
        }

        if (!known.Contains(migration, StringComparer.Ordinal))
        {
            throw new BackupException(string.CompareOrdinal(migration, known[^1]) > 0
                ? "Diese Sicherung stammt aus einer neueren Version von InvoiceMesh. Aktualisiere InvoiceMesh zuerst."
                : "Diese Sicherung stammt aus einer Version von InvoiceMesh, auf die diese nicht aufbaut. Nimm eine andere.");
        }

        return DatabaseRestore.OpenAsync(config.ConnectionString(), user, clock, tables, migration, ct);
    }

    internal static async Task<List<(string Name, string[] Columns)>> ListTablesAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string schema, CancellationToken ct)
    {
        const string sql = """
            SELECT t.table_name, c.column_name
            FROM information_schema.tables t
            JOIN information_schema.columns c ON c.table_schema = t.table_schema AND c.table_name = t.table_name
            WHERE t.table_schema = @schema AND t.table_type = 'BASE TABLE' AND t.table_name <> '__EFMigrationsHistory'
              AND c.is_generated = 'NEVER'
            ORDER BY t.table_name, c.ordinal_position
            """;
        var map = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        await using var cmd = new NpgsqlCommand(sql, conn, tx) { Parameters = { new("schema", schema) } };
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var table = reader.GetString(0);
            if (!map.TryGetValue(table, out var list))
            {
                map[table] = list = [];
            }

            list.Add(reader.GetString(1));
        }

        return [.. map.Select(p => (p.Key, p.Value.ToArray()))];
    }
}
