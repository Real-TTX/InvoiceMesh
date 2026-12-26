using System.Globalization;
using System.Text.RegularExpressions;
using InvoiceMesh.Core.Semantics;

namespace InvoiceMesh.Core.Extraction;

/// <summary>
/// A hybrid invoice says everything twice: in its XML and on its pages. A person reads the pages, InvoiceMesh the XML, so it matters when the two are not the same invoice. Only what can be
/// decided with certainty is compared: whether the number and the total of the XML stand anywhere on the pages.
/// </summary>
public static partial class HybridCheck
{
    public const string Code = "HYBRID-DIFFERS";

    [GeneratedRegex(@"\d[\d.,'’\u00A0\u202F ]*")]
    private static partial Regex NumberRegex();

    /// <summary>The differences between the data of the XML and the text of the pages, in words; empty when both agree or the pages have no text to compare.</summary>
    public static IEnumerable<ExtractionMessage> Compare(SemanticDocument xml, string text)
    {
        if (text.Count(char.IsLetterOrDigit) < 100)
        {
            yield break;
        }

        if (xml.Get("BT-1") is { } number && !Compact(text).Contains(Compact(number), StringComparison.OrdinalIgnoreCase))
        {
            yield return Differs($"Die Rechnungsnummer „{number}“ aus dem XML steht nicht auf den Seiten des PDFs. Vergleiche beide, bevor du zahlst.", "BT-1");
        }

        if (xml.Decimal("BT-112") is { } total && !HasAmount(text, total) && !(xml.Decimal("BT-115") is { } due && HasAmount(text, due)))
        {
            yield return Differs($"Der Gesamtbetrag {total.ToString("#,##0.00", CultureInfo.GetCultureInfo("de-DE"))} aus dem XML steht nicht auf den Seiten des PDFs. Vergleiche beide, bevor du zahlst.", "BT-112");
        }
    }

    /// <summary>
    /// Whether a text is the readable form of the invoice with this number and this total: both stand in it. A text that is too short to tell is not, and neither is anything when the number or
    /// the total is missing.
    /// </summary>
    public static bool IsTextOf(string? number, decimal? total, string? text)
        => text is not null && total is { } amount && Compact(number ?? "") is { Length: > 0 } digits && text.Count(char.IsLetterOrDigit) >= 100
           && Compact(text).Contains(digits, StringComparison.OrdinalIgnoreCase) && HasAmount(text, amount);

    /// <summary>Whether this number is printed somewhere in the text.</summary>
    public static bool HasNumber(string? text, string? number) => text is not null && Compact(number ?? "") is { Length: > 0 } digits && Compact(text).Contains(digits, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether two invoice numbers are the same one, however they are written ("RE-2026-08", "RE 2026/08").</summary>
    public static bool IsSameNumber(string? a, string? b) => Compact(a ?? "") is { Length: > 0 } first && first.Equals(Compact(b ?? ""), StringComparison.OrdinalIgnoreCase);

    private static ExtractionMessage Differs(string text, string key) => new(MessageSeverity.Warning, Code, text, Key: key);

    /// <summary>Only letters and digits: a number may be printed with spaces or another dash.</summary>
    private static string Compact(string text) => string.Concat(text.Where(char.IsLetterOrDigit));

    /// <summary>
    /// Whether the amount stands in the text, however its digits are grouped: only the digits are compared, with the two decimals (and without them, when they are zero). The digits of a
    /// longer number do not count.
    /// </summary>
    private static bool HasAmount(string text, decimal amount)
    {
        var cents = Math.Abs(Math.Round(amount, 2)).ToString("0.00", CultureInfo.InvariantCulture).Replace(".", "", StringComparison.Ordinal);
        foreach (Match m in NumberRegex().Matches(text))
        {
            // Spaces may group thousands or stand between two numbers: the parts are tried alone and joined.
            var parts = m.Value.Split([' ', '\u00A0', '\u202F'], StringSplitOptions.RemoveEmptyEntries);
            for (var from = 0; from < parts.Length; from++)
            {
                var joined = "";
                for (var to = from; to < Math.Min(parts.Length, from + 4); to++)
                {
                    joined += parts[to].TrimEnd('.', ',');
                    var digits = string.Concat(joined.Where(char.IsAsciiDigit)).TrimStart('0');
                    var plain = cents.TrimStart('0');
                    if (digits == plain || (plain.EndsWith("00", StringComparison.Ordinal) && digits == plain[..^2] && !joined[^Math.Min(3, joined.Length)..].Contains(',', StringComparison.Ordinal)))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }
}
