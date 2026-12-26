using InvoiceMesh.Core.Schemas;
using InvoiceMesh.Core.Semantics;

namespace InvoiceMesh.Core.Mapping;

/// <summary>
/// Which values of the document a field of the user is made of. A field that shows exactly one value as it is has no truth of its own: whoever corrects it corrects the document, so the page,
/// the list, the XRechnung and every export say the same. Only a field that is computed, joined or translated can be set for itself.
/// </summary>
public sealed class FieldSources
{
    /// <summary>Steps that write a value more tidily and do not make another one of it: "DE 811 907 980" and "DE811907980" are the same number.</summary>
    private static readonly HashSet<string> Tidying = new(StringComparer.OrdinalIgnoreCase) { "trim", "collapse", "upper", "lower", "compact" };

    private readonly SchemaDefinition _schema;
    private readonly MappingDefinition _mapping;
    private readonly SemanticDocument _effective;
    private readonly IReadOnlyDictionary<string, IReadOnlyList<int>> _places;
    private readonly Dictionary<string, IReadOnlyList<string>> _items = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="document">The document after the corrections, with the places of its deleted items: the keys returned here are keys in it.</param>
    public FieldSources(SchemaDefinition schema, MappingDefinition mapping, SemanticDocument document)
    {
        _schema = schema;
        _mapping = mapping;
        _effective = document.WithoutEmptyItems(out _places);
    }

    /// <summary>
    /// The key of the one value a field shows ("BT-1", "BG-25[2]/BT-129"); null when the field is made in another way: joined, translated, a fixed text, a raw element of the XML, or set by hand.
    /// A field without a value belongs to its first source, so that a person fills the gap of the document and not only that of the list.
    /// </summary>
    public string? Only(FieldOutcome field)
    {
        if (field.Status is FieldStatus.Manual or FieldStatus.NotMapped || RuleOf(field) is not { } rule || rule.Transforms.Any(t => !Tidying.Contains(t.Op))
            || (rule.Combine == CombineMode.Concat && rule.Sources.Count > 1))
        {
            return null;
        }

        var used = field.Candidates.FirstOrDefault(c => c.Used) ?? field.Candidates.FirstOrDefault();
        return used is null ? null : KeyOf(used.Source, field);
    }

    /// <summary>The keys of all values that can decide what a field shows: a correction of one of them makes a value set by hand out of date.</summary>
    public IReadOnlyList<string> All(FieldOutcome field)
    {
        var sources = new List<string>();
        var isJoined = RuleOf(field) is { Combine: CombineMode.Concat };
        foreach (var candidate in field.Candidates)
        {
            sources.Add(candidate.Source);
            if (!isJoined && !string.IsNullOrWhiteSpace(candidate.Value))
            {
                break; // the alternatives behind the first value do not count
            }
        }

        return [.. sources.Select(s => KeyOf(s, field)).OfType<string>()];
    }

    /// <summary>The rule that made the field: of several with conditions the one whose sources were asked.</summary>
    private MappingRule? RuleOf(FieldOutcome field)
        => _mapping.RulesFor(field.Target).FirstOrDefault(r => r.Sources.SequenceEqual(field.Candidates.Select(c => c.Source), StringComparer.OrdinalIgnoreCase));

    private string? KeyOf(string source, FieldOutcome field)
    {
        var colon = source.IndexOf(':', StringComparison.Ordinal);
        var term = source[(colon + 1)..];
        switch (colon <= 0 ? "" : source[..colon].ToLowerInvariant())
        {
            case "head":
                return SemanticCatalog.Field(term) is { Group: null } ? term : null;

            case "bt":
                // The same way the mapping looks for it: in the item, in the item around it, then in the document.
                for (var item = ItemOf(field); item is not null; item = OuterOf(item))
                {
                    if (_effective.Lookup($"{item}/{term}") is not null || SemanticCatalog.FieldsOf(GroupOf(item)).Any(f => string.Equals(f.Id, term, StringComparison.OrdinalIgnoreCase)))
                    {
                        return SemanticDocument.InPlace($"{item}/{term}", _places);
                    }
                }

                return SemanticCatalog.Field(term) is { Group: null } ? term : null;

            default:
                return null;
        }
    }

    /// <summary>The item of the document a field lies in ("BG-25[2]", "BG-25[2]/BG-27[1]"); null for a field of the document and for a list that is not one of the model.</summary>
    private string? ItemOf(FieldOutcome field)
        => field.Item is { } number && ItemsOf(field.Target.Split('.')[0]) is var items && number <= items.Count ? items[number - 1] : null;

    /// <summary>The items a list of the user is filled from, in the order the mapping counts them.</summary>
    private IReadOnlyList<string> ItemsOf(string group)
    {
        if (_items.TryGetValue(group, out var known))
        {
            return known;
        }

        var items = new List<string>();
        if (_mapping.CollectionOf(group) is { } source && source.StartsWith("bg:", StringComparison.OrdinalIgnoreCase))
        {
            var id = source[3..];
            if (SemanticCatalog.Group(id)?.Parent is null)
            {
                items.AddRange(Enumerable.Range(1, _effective.Items(id).Count).Select(n => $"{id}[{n}]"));
            }
            else if (_schema.Group(group)?.Parent is { Length: > 0 } parent)
            {
                // The list around it holds items of the document itself ("BG-25[2]"): a field list has lists in lists, and nothing deeper.
                foreach (var outer in ItemsOf(parent).Where(o => !o.Contains('/', StringComparison.Ordinal)))
                {
                    items.AddRange(Enumerable.Range(1, _effective.Items(GroupOf(outer))[NumberOf(outer) - 1].Items(id).Count).Select(n => $"{outer}/{id}[{n}]"));
                }
            }
        }

        return _items[group] = items;
    }

    private static string? OuterOf(string item) => item.LastIndexOf('/') is > 0 and var at ? item[..at] : null;

    private static string GroupOf(string item)
    {
        var last = item[(item.LastIndexOf('/') + 1)..];
        return last[..last.IndexOf('[', StringComparison.Ordinal)];
    }

    private static int NumberOf(string item) => int.Parse(item[(item.LastIndexOf('[') + 1)..^1], System.Globalization.CultureInfo.InvariantCulture);
}
