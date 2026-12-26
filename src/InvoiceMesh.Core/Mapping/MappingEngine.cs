using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using InvoiceMesh.Core.Extraction;
using InvoiceMesh.Core.Schemas;
using InvoiceMesh.Core.Semantics;

namespace InvoiceMesh.Core.Mapping;

/// <summary>What the mapping has to work with: the semantic model (after corrections), the raw fields and what the processing knows about the file.</summary>
public sealed class MappingInput
{
    public SemanticDocument Semantic { get; init; } = new();

    /// <summary>
    /// The numbers the items had before the deleted ones were taken out (<see cref="SemanticDocument.WithoutEmptyItems(out IReadOnlyDictionary{string, IReadOnlyList{int}})"/>), so that an item
    /// is known by the same place whatever is deleted before it. A list that is not in it has all of its items.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<int>> Places { get; init; } = new Dictionary<string, IReadOnlyList<int>>();

    public IReadOnlyList<SourceField> Raw { get; init; } = [];

    /// <summary>fileName, kind, syntax, standard, profile, version, method, receivedDate ...</summary>
    public IReadOnlyDictionary<string, string> Meta { get; init; } = new Dictionary<string, string>();
}

/// <summary>The state of one field after the mapping.</summary>
public enum FieldStatus
{
    /// <summary>A source had a value.</summary>
    Mapped,

    /// <summary>No source had one: the default of the rule or of the schema was used.</summary>
    Default,

    /// <summary>A person set the value by hand.</summary>
    Manual,

    /// <summary>The sources disagree; the value of the first was used.</summary>
    Conflict,

    /// <summary>The value does not fit the type of the field (or a transformation failed).</summary>
    Invalid,

    /// <summary>A rule exists but no source had a value, and there is no default.</summary>
    Missing,

    /// <summary>No rule fills this field.</summary>
    NotMapped,
}

/// <summary>One candidate source of a field: what it had and whether it was the one used.</summary>
public sealed record SourceCandidate(string Source, string? Value, bool Used);

/// <summary>
/// The outcome of one field (of one item in a repeating group): the value, where it came from, what was wrong. The items of a list inside a list are counted through the whole document;
/// <paramref name="OuterItem"/> says in which item of the outer list they lie, and <paramref name="Place"/> which item of the document an entry of a list stands for (see <see cref="ManualValue"/>).
/// </summary>
public sealed record FieldOutcome(
    string Target,
    string GroupLabel,
    string FieldLabel,
    int? Item,
    string? Value,
    FieldStatus Status,
    bool Required,
    string? Source,
    string? Message,
    IReadOnlyList<SourceCandidate> Candidates,
    IReadOnlyList<string> Applied,
    int? OuterItem = null,
    string? Place = null)
{
    /// <summary>"invoice.number" or "lines[2].quantity" (1-based like the pages).</summary>
    public string Address => Item is { } i ? Target.Replace(".", $"[{i}].", StringComparison.Ordinal) : Target;
}

/// <summary>A source value no rule used: shown so that nothing gets lost unnoticed. <paramref name="List"/> is the list of the document it belongs to ("BG-25"), empty for the document.</summary>
public sealed record UnusedSource(string Reference, string Label, string Value, string? List = null);

/// <summary>What the mapping did, for the preview, the comparison and the validation.</summary>
public sealed class MappingReport
{
    public List<FieldOutcome> Fields { get; } = [];

    public List<UnusedSource> Unused { get; } = [];

    /// <summary>Problems of the definition itself: rules for fields the schema does not have, unknown operations.</summary>
    public List<string> DefinitionProblems { get; } = [];

    /// <summary>The addresses of values set by hand that changed nothing: their field or their item is not there any more.</summary>
    public List<string> UnusedOverrides { get; } = [];

    public int Count(FieldStatus status) => Fields.Count(f => f.Status == status);

    public IEnumerable<FieldOutcome> MissingRequired => Fields.Where(f => f.Required && f.Value is null);
}

public sealed record NormalizationResult(JsonObject Data, MappingReport Report);

/// <summary>
/// Fills a user's schema from the sources by a mapping: for each field the first rule whose condition holds, its sources in order, its transformations,
/// the type of the field, the default. Every step is written down (<see cref="FieldOutcome"/>), so that the result can be traced back to the source.
/// The same code runs for the preview of a draft and for the processing: what the preview shows is what the processing will do.
/// </summary>
public static class MappingEngine
{
    /// <summary>The context a source reference is resolved in: the document, or one item of a collection (which may lie in an item of another one).</summary>
    /// <param name="List">The business group the item is from ("BG-25"); null for the document and for an item of a raw list.</param>
    /// <param name="Place">The place of the item in the document, which stays the same when another item is deleted: "BG-25[2]", or the path of its element.</param>
    private sealed record Context(SemanticItem? Item, string? RawPrefix, int? Index, Context? Outer = null, string? List = null, string? Place = null);

    /// <summary>What one run works with: the raw fields by their paths, the values set by hand, and the sources that were asked for.</summary>
    private sealed class Work(SchemaDefinition schema, MappingDefinition mapping, MappingInput input, IReadOnlyCollection<ManualValue> manual)
    {
        private readonly Dictionary<string, ManualValue> _manual = manual.GroupBy(m => m.Subject, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Last(), StringComparer.OrdinalIgnoreCase);

        private readonly HashSet<ManualValue> _applied = [];

        public SchemaDefinition Schema { get; } = schema;

        public MappingDefinition Mapping { get; } = mapping;

        public MappingInput Input { get; } = input;

        public RawFields Raw { get; } = new(input.Raw);

        /// <summary>The references of the rules, as "bt:BT-1", "BG-25:BT-153", "text:Kundennummer" and "xml:/Invoice/cbc:ID" (without indexes).</summary>
        public HashSet<string> Used { get; } = new(StringComparer.OrdinalIgnoreCase);

        public MappingReport Report { get; } = new();

        /// <summary>The value a person set for this field of this item. One that was stored without its item (before those were known) counts for the entry with its number.</summary>
        public ManualValue? ManualOf(string address, string? place)
        {
            var (own, byNumber) = (_manual.GetValueOrDefault(ManualValue.SubjectOf(address, place)), _manual.GetValueOrDefault(address));
            _applied.UnionWith(new[] { own, byNumber }.OfType<ManualValue>());
            return own ?? byNumber;
        }

        public IEnumerable<ManualValue> UnusedValues => _manual.Values.Where(m => !_applied.Contains(m));
    }

    /// <param name="manual">What a person set by hand. A value whose item or field is not there any more changes nothing and adds nothing; the report names it.</param>
    public static NormalizationResult Run(SchemaDefinition schema, MappingDefinition mapping, MappingInput input, IReadOnlyCollection<ManualValue>? manual = null)
    {
        var run = new Work(schema, mapping, input, manual ?? []);
        run.Report.DefinitionProblems.AddRange(MappingCheck.Problems(schema, mapping).Select(p => p.Text));
        var data = new JsonObject();
        foreach (var group in schema.Groups.Where(g => g.Parent is not { Length: > 0 }))
        {
            var context = new Context(null, null, null);
            data[group.Key] = group.Repeating ? List(run, group, Items(run, group, context)) : Item(run, group, group.Label, context, []);
        }

        run.Report.UnusedOverrides.AddRange(run.UnusedValues.Select(m => m.Address));
        CollectUnused(run);
        return new NormalizationResult(data, run.Report);
    }

    private static JsonArray List(Work run, SchemaGroup group, List<Context> items)
    {
        // The lists inside this list count through the whole document; which of their items lie in which item of this one is known before the fields are filled.
        var inner = run.Schema.ChildrenOf(group).Where(c => c.Repeating).Select(child =>
        {
            var number = 0;
            return (Child: child, Items: items.Select(outer => Items(run, child, outer).Select(i => i with { Index = ++number }).ToList()).ToList());
        }).ToList();

        var array = new JsonArray();
        for (var i = 0; i < items.Count; i++)
        {
            var at = i;
            array.Add(Item(run, group, group.Label, items[i], [.. inner.Select(l => (l.Child, l.Items[at]))]));
        }

        return array;
    }

    private static JsonObject Item(Work run, SchemaGroup group, string label, Context context, List<(SchemaGroup Child, List<Context> Items)> inner)
    {
        var item = new JsonObject();
        foreach (var field in group.Fields)
        {
            item[field.Key] = MapField(run, group, label, field, context);
        }

        foreach (var (child, items) in inner)
        {
            item[child.Key] = new JsonArray([.. items.Select(i => Item(run, child, $"{child.Label} ({group.Label} {context.Index})", i, []))]);
        }

        return item;
    }

    /// <summary>The place of an item in the document as it was read, "BG-25[2]" or "BG-25[2]/BG-27[1]": the number it has there and not the one among the items that are left.</summary>
    private static string PlaceOf(Work run, string? outer, string list, int index)
    {
        var path = outer is null ? list : $"{outer}/{list}";
        return $"{path}[{(run.Input.Places.TryGetValue(path, out var places) && index < places.Count ? places[index] : index) + 1}]";
    }

    /// <summary>The items of the list a group is filled from; for a list inside a list, those of the item it lies in.</summary>
    private static List<Context> Items(Work run, SchemaGroup group, Context outer)
    {
        if (run.Mapping.CollectionOf(group.Key) is not { } source)
        {
            return [];
        }

        var inside = group.Parent is { Length: > 0 };
        if (source.StartsWith("bg:", StringComparison.OrdinalIgnoreCase))
        {
            var id = source[3..];
            return SemanticCatalog.Group(id)?.Parent is not null
                ? [.. (outer.Item?.Items(id) ?? []).Select((item, i) => new Context(item, item.Origin, i + 1, outer, id, PlaceOf(run, outer.Place, id, i)))]
                : inside ? [] : [.. run.Input.Semantic.Items(id).Select((item, i) => new Context(item, item.Origin, i + 1, List: id, Place: PlaceOf(run, null, id, i)))];
        }

        if (source.StartsWith("xml:", StringComparison.OrdinalIgnoreCase))
        {
            var path = source[4..].TrimEnd('/');
            if (!path.StartsWith('/'))
            {
                path = outer.RawPrefix is null ? string.Empty : $"{outer.RawPrefix}/{path}";
            }

            // An item of a raw list has no business terms of its own: bt: finds nothing in it rather than the terms of the document.
            return path.Length == 0 ? [] : [.. run.Raw.Elements(path).Where(e => !inside || (outer.RawPrefix is not null && e.StartsWith(outer.RawPrefix + "/", StringComparison.Ordinal)))
                .Select((e, i) => new Context(new SemanticItem(), e, i + 1, inside ? outer : null, Place: e))];
        }

        return [];
    }

    private static JsonNode? MapField(Work run, SchemaGroup group, string groupLabel, SchemaField field, Context context)
    {
        var target = SchemaDefinition.Target(group.Key, field.Key);
        var candidates = new List<SourceCandidate>();
        var applied = new List<string>();
        var rule = run.Mapping.RulesFor(target).FirstOrDefault(r => r.Condition is null || Holds(run, r.Condition, context));
        string? value = null;
        string? source = null;
        string? message = null;
        var notation = Notation.Unknown;
        var status = FieldStatus.NotMapped;

        if (rule is not null)
        {
            var values = new List<(string Source, string Value, Notation Notation)>();
            foreach (var reference in rule.Sources)
            {
                var (v, n) = Resolve(run, reference, context);
                candidates.Add(new SourceCandidate(reference, v, false));
                if (!string.IsNullOrWhiteSpace(v))
                {
                    values.Add((reference, v, n));
                }
            }

            if (values.Count > 0)
            {
                var joined = rule.Combine == CombineMode.Concat;
                value = joined ? string.Join(rule.Separator ?? " ", values.Select(v => v.Value.Trim())) : values[0].Value;
                source = joined ? string.Join(" + ", values.Select(v => v.Source)) : values[0].Source;
                notation = joined && values.Count > 1 ? Notation.Unknown : values[0].Notation;
                MarkUsed(candidates, joined ? values.Select(v => v.Source) : [values[0].Source]);
                status = FieldStatus.Mapped;
                if (!joined && !rule.IgnoreDifferences && Disagree(values, rule, field))
                {
                    status = FieldStatus.Conflict;
                    message = $"Die Quellen sind sich nicht einig: {string.Join(" / ", values.Where(v => !IsFixed(v.Source)).Select(v => $"{SourceName.Of(v.Source)}: „{v.Value}“"))}. Verwendet wurde die erste.";
                }
            }

            foreach (var step in rule.Transforms)
            {
                var before = value;
                value = Transforms.Apply(value, step, ref notation, out var error);
                if (error is not null)
                {
                    status = FieldStatus.Invalid;
                    message = error;
                }
                else if (!string.Equals(before, value, StringComparison.Ordinal))
                {
                    applied.Add(Transforms.Describe(step));
                }
            }

            if (string.IsNullOrWhiteSpace(value))
            {
                value = null;
                if (rule.DefaultValue is { Length: > 0 } ruleDefault)
                {
                    (value, status, source, notation) = (ruleDefault, FieldStatus.Default, "Standardwert der Regel", Notation.German);
                }
                else if (status != FieldStatus.Invalid)
                {
                    status = FieldStatus.Missing;
                }
            }
        }

        if (value is null && field.DefaultValue is { Length: > 0 } schemaDefault)
        {
            (value, status, source, notation) = (schemaDefault, FieldStatus.Default, "Standardwert des Schemas", Notation.German);
        }

        // A value set by hand wins over everything; the candidates still show what the sources had.
        var address = context.Index is { } index ? $"{group.Key}[{index}].{field.Key}" : target;
        if (run.ManualOf(address, context.Place) is { } manual)
        {
            (value, status, source, message, notation) = (string.IsNullOrWhiteSpace(manual.Value) ? null : manual.Value, FieldStatus.Manual, "Manuelle Korrektur", null, Notation.Plain);
        }

        JsonNode? node = null;
        if (value is not null)
        {
            if (FieldValues.TryConvert(field, value, notation, out var typed, out var typeError))
            {
                node = typed;
                value = FieldValues.AsText(typed);
            }
            else
            {
                message = status == FieldStatus.Invalid ? message ?? typeError : typeError;
                status = FieldStatus.Invalid;
            }
        }

        if (value is null && field.Required && status is FieldStatus.NotMapped or FieldStatus.Missing)
        {
            message ??= status == FieldStatus.NotMapped ? "Pflichtfeld: es ist nicht festgelegt, woher der Wert kommt." : "Pflichtfeld: der Beleg hat dafür keinen Wert.";
        }

        // A transformation that failed left its value behind; it is shown, but it is no result.
        run.Report.Fields.Add(new FieldOutcome(target, groupLabel, field.Label, context.Index, value, status, field.Required, source, message, candidates, applied, context.Outer?.Index, context.Place));
        return status == FieldStatus.Invalid ? null : node;
    }

    private static void MarkUsed(List<SourceCandidate> candidates, IEnumerable<string> sources)
    {
        var set = sources.ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < candidates.Count; i++)
        {
            if (set.Contains(candidates[i].Source))
            {
                candidates[i] = candidates[i] with { Used = true };
            }
        }
    }

    private static bool IsFixed(string source) => source.StartsWith("const:", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether the sources say different things: compared is what would end up in the field, so that "60.00" and "60,00 EUR", or "de 811" and "DE811" after the same change, agree.
    /// A fixed value at the end of the list is what holds when nothing else has a value, not a second opinion.
    /// </summary>
    private static bool Disagree(List<(string Source, string Value, Notation Notation)> values, MappingRule rule, SchemaField field)
    {
        return values.Where(v => !IsFixed(v.Source)).Select(v => Result(v.Value, v.Notation)).Distinct(StringComparer.Ordinal).Skip(1).Any();

        string Result(string text, Notation notation)
        {
            string? value = text;
            foreach (var step in rule.Transforms)
            {
                value = Transforms.Apply(value, step, ref notation, out _);
            }

            if (value is null || !FieldValues.TryConvert(field, value, notation, out var typed, out _))
            {
                return SameText(value ?? string.Empty);
            }

            return typed is JsonValue v && v.TryGetValue<decimal>(out var number) ? number.ToString("0.############################", CultureInfo.InvariantCulture) : SameText(FieldValues.AsText(typed) ?? string.Empty);
        }
    }

    private static string SameText(string value) => Regex.Replace(value.Trim(), @"\s+", " ").ToUpperInvariant();

    private static bool Holds(Work run, RuleCondition condition, Context context)
    {
        var (found, notation) = Resolve(run, condition.Source, context, countAsUsed: false);
        var value = (found ?? string.Empty).Trim();
        var expected = (condition.Value ?? string.Empty).Trim();
        return condition.Operator switch
        {
            ConditionOperator.Equals => Same(condition.Source, value, notation, expected),
            ConditionOperator.NotEquals => !Same(condition.Source, value, notation, expected),
            ConditionOperator.Contains => value.Contains(expected, StringComparison.OrdinalIgnoreCase),
            ConditionOperator.StartsWith => value.StartsWith(expected, StringComparison.OrdinalIgnoreCase),
            ConditionOperator.Matches => SafeMatch(value, expected),
            ConditionOperator.IsEmpty => value.Length == 0,
            _ => value.Length > 0,
        };
    }

    /// <summary>
    /// An amount is the same however it is written ("100" and "100,00"), a date too; the number of an invoice is a text, and "0815" is not "815". What InvoiceMesh writes about a file may
    /// be compared with the word the pages show for it.
    /// </summary>
    private static bool Same(string source, string value, Notation notation, string expected)
    {
        if (string.Equals(value, expected, StringComparison.OrdinalIgnoreCase) || (value.Length > 0 && string.Equals(SourceName.ValueOf(source, value), expected, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return SourceName.TypeOf(source) switch
        {
            SemanticType.Amount or SemanticType.UnitPrice or SemanticType.Quantity or SemanticType.Percent
                => WrittenNumber.TryRead(value, notation, out var a, out _) && WrittenNumber.TryRead(expected, Notation.German, out var b, out _) && a == b,
            SemanticType.Date => WrittenDate.TryRead(value, notation, out var c, out _) && WrittenDate.TryRead(expected, Notation.German, out var d, out _) && c == d,
            _ => false,
        };
    }

    private static bool SafeMatch(string value, string pattern)
    {
        try
        {
            return Regex.IsMatch(value, pattern, RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(200));
        }
        catch (Exception ex) when (ex is ArgumentException or RegexMatchTimeoutException)
        {
            return false;
        }
    }

    /// <summary>The value of a source reference in a context (see <see cref="MappingRule"/> for the forms), and who wrote it.</summary>
    private static (string? Value, Notation Notation) Resolve(Work run, string reference, Context context, bool countAsUsed = true)
    {
        var colon = reference.IndexOf(':', StringComparison.Ordinal);
        if (colon <= 0)
        {
            return (null, Notation.Unknown);
        }

        var key = reference[(colon + 1)..];
        switch (reference[..colon].ToLowerInvariant())
        {
            case "bt":
                // A term of the item, of the item it lies in, or of the document: the catalog knows where a term belongs.
                for (var at = context; at?.Item is not null; at = at.Outer)
                {
                    // What the item could say and does not is empty: the amount of the line around it, or the bank of the first account, would be the wrong one.
                    var own = at.Item.Get(key);
                    if (own is not null || (at.List is { } list && SemanticCatalog.FieldsOf(list).Any(f => string.Equals(f.Id, key, StringComparison.OrdinalIgnoreCase))))
                    {
                        Use($"{at.List}:{key}");
                        return (own, NotationOf(key));
                    }
                }

                var home = SemanticCatalog.Field(key)?.Group;
                Use($"{home ?? "bt"}:{key}");
                return (home is not null || (context.Item is not null && SemanticCatalog.Field(key) is null) ? null : run.Input.Semantic.Get(key), NotationOf(key));

            case "head":
                Use("bt:" + key);
                return (run.Input.Semantic.Get(key), NotationOf(key));

            case "xml":
                if (PathOf(key, context) is not { } path)
                {
                    return (null, Notation.Plain);
                }

                Use("xml:" + SourceField.StripIndexes(path));
                return (run.Raw.Value(path), Notation.Plain);

            case "text":
                Use("text:" + key);
                return (run.Input.Raw.FirstOrDefault(f => string.Equals(f.Path, reference, StringComparison.OrdinalIgnoreCase))?.Value, Notation.Unknown);

            case "meta":
                return (string.Equals(key, "index", StringComparison.OrdinalIgnoreCase) ? context.Index?.ToString(CultureInfo.InvariantCulture) : run.Input.Meta.GetValueOrDefault(key), Notation.Plain);

            case "const":
                return (key, Notation.German);

            default:
                return (null, Notation.Unknown);
        }

        void Use(string name)
        {
            if (countAsUsed)
            {
                run.Used.Add(name);
            }
        }
    }

    // The readers write numbers and dates in the fixed form; a text of the invoice is what a person wrote.
    private static Notation NotationOf(string term) => SourceName.TypeOf("bt:" + term) is SemanticType.Amount or SemanticType.UnitPrice or SemanticType.Quantity or SemanticType.Percent or SemanticType.Date
        ? Notation.Plain : Notation.Unknown;

    /// <summary>The full path of a raw reference: from the root, or from the element of the item ("." is the element itself, ".." the one it lies in).</summary>
    private static string? PathOf(string path, Context context)
    {
        if (path.StartsWith('/'))
        {
            return path;
        }

        if (context.RawPrefix is not { } prefix)
        {
            return null;
        }

        while (path.StartsWith("../", StringComparison.Ordinal) && prefix.LastIndexOf('/') is > 0 and var cut)
        {
            (prefix, path) = (prefix[..cut], path[3..]);
        }

        return path == "." ? prefix : $"{prefix}/{path}";
    }

    /// <summary>Everything the document says that no rule asked for: the terms, the lines "Label: Wert" of a text, and the elements of an XML that no term stands for.</summary>
    private static void CollectUnused(Work run)
    {
        var semantic = run.Input.Semantic;
        foreach (var (id, value) in semantic.Fields.OrderBy(f => f.Key, StringComparer.Ordinal).Where(f => !run.Used.Contains("bt:" + f.Key)))
        {
            run.Report.Unused.Add(new UnusedSource("bt:" + id, SourceName.Of("bt:" + id), value.Value));
        }

        AddUnusedItems(run, semantic.Groups);
        foreach (var option in SourceCatalog.Raw(run.Input).Where(o => !run.Used.Contains(o.Reference)))
        {
            run.Report.Unused.Add(new UnusedSource(option.Reference, option.Label, option.Sample ?? string.Empty));
        }
    }

    /// <summary>The groups and those inside of their items: the allowances of the lines are lost as easily as the lines.</summary>
    private static void AddUnusedItems(Work run, IEnumerable<KeyValuePair<string, List<SemanticItem>>> groups)
    {
        foreach (var (group, items) in groups)
        {
            var ids = items.SelectMany(i => i.Fields.Keys).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal);
            foreach (var id in ids.Where(id => !run.Used.Contains($"{group}:{id}")))
            {
                var sample = items.Select(i => i.Get(id)).FirstOrDefault(v => v is not null) ?? string.Empty;
                run.Report.Unused.Add(new UnusedSource("bt:" + id, SourceName.InList(id, group), items.Count > 1 ? $"{sample} (von {items.Count})" : sample, group));
            }

            AddUnusedItems(run, items.SelectMany(i => i.Groups ?? []).GroupBy(g => g.Key, StringComparer.OrdinalIgnoreCase).Select(g => KeyValuePair.Create(g.Key, g.SelectMany(x => x.Value).ToList())));
        }
    }
}
