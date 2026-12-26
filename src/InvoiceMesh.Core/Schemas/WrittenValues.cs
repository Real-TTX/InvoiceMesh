using System.Globalization;
using System.Text.RegularExpressions;
using InvoiceMesh.Core.Extraction;
using InvoiceMesh.Core.Validation;

namespace InvoiceMesh.Core.Schemas;

/// <summary>
/// Who wrote a value. It decides what is certain about it: "1.250" is one and a quarter in the XML of an invoice, one thousand two hundred and fifty when a person typed it
/// into this (German) program, and could be either on a sheet of paper.
/// </summary>
public enum Notation
{
    /// <summary>Read from paper: only what can mean one thing is taken.</summary>
    Unknown,

    /// <summary>Written by a program: a dot before the decimals, no grouping, dates as yyyy-MM-dd.</summary>
    Plain,

    /// <summary>Typed by a person into the program: a comma before the decimals, a dot between thousands, the day before the month.</summary>
    German,

    /// <summary>
    /// Typed into the form of a document, where a wrong value would stand in the invoice: as <see cref="German"/>, but "158.125" is asked back. It is German for 158125, and just as often
    /// copied from an XML that says 158,125.
    /// </summary>
    Form,
}

/// <summary>
/// Numbers as people write them in German, English, French or Swiss: "1.234,56", "1,234.56", "1 234,56 €", "1'234.50 CHF", "(12,00)". The whole text has to be the number, with at
/// most a sign and a currency or a percent sign: "KST 47-12" is no number. A text that can mean two numbers is refused and never guessed, because a guess is wrong by a factor of 1000.
/// </summary>
public static partial class WrittenNumber
{
    [GeneratedRegex(@"^\d+$")]
    private static partial Regex Whole();

    // One kind of grouping (dot, comma, space, apostrophe) in threes, then maybe the other separator and the decimals.
    [GeneratedRegex(@"^\d{1,3}(?:(?<g>[., '])\d{3})(?:\k<g>\d{3})*(?:(?!\k<g>)(?<d>[.,])(?<f>\d+))?$")]
    private static partial Regex Grouped();

    [GeneratedRegex(@"^(?<i>\d*)(?<d>[.,])(?<f>\d+)$")]
    private static partial Regex OneSeparator();

    private static readonly string[] Symbols = ["€", "$", "£", "¥", "%", "Euro"];

    /// <summary>Reads a number; <paramref name="problem"/> says in words why it could not be read.</summary>
    public static bool TryRead(string text, Notation notation, out decimal value, out string? problem)
    {
        problem = null;
        if (notation == Notation.Plain && decimal.TryParse(text.Trim(), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out value))
        {
            return true;
        }

        if (!TryBody(text, out var body, out var negative))
        {
            return No(text, out value, out problem);
        }

        string? digits = null;
        if (Whole().IsMatch(body))
        {
            digits = body;
        }
        else if (OneSeparator().Match(body) is { Success: true } one)
        {
            var (whole, fraction) = (one.Groups["i"].Value, one.Groups["f"].Value);
            var isComma = one.Groups["d"].Value == ",";
            if (fraction.Length != 3 || whole.Length > 3 || whole.TrimStart('0').Length == 0)
            {
                digits = $"{whole}.{fraction}";
            }
            else if (notation == Notation.German || (notation == Notation.Form && isComma))
            {
                digits = isComma ? $"{whole}.{fraction}" : whole + fraction;
            }
            else if (notation == Notation.Form)
            {
                value = 0;
                problem = $"Meinst du {whole},{fraction} oder {whole}.{fraction},00?";
                return false;
            }
            else
            {
                value = 0;
                var trimmed = fraction.TrimEnd('0');
                problem = $"„{text.Trim()}“ ist nicht eindeutig: {whole}{fraction} oder {whole}{(trimmed.Length > 0 ? "," + trimmed : "")}?";
                return false;
            }
        }
        else if (Grouped().Match(body) is { Success: true } grouped)
        {
            var end = grouped.Groups["d"].Success ? grouped.Groups["d"].Index : body.Length;
            digits = Digits(body[..end]) + (grouped.Groups["f"].Success ? "." + grouped.Groups["f"].Value : "");
        }

        return digits is null ? No(text, out value, out problem) : Parse(digits, negative, text, out value, out problem);
    }

    /// <summary>Reads a number whose decimal separator is known ("," or "."): "1.250" is 1250 with a comma and 1.25 with a dot.</summary>
    public static bool TryRead(string text, char decimalSeparator, out decimal value, out string? problem)
    {
        if (!TryBody(text, out var body, out var negative))
        {
            return No(text, out value, out problem);
        }

        var at = body.IndexOf(decimalSeparator, StringComparison.Ordinal);
        var (whole, fraction) = at < 0 ? (body, "") : (body[..at], body[(at + 1)..]);
        var isWhole = Whole().IsMatch(whole) || (whole.Length == 0 && at >= 0) || (Grouped().Match(whole) is { Success: true } g && !g.Groups["d"].Success && g.Groups["g"].Value[0] != decimalSeparator);
        return isWhole && (at < 0 || Whole().IsMatch(fraction)) ? Parse(Digits(whole) + (fraction.Length > 0 ? "." + fraction : ""), negative, text, out value, out problem) : No(text, out value, out problem);
    }

    private static string Digits(string text) => new([.. text.Where(char.IsAsciiDigit)]);

    private static bool Parse(string digits, bool negative, string text, out decimal value, out string? problem)
    {
        problem = null;
        if (!decimal.TryParse(digits, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value))
        {
            return No(text, out value, out problem);
        }

        value = negative ? -value : value;
        return true;
    }

    private static bool No(string text, out decimal value, out string? problem)
    {
        value = 0;
        problem = $"„{text.Trim()}“ ist keine Zahl.";
        return false;
    }

    /// <summary>The number without its sign and its currency; false when something else is left that does not belong to a number.</summary>
    private static bool TryBody(string text, out string body, out bool negative)
    {
        negative = false;
        var t = text.Trim().Replace('\u2212', '-').Replace('\u2019', '\'').Replace('\u00a0', ' ').Replace('\u202f', ' ').Replace('\u2009', ' ');
        var signs = 0;
        var units = 0;
        if (t.StartsWith('(') && t.EndsWith(')'))
        {
            (negative, signs, t) = (true, 1, t[1..^1].Trim());
        }

        // The sign and the currency may stand on either side and in either order: "- 12,00 €", "EUR -12,00", "12,00- EUR".
        for (var again = true; again && t.Length > 0;)
        {
            again = false;
            if (signs == 0 && (t[0] is '-' or '+' || t[^1] == '-'))
            {
                (negative, signs, again) = (t[0] == '-' || t[^1] == '-', 1, true);
                t = (t[0] is '-' or '+' ? t[1..] : t[..^1]).Trim();
            }
            else if (units == 0 && UnitOf(t) is { } unit)
            {
                (units, again) = (1, true);
                t = (t.StartsWith(unit, StringComparison.OrdinalIgnoreCase) ? t[unit.Length..] : t[..^unit.Length]).Trim();
            }
        }

        body = t;
        return t.Length > 0 && t.All(c => char.IsAsciiDigit(c) || c is '.' or ',' or ' ' or '\'');
    }

    private static string? UnitOf(string t)
    {
        if (Symbols.FirstOrDefault(s => t.StartsWith(s, StringComparison.OrdinalIgnoreCase) || t.EndsWith(s, StringComparison.OrdinalIgnoreCase)) is { } symbol)
        {
            return symbol;
        }

        return t.Length <= 3 ? null : new[] { t[..3], t[^3..] }.FirstOrDefault(CodeLists.Currencies.Contains);
    }
}

/// <summary>
/// Dates as people write them: "2026-10-18", "18.10.2026", "18/10/2026", "18 octobre 2026", "October 18, 2026". The whole text has to be the date. "10/11/2026" is October in America
/// and November in Europe: it is refused unless it is known who wrote it.
/// </summary>
public static partial class WrittenDate
{
    [GeneratedRegex(@"^(\d{4})-(\d{1,2})-(\d{1,2})(?:[T ]\d{2}:\d{2}.*|Z|[+-]\d{2}:\d{2})?$")]
    private static partial Regex Iso();

    [GeneratedRegex(@"^(\d{4})(\d{2})(\d{2})$")]
    private static partial Regex Compact();

    [GeneratedRegex(@"^(\d{1,2})\s?([./-])\s?(\d{1,2})\s?\2\s?(\d{4}|\d{2})$")]
    private static partial Regex Numeric();

    [GeneratedRegex(@"^(?:\p{L}+,?\s+)?(\d{1,2})(?:\.|er|st|nd|rd|th)?\s+(?:de\s+|of\s+)?(\p{L}+)\.?,?\s+(?:de\s+)?(\d{4})$", RegexOptions.IgnoreCase)]
    private static partial Regex DayName();

    [GeneratedRegex(@"^(?:\p{L}+,\s+)?(\p{L}+)\.?\s+(\d{1,2})(?:st|nd|rd|th)?,?\s+(\d{4})$", RegexOptions.IgnoreCase)]
    private static partial Regex NameDay();

    public static bool TryRead(string text, Notation notation, out DateOnly date, out string? problem)
    {
        problem = null;
        var t = text.Trim();
        if (Iso().Match(t) is { Success: true } iso)
        {
            return Date(iso, 1, 2, 3, t, out date, out problem);
        }

        if (Compact().Match(t) is { Success: true } compact)
        {
            return Date(compact, 1, 2, 3, t, out date, out problem);
        }

        if (Numeric().Match(t) is { Success: true } numeric)
        {
            var (a, b) = (Int(numeric, 1), Int(numeric, 3));
            if (a > 12 || b > 12 || a == b || numeric.Groups[2].Value == "." || notation is Notation.German or Notation.Form)
            {
                // Only one order can be meant: 10/25/2026 is the 25th of October, everything else has the day first.
                return b > 12 && a <= 12 ? Date(numeric, 4, 1, 3, t, out date, out problem) : Date(numeric, 4, 3, 1, t, out date, out problem);
            }

            date = default;
            problem = $"„{t}“ ist nicht eindeutig: der {a}.{b}. oder der {b}.{a}.?";
            return false;
        }

        // The names of the months in several languages are known to the reader of the texts; the form around them is checked here, so that no other word is part of the date.
        if ((DayName().Match(t) is { Success: true } day && TextValues.TryFindDate($"{day.Groups[1].Value} {day.Groups[2].Value} {day.Groups[3].Value}", false, out date, out _))
            || (NameDay().Match(t) is { Success: true } name && TextValues.TryFindDate($"{name.Groups[1].Value} {name.Groups[2].Value}, {name.Groups[3].Value}", false, out date, out _)))
        {
            return true;
        }

        return No(t, out date, out problem);
    }

    private static int Int(Match m, int group) => int.Parse(m.Groups[group].Value, CultureInfo.InvariantCulture);

    private static bool Date(Match m, int year, int month, int day, string text, out DateOnly date, out string? problem)
    {
        problem = null;
        var y = Int(m, year);
        y = m.Groups[year].Length == 2 ? 2000 + y : y;
        if (y < 1 || Int(m, month) is < 1 or > 12 || Int(m, day) < 1 || Int(m, day) > DateTime.DaysInMonth(y, Int(m, month)))
        {
            return No(text, out date, out problem);
        }

        date = new DateOnly(y, Int(m, month), Int(m, day));
        return true;
    }

    private static bool No(string text, out DateOnly date, out string? problem)
    {
        date = default;
        problem = $"„{text}“ ist kein Datum.";
        return false;
    }
}
