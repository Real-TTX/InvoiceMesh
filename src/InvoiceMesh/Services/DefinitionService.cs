using InvoiceMesh.Core;
using InvoiceMesh.Core.Formats;
using InvoiceMesh.Core.Mapping;
using InvoiceMesh.Core.Output;
using InvoiceMesh.Core.Schemas;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace InvoiceMesh.Services;

public sealed class DefinitionException(string message) : Exception(message);

/// <summary>
/// The versioned definitions of the user, for reading: which schemas there are, which versions are in force, which mapping a document gets. A version that was activated never changes, and
/// the documents keep the version they were made with, so every result can be reproduced. How definitions change: <see cref="DefinitionEditor"/>.
/// </summary>
public sealed class DefinitionService(ImDbContext db, TimeProvider clock)
{
    // ------------------------------------------------------------------------------------------------------------ start

    /// <summary>A new installation gets the standard schema, the mapping for all formats and four exports.</summary>
    public async Task EnsureDefaultsAsync(CancellationToken ct = default)
    {
        if (await db.TargetSchema.IgnoreQueryFilters().AnyAsync(ct))
        {
            return;
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var schema = new TargetSchema { Name = "Standard", Description = "Die üblichen Angaben einer Rechnung, mit Positionen und Steuern.", IsDefault = true };
        schema.Versions.Add(new TargetSchemaVersion
        {
            Number = 1, State = VersionState.Active, ActivatedDate = now, ActivatedBy = "System", ChangeNote = "Erste Version",
            DefinitionJson = CoreJson.Serialize(Defaults.Schema()),
        });
        db.TargetSchema.Add(schema);
        await db.SaveChangesAsync(ct);

        var mapping = new MappingSet
        {
            Name = DefinitionEditor.StandardName, TargetSchemaId = schema.Id,
        };
        mapping.Versions.Add(new MappingSetVersion
        {
            Number = 1, State = VersionState.Active, ActivatedDate = now, ActivatedBy = "System", ChangeNote = "Erste Version",
            DefinitionJson = CoreJson.Serialize(Defaults.Mapping()),
        });
        db.MappingSet.Add(mapping);

        db.ExportProfile.AddRange(
            new ExportProfile { Name = "JSON (vollständig)", TargetSchemaId = schema.Id, Description = "Alle Gruppen, verschachtelt.", OptionsJson = CoreJson.Serialize(new ExportOptions { Format = ExportFormat.Json }) },
            new ExportProfile { Name = "CSV je Rechnung", TargetSchemaId = schema.Id, Description = "Eine Zeile je Rechnung, für die Buchhaltung.", OptionsJson = CoreJson.Serialize(new ExportOptions { Format = ExportFormat.Csv, Groups = ["invoice", "seller", "buyer", "totals"], CsvLabels = true, CsvDates = CsvDates.German }) },
            new ExportProfile { Name = "CSV je Position", TargetSchemaId = schema.Id, Description = "Eine Zeile je Rechnungsposition.", OptionsJson = CoreJson.Serialize(new ExportOptions { Format = ExportFormat.Csv, CsvLayout = CsvLayout.ItemPerRow, RowGroup = "lines", Groups = ["invoice", "seller", "lines"], CsvLabels = true, CsvDates = CsvDates.German }) },
            new ExportProfile { Name = "XML", TargetSchemaId = schema.Id, Description = "Alle Gruppen als XML.", OptionsJson = CoreJson.Serialize(new ExportOptions { Format = ExportFormat.Xml }) });
        await db.SaveChangesAsync(ct);
    }

    // ------------------------------------------------------------------------------------------------------------ schemas

    public static SchemaDefinition Definition(TargetSchemaVersion v) => CoreJson.Deserialize<SchemaDefinition>(v.DefinitionJson);

    /// <summary>The schemas data can be made in (those with an active version), the default first.</summary>
    public Task<List<TargetSchema>> SchemasAsync(CancellationToken ct = default)
        => db.TargetSchema.AsNoTracking().Where(s => db.TargetSchemaVersion.Any(v => v.TargetSchemaId == s.Id && v.State == VersionState.Active)).OrderByDescending(s => s.IsDefault).ThenBy(s => s.Name).ToListAsync(ct);

    /// <summary>The schema documents go into when nobody chose another: the default one, as long as it is in force.</summary>
    public async Task<TargetSchema> DefaultSchemaAsync(CancellationToken ct = default)
        => await ForNewDocuments().FirstOrDefaultAsync(ct)
           ?? throw new DefinitionException("Es sind noch keine Felder aktiv. Aktiviere sie unter „Meine Felder“.");

    /// <summary>The name of the fields new documents get; null while none are in force.</summary>
    public Task<string?> DefaultNameAsync(CancellationToken ct = default) => ForNewDocuments().Select(s => s.Name).FirstOrDefaultAsync(ct);

    private IQueryable<TargetSchema> ForNewDocuments() => db.TargetSchema.Where(s => s.Versions.Any(v => v.State == VersionState.Active)).OrderByDescending(s => s.IsDefault).ThenBy(s => s.Id);

    public Task<TargetSchemaVersion?> ActiveSchemaVersionAsync(long schemaId, CancellationToken ct = default)
        => db.TargetSchemaVersion.Where(v => v.TargetSchemaId == schemaId && v.State == VersionState.Active).OrderByDescending(v => v.Number).FirstOrDefaultAsync(ct);

    /// <summary>The names of values in plain words, taken from the newest version of the schema that still has the field: "Rechnung: Verwendungszweck".</summary>
    public async Task<List<string>> NamesAsync(long schemaId, IReadOnlyCollection<string> addresses, CancellationToken ct = default)
    {
        if (addresses.Count == 0)
        {
            return [];
        }

        var versions = await db.TargetSchemaVersion.AsNoTracking().Where(v => v.TargetSchemaId == schemaId && v.State != VersionState.Draft).OrderByDescending(v => v.Number).ToListAsync(ct);
        var definitions = versions.Select(Definition).ToList();
        return [.. addresses.Select(a => definitions.Select(d => d.NameOf(a)).FirstOrDefault(n => n is not null) ?? a)];
    }

    // ------------------------------------------------------------------------------------------------------------ mappings

    public static MappingDefinition Definition(MappingSetVersion v) => CoreJson.Deserialize<MappingDefinition>(v.DefinitionJson);

    public Task<MappingSetVersion?> ActiveMappingVersionAsync(long mappingSetId, CancellationToken ct = default)
        => db.MappingSetVersion.Where(v => v.MappingSetId == mappingSetId && v.State == VersionState.Active).OrderByDescending(v => v.Number).FirstOrDefaultAsync(ct);

    /// <summary>
    /// The mapping a document is normalized with: of the enabled mappings of the schema with an active version, those whose selector fits the format; the most
    /// specific wins, then the higher priority.
    /// </summary>
    public async Task<(MappingSet Set, MappingSetVersion Version)?> SelectMappingAsync(long schemaId, DetectedFormat format, CancellationToken ct = default)
    {
        var sets = await db.MappingSet.Where(m => m.TargetSchemaId == schemaId && m.IsEnabled).ToListAsync(ct);
        foreach (var set in InOrder(sets.Where(m => Fits(m, format))))
        {
            if (await ActiveMappingVersionAsync(set.Id, ct) is { } version)
            {
                return (set, version);
            }
        }

        return null;
    }

    /// <summary>The order in which mappings are asked: the most specific first, then the higher priority, then the older one.</summary>
    public static IEnumerable<MappingSet> InOrder(IEnumerable<MappingSet> sets) => sets.OrderByDescending(m => m.Specificity).ThenByDescending(m => m.Priority).ThenBy(m => m.Id);

    public static bool Fits(MappingSet m, DetectedFormat f)
    {
        var syntax = f.IsStructured ? f.Syntax.ToString() : "None";
        return (m.Syntax is null || string.Equals(m.Syntax, syntax, StringComparison.OrdinalIgnoreCase))
               && (m.Standard is null || (f.Standard ?? "").Contains(m.Standard, StringComparison.OrdinalIgnoreCase))
               && (m.Profile is null || (f.Profile ?? "").Contains(m.Profile, StringComparison.OrdinalIgnoreCase))
               && (m.FormatVersion is null || string.Equals(f.Version, m.FormatVersion, StringComparison.OrdinalIgnoreCase));
    }

    public static string SelectorText(MappingSet m)
    {
        var parts = new List<string>();
        if (m.Syntax is not null)
        {
            parts.Add(m.Syntax switch { "Ubl" => "UBL", "Cii" => "CII", "None" => "PDF-Text und Scans", _ => m.Syntax });
        }

        if (m.Standard is not null)
        {
            parts.Add(m.Standard);
        }

        if (m.Profile is not null)
        {
            parts.Add("Profil " + m.Profile);
        }

        if (m.FormatVersion is not null)
        {
            parts.Add("Version " + m.FormatVersion);
        }

        return parts.Count == 0 ? "Alle Formate" : string.Join(" · ", parts);
    }
}
