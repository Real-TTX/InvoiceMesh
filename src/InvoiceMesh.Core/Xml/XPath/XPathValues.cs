using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace InvoiceMesh.Core.Xml.XPath;

/// <summary>An expression that cannot be evaluated: a text that is no number, two values where one is expected. The official validator rejects a document that causes one.</summary>
public sealed class XPathException(string message) : Exception(message);

/// <summary>The text of a node whose type nobody declared (xs:untypedAtomic): it becomes a number beside a number and stays a text beside a text.</summary>
internal readonly record struct Untyped(string Text);

/// <summary>
/// The values of XPath 2.0 as far as the rules of the e-invoice standards need them. A sequence is a list of items: nodes (<see cref="XObject"/>) or single values (<see cref="string"/>,
/// <see cref="Untyped"/>, <see cref="BigInteger"/> for xs:integer, <see cref="decimal"/>, <see cref="double"/>, <see cref="bool"/>, <see cref="DateOnly"/>).
/// </summary>
internal static partial class XPathValues
{
    public static readonly IReadOnlyList<object> Empty = [];
    public static readonly IReadOnlyList<object> True = [true];
    public static readonly IReadOnlyList<object> False = [false];

    [GeneratedRegex(@"\A[+-]?(\d+(\.\d*)?|\.\d+)\z", RegexOptions.CultureInvariant)]
    private static partial Regex DecimalForm();

    [GeneratedRegex(@"\A[+-]?\d+\z", RegexOptions.CultureInvariant)]
    private static partial Regex IntegerForm();

    [GeneratedRegex(@"\A[+-]?(\d+(\.\d*)?|\.\d+)([eE][+-]?\d+)?\z", RegexOptions.CultureInvariant)]
    private static partial Regex DoubleForm();

    [GeneratedRegex(@"\A(\d{4}-\d{2}-\d{2})(Z|[+-]\d{2}:\d{2})?\z", RegexOptions.CultureInvariant)]
    private static partial Regex DateForm();

    public static IReadOnlyList<object> Of(bool value) => value ? True : False;

    public static string StringOf(object item) => item switch
    {
        string s => s,
        Untyped u => u.Text,
        XElement e => e.Value,
        XAttribute a => a.Value,
        XText t => t.Value,
        XDocument d => d.Root?.Value ?? "",
        bool b => b ? "true" : "false",
        BigInteger i => i.ToString(CultureInfo.InvariantCulture),
        decimal d => d == 0 ? "0" : d.ToString("0.############################", CultureInfo.InvariantCulture),
        double d => double.IsNaN(d) ? "NaN" : double.IsPositiveInfinity(d) ? "INF" : double.IsNegativeInfinity(d) ? "-INF" : d.ToString(CultureInfo.InvariantCulture),
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        _ => item.ToString() ?? "",
    };

    /// <summary>The value of a node (always untyped, there is no schema), or the item itself.</summary>
    public static object Atomic(object item) => item is XObject ? new Untyped(StringOf(item)) : item;

    /// <summary>The one value an argument may have; null for an empty sequence.</summary>
    public static object? Single(IReadOnlyList<object> sequence) => sequence.Count switch
    {
        0 => null,
        1 => Atomic(sequence[0]),
        _ => throw new XPathException("A sequence of more than one item is not allowed here."),
    };

    /// <summary>A text argument; an empty sequence is an empty text.</summary>
    public static string Text(IReadOnlyList<object> sequence)
    {
        var item = Single(sequence);
        return item switch
        {
            null => "",
            string or Untyped => StringOf(item),
            _ => throw new XPathException($"A text is expected, not „{StringOf(item)}“."),
        };
    }

    public static bool Boolean(IReadOnlyList<object> sequence)
    {
        if (sequence.Count == 0)
        {
            return false;
        }

        if (sequence[0] is XObject)
        {
            return true;
        }

        if (sequence.Count > 1)
        {
            throw new XPathException("A sequence of several values is neither true nor false.");
        }

        return sequence[0] switch
        {
            bool b => b,
            string s => s.Length > 0,
            Untyped u => u.Text.Length > 0,
            BigInteger i => !i.IsZero,
            decimal d => d != 0,
            double d => d != 0 && !double.IsNaN(d),
            _ => throw new XPathException("The value is neither true nor false."),
        };
    }

    // ------------------------------------------------------------------------------------------------------------ casts

    public static decimal ToDecimal(object item) => item switch
    {
        decimal d => d,
        BigInteger i => (decimal)i,
        double d => (decimal)d,
        bool b => b ? 1 : 0,
        string or Untyped => DecimalForm().IsMatch(StringOf(item).Trim()) && decimal.TryParse(StringOf(item).Trim(), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var d)
            ? d : throw new XPathException($"„{StringOf(item)}“ is no xs:decimal."),
        _ => throw new XPathException("The value is no xs:decimal."),
    };

    public static BigInteger ToInteger(object item) => item switch
    {
        BigInteger i => i,
        decimal d => new BigInteger(decimal.Truncate(d)),
        double d => new BigInteger(Math.Truncate(d)),
        bool b => b ? 1 : 0,
        string or Untyped => IntegerForm().IsMatch(StringOf(item).Trim()) ? BigInteger.Parse(StringOf(item).Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture)
            : throw new XPathException($"„{StringOf(item)}“ is no xs:integer."),
        _ => throw new XPathException("The value is no xs:integer."),
    };

    public static double ToDouble(object item) => item switch
    {
        double d => d,
        decimal d => (double)d,
        BigInteger i => (double)i,
        bool b => b ? 1 : 0,
        string or Untyped => StringOf(item).Trim() switch
        {
            "NaN" => double.NaN,
            "INF" => double.PositiveInfinity,
            "-INF" => double.NegativeInfinity,
            var t => DoubleForm().IsMatch(t) ? double.Parse(t, NumberStyles.Float, CultureInfo.InvariantCulture) : throw new XPathException($"„{t}“ is no xs:double."),
        },
        _ => throw new XPathException("The value is no xs:double."),
    };

    public static DateOnly ToDate(object item)
        => item is DateOnly d ? d
            : DateForm().Match(StringOf(item).Trim()) is { Success: true } m && DateOnly.TryParseExact(m.Groups[1].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date
            : throw new XPathException($"„{StringOf(item)}“ is no xs:date.");

    public static bool ToBoolean(object item) => item switch
    {
        bool b => b,
        string or Untyped => StringOf(item).Trim() switch
        {
            "true" or "1" => true,
            "false" or "0" => false,
            var t => throw new XPathException($"„{t}“ is no xs:boolean."),
        },
        _ => Boolean([item]),
    };

    /// <summary>A value as the given type ("xs:decimal").</summary>
    public static object Cast(object item, string type) => type switch
    {
        "xs:decimal" => ToDecimal(item),
        "xs:integer" or "xs:int" => ToInteger(item),
        "xs:double" or "xs:float" => ToDouble(item),
        "xs:string" => StringOf(item),
        "xs:boolean" => ToBoolean(item),
        "xs:date" => ToDate(item),
        _ => throw new XPathException($"The type {type} is not supported."),
    };

    // ------------------------------------------------------------------------------------------------------------ comparing and calculating

    private static bool IsNumber(object item) => item is BigInteger or decimal or double;

    /// <summary>Two single values in the order of their common type: below 0, 0, above 0; null when one of them is not a number (NaN).</summary>
    private static int? Order(object a, object b, bool isValueComparison)
    {
        if (isValueComparison)
        {
            // eq, lt ...: an untyped value is a text.
            a = a is Untyped ua ? ua.Text : a;
            b = b is Untyped ub ? ub.Text : b;
        }
        else
        {
            // =, < ...: an untyped value takes the type of the other side, a number then as xs:double.
            a = a is Untyped x ? Convert(x, b) : a;
            b = b is Untyped y ? Convert(y, a) : b;
        }

        if (IsNumber(a) && IsNumber(b))
        {
            if (a is double || b is double)
            {
                double p = ToDouble(a), q = ToDouble(b);
                return double.IsNaN(p) || double.IsNaN(q) ? null : p.CompareTo(q);
            }

            return a is BigInteger i && b is BigInteger j ? i.CompareTo(j) : ToDecimal(a).CompareTo(ToDecimal(b));
        }

        return (a, b) switch
        {
            (string s, string t) => string.CompareOrdinal(s, t),
            (bool s, bool t) => s.CompareTo(t),
            (DateOnly s, DateOnly t) => s.CompareTo(t),
            _ => throw new XPathException("The values cannot be compared."),
        };

        static object Convert(Untyped value, object other) => other switch
        {
            BigInteger or decimal or double => ToDouble(value),
            bool => ToBoolean(value),
            DateOnly => ToDate(value),
            _ => value.Text,
        };
    }

    public static bool Compare(object a, object b, string op, bool isValueComparison)
    {
        var order = Order(a, b, isValueComparison);
        return op switch
        {
            "=" or "eq" => order == 0,
            "!=" or "ne" => order != 0,
            "<" or "lt" => order < 0,
            "<=" or "le" => order <= 0,
            ">" or "gt" => order > 0,
            _ => order >= 0,
        };
    }

    public static object Calculate(object a, object b, string op)
    {
        a = a is Untyped ? ToDouble(a) : a;
        b = b is Untyped ? ToDouble(b) : b;
        if (!IsNumber(a) || !IsNumber(b))
        {
            throw new XPathException("Only numbers can be calculated with.");
        }

        try
        {
            if (a is double || b is double)
            {
                double p = ToDouble(a), q = ToDouble(b);
                return op switch { "+" => p + q, "-" => p - q, "*" => p * q, "div" => p / q, "mod" => p % q, _ => new BigInteger(Math.Truncate(p / q)) };
            }

            if (a is BigInteger i && b is BigInteger j && op != "div")
            {
                return op switch { "+" => i + j, "-" => i - j, "*" => i * j, "mod" => BigInteger.Remainder(i, j), _ => BigInteger.Divide(i, j) };
            }

            decimal m = ToDecimal(a), n = ToDecimal(b);
            return op switch { "+" => m + n, "-" => m - n, "*" => m * n, "div" => m / n, "mod" => m % n, _ => new BigInteger(decimal.Truncate(m / n)) };
        }
        catch (Exception ex) when (ex is DivideByZeroException or OverflowException)
        {
            throw new XPathException(ex.Message);
        }
    }

    /// <summary>round(): a half goes up, also below zero.</summary>
    public static object Round(object item) => item switch
    {
        Untyped => Round(ToDouble(item)),
        double d => Math.Floor(d + 0.5),
        decimal d => decimal.Floor(d + 0.5m),
        _ => item,
    };

    public static string NormalizeSpace(string text)
    {
        var result = new StringBuilder(text.Length);
        var space = false;
        foreach (var c in text)
        {
            if (c is ' ' or '\t' or '\r' or '\n')
            {
                space = result.Length > 0;
                continue;
            }

            if (space)
            {
                result.Append(' ');
                space = false;
            }

            result.Append(c);
        }

        return result.ToString();
    }
}
