using System.Globalization;
using System.Text.RegularExpressions;

namespace InvoiceMesh.Core.Extraction;

/// <summary>Which character separates the decimals in a text; it decides what "1.500" is.</summary>
internal enum DecimalMark
{
    Unknown,
    Comma,
    Point,
}

/// <summary>A number where it stands in a row of the text.</summary>
/// <param name="Start">The place of its first character, with a sign and a currency that belong to it.</param>
/// <param name="Decimals">How many decimals are written.</param>
/// <param name="Dash">Written with a dash for the cents ("650,-").</param>
/// <param name="Currency">The currency right beside it, as a code or a sign.</param>
internal sealed record TextNumber(int Start, int End, decimal Value, int Decimals, bool Dash, string? Currency)
{
    /// <summary>A percent sign follows.</summary>
    public bool IsPercent { get; init; }

    /// <summary>Letters follow without a space ("180x80", "5G"): a size or a name, unless they are a unit.</summary>
    public bool IsGlued { get; init; }

    /// <summary>What the same characters mean when the separator is read the other way ("1.500": 1500 or 1.5).</summary>
    public decimal? Other { get; init; }

    /// <summary>The number together with the digits before a plain space ("3 058,94"): two columns or one amount, which only the surroundings can tell.</summary>
    public TextNumber? Joined { get; init; }

    /// <summary>Written the way amounts are: two decimals, a dash for the cents, or a currency beside it.</summary>
    public bool IsMoney => !IsPercent && !IsGlued && (Decimals == 2 || Dash || Currency is not null);
}

/// <summary>Finds the numbers of a row: with their place, their sign and currency, and the second way to read them where the writing is ambiguous.</summary>
internal static partial class TextNumbers
{
    /// <summary>Stands for characters that are no numbers (dates, times, addresses of any kind); one for one, so that places stay the same.</summary>
    public const char Blank = '\uE000';

    public const string CurrencyCodes = "EUR|USD|GBP|CHF|SEK|NOK|DKK|PLN|CZK|HUF|RON|BGN|JPY|CNY|CAD|AUD|ISK|TRY";

    /// <summary>
    /// An amount, a quantity or a price has at most this many digits before its decimals. A longer group (a tracking number, an EAN, an SSCC, the number of a SIM card) is a name written in digits:
    /// it counts nothing, and nothing is calculated with it.
    /// </summary>
    public const int MaxDigits = 12;

    private const string CurrencyMarks = @"CA?\$|US\$|A\$|€|£|\$|¥|zł|Kč|Ft|kr\.?|S?Fr\.?|" + CurrencyCodes;

    // Thousands are grouped by a dot, a comma, an apostrophe (Switzerland) or a space that does not break (France); a plain space is offered as a second reading only.
    [GeneratedRegex(@"(?<![\p{L}\d.,/_'’\uE000])(?<![\p{L}\d\uE000][-–−])(?<n>\d{1,3}(?<g>[.,'’\u00A0\u202F\u2009])\d{3}(?!\d)(?:\k<g>\d{3}(?!\d))*(?:(?!\k<g>)[.,]\d{1,4}(?!\d))?|\d+(?:[.,]\d{1,6}(?!\d))?)(?<dash>[.,]\s?[-–—]{1,2}(?![\d\p{L}]))?(?!\d|[.,]\d|[-–/]\d|\uE000)")]
    private static partial Regex NumberRegex();

    [GeneratedRegex(@"(?<![\p{L}])(?<c>" + CurrencyMarks + @")[ \u00A0]{0,12}$")]
    private static partial Regex CurrencyBeforeRegex();

    [GeneratedRegex(@"\G[ \u00A0]{0,2}(?<c>" + CurrencyMarks + @")(?![\p{L}])")]
    private static partial Regex CurrencyAfterRegex();

    [GeneratedRegex(@"(?:^|(?<=[\s(€£$]))[-–−]$|(?:^|(?<=  |\())[-–−]\s$")]
    private static partial Regex SignRegex();

    [GeneratedRegex(@"\G\s?(?:%|v\.\s?H\.|Prozent\b|percent\b|pct\b)", RegexOptions.IgnoreCase)]
    private static partial Regex PercentAfterRegex();

    [GeneratedRegex(@"(?<![\p{L}\d.,/\-])\d{1,3}(?: \d{3})*$")]
    private static partial Regex GroupsBeforeRegex();

    // Read back from the separator, and not far: a page full of digits would otherwise be read again from every one of them.
    [GeneratedRegex(@"(?<=(?<![\d.,])\d{1,9}(?:[.'’ \u00A0\u202F]\d{3}){0,3}),(?:\d{2}|-{1,2}|–)(?![\d.,])")]
    private static partial Regex CommaRegex();

    [GeneratedRegex(@"(?<=(?<![\d.,])\d{1,9}(?:[,'’ \u00A0\u202F]\d{3}){0,3})\.(?:\d{2}|-{1,2}|–)(?![\d.,])")]
    private static partial Regex PointRegex();

    // More than MaxDigits digits, in one piece or in groups of three.
    [GeneratedRegex(@"(?<!\d)\d{13,}(?:[.,]\d{1,2}(?!\d))?|(?<![\p{L}\d.,'’])\d{1,3}(?:[ .,'’\u00A0\u202F]\d{3}){4,}(?!\d)(?:[.,]\d{1,2}(?!\d))?")]
    private static partial Regex LongNumberRegex();

    [GeneratedRegex(@"\b\d{1,2}:\d{2}(?::\d{2})?\b|(?<!\S)[^\s@]+@\S+|\bwww\.\S+|\bhttps?://\S+|(?<=\b(?:bis|zum|am|vom|den|ab|le|du|au|dal|al)\s)\d{1,2}\.\d{1,2}\.(?!\d)|§+\s*\d+")]
    private static partial Regex NoNumberRegex();

    [GeneratedRegex(@"\b[A-Z]{2}\d{2}(?:[ ]?[A-Z0-9]{4}){2,7}(?:[ ]?[A-Z0-9]{1,4})?\b")]
    private static partial Regex AccountRegex();

    /// <summary>How the text writes decimals: by the amounts with two of them, which nearly every invoice has.</summary>
    public static DecimalMark MarkOf(string text)
    {
        var comma = CommaRegex().Count(text);
        var point = PointRegex().Count(text);
        return comma == point ? DecimalMark.Unknown : comma > point ? DecimalMark.Comma : DecimalMark.Point;
    }

    /// <summary>The row without what only looks like a number: dates, times, mail addresses, accounts, VAT ids and telephone numbers.</summary>
    public static string Clean(string text, bool monthFirst)
    {
        char[]? chars = null;
        void Remove(int index, int length)
        {
            chars ??= text.ToCharArray();
            for (var i = index; i < index + length; i++)
            {
                chars[i] = Blank;
            }
        }

        foreach (var d in TextValues.FindDates(text, monthFirst))
        {
            Remove(d.Index, d.Length);
        }

        foreach (Match m in NoNumberRegex().Matches(text))
        {
            Remove(m.Index, m.Length);
        }

        foreach (Match m in AccountRegex().Matches(text))
        {
            Remove(m.Index, m.Length);
        }

        foreach (var m in TextValues.FindVatIds(text))
        {
            Remove(m.Index, m.Length);
        }

        foreach (Match m in TextValues.LabelledPhones(text))
        {
            Remove(m.Groups[1].Index, m.Groups[1].Length);
        }

        foreach (Match m in LongNumberRegex().Matches(text))
        {
            Remove(m.Index, m.Length);
        }

        return chars is null ? text : new string(chars);
    }

    /// <summary>The numbers of a cleaned row, from left to right.</summary>
    public static List<TextNumber> Read(string text, DecimalMark mark)
    {
        var result = new List<TextNumber>();
        foreach (Match m in NumberRegex().Matches(text))
        {
            var digits = m.Groups["n"].Value;
            if (!TryValue(digits, m.Groups["g"].Success, mark, out var value, out var decimals, out var other))
            {
                continue;
            }

            var end = m.Index + m.Length;
            var dash = m.Groups["dash"].Success;
            var percent = !dash && PercentAfterRegex().IsMatch(text, end);
            var start = m.Index;
            var currency = Left(text, result.Count == 0 ? 0 : result[^1].End, ref start, out var negative);
            if (!percent && CurrencyAfterRegex().Match(text, end) is { Success: true } after)
            {
                currency ??= after.Groups["c"].Value;
                end = after.Index + after.Length;
            }

            // "12,00-" is a negative amount, "650,-" is not; "(99.90)" in a cell of its own is one, too.
            var numberEnd = m.Index + m.Length;
            if (!dash && decimals == 2 && numberEnd < text.Length && text[numberEnd] is '-' or '−' && (numberEnd + 1 == text.Length || text[numberEnd + 1] == ' '))
            {
                negative = true;
                end = Math.Max(end, numberEnd + 1);
            }
            else if (!percent && decimals == 2 && start > 0 && text[start - 1] == '(' && end < text.Length && text[end] == ')' && (start == 1 || text[start - 2] == ' ') && Alone(text, start - 1, end + 1))
            {
                negative = true;
                start--;
                end++;
            }

            var glued = numberEnd < text.Length && !dash && currency is null && (char.IsLetter(text[numberEnd]) && !IsUnitAt(text, numberEnd) || text[numberEnd] is '°' or '"' or '″' or '\'' or '’' or '×' || text[numberEnd] == '-' && numberEnd + 1 < text.Length && char.IsLetter(text[numberEnd + 1]));
            var number = new TextNumber(start, end, negative ? -value : value, decimals, dash, currency)
            {
                IsPercent = percent,
                IsGlued = glued,
                Other = other is { } o ? negative ? -o : o : null,
            };

            result.Add(number with { Joined = Join(text, m, result, digits, decimals, dash, currency, end, value) });
        }

        return result;
    }

    /// <summary>The currency and the sign left of a number; moves the start before them. What belongs to the number before (up to <paramref name="floor"/>) is not taken.</summary>
    private static string? Left(string text, int floor, ref int start, out bool negative)
    {
        negative = false;
        string? currency = null;
        for (var round = 0; round < 2; round++)
        {
            if (!negative && SignRegex().Match(Before(text, start, out var from)) is { Success: true } sign && from + sign.Index >= floor)
            {
                negative = true;
                start = from + sign.Index;
            }

            if (currency is null && CurrencyBeforeRegex().Match(Before(text, start, out from)) is { Success: true } c && from + c.Index >= floor)
            {
                currency = c.Groups["c"].Value;
                start = from + c.Index;
            }
        }

        return currency;
    }

    /// <summary>The end of what stands before a place: a sign and a currency are never further away than this.</summary>
    private static string Before(string text, int end, out int from) => text[(from = Math.Max(0, end - 24))..end];

    private static bool Alone(string text, int start, int end)
        => (start == 0 || text[..start].EndsWith("  ", StringComparison.Ordinal)) && (end == text.Length || text[end..].StartsWith("  ", StringComparison.Ordinal));

    private static bool IsUnitAt(string text, int at)
    {
        var end = at;
        while (end < text.Length && (char.IsLetter(text[end]) || text[end] is '²' or '³'))
        {
            end++;
        }

        return TextInvoiceExtractor.UnitCode(text[at..end]) is not null && (end == text.Length || !char.IsDigit(text[end])) && end - at > 0 && !text.AsSpan(at, end - at).Equals("x", StringComparison.OrdinalIgnoreCase);
    }

    private static TextNumber? Join(string text, Match m, List<TextNumber> before, string digits, int decimals, bool dash, string? currency, int end, decimal value)
    {
        var whole = digits.IndexOfAny(['.', ',']) is var at && at >= 0 ? at : digits.Length;
        if (whole != 3 || !digits[..whole].All(char.IsDigit) || m.Index < 2 || text[m.Index - 1] != ' ' || decimals is not (2 or 0))
        {
            return null;
        }

        var groups = GroupsBeforeRegex().Match(Before(text, m.Index - 1, out var from));
        if (!groups.Success || groups.Value.StartsWith('0'))
        {
            return null;
        }

        var written = groups.Value.Replace(" ", string.Empty, StringComparison.Ordinal);
        if (written.Length + 3 <= MaxDigits && decimal.TryParse(written, NumberStyles.None, CultureInfo.InvariantCulture, out var high))
        {
            var start = from + groups.Index;
            var floor = before.Where(n => n.End <= start).Select(n => n.End).DefaultIfEmpty(0).Max();
            var left = Left(text, floor, ref start, out var negative);
            var joined = high * 1000 + value;
            return new TextNumber(start, end, negative ? -joined : joined, decimals, dash, currency ?? left);
        }

        return null;
    }

    private static bool TryValue(string digits, bool grouped, DecimalMark mark, out decimal value, out int decimals, out decimal? other)
    {
        other = null;
        decimals = 0;
        value = 0;
        var last = digits.LastIndexOfAny(['.', ',']);
        if (digits.Count(char.IsDigit) - (last < 0 ? 0 : digits.Length - last - 1) > MaxDigits)
        {
            return false;
        }

        if (grouped)
        {
            var separator = digits[digits.IndexOfAny(['.', ',', '\'', '’', '\u00A0', '\u202F', '\u2009'])];
            var single = digits.Count(c => !char.IsDigit(c)) == 1;
            if (single && separator is '.' or ',')
            {
                // "1.500": thousands, or three decimals. A leading zero can only be the second; else the other numbers of the invoice decide.
                var asGroup = Number(Digits(digits));
                var asDecimal = Number(digits.Replace(separator, '.'));
                var isDecimal = digits.StartsWith("0", StringComparison.Ordinal) || mark == (separator == ',' ? DecimalMark.Comma : DecimalMark.Point);
                decimals = isDecimal ? 3 : 0;
                value = isDecimal ? asDecimal : asGroup;
                other = digits.StartsWith("0", StringComparison.Ordinal) ? null : isDecimal ? asGroup : asDecimal;
                return true;
            }

            if (last >= 0 && digits[last] != separator)
            {
                decimals = digits.Length - last - 1;
                value = Number(Digits(digits[..last]) + "." + digits[(last + 1)..]);
                return true;
            }

            value = Number(Digits(digits));
            return true;
        }

        if (last < 0)
        {
            return decimal.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out value);
        }

        decimals = digits.Length - last - 1;
        return decimal.TryParse(digits[..last] + "." + digits[(last + 1)..], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value);
    }

    private static string Digits(string text) => string.Concat(text.Where(char.IsDigit));

    private static decimal Number(string text) => decimal.Parse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
}
