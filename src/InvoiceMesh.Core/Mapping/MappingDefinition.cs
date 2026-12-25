using InvoiceMesh.Core.Schemas;
using InvoiceMesh.Core.Semantics;

namespace InvoiceMesh.Core.Mapping;

/// <summary>How several sources of one rule become one value.</summary>
public enum CombineMode
{
    /// <summary>The first source that has a value (the order is the priority); the others are alternatives.</summary>
    First,

    /// <summary>All sources that have a value, joined with <see cref="MappingRule.Separator"/> (fields merged into one).</summary>
    Concat,
}

public enum ConditionOperator
{
    Equals,
    NotEquals,
    Contains,
    StartsWith,
    Matches,
    IsEmpty,
    IsNotEmpty,
}

/// <summary>A rule applies only when its condition holds, e.g. <c>meta:syntax</c> equals <c>CII</c>.</summary>
public sealed class RuleCondition
{
    public string Source { get; set; } = "";

    public ConditionOperator Operator { get; set; } = ConditionOperator.Equals;

    public string? Value { get; set; }
}

/// <summary>One step of a transformation (see <see cref="Transforms"/> for the operations and their arguments).</summary>
public sealed class TransformStep
{
    public string Op { get; set; } = "";

    public string? Arg { get; set; }

    public string? Arg2 { get; set; }
}

/// <summary>
/// How a field of the target schema gets its value. <see cref="Sources"/> are references in priority order:
/// <list type="bullet">
/// <item><c>bt:BT-1</c> a business term of EN 16931 (in a repeating group: of the item, e.g. <c>bt:BT-153</c>, or of the item it lies in)</item>
/// <item><c>head:BT-5</c> a business term of the document, from inside a repeating group</item>
/// <item><c>xml:/Invoice/cbc:ID</c> a raw XML path (in a repeating group relative to the item: <c>xml:cac:Item/cbc:Name</c>, <c>xml:../cbc:ID</c> for what lies above it, <c>xml:.</c> for the item itself)</item>
/// <item><c>text:Rechnungsnummer</c> a "Label: Wert" line of the text of a PDF or a scan</item>
/// <item><c>meta:syntax</c> what the processing knows (fileName, syntax, standard, profile, version, method, index)</item>
/// <item><c>const:EUR</c> a fixed value</item>
/// </list>
/// Several rules may target the same field: the first whose <see cref="Condition"/> holds is used.
/// </summary>
public sealed class MappingRule
{
    /// <summary>"group.field" of the target schema.</summary>
    public string Target { get; set; } = "";

    public List<string> Sources { get; set; } = [];

    public CombineMode Combine { get; set; } = CombineMode.First;

    public string? Separator { get; set; } = " ";

    public List<TransformStep> Transforms { get; set; } = [];

    public RuleCondition? Condition { get; set; }

    /// <summary>The value when no source has one (marked as a default, never as found).</summary>
    public string? DefaultValue { get; set; }

    /// <summary>Different values of the alternatives are expected (a legal and a trading name): they are not reported as a conflict.</summary>
    public bool IgnoreDifferences { get; set; }

    public string? Note { get; set; }
}

/// <summary>
/// Which collection of the source fills a repeating group of the schema: <c>bg:BG-25</c> (the lines) or a raw path (<c>xml:/Invoice/cac:InvoiceLine</c>); for a list inside a list
/// <c>bg:BG-27</c> (the allowances of the line, see <see cref="SemanticCatalog.NestedGroups"/>) or a path from the outer item (<c>xml:cac:AllowanceCharge</c>).
/// </summary>
public sealed class CollectionBinding
{
    public string Group { get; set; } = "";

    public string Source { get; set; } = "";
}

/// <summary>A mapping: the rules from the sources to one target schema. Versioned outside of this class, like the schema.</summary>
public sealed class MappingDefinition
{
    public List<CollectionBinding> Collections { get; set; } = [];

    public List<MappingRule> Rules { get; set; } = [];

    public IEnumerable<MappingRule> RulesFor(string target) => Rules.Where(r => string.Equals(r.Target, target, StringComparison.OrdinalIgnoreCase));

    public string? CollectionOf(string group) => Collections.FirstOrDefault(c => string.Equals(c.Group, group, StringComparison.OrdinalIgnoreCase))?.Source;

    /// <summary>
    /// The mapping after a change of the schema: rules and lists follow the new technical names, and what belongs to a field or a list that is gone goes with it.
    /// </summary>
    public MappingDefinition Follow(SchemaDefinition schema, IReadOnlyList<KeyRename> renames)
    {
        var next = Clone();
        foreach (var rule in next.Rules)
        {
            rule.Target = KeyRenames.Follow(renames, rule.Target);
        }

        foreach (var list in next.Collections)
        {
            list.Group = KeyRenames.Follow(renames, list.Group);
        }

        next.Rules.RemoveAll(r => schema.Find(r.Target) is null);
        next.Collections.RemoveAll(c => schema.Group(c.Group) is not { Repeating: true });
        return next;
    }

    /// <summary>
    /// Replaces the rules of a field. Those with a condition stand before the one without: it holds whenever no other does, and nothing behind it would ever be reached.
    /// </summary>
    public void SetRules(string target, IEnumerable<MappingRule> rules)
    {
        var at = Rules.FindIndex(r => string.Equals(r.Target, target, StringComparison.OrdinalIgnoreCase));
        Rules.RemoveAll(r => string.Equals(r.Target, target, StringComparison.OrdinalIgnoreCase));
        Rules.InsertRange(at < 0 ? Rules.Count : Math.Min(at, Rules.Count), rules.OrderBy(r => r.Condition is null ? 1 : 0));
    }

    /// <summary>Fills the gaps of a definition that came from a file: lists and entries that are null.</summary>
    public MappingDefinition Repair()
    {
        Collections = [.. (Collections ?? []).Where(c => !string.IsNullOrWhiteSpace(c?.Group) && !string.IsNullOrWhiteSpace(c.Source))];
        Rules = [.. (Rules ?? []).Where(r => !string.IsNullOrWhiteSpace(r?.Target))];
        foreach (var rule in Rules)
        {
            rule.Sources = [.. (rule.Sources ?? []).Where(s => !string.IsNullOrWhiteSpace(s))];
            rule.Transforms = [.. (rule.Transforms ?? []).Where(t => !string.IsNullOrWhiteSpace(t?.Op))];
            rule.Condition = string.IsNullOrWhiteSpace(rule.Condition?.Source) ? null : rule.Condition;
        }

        return this;
    }

    public MappingDefinition Clone() => CoreJson.Deserialize<MappingDefinition>(CoreJson.Serialize(this));
}
