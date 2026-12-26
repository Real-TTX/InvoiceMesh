using System.Text.RegularExpressions;

namespace InvoiceMesh.Core.Schemas;

/// <summary>The data types a field of a user's schema can have.</summary>
public enum FieldType
{
    Text,
    Integer,
    Decimal,
    Money,
    Percent,
    Date,
    Boolean,
    Code,
    Email,
}

/// <summary>A field (a column) of a user's schema.</summary>
public sealed class SchemaField
{
    /// <summary>The technical name: the key in JSON, the column in CSV, the element in XML. Letters, digits and underscores, starting with a letter.</summary>
    public string Key { get; set; } = "";

    public string Label { get; set; } = "";

    public FieldType Type { get; set; } = FieldType.Text;

    public bool Required { get; set; }

    /// <summary>The value when the mapping finds none. It is written as a default, never as a found value.</summary>
    public string? DefaultValue { get; set; }

    public string? Description { get; set; }

    /// <summary>For a code: the values it may take (empty: any).</summary>
    public List<string> AllowedValues { get; set; } = [];
}

/// <summary>
/// A group of fields: the invoice, a party, the totals; or a repeating group (<see cref="Repeating"/>) such as the lines or the VAT breakdown, which
/// becomes a list of objects in JSON, repeated elements in XML and, in CSV, one row per item when the export says so.
/// </summary>
public sealed class SchemaGroup
{
    public string Key { get; set; } = "";

    public string Label { get; set; } = "";

    public string? Description { get; set; }

    public bool Repeating { get; set; }

    /// <summary>The key of the list this list lies in: the allowances of a line lie in the lines. Empty for everything else.</summary>
    public string? Parent { get; set; }

    public List<SchemaField> Fields { get; set; } = [];
}

/// <summary>
/// The target schema a user defines: groups of fields in an order, with types, required fields and defaults. It is versioned outside of this class: a
/// version holds one definition and never changes once it is active.
/// </summary>
public sealed partial class SchemaDefinition
{
    public List<SchemaGroup> Groups { get; set; } = [];

    /// <summary>The technical names that changed since the version before (see <see cref="KeyRenames"/>).</summary>
    public List<KeyRename> Renames { get; set; } = [];

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_]{0,63}$")]
    private static partial Regex KeyRegex();

    public static bool IsValidKey(string? key) => key is not null && KeyRegex().IsMatch(key);

    /// <summary>The address of a field in mappings and overrides: "invoice.number".</summary>
    public static string Target(string group, string field) => $"{group}.{field}";

    public SchemaGroup? Group(string key) => Groups.FirstOrDefault(g => string.Equals(g.Key, key, StringComparison.OrdinalIgnoreCase));

    public (SchemaGroup Group, SchemaField Field)? Find(string target)
    {
        var dot = target.IndexOf('.', StringComparison.Ordinal);
        if (dot <= 0)
        {
            return null;
        }

        var group = Group(target[..dot]);
        var field = group?.Fields.FirstOrDefault(f => string.Equals(f.Key, target[(dot + 1)..], StringComparison.OrdinalIgnoreCase));
        return group is null || field is null ? null : (group, field);
    }

    /// <summary>The lists inside a list.</summary>
    public IEnumerable<SchemaGroup> ChildrenOf(SchemaGroup group) => Groups.Where(g => g.Parent is { Length: > 0 } p && string.Equals(p, group.Key, StringComparison.OrdinalIgnoreCase));

    /// <summary>"Rechnung: Rechnungsnummer" for "invoice.number"; the technical name itself when the schema has no such field.</summary>
    public string LabelOf(string target) => Find(target) is { } f ? $"{f.Group.Label}: {f.Field.Label}" : Group(target)?.Label ?? target;

    [GeneratedRegex(@"^(?<group>[^\[.]+)\[(?<item>\d+)\]\.(?<field>.+)$")]
    private static partial Regex ItemAddress();

    /// <summary>The field an address is about, without the number of the item: "lines.quantity" for "lines[2].quantity".</summary>
    public static string TargetOf(string address) => ItemAddress().Match(address) is { Success: true } m ? Target(m.Groups["group"].Value, m.Groups["field"].Value) : address;

    /// <summary>"Positionen 2: Menge" for the address "lines[2].quantity" of a value; null when the schema has no such field.</summary>
    public string? NameOf(string address)
    {
        var item = ItemAddress().Match(address);
        return Find(item.Success ? Target(item.Groups["group"].Value, item.Groups["field"].Value) : address) is not { } f ? null
            : item.Success ? $"{f.Group.Label} {item.Groups["item"].Value}: {f.Field.Label}"
            : $"{f.Group.Label}: {f.Field.Label}";
    }

    public IEnumerable<(SchemaGroup Group, SchemaField Field)> AllFields() => Groups.SelectMany(g => g.Fields.Select(f => (g, f)));

    /// <summary>What is wrong with a definition, in words; empty when it can be saved.</summary>
    public List<string> Problems()
    {
        var problems = new List<string>();
        if (Groups.Count == 0)
        {
            problems.Add("Die Feldliste hat noch keine Gruppe.");
        }
        else if (Groups.All(g => g.Fields.Count == 0))
        {
            problems.Add("Die Feldliste hat noch kein Feld.");
        }

        foreach (var duplicate in Groups.GroupBy(g => g.Key, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
        {
            problems.Add($"Den technischen Namen „{duplicate.Key}“ haben mehrere Gruppen.");
        }

        foreach (var group in Groups)
        {
            var label = group.Label.Length > 0 ? group.Label : group.Key;
            if (!IsValidKey(group.Key))
            {
                problems.Add($"Der technische Name „{group.Key}“ der Gruppe „{label}“ ist ungültig (Buchstaben, Ziffern, Unterstrich; zuerst ein Buchstabe).");
            }

            if (group.Parent is { Length: > 0 } parent && (!group.Repeating || Group(parent) is not { Repeating: true } outer || outer.Parent is { Length: > 0 } || outer == group))
            {
                problems.Add($"Die Liste „{label}“ kann nicht in „{Group(parent)?.Label ?? parent}“ liegen.");
            }

            foreach (var duplicate in group.Fields.Select(f => f.Key).Concat(ChildrenOf(group).Select(c => c.Key)).GroupBy(k => k, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            {
                problems.Add($"In der Gruppe „{label}“ kommt der technische Name „{duplicate.Key}“ mehrfach vor.");
            }

            foreach (var field in group.Fields)
            {
                var name = field.Label.Length > 0 ? field.Label : field.Key;
                if (!IsValidKey(field.Key))
                {
                    problems.Add($"Der technische Name „{field.Key}“ des Felds „{name}“ ist ungültig (Buchstaben, Ziffern, Unterstrich; zuerst ein Buchstabe).");
                }

                if (field.DefaultValue is { Length: > 0 } standard && !FieldValues.TryConvert(field, standard, out _, out var message))
                {
                    problems.Add($"Der Standardwert von „{name}“ passt nicht: {message}");
                }
            }
        }

        return problems;
    }

    /// <summary>
    /// Fills the gaps of a definition that came from a file: a list that is null or an entry that is null. Whatever is still wrong after that is found by <see cref="Problems"/>.
    /// </summary>
    public SchemaDefinition Repair()
    {
        Renames = [];
        Groups = [.. (Groups ?? []).Where(g => g is not null)];
        foreach (var group in Groups)
        {
            group.Key = group.Key?.Trim() ?? "";
            group.Label = string.IsNullOrWhiteSpace(group.Label) ? group.Key : group.Label.Trim();
            group.Fields = [.. (group.Fields ?? []).Where(f => f is not null)];
            foreach (var field in group.Fields)
            {
                field.Key = field.Key?.Trim() ?? "";
                field.Label = string.IsNullOrWhiteSpace(field.Label) ? field.Key : field.Label.Trim();
                field.AllowedValues = [.. (field.AllowedValues ?? []).Where(v => !string.IsNullOrWhiteSpace(v))];
            }
        }

        return this;
    }

    public SchemaDefinition Clone() => Core.CoreJson.Deserialize<SchemaDefinition>(Core.CoreJson.Serialize(this));
}
