using System.Collections.Concurrent;
using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace InvoiceMesh.Core.Xml.XPath;

/// <summary>The functions of XPath 2.0 the rules use, the type constructors (<c>xs:decimal(...)</c>) and those a rule file defines itself.</summary>
internal static class XPathFunctions
{
    private static readonly ConcurrentDictionary<string, Regex> Patterns = new();

    public static IReadOnlyList<object> Call(string name, IReadOnlyList<XPathNode> arguments, XPathContext c)
    {
        IReadOnlyList<object> Arg(int i) => i < arguments.Count ? arguments[i].Evaluate(c) : c.Item is { } item ? [item] : throw new XPathException("There is no context item.");
        string Text(int i) => XPathValues.Text(Arg(i));
        object? One(int i) => XPathValues.Single(Arg(i));
        name = name.StartsWith("fn:", StringComparison.Ordinal) ? name[3..] : name;

        if (name.StartsWith("xs:", StringComparison.Ordinal))
        {
            return One(0) is { } value ? [XPathValues.Cast(value, name)] : XPathValues.Empty;
        }

        switch (name)
        {
            case "true":
                return XPathValues.True;
            case "false":
                return XPathValues.False;
            case "not":
                return XPathValues.Of(!XPathValues.Boolean(Arg(0)));
            case "boolean":
                return XPathValues.Of(XPathValues.Boolean(Arg(0)));
            case "exists":
                return XPathValues.Of(Arg(0).Count > 0);
            case "empty":
                return XPathValues.Of(Arg(0).Count == 0);
            case "count":
                return [new BigInteger(Arg(0).Count)];
            case "last":
                return [new BigInteger(c.Size)];
            case "position":
                return [new BigInteger(c.Position)];
            case "string":
                return [One(0) is { } any ? XPathValues.StringOf(any) : ""];
            case "number":
                return [Number(One(0))];
            case "name" or "local-name":
                return [Arg(0) is [XObject node, ..] ? NameOf(node, name == "local-name") : ""];
            case "concat":
                return [string.Concat(arguments.Select((_, i) => One(i) is { } part ? XPathValues.StringOf(part) : ""))];
            case "string-join":
                return [string.Join(arguments.Count > 1 ? Text(1) : "", Arg(0).Select(XPathValues.StringOf))];
            case "string-length":
                return [new BigInteger(arguments.Count == 0 ? XPathValues.StringOf(Arg(0)[0]).Length : Text(0).Length)];
            case "normalize-space":
                return [XPathValues.NormalizeSpace(arguments.Count == 0 ? XPathValues.StringOf(Arg(0)[0]) : Text(0))];
            case "upper-case":
                return [Text(0).ToUpperInvariant()];
            case "lower-case":
                return [Text(0).ToLowerInvariant()];
            case "contains":
                return XPathValues.Of(Text(0).Contains(Text(1), StringComparison.Ordinal));
            case "starts-with":
                return XPathValues.Of(Text(0).StartsWith(Text(1), StringComparison.Ordinal));
            case "ends-with":
                return XPathValues.Of(Text(0).EndsWith(Text(1), StringComparison.Ordinal));
            case "substring-before":
                return [Text(0) is var before && before.IndexOf(Text(1), StringComparison.Ordinal) is > 0 and var b ? before[..b] : ""];
            case "substring-after":
                var (after, mark) = (Text(0), Text(1));
                return [after.IndexOf(mark, StringComparison.Ordinal) is >= 0 and var a ? after[(a + mark.Length)..] : ""];
            case "substring":
                return [Substring(Text(0), One(1), arguments.Count > 2 ? One(2) : null, arguments.Count > 2)];
            case "translate":
                return [Translate(Text(0), Text(1), Text(2))];
            case "replace":
                return [Pattern(Text(1)).Replace(Text(0), Text(2))];
            case "matches":
                return XPathValues.Of(Pattern(Text(1)).IsMatch(Text(0)));
            case "tokenize":
                return Text(0) is { Length: > 0 } text ? [.. Split(text, Pattern(Text(1)))] : XPathValues.Empty;
            case "string-to-codepoints":
                return [.. Text(0).EnumerateRunes().Select(r => (object)new BigInteger(r.Value))];
            case "codepoints-to-string":
                return [string.Concat(Arg(0).Select(p => char.ConvertFromUtf32((int)XPathValues.ToInteger(p))))];
            case "reverse":
                return [.. Arg(0).Reverse()];
            case "distinct-values":
                return [.. Arg(0).Select(XPathValues.Atomic).DistinctBy(XPathValues.StringOf)];
            case "sum":
                return [Arg(0).Select(XPathValues.Atomic).Select(v => v is Untyped ? XPathValues.ToDouble(v) : v).Aggregate((object)BigInteger.Zero, (x, y) => XPathValues.Calculate(x, y, "+"))];
            case "round":
                return One(0) is { } r ? [XPathValues.Round(r)] : XPathValues.Empty;
            case "abs":
                return One(0) is { } n ? [XPathValues.Compare(n is Untyped ? XPathValues.ToDouble(n) : n, BigInteger.Zero, "<", false) ? XPathValues.Calculate(BigInteger.Zero, n, "-") : n] : XPathValues.Empty;
            case "format-integer":
                return [((long)XPathValues.ToInteger(One(0)!)).ToString(Text(1), CultureInfo.InvariantCulture)];
        }

        return c.Call(name, [.. arguments.Select(x => x.Evaluate(c))]) ?? throw new XPathException($"The function {name}() is not supported.");
    }

    private static object Number(object? item)
    {
        try
        {
            return item is null ? double.NaN : XPathValues.ToDouble(item);
        }
        catch (XPathException)
        {
            return double.NaN;
        }
    }

    private static string NameOf(XObject node, bool isLocal) => node switch
    {
        XElement e => isLocal ? e.Name.LocalName : e.GetPrefixOfNamespace(e.Name.Namespace) is { Length: > 0 } prefix ? prefix + ":" + e.Name.LocalName : e.Name.LocalName,
        XAttribute a => a.Name.LocalName,
        _ => "",
    };

    /// <summary>The characters whose position (from 1) is at or after the start and before start plus length, both rounded.</summary>
    private static string Substring(string text, object? start, object? length, bool hasLength)
    {
        if (start is null || hasLength && length is null)
        {
            throw new XPathException("substring() needs a position.");
        }

        var from = Math.Floor(XPathValues.ToDouble(start) + 0.5);
        var to = hasLength ? from + Math.Floor(XPathValues.ToDouble(length!) + 0.5) : double.PositiveInfinity;
        var first = (int)Math.Clamp(from - 1, 0, text.Length);
        var end = (int)Math.Clamp(to - 1, first, text.Length);
        return double.IsNaN(from) || double.IsNaN(to) ? "" : text[first..end];
    }

    private static string Translate(string text, string from, string to)
        => string.Concat(text.Select(c => from.IndexOf(c, StringComparison.Ordinal) is var i && i < 0 ? c.ToString() : i < to.Length ? to[i].ToString() : ""));

    /// <summary>tokenize(): the parts between the separators, without what a group of the separator caught (Regex.Split would return that as well).</summary>
    private static IEnumerable<object> Split(string text, Regex separator)
    {
        var start = 0;
        foreach (Match m in separator.Matches(text))
        {
            yield return text[start..m.Index];
            start = m.Index + m.Length;
        }

        yield return text[start..];
    }

    /// <summary>A pattern in the notation of XML Schema. Two things differ in .NET: "$" would also stand before a last line break, and "\d" would take the digits of every script.</summary>
    private static Regex Pattern(string pattern) => Patterns.GetOrAdd(pattern, static p =>
    {
        var result = new System.Text.StringBuilder(p.Length + 4);
        var isClass = false;
        for (var i = 0; i < p.Length; i++)
        {
            if (p[i] == '\\' && i + 1 < p.Length)
            {
                result.Append(p[i]).Append(p[++i]);
                continue;
            }

            isClass = p[i] switch { '[' => true, ']' => false, _ => isClass };
            result.Append(p[i] == '$' && !isClass ? @"\z" : p[i]);
        }

        return new Regex(result.ToString(), RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
    });
}
