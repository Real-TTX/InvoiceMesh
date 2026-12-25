using System.Globalization;
using System.Numerics;
using System.Text;
using System.Xml.Linq;

namespace InvoiceMesh.Core.Xml.XPath;

/// <summary>
/// The part of XPath 2.0 the official rules of the e-invoice standards are written in: paths with all axes they use, comparisons, arithmetic with exact decimals, <c>for</c>, <c>if</c>,
/// <c>some</c> and <c>every</c>, casts and the functions of <see cref="XPathFunctions"/>. .NET itself only knows XPath 1.0. An expression outside of this part is refused when it is parsed, so that
/// a new version of the rules can never be checked only half.
/// </summary>
internal sealed class XPathExpression
{
    private static readonly HashSet<string> ValueComparisons = ["eq", "ne", "lt", "le", "gt", "ge"];

    private static readonly Dictionary<string, XPathAxis> Axes = new()
    {
        ["child"] = XPathAxis.Child, ["attribute"] = XPathAxis.Attribute, ["self"] = XPathAxis.Self, ["parent"] = XPathAxis.Parent, ["ancestor"] = XPathAxis.Ancestor,
        ["ancestor-or-self"] = XPathAxis.AncestorOrSelf, ["descendant"] = XPathAxis.Descendant, ["descendant-or-self"] = XPathAxis.DescendantOrSelf,
        ["following-sibling"] = XPathAxis.FollowingSibling, ["preceding-sibling"] = XPathAxis.PrecedingSibling, ["preceding"] = XPathAxis.Preceding,
    };

    private readonly string _text;
    private readonly IReadOnlyDictionary<string, string> _namespaces;
    private readonly List<(char Kind, string Text)> _tokens = [];
    private int _at;

    private XPathExpression(string text, IReadOnlyDictionary<string, string> namespaces)
    {
        _text = text;
        _namespaces = namespaces;
        Tokenize();
    }

    public static XPathNode Parse(string text, IReadOnlyDictionary<string, string> namespaces)
    {
        var parser = new XPathExpression(text, namespaces);
        var node = parser.Sequence();
        return parser._at == parser._tokens.Count ? node : throw parser.Unexpected();
    }

    /// <summary>The context of a rule (a pattern of XSLT): every node of the document that fits it.</summary>
    public static XPathNode ParsePattern(string text, IReadOnlyDictionary<string, string> namespaces)
    {
        static XPathNode Anywhere(XPathNode node) => node switch
        {
            PathNode path => path.Anywhere(),
            StepNode step => new PathNode(true, [step.Anywhere()]),
            _ => node,
        };

        return Parse(text, namespaces) is var node && node is UnionNode union ? new UnionNode([.. union.Parts.Select(Anywhere)]) : Anywhere(node);
    }

    // ------------------------------------------------------------------------------------------------------------ tokens: n(ame), s(tring), d(ecimal), $ variable, o(perator)

    private void Tokenize()
    {
        var i = 0;
        while (i < _text.Length)
        {
            var c = _text[i];
            if (char.IsWhiteSpace(c))
            {
                i++;
            }
            else if (c is '\'' or '"')
            {
                var value = new StringBuilder();
                for (i++; ; i++)
                {
                    if (i >= _text.Length)
                    {
                        throw new XPathException($"A text does not end: {_text}");
                    }

                    if (_text[i] != c)
                    {
                        value.Append(_text[i]);
                    }
                    else if (i + 1 < _text.Length && _text[i + 1] == c)
                    {
                        value.Append(c);
                        i++;
                    }
                    else
                    {
                        break;
                    }
                }

                i++;
                _tokens.Add(('s', value.ToString()));
            }
            else if (char.IsAsciiDigit(c) || c == '.' && i + 1 < _text.Length && char.IsAsciiDigit(_text[i + 1]))
            {
                var start = i;
                while (i < _text.Length && (char.IsAsciiDigit(_text[i]) || _text[i] == '.'))
                {
                    i++;
                }

                _tokens.Add(('d', _text[start..i]));
            }
            else if (c == '$')
            {
                var start = ++i;
                i = NameEnd(i);
                _tokens.Add(('$', _text[start..i]));
            }
            else if (char.IsLetter(c) || c == '_')
            {
                var start = i;
                i = NameEnd(i);
                _tokens.Add(('n', _text[start..i]));
            }
            else
            {
                var two = i + 1 < _text.Length ? _text.Substring(i, 2) : "";
                var symbol = two is "//" or "::" or ".." or "!=" or "<=" or ">=" ? two : c.ToString();
                _tokens.Add(('o', symbol));
                i += symbol.Length;
            }
        }
    }

    /// <summary>The end of a name with an optional prefix ("cbc:ID"; in "child::x" the name ends before the two colons).</summary>
    private int NameEnd(int i)
    {
        while (i < _text.Length && (char.IsLetterOrDigit(_text[i]) || _text[i] is '_' or '-' or '.'
                                    || _text[i] == ':' && i + 1 < _text.Length && (char.IsLetter(_text[i + 1]) || _text[i + 1] == '_') && _text[i - 1] != ':'))
        {
            i++;
        }

        return i;
    }

    private bool Is(string text, int ahead = 0) => _at + ahead < _tokens.Count && _tokens[_at + ahead] is var t && t.Kind is 'o' or 'n' && t.Text == text;

    private char Kind(int ahead = 0) => _at + ahead < _tokens.Count ? _tokens[_at + ahead].Kind : ' ';

    private string Next() => _at < _tokens.Count ? _tokens[_at++].Text : throw Unexpected();

    private bool Take(string text)
    {
        if (!Is(text))
        {
            return false;
        }

        _at++;
        return true;
    }

    private void Expect(string text)
    {
        if (!Take(text))
        {
            throw Unexpected();
        }
    }

    private XPathException Unexpected() => new($"„{(_at < _tokens.Count ? _tokens[_at].Text : "the end")}“ is not expected in: {_text.Trim()}");

    // ------------------------------------------------------------------------------------------------------------ grammar, from the weakest to the strongest operator

    private XPathNode Sequence()
    {
        var first = Single();
        if (!Is(","))
        {
            return first;
        }

        var parts = new List<XPathNode> { first };
        while (Take(","))
        {
            parts.Add(Single());
        }

        return new SequenceNode(parts);
    }

    private XPathNode Single()
    {
        if (Is("if") && Is("(", 1))
        {
            _at += 2;
            var condition = Sequence();
            Expect(")");
            Expect("then");
            var then = Single();
            Expect("else");
            return new IfNode(condition, then, Single());
        }

        if (Kind(1) == '$' && (Is("for") || Is("some") || Is("every")))
        {
            var kind = Next();
            var bindings = new List<(string Name, XPathNode Sequence)>();
            do
            {
                var name = Next();
                Expect("in");
                bindings.Add((name, Single()));
            }
            while (Take(","));

            Expect(kind == "for" ? "return" : "satisfies");
            var body = Single();
            for (var i = bindings.Count - 1; i >= 0; i--)
            {
                body = kind == "for" ? new ForNode(bindings[i].Name, bindings[i].Sequence, body) : new QuantifiedNode(kind == "every", bindings[i].Name, bindings[i].Sequence, body);
            }

            return body;
        }

        return Or();
    }

    private XPathNode Or()
    {
        var left = And();
        while (Take("or"))
        {
            left = new LogicNode(false, left, And());
        }

        return left;
    }

    private XPathNode And()
    {
        var left = Comparison();
        while (Take("and"))
        {
            left = new LogicNode(true, left, Comparison());
        }

        return left;
    }

    private XPathNode Comparison()
    {
        var left = Range();
        if (Kind() == 'o' && _tokens[_at].Text is "=" or "!=" or "<" or "<=" or ">" or ">=")
        {
            return new CompareNode(Next(), false, left, Range());
        }

        return Kind() == 'n' && ValueComparisons.Contains(_tokens[_at].Text) ? new CompareNode(Next(), true, left, Range()) : left;
    }

    private XPathNode Range()
    {
        var left = Additive();
        return Take("to") ? new RangeNode(left, Additive()) : left;
    }

    private XPathNode Additive()
    {
        var left = Multiplicative();
        while (Is("+") || Is("-"))
        {
            left = new CalculateNode(Next(), left, Multiplicative());
        }

        return left;
    }

    private XPathNode Multiplicative()
    {
        var left = Union();
        while (Is("*") || Is("div") || Is("idiv") || Is("mod"))
        {
            left = new CalculateNode(Next(), left, Union());
        }

        return left;
    }

    private XPathNode Union()
    {
        var first = Cast();
        if (!Is("|") && !Is("union"))
        {
            return first;
        }

        var parts = new List<XPathNode> { first };
        while (Take("|") || Take("union"))
        {
            parts.Add(Cast());
        }

        return new UnionNode(parts);
    }

    private XPathNode Cast()
    {
        var operand = Unary();
        while ((Is("castable") || Is("cast")) && Is("as", 1))
        {
            var isTest = Next() == "castable";
            _at++;
            operand = new CastNode(operand, Next(), isTest);
            Take("?");
        }

        return operand;
    }

    private XPathNode Unary()
    {
        if (Take("-"))
        {
            return new NegateNode(Unary());
        }

        return Take("+") ? Unary() : Path();
    }

    private XPathNode Path()
    {
        var steps = new List<XPathNode>();
        var isFromRoot = false;
        var isAnywhere = false;
        if (Take("/"))
        {
            isFromRoot = true;
            if (!StartsStep())
            {
                return new PathNode(true, []);
            }
        }
        else if (Take("//"))
        {
            isFromRoot = isAnywhere = true;
        }

        while (true)
        {
            var step = Step();
            if (isAnywhere)
            {
                // "//x" is the descendant x; anything else goes through every node.
                steps.AddRange(step is StepNode { Axis: XPathAxis.Child } child ? [child.Anywhere()] : [new StepNode(XPathAxis.DescendantOrSelf, null, "node()", []), step]);
            }
            else
            {
                steps.Add(step);
            }

            if (Take("//"))
            {
                isAnywhere = true;
            }
            else if (Take("/"))
            {
                isAnywhere = false;
            }
            else
            {
                break;
            }
        }

        return !isFromRoot && steps.Count == 1 ? steps[0] : new PathNode(isFromRoot, steps);
    }

    private bool StartsStep() => Kind() is 'n' or 's' or 'd' or '$' || Is("*") || Is("@") || Is(".") || Is("..") || Is("(");

    private XPathNode Step()
    {
        if (Take(".."))
        {
            return new StepNode(XPathAxis.Parent, null, "node()", Predicates());
        }

        if (Take("@"))
        {
            return NodeTest(XPathAxis.Attribute);
        }

        if (Is("*") || Kind() == 'n' && !Is("(", 1) || Kind() == 'n' && Is("(", 1) && _tokens[_at].Text is "text" or "node")
        {
            var axis = XPathAxis.Child;
            if (Is("::", 1))
            {
                axis = Axes.TryGetValue(_tokens[_at].Text, out var named) ? named : throw Unexpected();
                _at += 2;
            }

            return NodeTest(axis);
        }

        var primary = Primary();
        var predicates = Predicates();
        return predicates.Count == 0 ? primary : new FilterNode(primary, predicates);
    }

    private StepNode NodeTest(XPathAxis axis)
    {
        if (Take("*"))
        {
            return new StepNode(axis, null, "*", Predicates());
        }

        if (Kind() != 'n')
        {
            throw Unexpected();
        }

        var name = Next();
        if (Take("("))
        {
            Expect(")");
            return new StepNode(axis, null, name + "()", Predicates());
        }

        // "ram:*": every element of a namespace.
        if (Is(":") && Is("*", 1))
        {
            _at += 2;
            return new StepNode(axis, null, "*", Predicates(), NamespaceOf(name, name));
        }

        var colon = name.IndexOf(':', StringComparison.Ordinal);
        return new StepNode(axis, colon < 0 ? XName.Get(name) : NamespaceOf(name[..colon], name) + name[(colon + 1)..], name, Predicates());
    }

    private XNamespace NamespaceOf(string prefix, string name)
        => _namespaces.TryGetValue(prefix, out var ns) ? XNamespace.Get(ns) : throw new XPathException($"The prefix of „{name}“ is not declared.");

    private List<XPathNode> Predicates()
    {
        var predicates = new List<XPathNode>();
        while (Take("["))
        {
            predicates.Add(Sequence());
            Expect("]");
        }

        return predicates;
    }

    private XPathNode Primary()
    {
        switch (Kind())
        {
            case 's':
                return new LiteralNode(Next());
            case 'd':
                var number = Next();
                return new LiteralNode(number.Contains('.') ? decimal.Parse(number, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture) : (object)BigInteger.Parse(number, CultureInfo.InvariantCulture));
            case '$':
                return new VariableNode(Next());
            case 'n':
                var name = Next();
                Expect("(");
                var arguments = new List<XPathNode>();
                if (!Is(")"))
                {
                    do
                    {
                        arguments.Add(Single());
                    }
                    while (Take(","));
                }

                Expect(")");
                return new CallNode(name, arguments);
        }

        if (Take("."))
        {
            return new ContextItemNode();
        }

        Expect("(");
        if (Take(")"))
        {
            return new SequenceNode([]);
        }

        var inner = Sequence();
        Expect(")");
        return inner;
    }
}
