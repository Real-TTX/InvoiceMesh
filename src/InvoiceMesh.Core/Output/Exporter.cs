using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml;
using System.Xml.Linq;
using InvoiceMesh.Core.Schemas;

namespace InvoiceMesh.Core.Output;

public enum ExportFormat
{
    Json,
    Csv,
    Xml,
}

public enum CsvLayout
{
    /// <summary>One row per invoice; repeating groups are left out.</summary>
    InvoicePerRow,

    /// <summary>One row per item of <see cref="ExportOptions.RowGroup"/>, the invoice's fields repeated on every row.</summary>
    ItemPerRow,
}

/// <summary>How the text of a CSV file is stored.</summary>
public enum CsvEncoding
{
    /// <summary>UTF-8 with the mark at its start that Excel needs to show umlauts.</summary>
    Utf8Bom,

    Utf8,

    /// <summary>What older programs read; a character it does not know becomes a question mark.</summary>
    Windows1252,
}

public enum CsvDates
{
    /// <summary>2026-12-31</summary>
    Iso,

    /// <summary>31.12.2026</summary>
    German,
}

/// <summary>Whether a recipient gets a document for the first time or again, because its data were changed after the delivery.</summary>
public enum ExportChange
{
    New,
    Changed,
}

/// <summary>The configuration of an export: format, the groups and fields it holds, and the details of each format.</summary>
public sealed class ExportOptions
{
    public ExportFormat Format { get; set; } = ExportFormat.Json;

    /// <summary>The groups to export (keys); empty: all.</summary>
    public List<string> Groups { get; set; } = [];

    /// <summary>Single fields left out ("seller.phone").</summary>
    public List<string> Exclude { get; set; } = [];

    /// <summary>
    /// The fields in the order the user gave them ("invoice.number", "seller.name", "lines.netAmount"). Empty: every field of the schema in its order, also those
    /// that are added to the schema later (then <see cref="Groups"/> and <see cref="Exclude"/> count).
    /// </summary>
    public List<string> Columns { get; set; } = [];

    public string CsvDelimiter { get; set; } = ";";

    public CsvEncoding CsvEncoding { get; set; } = CsvEncoding.Utf8Bom;

    public CsvDates CsvDates { get; set; } = CsvDates.Iso;

    /// <summary>Text that a spreadsheet would run as a formula gets an apostrophe in front.</summary>
    public bool CsvExcelSafe { get; set; } = true;

    /// <summary>"." or ","; numbers are written with it in CSV.</summary>
    public string CsvDecimalSeparator { get; set; } = ",";

    public CsvLayout CsvLayout { get; set; } = CsvLayout.InvoicePerRow;

    /// <summary>The repeating group that makes the rows in <see cref="CsvLayout.ItemPerRow"/> ("lines").</summary>
    public string? RowGroup { get; set; } = "lines";

    /// <summary>Column heads are the labels ("Rechnung: Rechnungsnummer") instead of the keys ("invoice.number").</summary>
    public bool CsvLabels { get; set; }

    public string XmlRoot { get; set; } = "Invoices";

    public string XmlInvoice { get; set; } = "Invoice";

    public string XmlItem { get; set; } = "Item";

    public bool JsonIndented { get; set; } = true;

    /// <summary>Every document says whether it is new or changed (<see cref="ExportRecord.Change"/>): the planned exports of what is new and changed switch it on.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool MarkChanges { get; set; }
}

/// <summary>One invoice to export: its id in InvoiceMesh and its data in the schema.</summary>
public sealed record ExportRecord(long Id, string? Reference, JsonObject Data, ExportChange Change = ExportChange.New);

/// <summary>The start of a CSV file as cells, for a preview: the heads, the first rows and how many rows the whole file has.</summary>
public sealed record ExportTable(IReadOnlyList<string> Head, IReadOnlyList<IReadOnlyList<string>> Rows, int RowCount);

/// <summary>Writes normalized data in the form an export configuration describes. All three formats come from the same records and the same schema.</summary>
public static class Exporter
{
    private sealed record Column(SchemaGroup Group, SchemaField Field);

    private static readonly JsonSerializerOptions Compact = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static readonly JsonSerializerOptions Indented = new(Compact) { WriteIndented = true };

    public static (byte[] Bytes, string ContentType, string Extension) Write(IReadOnlyList<ExportRecord> records, SchemaDefinition schema, ExportOptions options)
    {
        var columns = Columns(schema, options);
        return options.Format switch
        {
            ExportFormat.Csv => (Csv(records, columns, options), $"text/csv; charset={(options.CsvEncoding == CsvEncoding.Windows1252 ? "windows-1252" : "utf-8")}", "csv"),
            ExportFormat.Xml => (Xml(records, columns, options), "application/xml", "xml"),
            _ => (Json(records, columns, options), "application/json", "json"),
        };
    }

    /// <summary>The first rows of the CSV file these records make, as cells.</summary>
    public static ExportTable Table(IReadOnlyList<ExportRecord> records, SchemaDefinition schema, ExportOptions options, int rows)
    {
        var columns = CsvColumns(Columns(schema, options), options, out var rowGroup);
        return new ExportTable(Head(columns, options), [.. Rows(records, columns, rowGroup, options).Take(rows)], RowCount(records, rowGroup));
    }

    /// <summary>The fields an export holds, in its order.</summary>
    public static IReadOnlyList<string> Fields(SchemaDefinition schema, ExportOptions options)
        => [.. Columns(schema, options).Select(c => SchemaDefinition.Target(c.Group.Key, c.Field.Key))];

    /// <summary>
    /// What a recipient of this export gets of a document, as a hash: it changes when a value the export holds changes, and not when the data were only made
    /// again. Fields without a value do not count, so a new field of the schema that is still empty changes nothing.
    /// </summary>
    public static string Fingerprint(JsonObject data, SchemaDefinition schema, ExportOptions options)
    {
        var sb = new StringBuilder();
        foreach (var c in Columns(schema, options).OrderBy(c => c.Group.Key, StringComparer.Ordinal).ThenBy(c => c.Field.Key, StringComparer.Ordinal))
        {
            var items = c.Group.Repeating ? (data[c.Group.Key] as JsonArray ?? []).OfType<JsonObject>().ToList() : data[c.Group.Key] is JsonObject one ? [one] : [];
            for (var i = 0; i < items.Count; i++)
            {
                if (items[i][c.Field.Key] is { } value)
                {
                    sb.Append(c.Group.Key).Append('[').Append(i).Append("].").Append(c.Field.Key).Append('=').Append(value.ToJsonString(Compact)).Append('\n');
                }
            }
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()))).ToLowerInvariant();
    }

    private static List<Column> Columns(SchemaDefinition schema, ExportOptions o)
    {
        if (o.Columns.Count > 0)
        {
            // A field that is not in the schema any more is left out.
            return [.. o.Columns.Distinct(StringComparer.OrdinalIgnoreCase).Select(schema.Find).Where(c => c is not null).Select(c => new Column(c!.Value.Group, c.Value.Field))];
        }

        return
        [
            .. schema.AllFields()
                .Where(c => o.Groups.Count == 0 || o.Groups.Contains(c.Group.Key, StringComparer.OrdinalIgnoreCase))
                .Where(c => !o.Exclude.Contains(SchemaDefinition.Target(c.Group.Key, c.Field.Key), StringComparer.OrdinalIgnoreCase))
                .Select(c => new Column(c.Group, c.Field)),
        ];
    }

    /// <summary>The columns by group, the groups in the order in which they first appear.</summary>
    private static List<(SchemaGroup Group, List<SchemaField> Fields)> Groups(List<Column> columns)
        => [.. columns.GroupBy(c => c.Group.Key, StringComparer.OrdinalIgnoreCase).Select(g => (g.First().Group, g.Select(c => c.Field).ToList()))];

    private static string Word(ExportChange change, bool german) => (change, german) switch
    {
        (ExportChange.Changed, true) => "geändert",
        (ExportChange.New, true) => "neu",
        (ExportChange.Changed, _) => "changed",
        _ => "new",
    };

    // ------------------------------------------------------------------------------------------------ JSON

    private static byte[] Json(IReadOnlyList<ExportRecord> records, List<Column> columns, ExportOptions o)
    {
        var groups = Groups(columns);
        var array = new JsonArray();
        foreach (var r in records)
        {
            var obj = new JsonObject { ["id"] = r.Id };
            if (o.MarkChanges)
            {
                obj["change"] = Word(r.Change, german: false);
            }

            foreach (var (g, fields) in groups)
            {
                if (g.Repeating)
                {
                    var items = new JsonArray();
                    foreach (var item in r.Data[g.Key] as JsonArray ?? [])
                    {
                        items.Add(Pick(item as JsonObject, fields));
                    }

                    obj[g.Key] = items;
                }
                else
                {
                    obj[g.Key] = Pick(r.Data[g.Key] as JsonObject, fields);
                }
            }

            array.Add(obj);
        }

        return Encoding.UTF8.GetBytes(array.ToJsonString(o.JsonIndented ? Indented : Compact));
    }

    private static JsonObject Pick(JsonObject? source, List<SchemaField> fields)
    {
        var obj = new JsonObject();
        foreach (var f in fields)
        {
            obj[f.Key] = source?[f.Key]?.DeepClone();
        }

        return obj;
    }

    // ------------------------------------------------------------------------------------------------ CSV

    /// <summary>The columns of the CSV file: a repeating group is only in it when its items make the rows.</summary>
    private static List<Column> CsvColumns(List<Column> columns, ExportOptions o, out SchemaGroup? rowGroup)
    {
        var rows = o.CsvLayout == CsvLayout.ItemPerRow ? columns.FirstOrDefault(c => c.Group.Repeating && string.Equals(c.Group.Key, o.RowGroup, StringComparison.OrdinalIgnoreCase))?.Group : null;
        rowGroup = rows;
        var used = columns.Where(c => !c.Group.Repeating || c.Group == rows);
        return o.Columns.Count > 0 ? [.. used] : [.. used.OrderBy(c => c.Group.Repeating)];
    }

    private static List<string> Head(List<Column> columns, ExportOptions o)
    {
        var head = new List<string> { "id" };
        head.AddRange(columns.Select(c => o.CsvLabels ? $"{c.Group.Label}: {c.Field.Label}" : SchemaDefinition.Target(c.Group.Key, c.Field.Key)));
        if (o.MarkChanges)
        {
            // The last column, so that the places of the others stay the same.
            head.Add(o.CsvLabels ? "Änderung" : "change");
        }

        return head;
    }

    private static int RowCount(IReadOnlyList<ExportRecord> records, SchemaGroup? rowGroup)
        => rowGroup is null ? records.Count : records.Sum(r => Math.Max(1, (r.Data[rowGroup.Key] as JsonArray)?.OfType<JsonObject>().Count() ?? 0));

    private static IEnumerable<List<string>> Rows(IReadOnlyList<ExportRecord> records, List<Column> columns, SchemaGroup? rowGroup, ExportOptions o)
    {
        foreach (var r in records)
        {
            var items = rowGroup is null ? [] : (r.Data[rowGroup.Key] as JsonArray ?? []).OfType<JsonObject>().ToList();
            for (var i = 0; i < Math.Max(1, items.Count); i++)
            {
                var item = i < items.Count ? items[i] : null;
                var row = new List<string> { r.Id.ToString(CultureInfo.InvariantCulture) };
                row.AddRange(columns.Select(c => Value(FieldValues.AsText((c.Group.Repeating ? item : r.Data[c.Group.Key] as JsonObject)?[c.Field.Key]), c.Field, o)));
                if (o.MarkChanges)
                {
                    row.Add(Word(r.Change, o.CsvLabels));
                }

                yield return row;
            }
        }
    }

    private static byte[] Csv(IReadOnlyList<ExportRecord> records, List<Column> all, ExportOptions o)
    {
        var columns = CsvColumns(all, o, out var rowGroup);
        var sb = new StringBuilder();
        foreach (var row in Rows(records, columns, rowGroup, o).Prepend(Head(columns, o)))
        {
            // The line ends of RFC 4180, on every system.
            sb.AppendJoin(o.CsvDelimiter, row.Select(cell => Quoted(cell, o))).Append("\r\n");
        }

        return o.CsvEncoding switch
        {
            CsvEncoding.Windows1252 => CodePagesEncodingProvider.Instance.GetEncoding(1252)!.GetBytes(sb.ToString()),
            CsvEncoding.Utf8 => Encoding.UTF8.GetBytes(sb.ToString()),
            _ => [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(sb.ToString())],
        };
    }

    /// <summary>The text of a cell: numbers and dates the way the export writes them, text made harmless for a spreadsheet.</summary>
    private static string Value(string? value, SchemaField field, ExportOptions o)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        if (field.Type is FieldType.Decimal or FieldType.Money or FieldType.Percent or FieldType.Integer)
        {
            return o.CsvDecimalSeparator == "," ? value.Replace('.', ',') : value;
        }

        if (field.Type == FieldType.Date && o.CsvDates == CsvDates.German && DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            return date.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
        }

        var text = XmlText.Clean(value);
        return o.CsvExcelSafe && CouldRun(text) ? "'" + text : text;
    }

    /// <summary>Would a spreadsheet take this text for a formula? A telephone number ("+49 30 123-45") and a negative number begin like one and cannot do anything.</summary>
    private static bool CouldRun(string text)
        => text.Length > 0 && text[0] is '=' or '+' or '-' or '@' or '\t' or '\r' && !(text[0] is '+' or '-' && text.Skip(1).All(c => char.IsAsciiDigit(c) || c is ' ' or '(' or ')' or '/' or '-' or '.'));

    private static string Quoted(string value, ExportOptions o)
        => value.Contains(o.CsvDelimiter, StringComparison.Ordinal) || value.AsSpan().ContainsAny('"', '\n', '\r')
            ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\""
            : value;

    // ------------------------------------------------------------------------------------------------ XML

    private static byte[] Xml(IReadOnlyList<ExportRecord> records, List<Column> columns, ExportOptions o)
    {
        var groups = Groups(columns);
        var root = new XElement(Name(o.XmlRoot, "Invoices"));
        foreach (var r in records)
        {
            var invoice = new XElement(Name(o.XmlInvoice, "Invoice"), new XAttribute("id", r.Id));
            if (o.MarkChanges)
            {
                invoice.Add(new XAttribute("change", Word(r.Change, german: false)));
            }

            foreach (var (g, fields) in groups)
            {
                if (g.Repeating)
                {
                    invoice.Add(new XElement(Name(g.Key, "group"), (r.Data[g.Key] as JsonArray ?? []).OfType<JsonObject>().Select(it => new XElement(Name(o.XmlItem, "Item"), Elements(it, fields)))));
                }
                else
                {
                    invoice.Add(new XElement(Name(g.Key, "group"), Elements(r.Data[g.Key] as JsonObject, fields)));
                }
            }

            root.Add(invoice);
        }

        using var stream = new MemoryStream();
        using (var writer = XmlWriter.Create(stream, new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = true }))
        {
            new XDocument(new XDeclaration("1.0", "UTF-8", null), root).Save(writer);
        }

        return stream.ToArray();
    }

    private static IEnumerable<XElement> Elements(JsonObject? source, List<SchemaField> fields)
        => fields.Select(f => FieldValues.AsText(source?[f.Key]) is { } v ? new XElement(Name(f.Key, "field"), XmlText.Clean(v)) : new XElement(Name(f.Key, "field")));

    private static XName Name(string candidate, string fallback)
    {
        try
        {
            return XmlConvert.VerifyNCName(candidate);
        }
        catch (XmlException)
        {
            return fallback;
        }
    }
}
