using System.Numerics;
using System.Xml.Linq;

namespace InvoiceMesh.Core.Xml.XPath;

/// <summary>A document with an index of its elements: the rules look for the same few names again and again.</summary>
public sealed class XPathDocument
{
    private readonly Dictionary<XName, List<XElement>> _byName;

    public XPathDocument(XDocument document)
    {
        Document = document;
        All = [.. document.Descendants()];
        _byName = All.GroupBy(e => e.Name).ToDictionary(g => g.Key, g => g.ToList());
    }

    public XDocument Document { get; }

    internal IReadOnlyList<XElement> All { get; }

    internal IReadOnlyList<XElement> Named(XName name) => _byName.TryGetValue(name, out var list) ? list : [];
}

/// <summary>What an expression is evaluated against: the item, its place in the sequence, the variables and the functions a rule file brings along.</summary>
internal sealed class XPathContext(XPathDocument document, Func<string, IReadOnlyList<object>?> variables, Func<string, IReadOnlyList<IReadOnlyList<object>>, IReadOnlyList<object>?> functions)
{
    public XPathDocument Document => document;

    public object? Item { get; private init; }

    public int Position { get; private init; } = 1;

    public int Size { get; private init; } = 1;

    public IReadOnlyList<object> Variable(string name) => variables(name) ?? throw new XPathException($"There is no variable ${name}.");

    public IReadOnlyList<object>? Call(string name, IReadOnlyList<IReadOnlyList<object>> arguments) => functions(name, arguments);

    public XPathContext With(object item, int position = 1, int size = 1) => new(document, variables, functions) { Item = item, Position = position, Size = size };

    public XPathContext With(string name, IReadOnlyList<object> value) => new(document, n => n == name ? value : variables(n), functions) { Item = Item, Position = Position, Size = Size };
}

/// <summary>A part of a parsed expression.</summary>
internal abstract class XPathNode
{
    public abstract IReadOnlyList<object> Evaluate(XPathContext c);
}

internal sealed class LiteralNode(object value) : XPathNode
{
    private readonly IReadOnlyList<object> _value = [value];

    public override IReadOnlyList<object> Evaluate(XPathContext c) => _value;
}

internal sealed class VariableNode(string name) : XPathNode
{
    public override IReadOnlyList<object> Evaluate(XPathContext c) => c.Variable(name);
}

internal sealed class ContextItemNode : XPathNode
{
    public override IReadOnlyList<object> Evaluate(XPathContext c) => c.Item is null ? throw new XPathException("There is no context item.") : [c.Item];
}

internal sealed class SequenceNode(IReadOnlyList<XPathNode> parts) : XPathNode
{
    public override IReadOnlyList<object> Evaluate(XPathContext c) => parts.Count == 0 ? XPathValues.Empty : [.. parts.SelectMany(p => p.Evaluate(c))];
}

internal sealed class IfNode(XPathNode condition, XPathNode then, XPathNode otherwise) : XPathNode
{
    public override IReadOnlyList<object> Evaluate(XPathContext c) => (XPathValues.Boolean(condition.Evaluate(c)) ? then : otherwise).Evaluate(c);
}

internal sealed class ForNode(string variable, XPathNode sequence, XPathNode body) : XPathNode
{
    public override IReadOnlyList<object> Evaluate(XPathContext c) => [.. sequence.Evaluate(c).SelectMany(item => body.Evaluate(c.With(variable, [item])))];
}

/// <summary><c>some $x in ... satisfies</c> and <c>every $x in ... satisfies</c>.</summary>
internal sealed class QuantifiedNode(bool isEvery, string variable, XPathNode sequence, XPathNode condition) : XPathNode
{
    public override IReadOnlyList<object> Evaluate(XPathContext c)
    {
        foreach (var item in sequence.Evaluate(c))
        {
            if (XPathValues.Boolean(condition.Evaluate(c.With(variable, [item]))) != isEvery)
            {
                return XPathValues.Of(!isEvery);
            }
        }

        return XPathValues.Of(isEvery);
    }
}

internal sealed class LogicNode(bool isAnd, XPathNode left, XPathNode right) : XPathNode
{
    public override IReadOnlyList<object> Evaluate(XPathContext c)
    {
        bool first;
        try
        {
            first = XPathValues.Boolean(left.Evaluate(c));
        }
        catch (XPathException) when (Decides(c))
        {
            return XPathValues.Of(!isAnd); // The other side decides alone; the order of the two is up to the processor.
        }

        return first != isAnd ? XPathValues.Of(first) : XPathValues.Of(XPathValues.Boolean(right.Evaluate(c)));
    }

    private bool Decides(XPathContext c)
    {
        try
        {
            return XPathValues.Boolean(right.Evaluate(c)) != isAnd;
        }
        catch (XPathException)
        {
            return false;
        }
    }
}

internal sealed class CompareNode(string op, bool isValueComparison, XPathNode left, XPathNode right) : XPathNode
{
    public override IReadOnlyList<object> Evaluate(XPathContext c)
    {
        if (isValueComparison)
        {
            var a = XPathValues.Single(left.Evaluate(c));
            var b = XPathValues.Single(right.Evaluate(c));
            return a is null || b is null ? XPathValues.Empty : XPathValues.Of(XPathValues.Compare(a, b, op, true));
        }

        // One pair that fits is enough.
        var others = right.Evaluate(c);
        if (others.Count == 0)
        {
            return XPathValues.False;
        }

        var values = others.Select(XPathValues.Atomic).ToList();
        return XPathValues.Of(left.Evaluate(c).Select(XPathValues.Atomic).Any(a => values.Any(b => XPathValues.Compare(a, b, op, false))));
    }
}

internal sealed class RangeNode(XPathNode from, XPathNode to) : XPathNode
{
    public override IReadOnlyList<object> Evaluate(XPathContext c)
    {
        if (XPathValues.Single(from.Evaluate(c)) is not { } a || XPathValues.Single(to.Evaluate(c)) is not { } b)
        {
            return XPathValues.Empty;
        }

        int first = (int)XPathValues.ToInteger(a), last = (int)XPathValues.ToInteger(b);
        return last < first ? XPathValues.Empty : [.. Enumerable.Range(first, last - first + 1).Select(i => (object)new BigInteger(i))];
    }
}

internal sealed class CalculateNode(string op, XPathNode left, XPathNode right) : XPathNode
{
    public override IReadOnlyList<object> Evaluate(XPathContext c)
    {
        var a = XPathValues.Single(left.Evaluate(c));
        var b = XPathValues.Single(right.Evaluate(c));
        return a is null || b is null ? XPathValues.Empty : [XPathValues.Calculate(a, b, op)];
    }
}

internal sealed class NegateNode(XPathNode operand) : XPathNode
{
    public override IReadOnlyList<object> Evaluate(XPathContext c) => XPathValues.Single(operand.Evaluate(c)) is { } value ? [XPathValues.Calculate(BigInteger.Zero, value, "-")] : XPathValues.Empty;
}

/// <summary><c>x castable as xs:integer</c> and <c>x cast as xs:integer</c>.</summary>
internal sealed class CastNode(XPathNode operand, string type, bool isTest) : XPathNode
{
    public override IReadOnlyList<object> Evaluate(XPathContext c)
    {
        if (!isTest)
        {
            return XPathValues.Single(operand.Evaluate(c)) is { } value ? [XPathValues.Cast(value, type)] : XPathValues.Empty;
        }

        try
        {
            return XPathValues.Of(XPathValues.Single(operand.Evaluate(c)) is { } value && XPathValues.Cast(value, type) is not null);
        }
        catch (XPathException)
        {
            return XPathValues.False;
        }
    }
}

internal sealed class UnionNode(IReadOnlyList<XPathNode> parts) : XPathNode
{
    public IReadOnlyList<XPathNode> Parts => parts;

    public override IReadOnlyList<object> Evaluate(XPathContext c)
    {
        var nodes = parts.SelectMany(p => p.Evaluate(c)).Distinct(ReferenceEqualityComparer.Instance).ToList();
        if (nodes.Count > 1 && nodes.All(n => n is XNode))
        {
            nodes.Sort((a, b) => XNode.CompareDocumentOrder((XNode)a!, (XNode)b!));
        }

        return nodes!;
    }
}

internal sealed class CallNode(string name, IReadOnlyList<XPathNode> arguments) : XPathNode
{
    public override IReadOnlyList<object> Evaluate(XPathContext c) => XPathFunctions.Call(name, arguments, c);
}

/// <summary>An expression with conditions behind it: <c>$digits[8]</c>, <c>(a | b)[1]</c>.</summary>
internal sealed class FilterNode(XPathNode source, IReadOnlyList<XPathNode> predicates) : XPathNode
{
    public override IReadOnlyList<object> Evaluate(XPathContext c) => Filter(source.Evaluate(c), predicates, c);

    public static IReadOnlyList<object> Filter(IReadOnlyList<object> items, IReadOnlyList<XPathNode> predicates, XPathContext c)
    {
        foreach (var predicate in predicates)
        {
            var kept = new List<object>();
            for (var i = 0; i < items.Count; i++)
            {
                var result = predicate.Evaluate(c.With(items[i], i + 1, items.Count));
                var isKept = result is [BigInteger or decimal or double] ? XPathValues.ToDouble(result[0]) == i + 1 : XPathValues.Boolean(result);
                if (isKept)
                {
                    kept.Add(items[i]);
                }
            }

            items = kept;
        }

        return items;
    }
}

internal enum XPathAxis
{
    Child,
    Attribute,
    Self,
    Parent,
    Ancestor,
    AncestorOrSelf,
    Descendant,
    DescendantOrSelf,
    FollowingSibling,
    PrecedingSibling,
    Preceding,
}

/// <summary>A step along an axis with the test of its nodes: a name, <c>*</c>, <c>ram:*</c>, <c>text()</c> or <c>node()</c>.</summary>
internal sealed class StepNode(XPathAxis axis, XName? name, string test, IReadOnlyList<XPathNode> predicates, XNamespace? within = null) : XPathNode
{
    public XPathAxis Axis => axis;

    /// <summary>The same step from anywhere below the root, which is how a rule finds the nodes it is about.</summary>
    public StepNode Anywhere() => axis == XPathAxis.Child ? new StepNode(XPathAxis.Descendant, name, test, predicates, within) : this;

    public override IReadOnlyList<object> Evaluate(XPathContext c)
    {
        if (c.Item is not XObject node)
        {
            throw new XPathException("A step needs a node to start from.");
        }

        IReadOnlyList<object> found = axis == XPathAxis.Descendant && node is XDocument && name is not null ? c.Document.Named(name) : [.. Along(node).Where(Fits)];
        return predicates.Count == 0 ? found : FilterNode.Filter(found, predicates, c);
    }

    private IEnumerable<XObject> Along(XObject node)
    {
        var element = node as XElement;
        var container = node as XContainer;
        var parent = (XObject?)node.Parent ?? (node is XElement { Document: { } document } ? document : null);
        return axis switch
        {
            XPathAxis.Child => container is null ? [] : name is not null ? container.Elements(name) : container.Nodes(),
            XPathAxis.Attribute => element is null ? [] : element.Attributes().Where(a => !a.IsNamespaceDeclaration),
            XPathAxis.Self => [node],
            XPathAxis.Parent => parent is null ? [] : [parent],
            XPathAxis.Ancestor => node.Parent is null ? [] : node.Parent.AncestorsAndSelf(),
            XPathAxis.AncestorOrSelf => element is not null ? element.AncestorsAndSelf() : node.Parent?.AncestorsAndSelf() ?? [],
            XPathAxis.Descendant => container is null ? [] : container.DescendantNodes(),
            XPathAxis.DescendantOrSelf => container is null ? [node] : container.DescendantNodes().Prepend<XObject>(node),
            XPathAxis.FollowingSibling => element is null ? [] : element.ElementsAfterSelf(),
            XPathAxis.Preceding => element is null ? [] : element.AncestorsAndSelf().SelectMany(e => e.ElementsBeforeSelf().Reverse()).SelectMany(e => e.DescendantNodesAndSelf().Reverse()),
            _ => element is null ? [] : element.ElementsBeforeSelf().Reverse(),
        };
    }

    private bool Fits(XObject node) => test switch
    {
        "node()" => true,
        "text()" => node is XText,
        "*" => axis == XPathAxis.Attribute ? node is XAttribute : node is XElement e && (within is null || e.Name.Namespace == within),
        _ => node switch { XElement e => e.Name == name, XAttribute a => a.Name == name, _ => false },
    };
}

/// <summary>A path: every step is evaluated for every node the step before it found.</summary>
internal sealed class PathNode(bool isFromRoot, IReadOnlyList<XPathNode> steps) : XPathNode
{
    public override IReadOnlyList<object> Evaluate(XPathContext c)
    {
        IReadOnlyList<object> current;
        var start = 0;
        if (isFromRoot)
        {
            current = [c.Document.Document];
        }
        else
        {
            current = steps[0].Evaluate(c);
            start = 1;
        }

        for (var i = start; i < steps.Count && current.Count > 0; i++)
        {
            if (current.Count == 1)
            {
                current = steps[i].Evaluate(c.With(current[0]));
                continue;
            }

            var next = new List<object>();
            for (var n = 0; n < current.Count; n++)
            {
                next.AddRange(steps[i].Evaluate(c.With(current[n], n + 1, current.Count)));
            }

            // Two nodes may lead to the same parent; values stay as they come.
            current = next.Count > 1 && next[0] is XObject && steps[i] is not StepNode { Axis: XPathAxis.Child or XPathAxis.Attribute or XPathAxis.Self } ? [.. next.Distinct(ReferenceEqualityComparer.Instance)!] : next;
        }

        return current;
    }

    /// <summary>The path as the context of a rule: a relative one is looked for everywhere in the document.</summary>
    public PathNode Anywhere() => isFromRoot ? this : new PathNode(true, [steps[0] is StepNode step ? step.Anywhere() : steps[0], .. steps.Skip(1)]);
}
