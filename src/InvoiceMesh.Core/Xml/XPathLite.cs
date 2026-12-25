using System.Globalization;
using System.Xml.Linq;

namespace InvoiceMesh.Core.Xml;

/// <summary>
/// The small path language of the bindings: steps <c>cac:Party/cbc:Name</c> with the prefixes of <see cref="XmlNames"/>, a last step <c>@unitCode</c> for an
/// attribute, conditions per step (<c>cac:PartyTaxScheme[cac:TaxScheme/cbc:ID='VAT']</c>, <c>[@schemeID!='VA']</c>, <c>[cac:TaxSubtotal]</c> for "has one",
/// <c>[1]</c> for the first of its parent that is left), <c>.</c> for the element itself, alternatives separated by <c>|</c> (the first that finds something wins) and paths
/// added up with <c>+</c>. Enough for the bindings of EN 16931, and much easier to read than XPath with namespace managers.
/// </summary>
public static class XPathLite
{
    private sealed record Condition(string? Path, string? Value, bool IsNegated, int Position);

    private sealed record Step(XName? Name, string? Attribute, IReadOnlyList<Condition> Conditions);

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, IReadOnlyList<Step>> Parsed = new();

    /// <summary>The elements a path finds below <paramref name="context"/> (the first alternative that finds any).</summary>
    public static IReadOnlyList<XElement> Elements(XElement context, string path)
    {
        foreach (var alternative in path.Split('|'))
        {
            var found = alternative.Split('+').Select(Parse).Where(s => s.Count == 0 || s[^1].Attribute is null).SelectMany(s => Walk(context, s)).ToList();
            if (found.Count > 0)
            {
                return found;
            }
        }

        return [];
    }

    /// <summary>The elements without children and the attributes a path finds that have a text (the first alternative that finds any).</summary>
    public static IReadOnlyList<XObject> Leaves(XElement context, string path)
    {
        foreach (var alternative in path.Split('|'))
        {
            var found = new List<XObject>();
            foreach (var steps in alternative.Split('+').Select(Parse))
            {
                found.AddRange(steps.Count > 0 && steps[^1].Attribute is { } attribute
                    ? Walk(context, [.. steps.Take(steps.Count - 1)]).Select(e => e.Attribute(attribute)).OfType<XObject>().Where(a => TextOf(a).Length > 0)
                    : Walk(context, steps).Where(e => !e.HasElements && TextOf(e).Length > 0));
            }

            if (found.Count > 0)
            {
                return found;
            }
        }

        return [];
    }

    /// <summary>The trimmed text of a leaf.</summary>
    public static string TextOf(XObject leaf) => (leaf is XAttribute a ? a.Value : ((XElement)leaf).Value).Trim();

    /// <summary>The trimmed, non-empty texts a path finds: of elements, or of an attribute when the last step is one.</summary>
    public static IReadOnlyList<string> Values(XElement context, string path) => [.. Leaves(context, path).Select(TextOf)];

    public static string? Value(XElement context, string path) => Leaves(context, path) is { Count: > 0 } found ? TextOf(found[0]) : null;

    private static IEnumerable<XElement> Walk(XElement context, IReadOnlyList<Step> steps)
    {
        IEnumerable<XElement> current = [context];
        foreach (var step in steps.Where(s => s.Name is not null))
        {
            current = [.. current.SelectMany(e => Matching(e.Elements(step.Name), step.Conditions))];
        }

        return current;
    }

    private static IEnumerable<XElement> Matching(IEnumerable<XElement> elements, IReadOnlyList<Condition> conditions)
    {
        foreach (var condition in conditions)
        {
            elements = condition.Position > 0 ? elements.Skip(condition.Position - 1).Take(1) : elements.Where(e => Matches(e, condition));
        }

        return elements;
    }

    private static bool Matches(XElement element, Condition condition)
    {
        // [cac:TaxSubtotal]: the condition is that the child is there.
        if (condition.Value is null)
        {
            return Elements(element, condition.Path!).Count > 0 || Leaves(element, condition.Path!).Count > 0;
        }

        var hit = Values(element, condition.Path!).Any(v => IsSame(v, condition.Value));
        return condition.IsNegated ? !hit : hit;
    }

    /// <summary>A code in any case; a truth value also as "1" and "0", which is how XML Schema lets a program write it.</summary>
    private static bool IsSame(string value, string expected)
        => string.Equals(value, expected, StringComparison.OrdinalIgnoreCase) || expected == "true" && value == "1" || expected == "false" && value == "0";

    private static IReadOnlyList<Step> Parse(string path) => Parsed.Count > 2000 ? Read(path) : Parsed.GetOrAdd(path, Read);

    private static IReadOnlyList<Step> Read(string path)
    {
        var steps = new List<Step>();
        foreach (var raw in SplitSteps(path))
        {
            var text = raw.Trim();
            if (text.Length == 0 || text == ".")
            {
                continue;
            }

            if (text.StartsWith('@'))
            {
                steps.Add(new Step(null, text[1..], []));
                continue;
            }

            var conditions = new List<Condition>();
            var bracket = text.IndexOf('[', StringComparison.Ordinal);
            if (bracket > 0)
            {
                conditions.AddRange(text[(bracket + 1)..].TrimEnd(']').Split("][").Select(ReadCondition));
                text = text[..bracket];
            }

            steps.Add(new Step(Name(text), null, conditions));
        }

        return steps;
    }

    private static Condition ReadCondition(string condition)
    {
        if (int.TryParse(condition, NumberStyles.None, CultureInfo.InvariantCulture, out var position))
        {
            return new Condition(null, null, false, position);
        }

        var op = condition.IndexOf('=', StringComparison.Ordinal);
        if (op < 0)
        {
            return new Condition(condition.Trim(), null, false, 0);
        }

        var isNegated = op > 0 && condition[op - 1] == '!';
        return new Condition(condition[..(isNegated ? op - 1 : op)].Trim(), condition[(op + 1)..].Trim().Trim('\'', '"'), isNegated, 0);
    }

    /// <summary>Splits at '/' outside of a condition.</summary>
    private static IEnumerable<string> SplitSteps(string path)
    {
        var depth = 0;
        var start = 0;
        for (var i = 0; i < path.Length; i++)
        {
            switch (path[i])
            {
                case '[':
                    depth++;
                    break;
                case ']':
                    depth--;
                    break;
                case '/' when depth == 0:
                    yield return path[start..i];
                    start = i + 1;
                    break;
            }
        }

        yield return path[start..];
    }

    private static XName Name(string qualified)
    {
        var colon = qualified.IndexOf(':', StringComparison.Ordinal);
        if (colon < 0)
        {
            return XName.Get(qualified);
        }

        var prefix = qualified[..colon];
        var local = qualified[(colon + 1)..];
        return XmlNames.PrefixToNamespace.TryGetValue(prefix, out var ns) ? XName.Get(local, ns) : XName.Get(local);
    }
}
