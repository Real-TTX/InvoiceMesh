using System.Globalization;

namespace InvoiceMesh.Core.Semantics;

/// <summary>
/// The numbers of the lines of an invoice (BT-126). By its definition such a number is unique in the invoice: whoever gets it refers to a line by it. What a new line and a line without a
/// number get goes on after the highest one, so that it never is the number of another line, also when a line in between was deleted.
/// </summary>
public static class LineNumbers
{
    public const string Term = "BT-126";

    /// <summary>The number a new line gets: one more than the highest. A number that is no whole number ("A-7", "1.2") does not count.</summary>
    public static string Next(IEnumerable<SemanticItem> lines) => (Highest(lines) + 1).ToString(CultureInfo.InvariantCulture);

    /// <summary>One number for each line, none of them twice: the number of the line, or the next free one for a line that has none or the number of a line before it.</summary>
    public static IReadOnlyList<string> Unique(IReadOnlyList<SemanticItem> lines)
    {
        var highest = Highest(lines);
        var used = new HashSet<string>(StringComparer.Ordinal);
        return [.. lines.Select(l => l.Get(Term) is { } own && used.Add(own) ? own : (++highest).ToString(CultureInfo.InvariantCulture))];
    }

    // A number with more digits than a long takes is an identifier, nothing to count on from.
    private static long Highest(IEnumerable<SemanticItem> lines)
        => lines.Select(l => long.TryParse(l.Get(Term), NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n < long.MaxValue / 2 ? n : 0).DefaultIfEmpty(0).Max();
}
