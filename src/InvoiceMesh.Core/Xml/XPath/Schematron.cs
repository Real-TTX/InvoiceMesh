using System.Xml.Linq;

namespace InvoiceMesh.Core.Xml.XPath;

/// <summary>A rule of the file a document does not keep.</summary>
/// <param name="Id">The id the standard gives the rule ("BR-CO-15").</param>
/// <param name="Flag">"fatal", "warning" or "information", as the file says.</param>
/// <param name="Text">The sentence of the file, without the id in front of it.</param>
/// <param name="Node">The element the rule was applied to.</param>
public sealed record SchematronHit(string Id, string Flag, string Text, XObject Node);

/// <summary>What a rule file found in a document. <paramref name="Failures"/> are rules that could not even be evaluated; a document that causes one is not valid.</summary>
public sealed record SchematronResult(IReadOnlyList<SchematronHit> Hits, IReadOnlyList<(string Id, XObject Node, string Error)> Failures);

/// <summary>
/// Applies an ISO Schematron file (query binding xslt2) to a document, without an XSLT processor: patterns, rules with their variables, assertions and reports, and the functions the file defines.
/// In a pattern the first rule whose context fits a node is the one that applies to it.
/// </summary>
public sealed class Schematron
{
    private static readonly XNamespace Sch = "http://purl.oclc.org/dsdl/schematron";
    private static readonly XNamespace Xsl = "http://www.w3.org/1999/XSL/Transform";

    private sealed record Let(string Name, XPathNode Value);

    private sealed record Check(string Id, string Flag, bool IsReport, XPathNode Test, IReadOnlyList<object> Text);

    private sealed record Rule(XPathNode Context, IReadOnlyList<Let> Lets, IReadOnlyList<Check> Checks);

    private sealed record Function(IReadOnlyList<(string Name, string Type)> Parameters, string Type, IReadOnlyList<XElement> Body);

    private readonly Dictionary<string, string> _namespaces;
    private readonly Dictionary<string, XPathNode> _globals = [];
    private readonly Dictionary<string, Function> _functions = [];
    private readonly Dictionary<XElement, XPathNode> _parts = [];
    private readonly List<IReadOnlyList<Rule>> _patterns = [];

    /// <param name="document">The rule file.</param>
    /// <param name="include">Reads a file the rule file includes.</param>
    public Schematron(XDocument document, Func<string, XDocument> include)
    {
        var root = document.Root!;
        foreach (var node in root.Elements(Sch + "include").ToList())
        {
            node.ReplaceWith(new XElement(include((string)node.Attribute("href")!).Root!));
        }

        _namespaces = root.Elements(Sch + "ns").ToDictionary(n => (string)n.Attribute("prefix")!, n => (string)n.Attribute("uri")!);
        foreach (var function in root.Elements(Xsl + "function"))
        {
            _functions[(string)function.Attribute("name")!] = new Function(
                [.. function.Elements(Xsl + "param").Select(p => ((string)p.Attribute("name")!, (string?)p.Attribute("as") ?? ""))],
                (string?)function.Attribute("as") ?? "",
                [.. function.Elements().Where(e => e.Name != Xsl + "param")]);
        }

        foreach (var part in _functions.Values.SelectMany(f => f.Body).SelectMany(e => e.DescendantsAndSelf()))
        {
            if ((string?)(part.Attribute("select") ?? part.Attribute("test")) is { } expression)
            {
                _parts[part] = Parse(expression);
            }
        }

        // The variables of a pattern are visible everywhere, as in the stylesheets that are made from these files.
        foreach (var let in root.Elements(Sch + "let").Concat(root.Elements(Sch + "pattern").Elements(Sch + "let")))
        {
            _globals[(string)let.Attribute("name")!] = Parse((string)let.Attribute("value")!);
        }

        foreach (var pattern in root.Elements(Sch + "pattern"))
        {
            _patterns.Add([.. pattern.Elements(Sch + "rule").Select(rule => new Rule(
                XPathExpression.ParsePattern((string)rule.Attribute("context")!, _namespaces),
                [.. rule.Elements(Sch + "let").Select(l => new Let((string)l.Attribute("name")!, Parse((string)l.Attribute("value")!)))],
                [.. rule.Elements().Where(e => e.Name == Sch + "assert" || e.Name == Sch + "report").Select(Read)]))]);
        }
    }

    /// <summary>The ids of all rules of the file.</summary>
    public IEnumerable<string> Ids => _patterns.SelectMany(p => p).SelectMany(r => r.Checks).Select(c => c.Id).Distinct();

    private XPathNode Parse(string expression) => XPathExpression.Parse(expression, _namespaces);

    private Check Read(XElement check) => new(
        (string?)check.Attribute("id") ?? "",
        (string?)check.Attribute("flag") ?? (string?)check.Attribute("role") ?? (string?)check.Parent!.Attribute("flag") ?? "fatal",
        check.Name == Sch + "report",
        Parse((string)check.Attribute("test")!),
        [.. check.Nodes().Select(n => n switch
        {
            XText text => (object)text.Value,
            XElement e when e.Name == Sch + "value-of" => Parse((string)e.Attribute("select")!),
            XElement e when e.Name == Sch + "name" => Parse((string?)e.Attribute("path") ?? "name()"),
            _ => "",
        })]);

    public SchematronResult Apply(XPathDocument document)
    {
        var hits = new List<SchematronHit>();
        var failures = new List<(string, XObject, string)>();
        var values = new Dictionary<string, IReadOnlyList<object>>();
        XPathContext context = null!;
        context = new XPathContext(document, Global, Call).With(document.Document);

        IReadOnlyList<object>? Global(string name)
            => values.TryGetValue(name, out var value) ? value : _globals.TryGetValue(name, out var node) ? values[name] = node.Evaluate(context) : null;

        IReadOnlyList<object>? Call(string name, IReadOnlyList<IReadOnlyList<object>> arguments)
            => _functions.TryGetValue(name, out var function) ? Run(function, arguments, document, Global, Call) : null;

        foreach (var pattern in _patterns)
        {
            var taken = new HashSet<object>(ReferenceEqualityComparer.Instance);
            foreach (var rule in pattern)
            {
                IReadOnlyList<object> nodes;
                try
                {
                    nodes = rule.Context.Evaluate(context);
                }
                catch (XPathException)
                {
                    continue; // An error inside a context means that the context does not fit (XSLT 2.0, 5.5.4).
                }

                foreach (var node in nodes.Where(taken.Add))
                {
                    Apply(rule, context.With(node), hits, failures);
                }
            }
        }

        return new SchematronResult(hits, failures);
    }

    private static void Apply(Rule rule, XPathContext context, List<SchematronHit> hits, List<(string, XObject, string)> failures)
    {
        var node = (XObject)context.Item!;
        try
        {
            foreach (var let in rule.Lets)
            {
                context = context.With(let.Name, let.Value.Evaluate(context));
            }
        }
        catch (XPathException ex)
        {
            failures.Add((rule.Checks.Count > 0 ? rule.Checks[0].Id : "", node, ex.Message));
            return;
        }

        foreach (var check in rule.Checks)
        {
            try
            {
                if (XPathValues.Boolean(check.Test.Evaluate(context)) == check.IsReport)
                {
                    hits.Add(new SchematronHit(check.Id, check.Flag, TextOf(check, context), node));
                }
            }
            catch (XPathException ex)
            {
                failures.Add((check.Id, node, ex.Message));
            }
        }
    }

    private static string TextOf(Check check, XPathContext context)
    {
        var text = XPathValues.NormalizeSpace(string.Concat(check.Text.Select(p => p is XPathNode n ? string.Join(' ', n.Evaluate(context).Select(XPathValues.StringOf)) : (string)p)));
        return text.StartsWith("[" + check.Id + "]", StringComparison.Ordinal) ? text[(check.Id.Length + 2)..].TrimStart('-', ' ') : text;
    }

    // ------------------------------------------------------------------------------------------------------------ functions of the file

    private IReadOnlyList<object> Run(Function function, IReadOnlyList<IReadOnlyList<object>> arguments, XPathDocument document, Func<string, IReadOnlyList<object>?> globals,
        Func<string, IReadOnlyList<IReadOnlyList<object>>, IReadOnlyList<object>?> call)
    {
        var context = new XPathContext(document, globals, call);
        for (var i = 0; i < function.Parameters.Count; i++)
        {
            context = context.With(function.Parameters[i].Name, As(arguments[i], function.Parameters[i].Type));
        }

        return As(Evaluate(function.Body, context), function.Type);
    }

    private IReadOnlyList<object> Evaluate(IEnumerable<XElement> body, XPathContext context)
    {
        var result = new List<object>();
        foreach (var part in body)
        {
            switch (part.Name.LocalName)
            {
                case "variable":
                    context = context.With((string)part.Attribute("name")!, As(_parts.TryGetValue(part, out var select) ? select.Evaluate(context) : part.HasElements ? Evaluate(part.Elements(), context) : [part.Value], (string?)part.Attribute("as") ?? ""));
                    break;
                case "sequence" or "value-of":
                    result.AddRange(_parts[part].Evaluate(context));
                    break;
                case "choose":
                    var branch = part.Elements(Xsl + "when").FirstOrDefault(w => XPathValues.Boolean(_parts[w].Evaluate(context))) ?? part.Element(Xsl + "otherwise");
                    result.AddRange(branch is null ? [] : Evaluate(branch.Elements(), context));
                    break;
                case "if":
                    result.AddRange(XPathValues.Boolean(_parts[part].Evaluate(context)) ? Evaluate(part.Elements(), context) : []);
                    break;
                default:
                    throw new XPathException($"{part.Name.LocalName} is not supported in a function.");
            }
        }

        return result;
    }

    /// <summary>The conversion of a function's argument: an untyped text is read as the declared type, a whole number also is an xs:decimal, everything else has to fit.</summary>
    private static IReadOnlyList<object> As(IReadOnlyList<object> value, string type)
    {
        if (type.Length == 0 || type.StartsWith("item", StringComparison.Ordinal) || type[^1] is '*' or '+')
        {
            return value;
        }

        var name = type.TrimEnd('?');
        if (XPathValues.Single(value) is not { } single)
        {
            return type[^1] == '?' ? value : throw new XPathException($"A value of the type {type} is expected.");
        }

        var fits = (name, single) switch
        {
            (_, Untyped) => true,
            ("xs:decimal", decimal or System.Numerics.BigInteger) => true,
            ("xs:integer", System.Numerics.BigInteger) => true,
            ("xs:double", double or decimal or System.Numerics.BigInteger) => true,
            ("xs:string", string) => true,
            ("xs:boolean", bool) => true,
            ("xs:date", DateOnly) => true,
            _ => false,
        };
        return fits ? [XPathValues.Cast(single, name)] : throw new XPathException($"A value of the type {type} is expected.");
    }
}
