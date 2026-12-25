using InvoiceMesh.Core.Schemas;

namespace InvoiceMesh.Core.Output;

/// <summary>A field in the choice of an export: its key ("group.field"), its name for a person and whether the export holds it.</summary>
public sealed record ExportColumn(string Key, string Label, string Group, bool Chosen);

/// <summary>The one ordered list with checks in which a person chooses the fields of an export, and back to the options.</summary>
public static class ExportColumns
{
    /// <summary>All fields of the schema: the chosen ones first, in the order of the export, then the others in the order of the schema.</summary>
    public static IReadOnlyList<ExportColumn> Of(SchemaDefinition schema, ExportOptions options)
    {
        var fields = schema.AllFields().ToDictionary(x => $"{x.Group.Key}.{x.Field.Key}", x => (x.Field.Label, Group: x.Group.Label));
        var chosen = Exporter.Fields(schema, options);
        // Without a choice of a person everything stands where the schema has it: a field that was left out is not moved to the end.
        var order = options.Columns.Count == 0 ? [.. fields.Keys] : chosen.Concat(fields.Keys.Except(chosen)).ToList();
        var holds = chosen.ToHashSet(StringComparer.Ordinal);
        return [.. order.Select(k => new ExportColumn(k, fields[k].Label, fields[k].Group, holds.Contains(k)))];
    }

    /// <summary>
    /// The list of the options for the fields a person ticked, in their order. All of them in the order of the schema is "everything" (an empty list): then a
    /// field that is added to the schema later comes along by itself.
    /// </summary>
    public static List<string> From(SchemaDefinition schema, IEnumerable<string> ticked)
    {
        var all = schema.AllFields().Select(x => $"{x.Group.Key}.{x.Field.Key}").ToList();
        var chosen = ticked.Where(all.Contains).Distinct(StringComparer.Ordinal).ToList();
        return chosen.SequenceEqual(all) ? [] : chosen;
    }

    /// <summary>The labels of the lists whose chosen fields a CSV file cannot hold: its rows are the entries of one list at most.</summary>
    public static IReadOnlyList<string> LeftOut(SchemaDefinition schema, ExportOptions options)
    {
        if (options.Format != ExportFormat.Csv)
        {
            return [];
        }

        var rows = options.CsvLayout == CsvLayout.ItemPerRow ? options.RowGroup : null;
        var chosen = Of(schema, options).Where(c => c.Chosen).Select(c => c.Key[..c.Key.IndexOf('.', StringComparison.Ordinal)]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. schema.Groups.Where(g => g.Repeating && !string.Equals(g.Key, rows, StringComparison.OrdinalIgnoreCase) && chosen.Contains(g.Key)).Select(g => g.Label)];
    }
}
