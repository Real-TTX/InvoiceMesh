using System.IO.Compression;
using InvoiceMesh.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace InvoiceMesh.Services.Backup;

/// <summary>
/// The database of a backup on its way back. It is built beside the one in use, in a schema of its own: first the tables as they were in the version that made the backup (the migrations up
/// to the one it names), then its data, then the later migrations, so that they convert the data exactly as they do in an installation that is updated. Only <see cref="ReplaceAsync"/> touches
/// the tables in use. All of it is one transaction: whatever fails, and even when the application or the server ends in the middle, the present state is as it was, and nothing is left behind.
/// </summary>
public sealed class DatabaseRestore : IAsyncDisposable
{
    private const string Live = "public";

    private readonly NpgsqlConnection _connection;
    private readonly ImDbContext _db;
    private readonly string _schema = "im_restore_" + Guid.NewGuid().ToString("N")[..12];
    private NpgsqlTransaction _transaction = null!;

    private DatabaseRestore(string connectionString, ICurrentUser user, TimeProvider clock)
    {
        // Only the schema beside is on the search path: a migration names its tables without a schema, and must never find one of those in use. Filling a large table may take
        // longer than a page waits for its data, so nothing here has a time limit but the locks.
        _connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(connectionString) { SearchPath = _schema, Pooling = false, CommandTimeout = 0 }.ConnectionString);
        _db = new ImDbContext(
            new DbContextOptionsBuilder<ImDbContext>()
                .UseNpgsql(_connection, o => o.MigrationsHistoryTable(DatabaseArchive.History, _schema))
                .ConfigureWarnings(w => w.Ignore(RelationalEventId.MigrationsUserTransactionWarning))
                .Options,
            user, clock);
    }

    /// <summary>The last step has begun. When it fails now, nobody knows on which side of it the database is.</summary>
    public bool IsCommitting { get; private set; }

    /// <summary>Makes the empty tables of the version the backup is from. Throws a <see cref="BackupException"/> when the backup does not have exactly those.</summary>
    internal static async Task<DatabaseRestore> OpenAsync(string connectionString, ICurrentUser user, TimeProvider clock, IReadOnlyList<TableInfo> tables, string migration, CancellationToken ct)
    {
        var restore = new DatabaseRestore(connectionString, user, clock);
        try
        {
            await restore._connection.OpenAsync(ct);
            restore._transaction = await restore._connection.BeginTransactionAsync(ct);
            await restore.ExecuteAsync($"CREATE SCHEMA {DatabaseArchive.Quote(restore._schema)}", ct);
            await restore._db.Database.UseTransactionAsync(restore._transaction, ct);

            // EF asks for the applied migrations and takes "no such table" for "none yet". Inside a transaction that error would be the end of it, so the table is there first.
            await restore.ExecuteAsync(restore._db.GetService<IHistoryRepository>().GetCreateScript(), ct);
            await restore._db.Database.MigrateAsync(migration, ct);
            foreach (var (name, columns) in await restore.TablesAsync(ct))
            {
                var saved = tables.FirstOrDefault(t => t.Name == name) ?? throw new BackupException($"Die Sicherung ist nicht vollständig: Die Tabelle „{name}“ fehlt. Nimm eine andere.");
                if (!saved.Columns.ToHashSet(StringComparer.Ordinal).SetEquals(columns))
                {
                    throw new BackupException($"Die Sicherung passt nicht zu der Version, aus der sie stammt: Die Tabelle „{name}“ hat andere Spalten. Nimm eine andere.");
                }
            }

            return restore;
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.InsufficientPrivilege)
        {
            await restore.DisposeAsync();
            throw new BackupException("Dem Datenbankbenutzer fehlt ein Recht: Er muss in der Datenbank ein Schema anlegen dürfen (GRANT CREATE ON DATABASE).", ex);
        }
        catch
        {
            await restore.DisposeAsync();
            throw;
        }
    }

    /// <summary>Fills the tables with the data of the backup and brings them to the present version.</summary>
    internal async Task LoadAsync(ZipArchive zip, IReadOnlyList<TableInfo> tables, CancellationToken ct)
    {
        foreach (var name in await ParentsFirstAsync(ct))
        {
            var table = tables.First(t => t.Name == name);
            if (table.Rows > 0)
            {
                var entry = zip.GetEntry(table.Entry) ?? throw new BackupException($"Die Sicherung ist nicht vollständig: Die Tabelle „{name}“ fehlt. Nimm eine andere.");
                await using var source = entry.Open();
                await using var copy = await _connection.BeginRawBinaryCopyAsync($"COPY {Beside(name)} ({Columns(table.Columns)}) FROM STDIN (FORMAT BINARY)", ct);
                await source.CopyToAsync(copy, ct);
            }

            await SetSequenceAsync(Beside(name), ct);
        }

        await _db.Database.MigrateAsync(ct);
    }

    /// <summary>Writes down where the files of the backup are kept here, when that is another place than before.</summary>
    public async Task SetStorageKeysAsync(IEnumerable<(long Id, string Key)> files, CancellationToken ct)
    {
        foreach (var (id, key) in files)
        {
            await _db.StoredFile.Where(f => f.Id == id).ExecuteUpdateAsync(s => s.SetProperty(f => f.StorageKey, key), ct);
        }
    }

    /// <summary>
    /// From here to the end nobody writes into the tables in use; they can still be read. A copy of the present state that is made now is the state that gets replaced, to the last entry.
    /// Waits a while for those who are just writing (<see cref="DatabaseArchive.LockWait"/>), then gives up.
    /// </summary>
    public async Task HoldAsync(CancellationToken ct)
    {
        await ExecuteAsync($"SET LOCAL lock_timeout = {(int)DatabaseArchive.LockWait.TotalMilliseconds}", ct);
        await ExecuteAsync($"LOCK TABLE {string.Join(", ", (await TablesAsync(ct)).Select(t => InUse(t.Name)))} IN EXCLUSIVE MODE", ct);
    }

    /// <summary>Puts the content of the prepared tables in the place of the present one. Tables somebody else made in this database are left alone.</summary>
    public async Task ReplaceAsync(CancellationToken ct)
    {
        var tables = (await TablesAsync(ct)).ToDictionary(t => t.Name, t => Columns(t.Columns), StringComparer.Ordinal);
        await ExecuteAsync($"TRUNCATE TABLE {string.Join(", ", tables.Keys.Select(InUse))} RESTART IDENTITY", ct);
        foreach (var name in await ParentsFirstAsync(ct))
        {
            await ExecuteAsync($"INSERT INTO {InUse(name)} ({tables[name]}) SELECT {tables[name]} FROM {Beside(name)}", ct);
            await SetSequenceAsync(InUse(name), ct);
        }

        await ExecuteAsync($"DROP SCHEMA {DatabaseArchive.Quote(_schema)} CASCADE", ct);
        IsCommitting = true;
        await _transaction.CommitAsync(ct);
    }

    public async ValueTask DisposeAsync()
    {
        // Without a commit everything is taken back, the schema beside included.
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private string Beside(string table) => DatabaseArchive.Quote(_schema) + "." + DatabaseArchive.Quote(table);

    private static string InUse(string table) => Live + "." + DatabaseArchive.Quote(table);

    private static string Columns(IEnumerable<string> columns) => string.Join(", ", columns.Select(DatabaseArchive.Quote));

    private Task<List<(string Name, string[] Columns)>> TablesAsync(CancellationToken ct) => DatabaseArchive.ListTablesAsync(_connection, _transaction, _schema, ct);

    /// <summary>New rows get numbers after the ones that came with the backup.</summary>
    private Task SetSequenceAsync(string table, CancellationToken ct)
        => ExecuteAsync($"SELECT setval(pg_get_serial_sequence('{table.Replace("'", "''", StringComparison.Ordinal)}', 'Id'), COALESCE(max(\"Id\"), 1), max(\"Id\") IS NOT NULL) FROM {table}", ct);

    /// <summary>The tables in an order in which every row finds the rows it points to.</summary>
    private async Task<List<string>> ParentsFirstAsync(CancellationToken ct)
    {
        const string sql = """
            SELECT child.relname, parent.relname
            FROM pg_constraint c
            JOIN pg_class child ON child.oid = c.conrelid
            JOIN pg_class parent ON parent.oid = c.confrelid
            JOIN pg_namespace n ON n.oid = c.connamespace
            WHERE c.contype = 'f' AND n.nspname = @schema AND c.conrelid <> c.confrelid
            """;
        var parents = (await TablesAsync(ct)).ToDictionary(t => t.Name, _ => new HashSet<string>(StringComparer.Ordinal), StringComparer.Ordinal);
        await using (var command = new NpgsqlCommand(sql, _connection, _transaction) { Parameters = { new("schema", _schema) } })
        await using (var reader = await command.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                parents[reader.GetString(0)].Add(reader.GetString(1));
            }
        }

        var ordered = new List<string>();
        while (parents.Count > 0)
        {
            var ready = parents.Where(p => p.Value.All(ordered.Contains)).Select(p => p.Key).ToList();
            if (ready.Count == 0)
            {
                throw new InvalidOperationException($"The tables {string.Join(", ", parents.Keys)} point to each other in a circle.");
            }

            ordered.AddRange(ready);
            ready.ForEach(name => parents.Remove(name));
        }

        return ordered;
    }

    private async Task ExecuteAsync(string sql, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(sql, _connection, _transaction);
        await command.ExecuteNonQueryAsync(ct);
    }
}
