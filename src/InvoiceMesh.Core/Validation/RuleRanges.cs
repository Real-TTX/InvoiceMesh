using System.Globalization;
using System.Text.RegularExpressions;

namespace InvoiceMesh.Core.Validation;

/// <summary>The ids of rules as a short text: a thousand of them are "BR-01 bis BR-65, BR-AE-01 bis BR-AE-10 …".</summary>
public static partial class RuleRanges
{
    public static string Text(IEnumerable<string> ids)
    {
        var rules = ids.Distinct().Select(id => (Id: id, Match: Numbered().Match(id)))
            .Select(r => r.Match.Success ? (r.Id, Family: r.Match.Groups[1].Value, Number: int.Parse(r.Match.Groups[2].Value, CultureInfo.InvariantCulture)) : (r.Id, Family: r.Id, Number: -1))
            .OrderBy(r => r.Family, StringComparer.Ordinal).ThenBy(r => r.Number).ToList();
        var parts = new List<string>();
        for (var from = 0; from < rules.Count;)
        {
            var to = from;
            while (to + 1 < rules.Count && rules[to + 1].Family == rules[from].Family && rules[to + 1].Number == rules[to].Number + 1)
            {
                to++;
            }

            // Two neighbours are no range.
            parts.AddRange(to - from >= 2 ? [$"{rules[from].Id} bis {rules[to].Id}"] : rules[from..(to + 1)].Select(r => r.Id));
            from = to + 1;
        }

        return string.Join(", ", parts);
    }

    [GeneratedRegex(@"^(.*?)(\d{1,6})$")]
    private static partial Regex Numbered();
}
