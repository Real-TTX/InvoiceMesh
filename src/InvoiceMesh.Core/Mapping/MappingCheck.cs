using System.Text.RegularExpressions;
using InvoiceMesh.Core.Schemas;
using InvoiceMesh.Core.Semantics;

namespace InvoiceMesh.Core.Mapping;

public enum MappingProblemKind
{
    /// <summary>A rule or a list for something the schema does not have: it can only be removed.</summary>
    Orphan,

    /// <summary>A rule that can never do what it says.</summary>
    Mistake,
}

/// <summary>Something that is wrong with the definition itself, whatever document comes: what, and the field or group it belongs to.</summary>
public sealed record MappingProblem(MappingProblemKind Kind, string Target, string Text);

/// <summary>Finds what is wrong with a mapping before a document shows it: rules nobody reaches, sources that do not exist, lists without a source.</summary>
public static class MappingCheck
{
    public static List<MappingProblem> Problems(SchemaDefinition schema, MappingDefinition mapping)
    {
        var problems = new List<MappingProblem>();
        foreach (var target in mapping.Rules.Where(r => schema.Find(r.Target) is null).Select(r => r.Target).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            problems.Add(new MappingProblem(MappingProblemKind.Orphan, target, $"Für „{target}“ ist eine Quelle festgelegt, aber das Feld gibt es nicht."));
        }

        foreach (var list in mapping.Collections.Where(c => schema.Group(c.Group) is not { Repeating: true }))
        {
            problems.Add(new MappingProblem(MappingProblemKind.Orphan, list.Group, $"Für „{schema.Group(list.Group)?.Label ?? list.Group}“ ist eine Liste festgelegt, aber die Gruppe ist keine Liste."));
        }

        foreach (var group in schema.Groups.Where(g => g.Repeating))
        {
            CheckList(schema, mapping, group, problems);
        }

        foreach (var rules in mapping.Rules.Where(r => schema.Find(r.Target) is not null).GroupBy(r => r.Target, StringComparer.OrdinalIgnoreCase))
        {
            var (group, _) = schema.Find(rules.Key)!.Value;
            var label = schema.LabelOf(rules.Key);
            var isCovered = false;
            foreach (var rule in rules)
            {
                foreach (var problem in OfRule(schema, mapping, group, rule))
                {
                    problems.Add(new MappingProblem(MappingProblemKind.Mistake, rules.Key, $"{label}: {problem}"));
                }

                if (isCovered)
                {
                    problems.Add(new MappingProblem(MappingProblemKind.Mistake, rules.Key, $"{label}: eine Quelle wirkt nie, weil davor eine ohne Bedingung steht."));
                }

                isCovered |= rule.Condition is null;
            }
        }

        return problems;
    }

    private static void CheckList(SchemaDefinition schema, MappingDefinition mapping, SchemaGroup group, List<MappingProblem> problems)
    {
        void Add(string text) => problems.Add(new MappingProblem(MappingProblemKind.Mistake, group.Key, text));

        var outer = group.Parent is { Length: > 0 } parent ? mapping.CollectionOf(parent) : null;
        if (mapping.CollectionOf(group.Key) is not { } source)
        {
            if (mapping.Rules.Any(r => r.Target.StartsWith(group.Key + ".", StringComparison.OrdinalIgnoreCase)))
            {
                Add($"Die Liste „{group.Label}“ bleibt leer: es ist nicht festgelegt, woher ihre Einträge kommen.");
            }

            return;
        }

        var (kind, id) = SourceName.Split(source);
        var inner = kind == "bg" ? InnerLists.List(id) : null;
        if (kind is not ("bg" or "xml") || (kind == "bg" && SemanticCatalog.Group(id) is null && inner is null) || (kind == "xml" && !IsPath(id)))
        {
            Add($"Die Liste „{group.Label}“ bleibt leer: „{source}“ gibt es nicht.");
        }
        else if (group.Parent is not { Length: > 0 } ? inner is not null || (kind == "xml" && !id.StartsWith('/')) : inner is not null ? !string.Equals("bg:" + inner.Parent, outer, StringComparison.OrdinalIgnoreCase) : kind == "bg")
        {
            Add($"Die Liste „{group.Label}“ bleibt leer: „{SourceName.List(source)}“ gibt es an dieser Stelle nicht.");
        }
    }

    private static IEnumerable<string> OfRule(SchemaDefinition schema, MappingDefinition mapping, SchemaGroup group, MappingRule rule)
    {
        if (rule.Sources.Count == 0 && string.IsNullOrEmpty(rule.DefaultValue))
        {
            yield return "es ist keine Quelle gewählt.";
        }

        foreach (var source in rule.Sources.Select(s => OfSource(schema, mapping, group, s)).OfType<string>())
        {
            yield return source;
        }

        foreach (var step in rule.Transforms.Select(Transforms.Problem).OfType<string>())
        {
            yield return step;
        }

        if (rule.DefaultValue is { Length: > 0 } standard && schema.Find(rule.Target)?.Field is { } field && !FieldValues.TryConvert(field, standard, out _, out var message))
        {
            yield return $"der Wert für „wenn leer“ passt nicht zum Feld. {message}";
        }

        if (rule.Condition is { } condition)
        {
            if (OfSource(schema, mapping, group, condition.Source) is { } problem)
            {
                yield return $"Bedingung: {problem}";
            }

            if (condition.Operator == ConditionOperator.Matches && !IsRegex(condition.Value))
            {
                yield return $"Bedingung: „{condition.Value}“ ist kein gültiger regulärer Ausdruck.";
            }
        }
    }

    /// <summary>What is wrong with one source at the place it is used, in words; null when it can have a value there.</summary>
    private static string? OfSource(SchemaDefinition schema, MappingDefinition mapping, SchemaGroup group, string source)
    {
        var (kind, id) = SourceName.Split(source);
        switch (kind)
        {
            case "bt":
                var list = SemanticCatalog.Field(id)?.Group ?? InnerLists.Term(id)?.List.Id;
                if (SemanticCatalog.Field(id) is null && list is null)
                {
                    return $"die Quelle „{id}“ gibt es nicht.";
                }

                // A term of a list has a value only in a group filled from that list, or in a list inside it.
                for (var at = group; list is not null && at is { Repeating: true }; at = at.Parent is { Length: > 0 } p ? schema.Group(p) : null)
                {
                    if (string.Equals(mapping.CollectionOf(at.Key), "bg:" + list, StringComparison.OrdinalIgnoreCase))
                    {
                        return null;
                    }
                }

                return list is null || (group.Repeating && mapping.CollectionOf(group.Key) is null) ? null : $"„{SourceName.Of(source)}“ gibt es nur in der Liste „{SourceName.List(list)}“.";
            case "head":
                return SemanticCatalog.Field(id) is { Group: null } ? null : $"die Quelle „{id}“ gibt es nicht.";
            case "meta":
                return SourceName.MetaNames.ContainsKey(id) ? null : $"die Quelle „{id}“ gibt es nicht.";
            case "xml":
                return !IsPath(id) ? $"„{id}“ ist kein Pfad." : !id.StartsWith('/') && !group.Repeating ? $"der Pfad „{id}“ muss mit / beginnen." : null;
            case "text" or "const" when id.Length > 0:
                return null;
            default:
                return source.Length == 0 ? "es ist keine Quelle gewählt." : $"die Quelle „{source}“ gibt es nicht.";
        }
    }

    // A path of names with, at most, the number of an element: "/Invoice/cac:InvoiceLine[2]/cbc:ID".
    private static bool IsPath(string path) => path == "." || Regex.IsMatch(path, @"^/?(?:\.\./)*@?[\w.\-]+(?::[\w.\-]+)?(?:\[\d+\])?(?:/@?[\w.\-]+(?::[\w.\-]+)?(?:\[\d+\])?)*/?$");

    private static bool IsRegex(string? pattern)
    {
        try
        {
            _ = new Regex(pattern ?? string.Empty);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
