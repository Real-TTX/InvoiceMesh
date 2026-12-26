using System.Globalization;
using System.Text.RegularExpressions;
using InvoiceMesh.Core.Extraction;
using InvoiceMesh.Core.Semantics;

namespace InvoiceMesh.Services.Documents;

/// <summary>
/// Where the values of a document stand on its pages. Values read from text name their line; for structured data the line is looked for that shows the value (a date and an amount in the usual
/// ways of writing them). What is not found stays without a mark. The lines are put into an index once: an invoice with thousands of lines asks for tens of thousands of values.
/// </summary>
public sealed partial class ValuePlaces
{
    private readonly IReadOnlyList<PreviewLine> _lines;
    private readonly SemanticDocument? _rendered;
    private readonly Dictionary<int, TextLineBox> _byNumber = [];
    private readonly Dictionary<string, List<int>> _byWord = new(StringComparer.OrdinalIgnoreCase);
    private List<int>? _rows;

    /// <param name="rendered">Set when the pages are the readable view of an XML invoice: the document that view was made of. Its totals are found by their labels, its lines by their rows.</param>
    public ValuePlaces(IReadOnlyList<PreviewLine> lines, SemanticDocument? rendered = null)
    {
        _lines = lines;
        _rendered = rendered;
        for (var i = 0; i < lines.Count; i++)
        {
            _byNumber.TryAdd(lines[i].Box.Line, lines[i].Box);
            foreach (var word in Word().Matches(lines[i].Text).Select(m => m.Value).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                (_byWord.TryGetValue(word, out var list) ? list : _byWord[word] = []).Add(i);
            }
        }
    }

    [GeneratedRegex(@"Zeile (\d+)")]
    private static partial Regex LineNumber();

    /// <summary>What stands between two characters that are neither a letter nor a digit: the borders <see cref="Contains"/> asks for.</summary>
    [GeneratedRegex(@"[\p{L}\p{Nd}]+")]
    private static partial Regex Word();

    /// <summary>The lines that show a value. <paramref name="read"/> is what the reading found, <paramref name="current"/> what counts now.</summary>
    public IReadOnlyList<TextLineBox> Of(string key, SemanticValue? read, SemanticValue? current)
    {
        // The readable view shows what counts now; on the original stands what was read, whatever a person made of it.
        var value = _rendered is not null ? current : read ?? current;
        if (value is null || _lines.Count == 0)
        {
            return [];
        }

        if (_rendered is null && value.Source is { } source && source.Contains("Zeile ", StringComparison.Ordinal))
        {
            var numbers = LineNumber().Matches(source).Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).Distinct().Order().ToList();
            if (numbers.Count > 0)
            {
                return [.. numbers.Where(_byNumber.ContainsKey).Select(n => _byNumber[n])];
            }
        }

        var id = key[(key.LastIndexOf('/') + 1)..];
        var (from, to) = _rendered is not null && SemanticDocument.TryParseItemKey(key, out var group, out var index, out _) && group == SemanticCatalog.Lines ? RowOf(index) : (0, _lines.Count);
        var hits = Forms(id, value.Value).SelectMany(f => LinesWith(f, from, to));
        var isTotal = SemanticCatalog.Field(id)?.Section == "Beträge";
        if (_rendered is not null && InvoicePdf.LabelsOfTotals.TryGetValue(id, out var labels))
        {
            var all = hits.Distinct().Order().ToList();
            // "Netto" and "Zahlbetrag" may be the same amount: the label says which of them it is.
            foreach (var label in labels)
            {
                if (all.FindIndex(i => _lines[i].Text.Contains(label, StringComparison.Ordinal)) is >= 0 and var at)
                {
                    return [_lines[all[at]].Box];
                }
            }

            return all.Count == 0 ? [] : [_lines[all[^1]].Box];
        }

        var hit = -1;
        foreach (var i in hits)
        {
            hit = hit < 0 ? i : isTotal ? Math.Max(hit, i) : Math.Min(hit, i);
        }

        return hit < 0 ? [] : [_lines[hit].Box];
    }

    /// <summary>The lines that show a text as a word of its own. Every word of the text has to be in the line, so only the lines with the rarest of them are looked at.</summary>
    private IEnumerable<int> LinesWith(string form, int from, int to)
    {
        List<int>? candidates = null;
        foreach (Match word in Word().Matches(form))
        {
            if (!_byWord.TryGetValue(word.Value, out var list))
            {
                return [];
            }

            candidates = candidates is null || list.Count < candidates.Count ? list : candidates;
        }

        if (candidates is null)
        {
            return [];
        }

        var start = candidates.BinarySearch(from);
        return candidates.Skip(start < 0 ? ~start : start).TakeWhile(i => i < to).Where(i => Contains(_lines[i].Text, form));
    }

    /// <summary>The lines of the readable view an item of the invoice takes: from the one with its number and its amount to the one before the next item.</summary>
    private (int From, int To) RowOf(int index)
    {
        if (_rows is null)
        {
            _rows = [];
            var at = 0;
            var items = _rendered!.Items(SemanticCatalog.Lines);
            for (var n = 0; n < items.Count; n++)
            {
                var number = items[n].Get("BT-126") ?? (n + 1).ToString(CultureInfo.InvariantCulture);
                var signs = Forms("BT-131", items[n].Get("BT-131") ?? "").Append(Word().Match(items[n].Get("BT-153") ?? "").Value).Where(s => s.Length > 0).ToList();
                var row = LinesWith(number, at, _lines.Count).FirstOrDefault(i => _lines[i].Text.TrimStart().StartsWith(number, StringComparison.OrdinalIgnoreCase) && signs.Any(s => Contains(_lines[i].Text, s)), -1);
                _rows.Add(row);
                at = row < 0 ? at : row + 1;
            }
        }

        if (index >= _rows.Count || _rows[index] < 0)
        {
            return (0, 0);
        }

        var next = _rows.FindIndex(index + 1, r => r > _rows[index]);
        return (_rows[index], next < 0 ? _lines.Count : _rows[next]);
    }

    private static List<string> Forms(string id, string value)
    {
        var type = SemanticCatalog.Field(id)?.Type ?? SemanticType.Text;
        if (type == SemanticType.Date && SemanticDocument.ParseDate(value) is { } d)
        {
            return [d.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture), d.ToString("d.M.yyyy", CultureInfo.InvariantCulture), value, d.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture), d.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture),
                d.ToString("d. MMMM yyyy", Fmt.Culture), d.ToString("MMMM d, yyyy", CultureInfo.InvariantCulture)];
        }

        if (type is SemanticType.Amount or SemanticType.UnitPrice && SemanticDocument.ParseDecimal(value) is { } n)
        {
            return [n.ToString("#,##0.00##", Fmt.Culture), n.ToString("0.00##", Fmt.Culture), n.ToString("#,##0.00##", CultureInfo.InvariantCulture), n.ToString("0.00##", CultureInfo.InvariantCulture)];
        }

        // A code, a percentage or a quantity is too short to be found by its text.
        return type is SemanticType.Text or SemanticType.Identifier && value.Length >= 3 ? [value, ValueText.Of(id, value, null)] : [];
    }

    /// <summary>Whether the text shows the value as a word of its own: "1.234,50" is not in "11.234,50".</summary>
    private static bool Contains(string text, string form)
    {
        for (var at = text.IndexOf(form, StringComparison.OrdinalIgnoreCase); at >= 0; at = text.IndexOf(form, at + 1, StringComparison.OrdinalIgnoreCase))
        {
            var end = at + form.Length;
            if ((at == 0 || !char.IsLetterOrDigit(text[at - 1]) && !(char.IsDigit(form[0]) && text[at - 1] is '.' or ',')) && (end == text.Length || !char.IsLetterOrDigit(text[end])))
            {
                return true;
            }
        }

        return false;
    }
}
