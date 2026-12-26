using System.Text.RegularExpressions;

namespace InvoiceMesh.Core.Extraction;

/// <summary>The words of a row between two wide gaps: a cell of a table, or a piece of one of several blocks that stand side by side.</summary>
/// <param name="Row">The index of its row in <see cref="TextPage.Rows"/>.</param>
/// <param name="Start">The column of its first character.</param>
internal sealed record TextCell(int Row, int Index, int Start, string Text)
{
    public int End => Start + Text.Length;
}

/// <summary>A line of the text that is not empty.</summary>
internal sealed class TextRow
{
    public required int Index { get; init; }

    /// <summary>The number of the line in the text, from 1, as the values name it ("Text Zeile 12").</summary>
    public required int Number { get; init; }

    public required string Text { get; init; }

    /// <summary>The same text without what only looks like a number (dates, accounts, telephone numbers), character for character.</summary>
    public required string Clean { get; init; }

    public required IReadOnlyList<TextCell> Cells { get; init; }

    public required IReadOnlyList<TextNumber> Numbers { get; init; }

    /// <summary>An empty line stands before it.</summary>
    public required bool AfterGap { get; init; }

    /// <summary>The same words stand on other pages, too: the head or the foot of the paper.</summary>
    public bool IsRepeated { get; set; }

    private SumLabel? _label;

    /// <summary>What the words before the first amount say about it; before the number at the end of the row when none is written like an amount.</summary>
    public SumLabel Label => _label ??= TextSums.LabelOf(Words(0, Numbers.FirstOrDefault(n => n.IsMoney)?.Start ?? (Cells.Count > 1 && IsNumeric(Cells[^1]) ? Cells[^1].Start : Text.Length)));

    /// <summary>An amount stands in the row, and the words before it name a sum of the invoice.</summary>
    public bool IsSum => Numbers.Any(n => n.IsMoney) && Label.Strength >= 2;

    public IEnumerable<TextNumber> NumbersOf(TextCell cell) => Numbers.Where(n => n.Start >= cell.Start && n.Start < cell.End);

    /// <summary>The text of a cell without its numbers, currencies and percent signs.</summary>
    public string WordsOf(TextCell cell) => Words(cell.Start, cell.End);

    public string Words(int from, int to)
    {
        if (to <= from)
        {
            return string.Empty;
        }

        var chars = Clean[from..to].ToCharArray();
        foreach (var n in Numbers.Where(n => n.End > from && n.Start < to))
        {
            var end = n.End;
            if (n.IsPercent)
            {
                while (end < Clean.Length && Clean[end] is ' ' or '%')
                {
                    end++;
                }
            }

            for (var i = Math.Max(n.Start, from); i < Math.Min(end, to); i++)
            {
                chars[i - from] = ' ';
            }
        }

        return new string(chars).Replace(TextNumbers.Blank, ' ').Trim();
    }

    /// <summary>Whether a cell holds numbers only (with a currency, a unit or a percent sign), as the cells of an amount column do.</summary>
    public bool IsNumeric(TextCell cell) => NumbersOf(cell).Any() && !WordsOf(cell).Any(char.IsLetter);
}

/// <summary>
/// The text of an invoice as rows of cells. Where the columns stand is known when the text keeps their places (the text layer of a PDF); text whose gaps are all the same
/// (text recognition) has cells, but no columns: there only the order of the cells counts.
/// </summary>
internal sealed partial class TextPage
{
    [GeneratedRegex(@" {2,}")]
    private static partial Regex GapRegex();

    [GeneratedRegex(@"^(?:€|£|\$|zł|Kč|kr\.?|S?Fr\.?|" + TextNumbers.CurrencyCodes + @")$")]
    private static partial Regex CurrencyOnlyRegex();

    [GeneratedRegex(@"\S {4,}\S|^ {4,}\S", RegexOptions.Multiline)]
    private static partial Regex PlacedRegex();

    [GeneratedRegex(@"\b\d{1,2}/(\d{1,2})/(?:20)?\d{2}\b")]
    private static partial Regex SlashDateRegex();

    [GeneratedRegex(@",\s(?:A[KLRZ]|C[AOT]|D[CE]|FL|GA|HI|I[ADLN]|K[SY]|LA|M[ADEINOST]|N[CDEHJMVY]|O[HKR]|PA|RI|S[CD]|T[NX]|UT|V[AT]|W[AIVY])\s+\d{5}(?:-\d{4})?\b")]
    private static partial Regex StateRegex();

    /// <summary>
    /// What a text can hold at most. No invoice comes near it: a row of the widest page has some three hundred characters, and one with more numbers than this is a calendar or a statistic, no
    /// line of an invoice. A text made to keep the reader busy is cut here, and <see cref="LeftOut"/> says so.
    /// </summary>
    public const int MaxRowLength = 500;

    public const int MaxNumbers = 24;

    public const int MaxRows = 12_000;

    public const int MaxCharacters = 600_000;

    public required IReadOnlyList<TextRow> Rows { get; init; }

    /// <summary>The heads of tables that were looked for, by row; null where there is none.</summary>
    public Dictionary<int, TextItems.Head?> Heads { get; } = [];

    /// <summary>What was not read because it goes beyond the limits, each as the object of "Nicht ausgewertet sind ...".</summary>
    public required List<string> LeftOut { get; init; }

    /// <summary>The places of the cells say which column they belong to.</summary>
    public required bool HasColumns { get; init; }

    public required DecimalMark Mark { get; init; }

    /// <summary>Written in the United States: a state and a ZIP code stand in an address.</summary>
    public required bool IsAmerican { get; init; }

    /// <summary>Dates with slashes start with the month.</summary>
    public required bool MonthFirst { get; init; }

    /// <summary>Whether the order of day and month is sure: by the address, or by a date that can be read in one way only.</summary>
    public required bool DateOrderKnown { get; init; }

    // Signs of Europe in an English text: there the day stands before the month.
    [GeneratedRegex(@"£|€|\b(?:GBP|EUR|VAT|IBAN|Ltd)\b")]
    private static partial Regex EuropeRegex();

    /// <summary>
    /// The lines of a text that are read, with their numbers. Of a text that is too long the first and the last ones, because the head of an invoice stands at the front and its totals at the end.
    /// </summary>
    private static List<(int Number, string Text, bool AfterGap)> Lines(string text, List<string> leftOut)
    {
        var lines = new List<(int Number, string Text, bool AfterGap)>();
        var (gap, number, cut) = (false, 0, new List<int>());
        foreach (var written in text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\t", "    ", StringComparison.Ordinal).Split('\n'))
        {
            number++;
            var line = written.TrimEnd();
            if (line.Length > MaxRowLength)
            {
                // Cut between two words: half a number would be a wrong one.
                cut.Add(number);
                line = line[..(line.LastIndexOf(' ', MaxRowLength) + 1)].TrimEnd();
            }

            if (line.Length == 0)
            {
                gap = true;
                continue;
            }

            lines.Add((number, line, gap));
            gap = false;
        }

        if (cut.Count > 0)
        {
            leftOut.Add(cut.Count == 1 ? $"das Ende von Zeile {cut[0]}, die für eine Rechnung zu lang ist" : $"die Enden von {cut.Count} Zeilen, die für eine Rechnung zu lang sind");
        }

        int Fitting(IEnumerable<(int Number, string Text, bool AfterGap)> from, double share)
        {
            var characters = 0;
            return from.Take((int)(share * MaxRows)).TakeWhile(l => (characters += l.Text.Length) <= share * MaxCharacters).Count();
        }

        if (Fitting(lines, 1) is var all && all < lines.Count)
        {
            var (first, last) = (Fitting(lines, 0.7), Fitting(Enumerable.Reverse(lines), 0.3));
            leftOut.Add($"{lines.Count - first - last} der {lines.Count} Zeilen, aus der Mitte des Textes");
            lines.RemoveRange(first, lines.Count - first - last);
            lines[first] = lines[first] with { AfterGap = true };
        }

        return lines;
    }

    public static TextPage Of(string text)
    {
        var leftOut = new List<string>();
        var lines = Lines(text, leftOut);
        text = string.Join('\n', lines.Select(l => l.Text));
        var american = StateRegex().IsMatch(text);
        var slashes = SlashDateRegex().Matches(text).Select(m => (First: int.Parse(m.Value[..m.Value.IndexOf('/', StringComparison.Ordinal)], System.Globalization.CultureInfo.InvariantCulture), Second: int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture))).ToList();
        var dayFirst = slashes.Any(s => s.First > 12);
        var monthFirst = !dayFirst && (american || slashes.Any(s => s.Second > 12) || IsMostlyEnglish(text) && text.Contains('$', StringComparison.Ordinal));
        var mark = TextNumbers.MarkOf(text);
        var rows = new List<TextRow>();
        var crowded = new List<int>();
        foreach (var (number, line, gap) in lines)
        {
            var clean = TextNumbers.Clean(line, monthFirst);
            var numbers = clean.Any(char.IsDigit) ? TextNumbers.Read(clean, mark) : [];
            if (numbers.Count > MaxNumbers)
            {
                crowded.Add(number);
                numbers = [];
            }

            rows.Add(new TextRow
            {
                Index = rows.Count,
                Number = number,
                Text = line,
                Clean = clean,
                Cells = Cells(line, rows.Count),
                Numbers = numbers,
                AfterGap = gap,
            });
        }

        if (crowded.Count > 0)
        {
            leftOut.Add(crowded.Count == 1 ? $"die Zahlen in Zeile {crowded[0]}, weil es sehr viele sind" : $"die Zahlen in {crowded.Count} Zeilen, weil es dort sehr viele sind");
        }

        foreach (var group in rows.Where(r => r.Text.Count(char.IsLetter) >= 8).GroupBy(r => GapRegex().Replace(r.Text.Trim(), " ")).Where(g => g.Count() > 1))
        {
            foreach (var row in group)
            {
                row.IsRepeated = true;
            }
        }

        return new TextPage
        {
            Rows = rows,
            LeftOut = leftOut,
            HasColumns = PlacedRegex().IsMatch(text),
            Mark = mark,
            IsAmerican = american,
            MonthFirst = monthFirst,
            DateOrderKnown = american || slashes.Any(s => s.First > 12 || s.Second > 12) || !monthFirst && (!IsMostlyEnglish(text) || EuropeRegex().IsMatch(text)),
        };
    }

    private static List<TextCell> Cells(string line, int row)
    {
        var cells = new List<TextCell>();
        var at = line.Length - line.TrimStart().Length;
        var parts = new List<(int Start, int End)>();
        foreach (Match gap in GapRegex().Matches(line, at))
        {
            parts.Add((at, gap.Index));
            at = gap.Index + gap.Length;
        }

        parts.Add((at, line.Length));
        for (var i = 0; i < parts.Count; i++)
        {
            var (start, end) = parts[i];

            // "EUR      96,60": the currency at the left edge of the column belongs to the amount.
            while (i + 1 < parts.Count && CurrencyOnlyRegex().IsMatch(line[start..end]) && line[parts[i + 1].Start] is var c && (char.IsDigit(c) || c is '-' or '−' or '–'))
            {
                end = parts[++i].End;
            }

            cells.Add(new TextCell(row, cells.Count, start, line[start..end]));
        }

        return cells;
    }

    /// <summary>
    /// The cell of another row that stands in the column of this one: by its place, or, when places are not known, by its number when both rows have as many cells.
    /// Null when it is not clear.
    /// </summary>
    public TextCell? InColumn(TextCell cell, TextRow other, int tolerance = 3)
    {
        if (HasColumns)
        {
            return other.Cells.Where(c => Math.Abs(c.Start - cell.Start) <= tolerance).OrderBy(c => Math.Abs(c.Start - cell.Start)).FirstOrDefault()
                   ?? other.Cells.Where(c => c.Start < cell.End && c.End > cell.Start).OrderBy(c => Math.Abs(c.Start - cell.Start)).FirstOrDefault(c => Rows[cell.Row].Cells.Count(o => o.Start < c.End && o.End > c.Start) == 1);
        }

        // A row with fewer cells belongs to one of the blocks, and nothing says to which.
        var count = Rows[cell.Row].Cells.Count;
        return other.Cells.Count == count || cell.Index == 0 && other.Cells.Count > count ? other.Cells.ElementAtOrDefault(cell.Index) : null;
    }

    /// <summary>
    /// The cell above (or, with <paramref name="step"/> 1, below) in the same column and the same block. Two blocks side by side seldom have their lines at the same height: rows
    /// that only belong to the other block are passed over.
    /// </summary>
    public TextCell? Next(TextCell cell, int step, Func<int, bool> skip)
    {
        for (var i = cell.Row + step; i >= 0 && i < Rows.Count && Math.Abs(i - cell.Row) <= (HasColumns ? 3 : 1); i += step)
        {
            if (skip(i) || (step < 0 ? Rows[i + 1] : Rows[i]).AfterGap)
            {
                return null;
            }

            if (InColumn(cell, Rows[i]) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    /// <summary>Where a value comes from, for the person who checks it; the number of the line leads to its place on the page.</summary>
    public string Where(TextCell cell) => Where(Rows[cell.Row], cell.Text);

    /// <summary>The place of a value that goes over several rows; every one of them is marked on the page.</summary>
    public static string Where(IEnumerable<TextRow> rows) => $"Text {string.Join(", ", rows.Select(r => "Zeile " + r.Number))}";

    public static string Where(TextRow row, string? text = null)
    {
        var quoted = GapRegex().Replace((text ?? row.Text).Trim(), "  ");
        return $"Text Zeile {row.Number}: „{(quoted.Length > 80 ? quoted[..77] + "..." : quoted)}“";
    }

    [GeneratedRegex(@"\b(invoice|amount|total|due|date|price|quantity|bill to|payment)\b", RegexOptions.IgnoreCase)]
    private static partial Regex EnglishRegex();

    [GeneratedRegex(@"\b(rechnung|betrag|datum|menge|facture|montant|factura|importe|fattura|importo|factuur|bedrag)\b", RegexOptions.IgnoreCase)]
    private static partial Regex OtherLanguageRegex();

    private static bool IsMostlyEnglish(string text) => EnglishRegex().Count(text) > OtherLanguageRegex().Count(text);
}
