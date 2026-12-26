using System.Globalization;
using System.Text.RegularExpressions;

namespace InvoiceMesh.Core.Extraction;

/// <summary>
/// Numbers, dates and identifiers as people write them on invoices in several languages: <c>1.234,56</c>, <c>1,234.56</c>, <c>1 234,56 €</c>,
/// <c>18.10.2026</c>, <c>18 octobre 2026</c>, <c>October 18, 2026</c>, IBANs with spaces. Each parser says whether it was sure.
/// </summary>
public static partial class TextValues
{
    [GeneratedRegex(@"\b(\d{4})([-/])(\d{1,2})\2(\d{1,2})\b")]
    private static partial Regex IsoDateRegex();

    [GeneratedRegex(@"(?<![\d.,/\-])(\d{1,2})\s?([./-])\s?(\d{1,2})\s?\2\s?(\d{4}|\d{2})\b(?![/\-]\d)")]
    private static partial Regex NumericDateRegex();

    [GeneratedRegex(@"(?<![\d.,/\-])(\d{1,2})(?:\.|st|nd|rd|th|er|º|°)?[ \u00A0\-/]{1,2}(?:de\s+)?(\p{L}{3,12})\.?[ \u00A0\-/,]{1,2}(?:de\s+)?(\d{4})\b")]
    private static partial Regex DayMonthNameRegex();

    [GeneratedRegex(@"\b(\p{L}{3,12})\.?\s+(\d{1,2})(?:st|nd|rd|th)?,?\s+(\d{4})\b")]
    private static partial Regex MonthNameDayRegex();

    private static readonly Dictionary<string, int> MonthNames = BuildMonths();

    private static Dictionary<string, int> BuildMonths()
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        string[][] names =
        [
            ["januar", "jänner", "january", "janvier", "enero", "gennaio", "januari", "janeiro", "stycznia", "styczeń", "ledna", "leden", "jan"],
            ["februar", "february", "février", "fevrier", "febrero", "febbraio", "februari", "fevereiro", "lutego", "luty", "února", "únor", "feb", "febr", "fév"],
            ["märz", "maerz", "march", "mars", "marzo", "maart", "marts", "março", "marca", "marzec", "března", "březen", "mär", "mar", "mrz"],
            ["april", "avril", "abril", "aprile", "kwietnia", "kwiecień", "dubna", "duben", "apr", "avr"],
            ["mai", "may", "mayo", "maggio", "mei", "maj", "maio", "maja", "května", "květen"],
            ["juni", "june", "juin", "junio", "giugno", "junho", "czerwca", "czerwiec", "června", "červen", "jun"],
            ["juli", "july", "juillet", "julio", "luglio", "julho", "lipca", "lipiec", "července", "červenec", "jul", "juil"],
            ["august", "août", "aout", "agosto", "augustus", "augusti", "sierpnia", "sierpień", "srpna", "srpen", "aug"],
            ["september", "septembre", "septiembre", "settembre", "setembro", "września", "wrzesień", "září", "sep", "sept"],
            ["oktober", "october", "octobre", "octubre", "ottobre", "outubro", "października", "październik", "října", "říjen", "okt", "oct"],
            ["november", "novembre", "noviembre", "novembro", "listopada", "listopadu", "nov"],
            ["dezember", "december", "décembre", "decembre", "diciembre", "dicembre", "desember", "dezembro", "grudnia", "grudzień", "prosince", "prosinec", "dez", "dec", "déc", "des"],
        ];
        for (var m = 0; m < names.Length; m++)
        {
            foreach (var n in names[m])
            {
                map[n] = m + 1;
            }
        }

        return map;
    }

    /// <summary>
    /// Reads an amount: the last separator followed by exactly two digits is the decimal one. "(12,00)" and "12,00-" are negative.
    /// </summary>
    public static bool TryParseAmount(string text, out decimal value)
    {
        value = 0;
        // "650,-" and "4'250.–": the dash stands for the cents, it is no minus.
        var t = CentsDashRegex().Replace(text.Trim(), string.Empty).Replace('−', '-');
        var negative = t.StartsWith('-') || t.EndsWith('-') || (t.StartsWith('(') && t.EndsWith(')'));
        t = NoNumberRegex().Replace(t, string.Empty);
        if (t.Length == 0)
        {
            return false;
        }

        var lastDot = t.LastIndexOf('.');
        var lastComma = t.LastIndexOf(',');
        var decimalAt = Math.Max(lastDot, lastComma);
        string integerPart, fraction;
        if (decimalAt >= 0 && t.Length - decimalAt - 1 is 1 or 2)
        {
            integerPart = t[..decimalAt];
            fraction = t[(decimalAt + 1)..];
        }
        else if (decimalAt >= 0 && t.Length - decimalAt - 1 == 3 && (lastDot < 0 || lastComma < 0) && t.Count(c => c == t[decimalAt]) == 1 && decimalAt <= 3)
        {
            // "1.234" or "1,234": a thousands separator in a money context (amounts with three decimals are rare on invoices).
            integerPart = t;
            fraction = string.Empty;
        }
        else if (decimalAt >= 0 && t.Length - decimalAt - 1 > 3)
        {
            return false;
        }
        else
        {
            integerPart = t;
            fraction = string.Empty;
        }

        integerPart = integerPart.Replace(".", string.Empty, StringComparison.Ordinal).Replace(",", string.Empty, StringComparison.Ordinal);
        if (integerPart.Length == 0)
        {
            integerPart = "0";
        }

        if (!decimal.TryParse(integerPart + (fraction.Length > 0 ? "." + fraction : string.Empty), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value))
        {
            return false;
        }

        if (negative)
        {
            value = -value;
        }

        return true;
    }

    [GeneratedRegex(@"[.,]\s?[-–—]{1,2}(?=\D*$)")]
    private static partial Regex CentsDashRegex();

    /// <summary>A plain number (a quantity, a percentage): "2", "1,5", "0.25".</summary>
    public static bool TryParseNumber(string text, out decimal value)
    {
        var t = text.Trim().TrimEnd('%').Trim();
        if (WholeRegex().IsMatch(t))
        {
            return decimal.TryParse(t, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
        }

        if (FractionRegex().IsMatch(t))
        {
            return decimal.TryParse(t.Replace(',', '.'), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value);
        }

        return TryParseAmount(t, out value);
    }

    /// <summary>A date and where it stands in a text.</summary>
    public readonly record struct FoundDate(int Index, int Length, DateOnly Date, bool Ambiguous);

    /// <summary>
    /// Finds the first date in a text. Numeric dates are read day first (Europe); with <paramref name="monthFirst"/> (American text) a date whose
    /// first number could be a month is read month first, which is reported as less sure.
    /// </summary>
    public static bool TryFindDate(string text, bool monthFirst, out DateOnly date, out bool ambiguous)
    {
        var dates = FindDates(text, monthFirst);
        (date, ambiguous) = dates.Count == 0 ? (default, false) : (dates[0].Date, dates[0].Ambiguous && monthFirst);
        return dates.Count > 0;
    }

    /// <summary>All dates of a text in the order they stand in it.</summary>
    public static IReadOnlyList<FoundDate> FindDates(string text, bool monthFirst)
    {
        if (!text.Any(char.IsDigit))
        {
            return [];
        }

        static int I(Group g) => int.Parse(g.Value, CultureInfo.InvariantCulture);
        var found = new List<FoundDate>();
        void Add(Match m, int year, int month, int day, bool ambiguous = false)
        {
            if (TryDate(year, month, day, out var d))
            {
                found.Add(new FoundDate(m.Index, m.Length, d, ambiguous));
            }
        }

        foreach (Match m in IsoDateRegex().Matches(text))
        {
            Add(m, I(m.Groups[1]), I(m.Groups[3]), I(m.Groups[4]));
        }

        foreach (Match m in NumericDateRegex().Matches(text))
        {
            var (a, b, y) = (I(m.Groups[1]), I(m.Groups[3]), I(m.Groups[4]));
            y = y < 100 ? y + 2000 : y;
            var slash = m.Groups[2].Value == "/";
            var (day, month) = monthFirst && slash && a <= 12 ? (b, a) : (a, b);

            // 10/25/2026 cannot be read day first: the other order is the only one possible, so it is not ambiguous.
            if (!TryDate(y, month, day, out _))
            {
                Add(m, y, day, month);
            }
            else
            {
                Add(m, y, month, day, slash && a <= 12 && b <= 12 && a != b);
            }
        }

        foreach (Match m in DayMonthNameRegex().Matches(text))
        {
            if (MonthNames.TryGetValue(m.Groups[2].Value, out var month))
            {
                Add(m, I(m.Groups[3]), month, I(m.Groups[1]));
            }
        }

        foreach (Match m in MonthNameDayRegex().Matches(text))
        {
            if (MonthNames.TryGetValue(m.Groups[1].Value, out var month))
            {
                Add(m, I(m.Groups[3]), month, I(m.Groups[2]));
            }
        }

        found.Sort((x, y) => x.Index.CompareTo(y.Index));
        return found;
    }

    private static bool TryDate(int year, int month, int day, out DateOnly date)
    {
        date = default;
        if (year is < 1990 or > 2100 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month))
        {
            return false;
        }

        date = new DateOnly(year, month, day);
        return true;
    }

    /// <summary>Checks the check digits of an IBAN (ISO 13616, modulo 97).</summary>
    public static bool IsValidIban(string? iban)
    {
        if (string.IsNullOrWhiteSpace(iban))
        {
            return false;
        }

        var s = iban.Replace(" ", string.Empty, StringComparison.Ordinal).ToUpperInvariant();
        if (s.Length is < 15 or > 34 || !IbanShapeRegex().IsMatch(s))
        {
            return false;
        }

        var rearranged = s[4..] + s[..4];
        var remainder = 0;
        foreach (var c in rearranged)
        {
            var digits = char.IsLetter(c) ? (c - 'A' + 10).ToString(CultureInfo.InvariantCulture) : c.ToString();
            foreach (var d in digits)
            {
                remainder = (remainder * 10 + (d - '0')) % 97;
            }
        }

        return remainder == 1;
    }

    /// <summary>How long an IBAN is in the countries whose account numbers have digits only: there a letter can only be a misread digit.</summary>
    private static readonly Dictionary<string, int> DigitOnlyIbans = new(StringComparer.Ordinal)
    {
        ["DE"] = 22, ["AT"] = 20, ["BE"] = 16, ["CZ"] = 24, ["DK"] = 18, ["EE"] = 20, ["ES"] = 24, ["FI"] = 18, ["HR"] = 21, ["HU"] = 28, ["LT"] = 20,
        ["NO"] = 15, ["PL"] = 28, ["PT"] = 25, ["SE"] = 24, ["SI"] = 19, ["SK"] = 24,
    };

    private static readonly Dictionary<string, int> IbanLengths = new(DigitOnlyIbans, StringComparer.Ordinal)
    {
        ["BG"] = 22, ["CH"] = 21, ["CY"] = 28, ["FR"] = 27, ["GB"] = 22, ["GR"] = 27, ["IE"] = 22, ["IT"] = 27, ["LI"] = 21, ["LU"] = 20, ["LV"] = 21, ["MC"] = 27, ["MT"] = 31, ["NL"] = 18, ["RO"] = 24, ["SM"] = 27,
    };

    [GeneratedRegex(@"(?<![\p{L}\d])[A-Z]{2}\d{2}(?:[ \u00A0]?[A-Z0-9]){11,30}")]
    private static partial Regex IbanRegex();

    /// <summary>The IBANs of a text whose check digits are right, with their places. What follows an IBAN without a separator ("... 51 BIC") is not part of it.</summary>
    public static IEnumerable<(int Index, string Iban)> FindIbans(string text)
    {
        foreach (Match m in IbanRegex().Matches(text))
        {
            var compact = CompactId(m.Value);
            if (IbanLengths.TryGetValue(compact[..2], out var length))
            {
                if (compact.Length >= length && IsValidIban(compact[..length]))
                {
                    yield return (m.Index, compact[..length]);
                }
            }
            else if (IsValidIban(compact))
            {
                yield return (m.Index, compact);
            }
        }
    }

    private const string MisreadLetters = "OIlSBZG";

    private const string MeantDigits = "0115826";

    [GeneratedRegex(@"(?<![\p{L}\d])[A-Z]{2} ?[0-9OIlSBZG]{2}(?: ?[A-Z0-9l]{4}){2,7}(?: ?[A-Z0-9l]{1,3})?(?![\p{L}\d])")]
    private static partial Regex MisreadIbanRegex();

    /// <summary>
    /// An IBAN that text recognition got nearly right: a letter that looks like a digit stands where only a digit can be (<c>DEO2 1203 ...</c>). The digits are put in only
    /// when the check digits then fit, so that a wrong account never comes out of it. <paramref name="changed"/> says what was replaced ("O → 0").
    /// </summary>
    public static bool TryRepairIban(string text, out string iban, out string changed)
    {
        foreach (Match m in MisreadIbanRegex().Matches(text))
        {
            var raw = m.Value.Replace(" ", string.Empty, StringComparison.Ordinal);
            var digitsOnly = DigitOnlyIbans.TryGetValue(raw[..2], out var length);
            if (digitsOnly && raw.Length < length)
            {
                continue;
            }

            var chars = (digitsOnly ? raw[..length] : raw).ToCharArray();
            var replaced = new List<string>();
            for (var i = 2; i < (digitsOnly ? chars.Length : 4); i++)
            {
                if (MisreadLetters.IndexOf(chars[i], StringComparison.Ordinal) is var at && at >= 0)
                {
                    replaced.Add($"{chars[i]} → {MeantDigits[at]}");
                    chars[i] = MeantDigits[at];
                }
            }

            var candidate = new string(chars);
            if (replaced.Count > 0 && IsValidIban(candidate))
            {
                iban = candidate.ToUpperInvariant();
                changed = string.Join(", ", replaced.Distinct());
                return true;
            }
        }

        iban = changed = string.Empty;
        return false;
    }

    /// <summary>What follows the two letters of the country.</summary>
    private static readonly Dictionary<string, Regex> VatPatterns = new(StringComparer.Ordinal)
    {
        ["AT"] = new(@"^ATU\d{8}$"), ["BE"] = new(@"^BE[01]\d{9}$"), ["BG"] = new(@"^BG\d{9,10}$"), ["CY"] = new(@"^CY\d{8}[A-Z]$"), ["CZ"] = new(@"^CZ\d{8,10}$"), ["DE"] = new(@"^DE\d{9}$"),
        ["DK"] = new(@"^DK\d{8}$"), ["EE"] = new(@"^EE\d{9}$"), ["EL"] = new(@"^EL\d{9}$"), ["ES"] = new(@"^ES[A-Z0-9]\d{7}[A-Z0-9]$"), ["FI"] = new(@"^FI\d{8}$"), ["FR"] = new(@"^FR[A-HJ-NP-Z0-9]{2}\d{9}$"),
        ["HR"] = new(@"^HR\d{11}$"), ["HU"] = new(@"^HU\d{8}$"), ["IE"] = new(@"^IE\d[A-Z0-9+*]\d{5}[A-Z]{1,2}$"), ["IT"] = new(@"^IT\d{11}$"), ["LT"] = new(@"^LT(\d{9}|\d{12})$"), ["LU"] = new(@"^LU\d{8}$"),
        ["LV"] = new(@"^LV\d{11}$"), ["MT"] = new(@"^MT\d{8}$"), ["NL"] = new(@"^NL\d{9}B\d{2}$"), ["PL"] = new(@"^PL\d{10}$"), ["PT"] = new(@"^PT\d{9}$"), ["RO"] = new(@"^RO\d{2,10}$"), ["SE"] = new(@"^SE\d{12}$"),
        ["SI"] = new(@"^SI\d{8}$"), ["SK"] = new(@"^SK\d{10}$"), ["GB"] = new(@"^GB(\d{9}|\d{12})$"), ["XI"] = new(@"^XI\d{9}$"), ["CH"] = new(@"^CHE\d{9}(MWST|TVA|IVA)?$"), ["NO"] = new(@"^NO\d{9}(MVA)?$"),
    };

    /// <summary>Whether a text is a VAT identification number in the form of its country (not the check digits, which differ per country).</summary>
    public static bool LooksLikeVatId(string candidate) => candidate.Length > 2 && VatPatterns.TryGetValue(candidate[..2], out var pattern) && pattern.IsMatch(candidate);

    [GeneratedRegex(@"(?<![\p{L}\d])(?:ATU|CHE|[A-Z]{2})(?:[ \u00A0.\-]?[0-9A-Z]){7,16}(?![\p{L}\d])")]
    private static partial Regex VatCandidateRegex();

    /// <summary>The places of a text with a VAT identification number in the form of its country, however it is spaced.</summary>
    public static IEnumerable<(int Index, int Length, string Id)> FindVatIds(string text)
    {
        // "TVA FR98765432109": the first two capitals of a word before the id look like a country, too, so every start is tried.
        for (var m = VatCandidateRegex().Match(text); m.Success;)
        {
            var found = 0;
            for (var length = VatPatterns.ContainsKey(m.Value[..2]) ? m.Length : 0; length >= 8 && found == 0; length--)
            {
                // The characters behind it may be the next word ("DE 811 907 980 BIC"): the longest part that has the form of an id counts.
                var part = m.Value[..length];
                if (!char.IsLetterOrDigit(part[^1]) || length < m.Length && char.IsLetterOrDigit(m.Value[length]))
                {
                    continue;
                }

                var id = CompactId(part);
                if (LooksLikeVatId(id))
                {
                    found = length;
                    yield return (m.Index, length, id);
                }
            }

            m = VatCandidateRegex().Match(text, m.Index + Math.Max(1, found));
        }
    }

    // A telephone number behind its label. The label is a word of its own: "Projekt 2026-0815" has none, although it ends in a "t".
    [GeneratedRegex(@"(?<!\p{L})(?:tel(?:efon|ephone|éfono|efono|efone|efoon|efonnummer)?|t[ée]l[ée]?phone|phone|fon|tfn|tlf|tél|mobil(?:e|funk|telefon)?|handy|telefonnr|(?<=^\s*)t(?=\s0\d)|t(?=\s?[.:]|\s\+\d))(?:\s{0,3}(?:nr|no)\b)?[\s.:]{0,60}(\+?\(?\d(?:(?:[ \u00A0]|[ \u00A0]?[/().\-–]{1,2}[ \u00A0]?)?\d){5,})", RegexOptions.IgnoreCase)]
    private static partial Regex LabelledPhoneRegex();

    /// <summary>Telephone numbers behind their label; the number is the first group.</summary>
    public static MatchCollection LabelledPhones(string text) => LabelledPhoneRegex().Matches(text);

    /// <summary>A VAT id without the spaces, dots and dashes people write into it.</summary>
    public static string CompactId(string text) => SeparatorRegex().Replace(text.ToUpperInvariant(), string.Empty);

    [GeneratedRegex(@"[\s.\-]")]
    private static partial Regex SeparatorRegex();

    [GeneratedRegex(@"[^\d.,]")]
    private static partial Regex NoNumberRegex();

    [GeneratedRegex(@"^-?\d+$")]
    private static partial Regex WholeRegex();

    [GeneratedRegex(@"^-?\d+[.,]\d{1,4}$")]
    private static partial Regex FractionRegex();

    [GeneratedRegex(@"^[A-Z]{2}[0-9]{2}[A-Z0-9]+$")]
    private static partial Regex IbanShapeRegex();
}
