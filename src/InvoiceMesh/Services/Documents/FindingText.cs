using System.Globalization;
using System.Text.RegularExpressions;
using InvoiceMesh.Core.Semantics;
using InvoiceMesh.Core.Validation;

namespace InvoiceMesh.Services.Documents;

/// <summary>
/// A finding in the words of a person who checks an invoice. The validation writes for the standard ("Gesamtbetrag mit USt (BT-112) 1234.50 ≠ BT-109 + BT-110 = 1240.00."); on the page of the
/// document it says "In der Rechnung steht 1.234,50, gerechnet sind es 1.240,00." The rule and the exact text stay in the report.
/// </summary>
public static partial class FindingText
{
    [GeneratedRegex(@"\s*\((?:B[TG]-(?:DEX-)?\d+(?:-(?:scheme|version|mime|size))?(?:\s*(?:,|oder|und)\s*)?)+\)")]
    private static partial Regex Bracketed();

    [GeneratedRegex(@"\((B[TG]-(?:DEX-)?\d+(?:-(?:scheme|version|mime|size))?,\s*)")]
    private static partial Regex BracketStart();

    [GeneratedRegex(@"B[TG]-(?:DEX-)?\d+(?:-(?:scheme|version|mime|size))?")]
    private static partial Regex Term();

    [GeneratedRegex(@"^(?<what>.*?)\s*(?<stated>-?\d+(?:\.\d+)?)\s*≠\s*(?<how>.+?)\s*=\s*(?<right>-?\d+(?:\.\d+)?)(?<rest>\s*\(.+\))?\.?$")]
    private static partial Regex Sum();

    [GeneratedRegex(@"(?<![\w.,-])-?\d+\.\d{2,4}(?!\w|[.,]\d)")]
    private static partial Regex Decimal();

    [GeneratedRegex(@"\b(\d{4})-(\d{2})-(\d{2})\b")]
    private static partial Regex Day();

    public static string Plain(Finding finding)
    {
        var text = finding.Message;
        foreach (var field in Term().Matches(text).Select(m => m.Value).Distinct())
        {
            // "BT-34 Verkäufer: Elektronische Adresse" says the same twice.
            text = text.Replace(SemanticCatalog.Describe(field), SemanticCatalog.LabelOf(field), StringComparison.Ordinal);
        }

        text = BracketStart().Replace(Bracketed().Replace(text, ""), "(");
        text = Term().Replace(text, m => SemanticCatalog.LabelOf(m.Value));
        if (Sum().Match(text) is { Success: true } sum)
        {
            var what = sum.Groups["what"].Value.TrimEnd(':', ' ');
            text = $"{(what.Length == 0 ? "" : what + ": ")}In der Rechnung steht {Number(sum.Groups["stated"].Value)}, gerechnet sind es {Number(sum.Groups["right"].Value)}.";
        }

        text = Decimal().Replace(text, m => Number(m.Value));
        text = Day().Replace(text, "$3.$2.$1");
        return text.Replace("  ", " ", StringComparison.Ordinal).Replace(" .", ".", StringComparison.Ordinal).Trim();
    }

    private static string Number(string invariant)
        => decimal.TryParse(invariant, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? d.ToString("#,##0.00##", Fmt.Culture) : invariant;
}
