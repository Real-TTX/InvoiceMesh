using System.Globalization;
using System.Text.Json.Serialization;
using InvoiceMesh.Core.Xml;

namespace InvoiceMesh.Core.Semantics;

/// <summary>
/// How sure the reader is of a value. Values of structured data (UBL, CII) are <see cref="High"/>; values read from the text of a PDF or a scan are
/// <see cref="Medium"/> when a label stood right before them and <see cref="Low"/> when they were guessed from their position or shape.
/// Anything below <see cref="High"/> is shown as "unsicher" and asks for a look.
/// </summary>
public enum Confidence
{
    Low = 1,
    Medium = 2,
    High = 3,
}

/// <summary>One value of the semantic model, always as text in a fixed form: dates <c>yyyy-MM-dd</c>, numbers invariant (<c>1234.5</c>).</summary>
/// <param name="Source">Where it came from: an XML path, "Text Zeile 12", "Korrektur".</param>
public sealed record SemanticValue(string Value, Confidence Confidence = Confidence.High, string? Source = null);

/// <summary>An amount between the totals of a paper invoice that the reader could not give a meaning: the reason why the totals do not add up, when they do not.</summary>
/// <param name="Line">The line of the text ("Text Zeile 12").</param>
public sealed record UnassignedAmount(int Line, string Words, decimal Amount);

/// <summary>One item of a repeating business group: a line (BG-25), a row of the VAT breakdown (BG-23), an allowance (BG-20), an attachment (BG-24).</summary>
public sealed class SemanticItem
{
    public Dictionary<string, SemanticValue> Fields { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What repeats inside the item: the allowances (BG-27) and attributes (BG-32) of a line. Null when there is nothing, so that the stored form stays small.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, List<SemanticItem>>? Groups { get; set; }

    /// <summary>The XML path of the element the item was read from ("/Invoice/cac:InvoiceLine[2]"), for the provenance of its values.</summary>
    public string? Origin { get; init; }

    public string? Get(string id) => Fields.TryGetValue(id, out var v) ? v.Value : null;

    public decimal? Decimal(string id) => SemanticDocument.ParseDecimal(Get(id));

    public IReadOnlyList<SemanticItem> Items(string groupId) => Groups?.FirstOrDefault(g => string.Equals(g.Key, groupId, StringComparison.OrdinalIgnoreCase)).Value ?? [];

    public List<SemanticItem> EnsureGroup(string groupId)
    {
        Groups ??= new Dictionary<string, List<SemanticItem>>(StringComparer.OrdinalIgnoreCase);
        return Groups.TryGetValue(groupId, out var list) ? list : Groups[groupId] = [];
    }

    public void Set(string id, string? value, Confidence confidence = Confidence.High, string? source = null)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            Fields.Remove(id);
            return;
        }

        Fields[id] = new SemanticValue(XmlText.Clean(value).Trim(), confidence, source);
    }

    /// <summary>The value under the rest of a key: "BT-129", or "BG-27[1]/BT-136" for one of the groups inside.</summary>
    internal SemanticValue? Lookup(string key)
        => !SemanticDocument.TryParseItemKey(key, out var group, out var index, out var field) ? Fields.GetValueOrDefault(key)
            : Items(group) is var items && index < items.Count ? items[index].Lookup(field) : null;

    internal void Put(string key, string? value, Confidence confidence, string? source)
    {
        if (!SemanticDocument.TryParseItemKey(key, out var group, out var index, out var field))
        {
            Set(key, value, confidence, source);
            return;
        }

        var items = EnsureGroup(group);
        while (items.Count <= index)
        {
            items.Add(new SemanticItem());
        }

        items[index].Put(field, value, confidence, source);
    }

    /// <summary>All values of the item and of the groups inside, with their keys below <paramref name="prefix"/>.</summary>
    public IEnumerable<(string Key, SemanticValue Value)> All(string prefix)
        => Fields.Select(f => ($"{prefix}/{f.Key}", f.Value))
            .Concat((Groups ?? []).SelectMany(g => g.Value.SelectMany((item, i) => item.All($"{prefix}/{g.Key}[{i + 1}]"))));

    public SemanticItem Clone() => new()
    {
        Fields = new Dictionary<string, SemanticValue>(Fields, StringComparer.OrdinalIgnoreCase),
        Groups = Groups?.ToDictionary(g => g.Key, g => g.Value.Select(i => i.Clone()).ToList(), StringComparer.OrdinalIgnoreCase),
        Origin = Origin,
    };
}

/// <summary>
/// The invoice in the semantic model of EN 16931, independent of its syntax: business terms (<c>BT-1</c> ... <c>BT-165</c>) of the document and items of
/// the repeating groups (<c>BG-25</c> lines, <c>BG-23</c> VAT breakdown, <c>BG-20</c> allowances, <c>BG-21</c> charges, <c>BG-24</c> attachments ...), some of which
/// have groups inside (<c>BG-27</c>, the allowances of a line). Every reader writes it, the rules check it,
/// the XRechnung writers read it. The user's schema is a different thing: it is filled from this model (and from the raw fields) by a mapping.
/// </summary>
public sealed class SemanticDocument
{
    public Dictionary<string, SemanticValue> Fields { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    public Dictionary<string, List<SemanticItem>> Groups { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What the reader of a text could not assign; null when there is nothing. No value of the invoice, only a hint for the person who looks for the difference.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<UnassignedAmount>? Unassigned { get; set; }

    public string? Get(string id) => Fields.TryGetValue(id, out var v) ? v.Value : null;

    public SemanticValue? Value(string id) => Fields.GetValueOrDefault(id);

    public bool Has(string id) => Fields.ContainsKey(id);

    public decimal? Decimal(string id) => ParseDecimal(Get(id));

    public DateOnly? Date(string id) => ParseDate(Get(id));

    public IReadOnlyList<SemanticItem> Items(string groupId) => Groups.TryGetValue(groupId, out var list) ? list : [];

    public List<SemanticItem> EnsureGroup(string groupId)
    {
        if (!Groups.TryGetValue(groupId, out var list))
        {
            list = [];
            Groups[groupId] = list;
        }

        return list;
    }

    public void Set(string id, string? value, Confidence confidence = Confidence.High, string? source = null)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            Fields.Remove(id);
            return;
        }

        Fields[id] = new SemanticValue(XmlText.Clean(value).Trim(), confidence, source);
    }

    /// <summary>All values with the key they are under ("BT-1", "BG-25[2]/BT-129", "BG-25[2]/BG-27[1]/BT-136").</summary>
    public IEnumerable<(string Key, SemanticValue Value)> All()
        => Fields.Select(f => (f.Key, f.Value)).Concat(Groups.SelectMany(g => g.Value.SelectMany((item, i) => item.All($"{g.Key}[{i + 1}]"))));

    /// <summary>All values below <see cref="Confidence.High"/>, with their keys.</summary>
    public IEnumerable<(string Key, SemanticValue Value)> Uncertain() => All().Where(v => v.Value.Confidence < Confidence.High);

    /// <summary>The values that were guessed or that the evidence contradicts (<see cref="Confidence.Low"/>): a person has to look at them.</summary>
    public IEnumerable<(string Key, SemanticValue Value)> Unsure() => Uncertain().Where(v => v.Value.Confidence == Confidence.Low);

    /// <summary>The key of a value inside an item: "BG-25[2]/BT-129" (the index counts from 1, like XPath).</summary>
    public static string ItemKey(string group, int index, string field) => $"{group}[{index + 1}]/{field}";

    /// <summary>Reads a key of <see cref="ItemKey"/>; false for a key of the document level. For a group inside an item the field is a key again ("BG-27[1]/BT-136").</summary>
    public static bool TryParseItemKey(string key, out string group, out int index, out string field)
    {
        group = field = string.Empty;
        index = -1;
        var open = key.IndexOf('[', StringComparison.Ordinal);
        var close = key.IndexOf("]/", StringComparison.Ordinal);
        if (open <= 0 || close < open || !int.TryParse(key[(open + 1)..close], NumberStyles.None, CultureInfo.InvariantCulture, out var n) || n < 1)
        {
            return false;
        }

        group = key[..open];
        index = n - 1;
        field = key[(close + 2)..];
        return field.Length > 0;
    }

    /// <summary>The value under a key of the document level or of an item.</summary>
    public SemanticValue? Lookup(string key)
    {
        if (TryParseItemKey(key, out var group, out var index, out var field))
        {
            var items = Items(group);
            return index < items.Count ? items[index].Lookup(field) : null;
        }

        return Value(key);
    }

    /// <summary>Sets a value under a key of the document level or of an item; an item that is not there yet is added (a correction may add a line).</summary>
    public void Put(string key, string? value, Confidence confidence, string? source)
    {
        if (TryParseItemKey(key, out var group, out var index, out var field))
        {
            var items = EnsureGroup(group);
            while (items.Count <= index)
            {
                items.Add(new SemanticItem());
            }

            items[index].Put(field, value, confidence, source);
            return;
        }

        Set(key, value, confidence, source);
    }

    public SemanticDocument Clone() => new()
    {
        Fields = new Dictionary<string, SemanticValue>(Fields, StringComparer.OrdinalIgnoreCase),
        Groups = Groups.ToDictionary(g => g.Key, g => g.Value.Select(i => i.Clone()).ToList(), StringComparer.OrdinalIgnoreCase),
        Unassigned = Unassigned,
    };

    /// <summary>
    /// The document without the items a person emptied: a deleted line keeps its place in the corrected model (the keys of the other lines stay what they are), but it is no line
    /// any more for the rules, the mapping and the outputs. <paramref name="places"/> says for every group ("BG-25", and inside a line "BG-25[2]/BG-27") which place each
    /// remaining item had.
    /// </summary>
    public SemanticDocument WithoutEmptyItems(out IReadOnlyDictionary<string, IReadOnlyList<int>> places)
    {
        var kept = new Dictionary<string, IReadOnlyList<int>>(StringComparer.OrdinalIgnoreCase);
        var groups = Remaining(Groups, "", kept, out var changed);
        places = kept;
        return changed ? new SemanticDocument { Fields = Fields, Groups = groups, Unassigned = Unassigned } : this;
    }

    private static Dictionary<string, List<SemanticItem>> Remaining(Dictionary<string, List<SemanticItem>> groups, string prefix, Dictionary<string, IReadOnlyList<int>> kept, out bool changed)
    {
        changed = false;
        var result = new Dictionary<string, List<SemanticItem>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, items) in groups)
        {
            int[] indexes = [.. Enumerable.Range(0, items.Count).Where(i => items[i].Fields.Count > 0)];
            kept[prefix + id] = indexes;
            changed |= indexes.Length != items.Count;
            var remaining = new List<SemanticItem>(indexes.Length);
            foreach (var i in indexes)
            {
                var item = items[i];
                if (item.Groups is { Count: > 0 } inner)
                {
                    var innerRemaining = Remaining(inner, $"{prefix}{id}[{i + 1}]/", kept, out var innerChanged);
                    changed |= innerChanged;
                    item = innerChanged ? new SemanticItem { Fields = item.Fields, Groups = innerRemaining, Origin = item.Origin } : item;
                }

                remaining.Add(item);
            }

            result[id] = remaining;
        }

        return result;
    }

    /// <summary>The key a value of the document without its empty items has in the document it came from.</summary>
    public static string InPlace(string key, IReadOnlyDictionary<string, IReadOnlyList<int>> places)
    {
        var prefix = "";
        var rest = key;
        while (TryParseItemKey(rest, out var group, out var index, out var field))
        {
            if (!places.TryGetValue(prefix + group, out var kept) || index >= kept.Count)
            {
                return prefix + rest;
            }

            prefix += $"{group}[{kept[index] + 1}]/";
            rest = field;
        }

        return prefix + rest;
    }

    /// <summary>The same document without its empty items.</summary>
    public SemanticDocument WithoutEmptyItems() => WithoutEmptyItems(out _);

    /// <summary>A number of the model. Only its own form counts: "1.234,56" or "1,234.56" is no number here, and no part of the program may take it for one.</summary>
    public static decimal? ParseDecimal(string? text)
        => decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var d) ? d : null;

    public static DateOnly? ParseDate(string? text)
        => DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    public static string Format(decimal value) => value.ToString("0.############", CultureInfo.InvariantCulture);

    public static string Format(DateOnly value) => value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
