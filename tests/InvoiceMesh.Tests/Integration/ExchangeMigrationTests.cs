using InvoiceMesh.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace InvoiceMesh.Tests.Integration;

/// <summary>
/// The planned exports of an installation that is updated: what they delivered was only known as "everything up to this moment". After the migration it is known
/// per document, so nothing comes twice, a correction made since comes again, and an invalid document is not taken for delivered.
/// </summary>
[Collection(IntegrationCollection.Name)]
public sealed class ExchangeMigrationTests
{
    [DatabaseFact]
    public async Task The_deliveries_of_the_past_are_written_down()
    {
        var name = "im_it_mig_" + Guid.NewGuid().ToString("N")[..8];
        var builder = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable(AppFixture.Variable)) { Database = name, Pooling = false };
        var options = new DbContextOptionsBuilder<ImDbContext>().UseNpgsql(builder.ConnectionString).Options;
        await using var db = new ImDbContext(options, new InvoiceMesh.Services.CurrentUser(new Microsoft.AspNetCore.Http.HttpContextAccessor()), TimeProvider.System);
        try
        {
            var migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync("TextLayout");
            await using (var connection = new NpgsqlConnection(builder.ConnectionString))
            {
                await connection.OpenAsync();

                // Fills every column that must not be null with something harmless, so that the test names only what matters.
                async Task<long> InsertAsync(string table, Dictionary<string, object> values)
                {
                    var columns = new List<(string Name, string Type)>();
                    await using (var ask = new NpgsqlCommand("SELECT column_name, data_type FROM information_schema.columns WHERE table_schema = 'public' AND table_name = @t AND is_nullable = 'NO' AND column_name <> 'Id'", connection) { Parameters = { new("t", table) } })
                    await using (var reader = await ask.ExecuteReaderAsync())
                    {
                        while (await reader.ReadAsync())
                        {
                            columns.Add((reader.GetString(0), reader.GetString(1)));
                        }
                    }

                    foreach (var (column, type) in columns.Where(c => !values.ContainsKey(c.Name)))
                    {
                        values[column] = type switch
                        {
                            "bigint" => 0L, "integer" => 0, "smallint" => (short)0, "boolean" => false, "uuid" => Guid.NewGuid(), "double precision" => 0d, "numeric" => 0m, "jsonb" => "{}", "date" => new DateOnly(2026, 1, 1),
                            "time without time zone" => new TimeOnly(6, 0), "timestamp with time zone" => DateTime.UtcNow, _ => "x",
                        };
                    }

                    var keys = values.Keys.ToList();
                    await using var insert = new NpgsqlCommand($"INSERT INTO \"{table}\" ({string.Join(", ", keys.Select(k => $"\"{k}\""))}) VALUES ({string.Join(", ", keys.Select((k, i) => columns.Any(c => c.Name == k && c.Type == "jsonb") ? $"@p{i}::jsonb" : $"@p{i}"))}) RETURNING \"Id\"", connection);
                    for (var i = 0; i < keys.Count; i++)
                    {
                        insert.Parameters.Add(new NpgsqlParameter($"p{i}", values[keys[i]]));
                    }

                    return (long)(await insert.ExecuteScalarAsync())!;
                }

                await using (var loose = new NpgsqlCommand("SET session_replication_role = replica", connection))
                {
                    // The rows stand alone here: the foreign keys to files, schemas and mappings are not what is tested.
                    await loose.ExecuteNonQueryAsync();
                }

                var covered = new DateTime(2026, 12, 10, 6, 0, 0, DateTimeKind.Utc);
                async Task<long> InvoiceAsync(DateTime processed, string statusThen, DateTime? correctedOn = null)
                {
                    var id = await InsertAsync("Invoice", new() { ["ProcessingStatus"] = "Processed", ["ProcessedDate"] = processed, ["ValidationStatus"] = "Valid" });
                    var revision = await InsertAsync("InvoiceRevision", new() { ["InvoiceId"] = id, ["Number"] = 1, ["CreateDate"] = processed });
                    await InsertAsync("InvoiceValidation", new() { ["InvoiceId"] = id, ["Status"] = statusThen, ["CreateDate"] = processed });
                    if (correctedOn is { } later)
                    {
                        revision = await InsertAsync("InvoiceRevision", new() { ["InvoiceId"] = id, ["Number"] = 2, ["CreateDate"] = later });
                        await InsertAsync("InvoiceValidation", new() { ["InvoiceId"] = id, ["Status"] = "Valid", ["CreateDate"] = later });
                    }

                    await using var set = new NpgsqlCommand($"UPDATE \"Invoice\" SET \"CurrentRevisionId\" = {revision} WHERE \"Id\" = {id}", connection);
                    await set.ExecuteNonQueryAsync();
                    return id;
                }

                var delivered = await InvoiceAsync(covered.AddDays(-2), "Valid");
                var corrected = await InvoiceAsync(covered.AddDays(-2), "Valid", covered.AddDays(1));
                var invalidThen = await InvoiceAsync(covered.AddDays(-2), "Invalid", covered.AddDays(1));
                var later = await InvoiceAsync(covered.AddDays(2), "Valid");
                var plan = await InsertAsync("ExportPlan", new()
                {
                    ["Name"] = "Alt", ["Selection"] = "New", ["OnlyValid"] = true, ["Days"] = 7, ["CoveredUntil"] = covered, ["CreateDate"] = covered.AddDays(-3), ["Delivery"] = "Folder", ["Schedule"] = "Daily",
                });

                await migrator.MigrateAsync();

                var rows = new Dictionary<long, bool>();
                await using (var ask = new NpgsqlCommand("SELECT d.\"InvoiceId\", d.\"RevisionId\" = i.\"CurrentRevisionId\" FROM \"ExportDelivery\" d JOIN \"Invoice\" i ON i.\"Id\" = d.\"InvoiceId\" WHERE d.\"ExportPlanId\" = " + plan, connection))
                await using (var reader = await ask.ExecuteReaderAsync())
                {
                    while (await reader.ReadAsync())
                    {
                        rows[reader.GetInt64(0)] = reader.GetBoolean(1);
                    }
                }

                Assert.True(rows[delivered], "delivered, and nothing changed since");
                Assert.False(rows[corrected], "delivered with the state before the correction");
                Assert.DoesNotContain(invalidThen, rows.Keys);
                Assert.DoesNotContain(later, rows.Keys);
                await using var since = new NpgsqlCommand($"SELECT \"SinceDate\" FROM \"ExportPlan\" WHERE \"Id\" = {plan}", connection);
                Assert.True((DateTime)(await since.ExecuteScalarAsync())! < covered.AddDays(-2), "the document that was invalid is still looked at");
            }

            // and back, for an installation that goes to the version before
            await migrator.MigrateAsync("TextLayout");
            Assert.Contains("TextLayout", (await db.Database.GetAppliedMigrationsAsync()).Last(), StringComparison.Ordinal);
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }
}
