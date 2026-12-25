using System.Globalization;
using System.Text.RegularExpressions;
using InvoiceMesh.Core.Semantics;

namespace InvoiceMesh.Core.Extraction;

/// <summary>What stands in a column of the table of lines.</summary>
internal enum ColumnKind
{
    Other,
    Position,
    Article,
    Description,
    Quantity,
    Unit,
    Price,
    Discount,
    Vat,
    TaxAmount,
    Amount,
    Gross,
}

/// <summary>
/// The lines of an invoice. The head of the table names the columns, but the arithmetic decides: numbers of a row that give quantity × price = amount are taken for that,
/// wherever they stand. A table without a head is recognised by such rows, or by amounts that add up to a sum below them. Rows of text under a line belong to it.
/// </summary>
internal sealed partial class TextItems
{
    // ------------------------------------------------------------------------------------------------------------ the words of a table head

    private static Regex Title(string pattern) => new($@"^(?:{pattern})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private const string Vat = @"(?:mwst|ust|mehrwertsteuer|umsatzsteuer|steuer|vat|tax|tva|iva|btw|moms|mva|dph)";

    // The order matters: "Nettopreis" is a price before it is an amount.
    private static readonly (ColumnKind Kind, Regex Title)[] Titles =
    [
        (ColumnKind.Position, Title(@"pos(?:ition)?(?:\.?\s?-?nr)?|nr|lfd\.?\s?(?:nr)?|lp|l\.p|no|n[°º]|#|rang|č|line|zeile")),
        (ColumnKind.Article, Title(@"art(?:ikel)?\.?\s?-?\s?(?:nr|no|nummer|code)|best(?:ell)?\.?-?\s?nr|code|codice|código|cod|sku|ref(?:erence|erencia)?|réf(?:érence)?|material(?:nr|nummer)?|(?:product|item|part)\s(?:code|no|id|number|#)|ean|gtin|kód|varenr|artnr|artikelnummer")),
        (ColumnKind.TaxAmount, Title(Vat + @"\.?\s?-?\s?(?:betrag|amount|bedrag)|kwota\svat|montant\stva|importe\siva|částka\sdph")),
        (ColumnKind.Vat, Title(Vat + @"\.?(?:\s?-?\s?(?:satz|rate|sats))?|taux(?:\s(?:de\s)?tva)?|steuersatz|stawka(?:\svat)?|sazba(?:\sdph)?|aliquota|tipo(?:\siva)?")),
        (ColumnKind.Quantity, Title(@"menge|anzahl|anz|stück(?:zahl)?|stk|stunden|std|tage|qty|quantity|hours|hrs|days|units|qté|qte|quantité|nombre|heures|cantidad|cant|uds|unidades|horas|quantità|q\.?\s?tà|qta|ore|aantal|uren|uur|antal|antall|timer|timmar|ilość|množství|počet|quantidade|qtde?")),
        (ColumnKind.Unit, Title(@"einheit|einh|eh|me|unit|unité|unidad|u\.?\s?m|eenheid|enhet|enhed|j\.?\s?m|mj|unidade|un")),
        (ColumnKind.Discount, Title(@"rabatt|rab|nachlass|discount|disc|remise|rem|descuento|dto|sconto|korting|rabat|sleva|desconto")),
        (ColumnKind.Price, Title(@"(?:einzel|stück|netto|e|einheits|listen|grund|vk)-?\s?preis(?:\snetto|\sexkl\.?\smwst)?|preis(?:\s?/\s?\p{L}+|\s(?:pro|je|per)\s\p{L}+)?|ep|einzel|ansatz|satz|stundensatz|unit\s(?:price|cost|rate)(?:\s.*)?|price(?:\s(?:per\sunit|each))?|rate|cost|each|p\.?\s?u\.?(?:\sht)?|prix(?:\s(?:unitaire|unit|u))?\.?(?:\sht)?|tarif|precio(?:\s(?:unitario|unit|ud))?|prezzo(?:\s(?:unitario|unit))?|(?:eenheids|stuks)?prijs(?:\sper\s\p{L}+)?|[àa]-?\s?pris|(?:enhets|styck|stk|styk|enheds)?-?pris|cena(?:\s(?:netto|jedn(?:ostkowa)?|jednostkowa(?:\snetto)?|za\s\p{L}+|jedn\.?\snetto))?|preço(?:\s(?:unitário|unit))?")),
        (ColumnKind.Gross, Title(@"brutto(?:betrag|preis|wert)?|gesamt\sbrutto|(?:total|montant)\sttc|gross(?:\s(?:amount|total))?|wartość\sbrutto|total\sincl.*|celkem\ss\sdph")),
        (ColumnKind.Amount, Title(@"(?:gesamt|netto|rechnungs|zeilen|positions|end)?-?(?:betrag|preis|summe|wert|total)(?:\snetto)?|gesamt(?:\snetto|\sexkl\.?\smwst)?|gp|g-preis|netto|total(?:\s(?:ht|net|price|amount|excl\.?\s\p{L}+))?|amount(?:\snet)?|line\stotal|net(?:\s(?:amount|value|total|price))?|value|montant(?:\sht)?|importe|importo(?:\snetto)?|totale|imponibile|bedrag|totaal|(?:netto)?belopp|summa|beløb|beløp|sum|wartość(?:\snetto)?|celkem(?:\sbez\sdph)?|valor")),
        (ColumnKind.Description, Title(@"(?:artikel|leistungs?|produkt|waren?|positions)?-?(?:bezeichnung|beschreibung)|artikel|leistung(?:en)?|produkt|ware|text|tätigkeit|gegenstand|description(?:\s(?:of\s)?(?:goods|services|work))?|items?(?:\sdescription)?|details?|services?|product|particulars|activity|désignation|designation|libellé|prestations?|article|descripción|concepto|producto|artículo|descrizione|prodotto|articolo|servizio|omschrijving|beskrivning|benämning|beskrivelse|varebeskrivelse|vare|nazwa(?:\s(?:towaru|usługi|towaru\s?(?:/|lub|i)\s?usługi))?|popis|název|označení(?:\sdodávky)?|descrição|designação")),
    ];

    private static readonly Regex HourTitle = Title(@"stunden|std|hours|hrs|heures|horas|ore|uren|uur|timer|timmar|stundensatz");

    [GeneratedRegex(@"\([^)]*\)|\b(?:" + TextNumbers.CurrencyCodes + @")\b|[€£$%]|\bin\b")]
    private static partial Regex TitleNoiseRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex SpacesRegex();

    private static string Normal(string title) => SpacesRegex().Replace(TitleNoiseRegex().Replace(title, " "), " ").Trim(' ', '.', ':', '/', '-');

    private static ColumnKind KindOf(string title)
    {
        var t = Normal(title);
        if (t.Length == 0)
        {
            return title.Contains('%', StringComparison.Ordinal) ? ColumnKind.Vat : ColumnKind.Other;
        }

        if (t.Length > 40)
        {
            return ColumnKind.Other;
        }

        var kind = Titles.FirstOrDefault(k => k.Title.IsMatch(t)).Kind;
        if (kind == ColumnKind.Other && BothRegex().Split(t) is { Length: 2 } both && both.All(b => b.Length > 0))
        {
            // "Item & Description", "Menge/Einheit"
            var kinds = both.Select(b => Titles.FirstOrDefault(k => k.Title.IsMatch(b)).Kind).ToList();
            kind = kinds.Contains(ColumnKind.Other) ? ColumnKind.Other : kinds[0];
        }

        return kind;
    }

    [GeneratedRegex(@"\s*(?:/|&|\+)\s*|\s+(?:und|and|et|y|e|en|og|och)\s+", RegexOptions.IgnoreCase)]
    private static partial Regex BothRegex();

    private sealed record Column(ColumnKind Kind, int Start, int End, string Title);

    /// <param name="LastRow">The last row of the head; a head can take two.</param>
    /// <param name="Placed">The cells of the head are the columns; false when the head is only a row of words.</param>
    private sealed record Head(int FirstRow, int LastRow, IReadOnlyList<Column> Columns, bool Placed)
    {
        public bool Has(ColumnKind kind) => Columns.Any(c => c.Kind == kind);
    }

    // ------------------------------------------------------------------------------------------------------------ the rows

    private sealed record Token(decimal Value, int Start, int End, TextNumber Number, bool Joined);

    private sealed class Line
    {
        public required TextRow Row { get; init; }

        public string? Position { get; init; }

        public string? Article { get; init; }

        public string Name { get; set; } = string.Empty;

        public string NameWhere { get; set; } = string.Empty;

        public decimal? Quantity { get; init; }

        public string? Unit { get; init; }

        public decimal? Price { get; init; }

        public required decimal Amount { get; init; }

        public decimal? Rate { get; init; }

        /// <summary>The discount of the line in percent, when quantity × price less this gives the amount, and what its column is called.</summary>
        public decimal? Discount { get; init; }

        public string? DiscountTitle { get; init; }

        /// <summary>Quantity × price gives the amount.</summary>
        public bool Proven { get; init; }

        /// <summary>The amount stands in a cell of its own at the end of the row.</summary>
        public bool AmountAlone { get; init; }

        public List<string> More { get; } = [];

        public List<int> MoreRows { get; } = [];
    }

    private readonly TextPage _page;
    private readonly List<TextSums.Sum> _sums;
    private readonly HashSet<int> _rows = [];
    private readonly List<Line> _lines = [];
    private Head? _head;

    private TextItems(TextPage page, SemanticDocument doc)
    {
        _page = page;
        _sums = TextSums.All(page, doc);
    }

    /// <summary>The rows that belong to the table (its head, its lines and what stands below them), so that nothing else is read from them.</summary>
    public IReadOnlySet<int> Rows => _rows;

    public int LastRow => _lines.Count == 0 ? -1 : _lines.Max(l => Math.Max(l.Row.Index, l.MoreRows.DefaultIfEmpty(-1).Max()));

    public int FirstRow => _rows.Count == 0 ? int.MaxValue : _rows.Min();

    public bool HasHead => _head is not null;

    public int Count => _lines.Count;

    public decimal? Sum => _lines.Count == 0 ? null : _lines.Sum(l => l.Amount);

    public static TextItems Read(TextPage page, SemanticDocument doc)
    {
        var items = new TextItems(page, doc);
        items.ReadWithHead();
        if (items._lines.Count == 0)
        {
            items._rows.Clear();
            items.ReadWithoutHead();
        }

        return items;
    }

    /// <summary>Whether a row is the head of a table of lines.</summary>
    public static bool IsHead(TextPage page, int row) => HeadAt(page, row) is not null;

    private static Head? HeadAt(TextPage page, int index)
    {
        var row = page.Rows[index];
        if (row.Numbers.Any(n => n.IsMoney))
        {
            return null;
        }

        if (row.Cells.Count >= 2)
        {
            var columns = row.Cells.SelectMany(c => KindOf(c.Text) is var k && k == ColumnKind.Other && Split(c) is { } parts ? parts : [new Column(k, c.Start, c.End, c.Text)]).ToList();
            if (IsHead(columns))
            {
                return new Head(index, index, Settle(columns), true);
            }

            // "Einzel-" over "preis": the head takes two rows.
            if (page.HasColumns && index + 1 < page.Rows.Count && page.Rows[index + 1] is { AfterGap: false, Numbers.Count: 0 } next)
            {
                var both = row.Cells.Select(c =>
                {
                    var below = next.Cells.FirstOrDefault(o => o.Start < c.End + 2 && o.End > c.Start - 2);
                    var text = below is null ? c.Text : c.Text.EndsWith('-') ? c.Text[..^1] + below.Text : c.Text + " " + below.Text;
                    return new Column(KindOf(text) is var k && k != ColumnKind.Other ? k : KindOf(c.Text), Math.Min(c.Start, below?.Start ?? c.Start), Math.Max(c.End, below?.End ?? c.End), text);
                }).ToList();
                if (IsHead(both) && next.Cells.All(o => row.Cells.Any(c => o.Start < c.End + 2 && o.End > c.Start - 2)))
                {
                    return new Head(index, index + 1, Settle(both), true);
                }
            }

            return null;
        }

        // Text recognition can lose the gaps: then the words of the row in their order are the head.
        var found = TitlesOf(row.Text, 0, out var words, out var known);
        return words is >= 3 and <= 16 && found.Count >= 3 && known * 10 >= words * 7 && IsHead(found) ? new Head(index, index, Settle(found), false) : null;
    }

    /// <summary>Titles that stand so close that they became one cell ("Pos Bezeichnung"), when every word of it is part of a title.</summary>
    private static List<Column>? Split(TextCell cell)
    {
        var titles = TitlesOf(cell.Text, cell.Start, out var words, out var known);
        return titles.Count > 1 && known == words ? titles : null;
    }

    private static List<Column> TitlesOf(string text, int start, out int count, out int known)
    {
        var words = WordRegex().Matches(text).ToList();
        var found = new List<Column>();
        (count, known) = (words.Count, 0);
        for (var i = 0; i < words.Count;)
        {
            var taken = 1;
            var kind = ColumnKind.Other;
            for (var n = Math.Min(3, words.Count - i); n >= 1 && kind == ColumnKind.Other; n--)
            {
                (kind, taken) = (KindOf(text[words[i].Index..(words[i + n - 1].Index + words[i + n - 1].Length)]), n);
            }

            if (kind != ColumnKind.Other)
            {
                var (from, to) = (words[i].Index, words[i + taken - 1].Index + words[i + taken - 1].Length);
                found.Add(new Column(kind, start + from, start + to, text[from..to]));
                known += taken;
            }

            i += taken;
        }

        return found;
    }

    [GeneratedRegex(@"\S+")]
    private static partial Regex WordRegex();

    private static bool IsHead(List<Column> columns)
        => columns.Count(c => c.Kind != ColumnKind.Other) >= 2
           && columns.Any(c => c.Kind is ColumnKind.Amount or ColumnKind.Price or ColumnKind.Gross)
           && columns.Any(c => c.Kind is ColumnKind.Description or ColumnKind.Quantity or ColumnKind.Article or ColumnKind.Position)
           && columns.Count(c => c.Kind != ColumnKind.Other) * 2 >= columns.Count;

    /// <summary>The same word can name two columns; the others decide: "Item | Description" is a number and a text, "Einzelpreis | Preis" a price and an amount.</summary>
    private static List<Column> Settle(List<Column> columns)
    {
        void Change(int index, ColumnKind kind) => columns[index] = columns[index] with { Kind = kind };

        var texts = columns.Select((c, i) => (c.Kind, i)).Where(c => c.Kind == ColumnKind.Description).Select(c => c.i).ToList();
        if (texts.Count > 1 && !columns.Any(c => c.Kind == ColumnKind.Article))
        {
            Change(texts[0], ColumnKind.Article);
        }

        var prices = columns.Select((c, i) => (c.Kind, i)).Where(c => c.Kind == ColumnKind.Price).Select(c => c.i).ToList();
        if (prices.Count > 1 && !columns.Any(c => c.Kind is ColumnKind.Amount or ColumnKind.Gross))
        {
            Change(prices[^1], ColumnKind.Amount);
        }

        if (!columns.Any(c => c.Kind == ColumnKind.Amount) && columns.FindIndex(c => c.Kind == ColumnKind.Gross) is var gross and >= 0)
        {
            Change(gross, ColumnKind.Amount);
        }

        return columns;
    }

    private Dictionary<int, Column>? Map(TextRow row, Head? head)
    {
        if (head is null || !head.Placed)
        {
            return null;
        }

        var full = row.Cells.Count == head.Columns.Count;
        if (!_page.HasColumns)
        {
            return full ? row.Cells.ToDictionary(c => c.Index, c => head.Columns[c.Index]) : null;
        }

        var map = new Dictionary<int, Column>();
        foreach (var cell in row.Cells)
        {
            // A column of numbers ends where its title ends, a column of text starts where its title starts.
            map[cell.Index] = head.Columns.MinBy(c =>
            {
                var overlap = Math.Min(cell.End, c.End) - Math.Max(cell.Start, c.Start);
                return overlap > 0 ? -overlap / 100.0 - (cell.Start == c.Start || cell.End == c.End ? 1 : 0) : 1.0 - overlap;
            })!;
        }

        // "1 psch" under "Menge ME": the quantity with its unit in one cell, wherever its edges are.
        if (head.Columns.FirstOrDefault(c => c.Kind == ColumnKind.Quantity) is { } quantity && !map.Values.Contains(quantity)
            && row.Cells.FirstOrDefault(c => map[c.Index].Kind == ColumnKind.Unit && row.NumbersOf(c).Any()) is { } both)
        {
            map[both.Index] = quantity;
        }

        // As many cells as titles: every column is filled, so the order tells more than places that are not quite right.
        return full && map.Values.Distinct().Count() < map.Count ? row.Cells.ToDictionary(c => c.Index, c => head.Columns[c.Index]) : map;
    }

    [GeneratedRegex(@"^\s*(\d{1,4}(?:\.\d{1,3}){0,3})[.)]?\s+(?=\S*\p{L})")]
    private static partial Regex PositionRegex();

    [GeneratedRegex(@"^\d{1,5}(?:\.\d{1,3}){0,3}\.?$")]
    private static partial Regex PositionCellRegex();

    [GeneratedRegex(@"^\s*[.)]?\s*(?<u>[mc]?m[23](?![\d\p{L}])|[\p{L}²³]+\.?)", RegexOptions.IgnoreCase)]
    private static partial Regex UnitRegex();

    /// <summary>Reads a row as a line: what the numbers prove, else what the columns say. Null when no amount stands where the amount of a line stands.</summary>
    private Line? LineOf(TextRow row, Head? head, bool nameless = false)
    {
        var tokens = Tokens(row);
        if (tokens.Count == 0)
        {
            return null;
        }

        var map = Map(row, head);
        ColumnKind? At(Token t) => map is null ? null : map[row.Cells.Last(c => c.Start <= t.Start || c.Index == 0).Index].Kind;
        var position = map is not null
            ? row.Cells.FirstOrDefault(c => map[c.Index].Kind == ColumnKind.Position && PositionCellRegex().IsMatch(c.Text))?.Text.TrimEnd('.')
            : head?.Has(ColumnKind.Position) != false && PositionRegex().Match(row.Text) is { Success: true } p ? p.Groups[1].Value : null;
        var positionEnd = position is null ? row.Cells[0].Start : row.Text.IndexOf(position, StringComparison.Ordinal) + position.Length;
        if (head is not null && map is not null && position is not null)
        {
            tokens = [.. tokens.Where(t => At(t) != ColumnKind.Position)];
        }

        // "Rabatt %" over a number without the sign is a percentage too.
        var percents = row.Numbers.Where(n => n.IsPercent || map?[row.Cells.Last(c => c.Start <= n.Start || c.Index == 0).Index] is { Kind: ColumnKind.Discount, Title: var title } && title.Contains('%', StringComparison.Ordinal)).ToList();
        var (q, price, amount, discount) = Prove(row, tokens, At, percents, position is not null && map is null ? positionEnd : -1);
        var proven = amount is not null;
        if (!proven)
        {
            if (map is not null)
            {
                Token? In(ColumnKind kind) => tokens.FirstOrDefault(t => At(t) == kind && t.Joined && !row.Words(row.Cells.Last(c => c.Start <= t.Start || c.Index == 0).Start, t.Start).Any(char.IsLetterOrDigit))
                                              ?? tokens.LastOrDefault(t => At(t) == kind && !t.Joined && row.IsNumeric(row.Cells.Last(c => c.Start <= t.Start || c.Index == 0)))
                                              ?? (kind == ColumnKind.Quantity ? tokens.FirstOrDefault(t => At(t) == kind && !t.Joined) : null);
                (q, price, amount) = (In(ColumnKind.Quantity), In(ColumnKind.Price), In(ColumnKind.Amount));
            }
            else if (tokens.Where(t => t.Number.IsMoney).MaxBy(t => (t.End, t.Joined ? 1 : 0)) is { } last && EndsRow(row, last))
            {
                amount = last;
            }

            if (amount is null)
            {
                return null;
            }
        }

        var alone = row.IsNumeric(row.Cells.Last(c => c.Start <= amount!.Start || c.Index == 0)) && EndsRow(row, amount!);
        if (position is not null && map is null && q is not null && q.Start < positionEnd)
        {
            position = null; // the first number is the quantity
        }

        // The name: the column of the descriptions, or the words before the first number that means something.
        string name, article = string.Empty, where;
        var used = new[] { q, price, amount }.OfType<Token>().ToList();
        if (map is not null)
        {
            var cells = row.Cells.Where(c => map[c.Index].Kind == ColumnKind.Description).ToList();
            name = string.Join(' ', cells.Select(c => c.Text));
            where = cells.Count == 0 ? TextPage.Where(row) : string.Join("  ", cells.Select(c => c.Text));
            article = row.Cells.FirstOrDefault(c => map[c.Index].Kind == ColumnKind.Article) is { } code && (code.Text.Any(char.IsDigit) || KindOf(map[code.Index].Title) == ColumnKind.Article && !code.Text.Contains(' ', StringComparison.Ordinal)) ? code.Text : string.Empty;

            // "Nr." over numbers with letters ("A100"): the numbers of the articles, not of the lines.
            if (article.Length == 0 && position is null && row.Cells.FirstOrDefault(c => map[c.Index].Kind == ColumnKind.Position) is { Text.Length: >= 3 } number && number.Text.Any(char.IsDigit) && number.Text.Any(char.IsLetter))
            {
                article = number.Text;
            }
        }
        else
        {
            var from = position is null ? row.Cells[0].Start : positionEnd;
            if (q is not null && q.Start <= from + 1)
            {
                from = q.End;
                if (UnitRegex().Match(row.Text[from..]) is { Success: true } u && TextInvoiceExtractor.UnitCode(u.Groups["u"].Value) is not null)
                {
                    from += u.Length;
                }

                used.Remove(q);
            }

            var to = used.Count == 0 ? row.Text.Length : used.Min(t => t.Start);
            name = from < to ? row.Text[from..to] : string.Empty;

            // Of several cells those with words are the name; a number of an order or a date beside it is not.
            var cells = Regex.Split(name, " {2,}").Where(c => c.Trim().Length > 0).ToList();
            if (cells.Count > 1)
            {
                name = string.Join(' ', cells.Where(c => TextValues.FindDates(c, false).Aggregate(c, (t, d) => t.Remove(d.Index, d.Length)).Count(char.IsLetter) >= 2));
            }

            where = string.Join("  ", cells);
        }

        // The date of the service has a column of its own that stands close to the name.
        if (head?.Columns.Any(c => c.Kind == ColumnKind.Other && DateTitleRegex().IsMatch(c.Title)) == true && TextValues.FindDates(name, false) is [{ Index: <= 1 } day, ..] && name.Length > day.Index + day.Length + 2)
        {
            name = name[(day.Index + day.Length)..];
        }

        name = Tidy(name);
        if (name.Count(char.IsLetter) < 2 && !nameless)
        {
            return null;
        }

        var rate = percents.Where(n => discount is null || n != discount).Select(n => (n, Kind: map?[row.Cells.Last(c => c.Start <= n.Start || c.Index == 0).Index].Kind))
            .Where(n => map is null ? !(head is not null && head.Has(ColumnKind.Discount) && !head.Has(ColumnKind.Vat)) && n.n.Start > (used.Count == 0 ? 0 : used.Min(t => t.Start)) : n.Kind == ColumnKind.Vat || head!.Has(ColumnKind.Vat) && !head.Has(ColumnKind.Discount) && n.Kind != ColumnKind.Description).Select(n => (decimal?)n.n.Value).FirstOrDefault();
        if (rate is null && map is not null)
        {
            rate = row.Numbers.FirstOrDefault(n => !n.IsPercent && !n.IsGlued && n.Currency is null && map[row.Cells.Last(c => c.Start <= n.Start || c.Index == 0).Index].Kind == ColumnKind.Vat && (n.Decimals != 2 || map.Values.Any(c => c.Kind == ColumnKind.Vat && c.Title.Contains('%', StringComparison.Ordinal))) && n.Value is >= 0 and < 40)?.Value;
        }

        return new Line
        {
            Row = row,
            Position = position,
            Article = article.Length > 0 ? article : null,
            Name = name,
            NameWhere = where.Length == 0 ? TextPage.Where(row) : TextPage.Where(row, where),
            Quantity = q?.Value,
            Unit = q is null ? null : UnitOf(row, q, map, head, used),
            Price = price?.Value,
            Amount = amount!.Value,
            Rate = rate,
            Discount = discount?.Value,
            DiscountTitle = head?.Columns.FirstOrDefault(c => c.Kind == ColumnKind.Discount)?.Title.Trim(' ', '%', '(', ')'),
            Proven = proven,
            AmountAlone = alone,
        };
    }

    private static string Tidy(string name)
    {
        var t = SpacesRegex().Replace(name.Replace(TextNumbers.Blank, ' '), " ").Trim(' ', '-', '–', '|', ',', ';', ':', '·');
        return TrailingRegex().Replace(t, string.Empty).TrimEnd(' ', ',', ';');
    }

    [GeneratedRegex(@"^(?:datum|date|tag|day|fecha|data|dato)\b", RegexOptions.IgnoreCase)]
    private static partial Regex DateTitleRegex();

    [GeneratedRegex(@"[\s,]+(?:à|a|@|je|x|zu)$")]
    private static partial Regex TrailingRegex();

    private static bool EndsRow(TextRow row, Token t) => !row.Words(t.End, row.Text.Length).Any(char.IsLetterOrDigit) && !row.Numbers.Any(n => n.Start >= t.End && !n.IsPercent);

    private static List<Token> Tokens(TextRow row)
    {
        var tokens = new List<Token>();
        foreach (var n in row.Numbers.Where(n => !n.IsPercent && !n.IsGlued))
        {
            tokens.Add(new Token(n.Value, n.Start, n.End, n, false));
            if (n.Other is { } other)
            {
                tokens.Add(new Token(other, n.Start, n.End, n, false));
            }

            if (n.Joined is { } j)
            {
                tokens.Add(new Token(j.Value, j.Start, j.End, n, true));
            }
        }

        return tokens;
    }

    /// <summary>Finds quantity, price and amount among the numbers of a row by quantity × price = amount, with a discount in percent when the row has one.</summary>
    private static (Token? Quantity, Token? Price, Token? Amount, TextNumber? Discount) Prove(TextRow row, List<Token> tokens, Func<Token, ColumnKind?> at, List<TextNumber> percents, int positionEnd)
    {
        (Token? Quantity, Token? Price, Token? Amount, TextNumber? Discount) best = default;
        var bestScore = 0;
        foreach (var a in tokens.Where(t => t.Value != 0))
        {
            foreach (var p in tokens.Where(t => t.End <= a.Start && t.Value != 0))
            {
                foreach (var q in tokens.Where(t => (t.End <= p.Start || t.Start >= p.End && t.End <= a.Start) && t.Value != 0))
                {
                    // Every digit has to be explained: "1 400,00   2 800,00" is not 400 × 2 = 800, because nothing says what the 1 is.
                    if (LeavesDigits(a, p, q) || LeavesDigits(p, a, q) || LeavesDigits(q, a, p))
                    {
                        continue;
                    }

                    foreach (var d in percents.Prepend(null))
                    {
                        if (d is not null && (d.Value is <= 0 or > 100 || d.Start < Math.Min(q.Start, p.Start)))
                        {
                            continue;
                        }

                        // The price can be rounded on the paper ("6 × 128,19 = 769,12"): what the rounding of its last digit can make out is no contradiction.
                        var product = q.Value * p.Value * (1 - (d?.Value ?? 0) / 100);
                        var rounding = Math.Min(Math.Abs(q.Value) * 0.5m * Power(p.Number.Decimals), Math.Abs(a.Value) * 0.003m) + 0.006m;
                        if (Math.Abs(product - a.Value) > rounding)
                        {
                            continue;
                        }

                        var score = 20 + (Math.Abs(product - a.Value) < 0.006m ? 3 : 0) + Fit(at(q), ColumnKind.Quantity) + Fit(at(p), ColumnKind.Price) + Fit(at(a), ColumnKind.Amount)
                                    + (q.End <= p.Start ? 2 : -2) + (p.Number.IsMoney || p.Number.Decimals > 2 ? 2 : 0) + (a.Number.IsMoney ? 2 : -3) + (EndsRow(row, a) ? 1 : 0)
                                    - (q.Number.IsMoney ? 2 : 0) - (q.Start < positionEnd ? 4 : 0) - (d is null ? 0 : 1)
                                    - tokens.Count(t => !t.Joined && t.Start >= q.End && t.End <= p.Start) - tokens.Count(t => !t.Joined && t.Start >= p.End && t.End <= a.Start)
                                    + (TextInvoiceExtractor.UnitCode(UnitRegex().Match(row.Text[q.End..]).Groups["u"].Value) is not null ? 5 : 0);
                        if (score > bestScore)
                        {
                            (best, bestScore) = ((q, p, a, d), score);
                        }
                    }
                }
            }
        }

        return best;

        // The digits before the space of "1 400,00" are the number of the line, the quantity or the price; otherwise they belong to the amount.
        bool LeavesDigits(Token t, Token one, Token other) => t is { Joined: false, Number: { IsMoney: true, Joined: { } whole } } && whole.Start >= positionEnd && !(one.Start >= whole.Start && one.End <= t.Start) && !(other.Start >= whole.Start && other.End <= t.Start);

        static int Fit(ColumnKind? found, ColumnKind wanted) => found is null ? 0 : found == wanted ? 3 : found is ColumnKind.Other ? 0 : -5;
    }

    private static decimal Power(int decimals)
    {
        var p = 1m;
        for (var i = 0; i < decimals; i++)
        {
            p /= 10;
        }

        return p;
    }

    private static string? UnitOf(TextRow row, Token q, Dictionary<int, Column>? map, Head? head, List<Token> used)
    {
        var cell = row.Cells.Last(c => c.Start <= q.Start || c.Index == 0);
        var to = used.Where(t => t.Start >= q.End).Select(t => t.Start).DefaultIfEmpty(row.Text.Length).Min();
        if (UnitRegex().Match(row.Text[q.End..Math.Max(q.End, Math.Min(to, cell.End))]) is { Success: true } m)
        {
            // "4 x 1,99": the sign of the multiplication is no unit.
            return m.Groups["u"].Value is "x" or "X" ? null : TextInvoiceExtractor.UnitCode(m.Groups["u"].Value);
        }

        if (map is not null)
        {
            var unit = row.Cells.FirstOrDefault(c => map[c.Index].Kind == ColumnKind.Unit);
            return unit is not null ? TextInvoiceExtractor.UnitCode(unit.Text) : map[cell.Index] is { Kind: ColumnKind.Quantity } c && HourTitle.IsMatch(Normal(c.Title)) ? "HUR" : null;
        }

        if (row.Cells.ElementAtOrDefault(cell.Index + 1) is { } next && next.Start < to && TextInvoiceExtractor.UnitCode(next.Text) is { } code)
        {
            return code;
        }

        return head?.Columns.FirstOrDefault(c => c.Kind == ColumnKind.Quantity) is { } quantity && HourTitle.IsMatch(Normal(quantity.Title)) ? "HUR" : null;
    }

    // ------------------------------------------------------------------------------------------------------------ a table with a head

    private void ReadWithHead()
    {
        var heads = new List<Head>();
        for (var i = 0; i < _page.Rows.Count; i++)
        {
            if (HeadAt(_page, i) is { } h)
            {
                heads.Add(h);
                i = h.LastRow;
            }
        }

        for (var h = 0; h < heads.Count; h++)
        {
            var head = heads[h];

            // The same head again is the next page of the table; another table below it (an overview, a statement of times) is not.
            if (_head is not null && !(head.Columns.Count == _head.Columns.Count && head.Columns.Zip(_head.Columns).All(p => p.First.Kind == p.Second.Kind)))
            {
                continue;
            }

            var before = _lines.Count;
            ReadRows(head, h + 1 < heads.Count ? heads[h + 1].FirstRow : _page.Rows.Count, h + 1 < heads.Count);
            if (_lines.Count > before || _head is not null)
            {
                _head ??= head;
                for (var r = head.FirstRow; r <= head.LastRow; r++)
                {
                    _rows.Add(r);
                }
            }
        }
    }

    private void ReadRows(Head head, int end, bool continues)
    {
        Line? current = null;
        (string Position, string Text, TextRow Row)? pending = null;
        var headings = false;
        for (var i = head.LastRow + 1; i < end; i++)
        {
            var row = _page.Rows[i];
            var label = SumOf(row);
            if (label.Kind == SumKind.Carry)
            {
                _rows.Add(i);
                current = null;
                continue;
            }

            var line = LineOf(row, head, pending is not null) ?? (head.Placed && LineOf(row, head with { Placed = false }) is { Proven: true } moved ? moved : null);
            var isSum = label is { Kind: not SumKind.None, Strength: >= 2 } && HasAmount(row);
            if (isSum && (line is null || !line.Proven && !(line.Position is not null && line.Quantity is not null && line.Price is not null) || label.Strength == 3 && line.Position is null && line.Quantity is null))
            {
                // "Zwischensumme" between two lines ends nothing.
                if (label.Kind == SumKind.Subtotal && AnyProvenBelow(head, i, end))
                {
                    _rows.Add(i);
                    current = null;
                    continue;
                }

                // A sum at the end of a page is followed by the head of the next one; else the table is over, unless the lines only add up with this row.
                if (!continues && label.Kind is not (SumKind.Discount or SumKind.Charge) && !AddsUp(i))
                {
                    TryFurther(head, i, end);
                }

                return;
            }

            if (line is not null && (line.Proven || line.AmountAlone || line.Quantity is not null && line.Price is not null))
            {
                if (pending is { } first && line.Position is null)
                {
                    if (line.Name.Length > 0)
                    {
                        line.More.Add(line.Name);
                    }

                    line = With(line, first.Position, first.Text, TextPage.Where(first.Row, first.Text));
                    _rows.Add(first.Row.Index);
                }
                else if (line.Name.Count(char.IsLetter) < 2)
                {
                    pending = null;
                    continue;
                }

                pending = null;
                current = line;
                _lines.Add(line);
                _rows.Add(i);
                continue;
            }

            if (pending is null && StartsLine(row, head) is { } start)
            {
                pending = (start.Position, start.Text, row);
                current = null;
                continue;
            }

            // A row of words between the head and the first line is the heading of a group ("Arbeitslohn"). Where there are such headings, the words below a line can be the next one.
            headings |= _lines.Count == 0 && row.Cells.Count == 1 && row.Numbers.Count == 0;
            if (headings && current is not null && row.Cells.Count == 1 && row.Numbers.Count == 0 && row.Text.Trim().Length <= 30 && i + 1 < end && LineOf(_page.Rows[i + 1], head) is not null)
            {
                current = null;
                continue;
            }

            if (current is not null && !row.AfterGap && !row.IsRepeated && Continues(row, head, current))
            {
                current.More.Add(SpacesRegex().Replace(row.Text.Trim(), " "));
                current.MoreRows.Add(i);
                _rows.Add(i);
                continue;
            }

            current = null;
            if (_lines.Count > 0 && row.AfterGap && !AnyLineBelow(head, i, end))
            {
                return;
            }
        }
    }

    private static Line With(Line l, string position, string name, string where)
    {
        var line = new Line
        {
            Row = l.Row, Position = position, Article = l.Article, Name = name, NameWhere = where, Quantity = l.Quantity, Unit = l.Unit, Price = l.Price, Amount = l.Amount, Rate = l.Rate,
            Proven = l.Proven, AmountAlone = l.AmountAlone,
        };
        line.More.AddRange(l.More);
        return line;
    }

    /// <summary>Whether a line whose quantity and price give its amount stands below a row, before the next sum.</summary>
    private bool AnyProvenBelow(Head head, int row, int end)
        => Enumerable.Range(row + 1, Math.Max(0, end - row - 1)).Select(r => _page.Rows[r]).TakeWhile(r => !(SumOf(r) is { Kind: not SumKind.None, Strength: 3 } && HasAmount(r))).Any(r => LineOf(r, head) is { Proven: true });

    private bool AnyLineBelow(Head head, int from, int end)
    {
        for (var i = from; i < end; i++)
        {
            if (SumOf(_page.Rows[i]) is { Kind: not SumKind.None, Strength: >= 2 } && HasAmount(_page.Rows[i]))
            {
                return false;
            }

            if (LineOf(_page.Rows[i], head) is { Proven: true } or { AmountAlone: true })
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>A row that starts a line without its numbers: they follow on the next row.</summary>
    private (string Position, string Text)? StartsLine(TextRow row, Head head)
    {
        if (!head.Has(ColumnKind.Position) || row.Cells.Count > 2 || HasAmount(row))
        {
            return null;
        }

        return PositionRegex().Match(row.Text) is { Success: true } m && row.Text[m.Length..].Trim() is { Length: > 1 } text ? (m.Groups[1].Value, SpacesRegex().Replace(text, " ")) : null;
    }

    private bool Continues(TextRow row, Head head, Line line)
    {
        if (row.Text.Contains("IBAN", StringComparison.OrdinalIgnoreCase) || PageRegex().IsMatch(row.Text) || row.Cells.Count > 2)
        {
            return false;
        }

        // Text at the left edge below a table whose descriptions stand further right is a heading or the next block.
        var column = head.Columns.FirstOrDefault(c => c.Kind == ColumnKind.Description);
        if (!_page.HasColumns || !head.Placed || column is null || row.Cells[0].Start >= column.Start - 1)
        {
            return true;
        }

        // The names can begin left of their heading; then a row that begins exactly below the name goes on with it.
        var name = line.Name.Length == 0 ? -1 : line.Row.Text.IndexOf(line.Name, StringComparison.Ordinal);
        return name > 0 && row.Cells[0].Start == name;
    }

    [GeneratedRegex(@"\b(?:Seite|Page|Página|Pagina|Sida|Side|Strona|Strana|Blatt)\s*:?\s*\d+", RegexOptions.IgnoreCase)]
    private static partial Regex PageRegex();

    private static bool HasAmount(TextRow row) => row.Numbers.Any(n => n.IsMoney) || row.Cells.Count > 1 && row.IsNumeric(row.Cells[^1]) && row.Numbers.Any(n => !n.IsPercent && !n.IsGlued);

    /// <summary>What the words before the first amount say, without a printed position number.</summary>
    private static SumLabel SumOf(TextRow row)
    {
        var first = row.Numbers.FirstOrDefault(n => n.IsMoney)?.Start ?? (row.Cells.Count > 1 && row.IsNumeric(row.Cells[^1]) ? row.Cells[^1].Start : row.Text.Length);
        return TextSums.LabelOf(row.Words(0, first));
    }

    private bool AddsUp(int row) => Sum is { } sum && _sums.Any(s => s.Row >= row && s.Value == sum);

    /// <summary>"abzüglich 1. Abschlag": rows that look like a sum but belong to the lines, because only with them the lines give the net amount.</summary>
    private void TryFurther(Head head, int from, int end)
    {
        var sum = Sum ?? 0;
        var more = new List<Line>();
        for (var i = from; i < Math.Min(end, from + 5); i++)
        {
            if (LineOf(_page.Rows[i], head) is not { } line)
            {
                return;
            }

            more.Add(line);
            sum += line.Amount;
            if (_sums.Any(s => s.Row > i && s.Value == sum && s.Kind is SumKind.Net or SumKind.Subtotal or SumKind.Total))
            {
                _lines.AddRange(more);
                foreach (var l in more)
                {
                    _rows.Add(l.Row.Index);
                }

                return;
            }
        }
    }

    // ------------------------------------------------------------------------------------------------------------ a table without a head

    private void ReadWithoutHead()
    {
        // The first sum of the invoice ends the lines; the sums below it can confirm them.
        var end = _page.Rows.FirstOrDefault(r => HasAmount(r) && SumOf(r) is { Kind: not (SumKind.None or SumKind.Discount or SumKind.Charge or SumKind.Skonto or SumKind.Carry), Strength: >= 2 } && LineOf(r, null) is not { Proven: true })?.Index ?? _page.Rows.Count;
        var candidates = new List<Line>();
        for (var i = 0; i < end; i++)
        {
            var row = _page.Rows[i];
            if (HasAmount(row) && SumOf(row) is not { Kind: SumKind.Carry or SumKind.Skonto } && LineOf(row, null) is { } line && (line.AmountAlone || line.Proven) && EndsWithMoney(row))
            {
                candidates.Add(line);
            }
        }

        if (candidates.Count == 0)
        {
            return;
        }

        bool Fits(decimal sum) => _sums.Any(s => s.Row >= end && s.Value == sum);

        // A surcharge or a discount below the lines is one of the whole invoice, when the sum is right with it.
        SumKind Kind(Line l) => l.Quantity is null && SumOf(l.Row) is { Strength: 3 } label ? label.Kind : SumKind.None;
        var plain = candidates.TakeWhile(l => Kind(l) is not (SumKind.Discount or SumKind.Charge)).ToList();
        var rest = candidates.Skip(plain.Count).ToList();
        var below = plain.Count > 0 && rest.Count > 0 && rest.All(l => Kind(l) is SumKind.Discount or SumKind.Charge)
                    && Fits(plain.Sum(l => l.Amount) + rest.Sum(l => Kind(l) == SumKind.Discount ? -Math.Abs(l.Amount) : Math.Abs(l.Amount)));
        var chosen = below ? plain : Fits(candidates.Sum(l => l.Amount)) ? candidates : candidates.Where(l => l.Proven).ToList();
        foreach (var line in chosen)
        {
            _lines.Add(line);
            _rows.Add(line.Row.Index);
        }
    }

    private static bool EndsWithMoney(TextRow row) => row.Numbers.LastOrDefault(n => !n.IsPercent && !n.IsGlued) is { IsMoney: true };

    // ------------------------------------------------------------------------------------------------------------ the result

    /// <summary>Writes the lines. <paramref name="confirmed"/>: their amounts add up to a sum of the invoice; <paramref name="gross"/>: they add up to the total with VAT, so they are no net amounts.</summary>
    public void Write(SemanticDocument doc, bool confirmed, bool gross)
    {
        var items = new List<SemanticItem>();
        foreach (var line in _lines)
        {
            var item = new SemanticItem();
            var where = TextPage.Where(line.Row);
            var sure = line.Proven || confirmed ? Confidence.Medium : Confidence.Low;
            if (line.Position is { } position && _lines.Count(l => l.Position == position) == 1)
            {
                item.Set("BT-126", position, sure, where);
            }
            else
            {
                item.Set("BT-126", (items.Count + 1).ToString(CultureInfo.InvariantCulture), sure, "Abgeleitet: Reihenfolge im Text");
            }

            item.Set("BT-153", line.Name, sure, line.NameWhere);
            if (line.More.Count > 0)
            {
                item.Set("BT-154", string.Join(' ', line.More), sure, line.MoreRows.Count switch { 0 => where, 1 => TextPage.Where(_page.Rows[line.MoreRows[0]]), _ => TextPage.Where(line.MoreRows.Select(i => _page.Rows[i])) });
            }

            item.Set("BT-155", line.Article, sure, where);
            var amounts = gross ? Confidence.Low : line.Proven ? Confidence.Medium : Confidence.Low;
            if (line.Quantity is { } q)
            {
                item.Set("BT-129", SemanticDocument.Format(q), line.Proven ? Confidence.Medium : Confidence.Low, where);
                item.Set("BT-130", line.Unit, line.Proven ? Confidence.Medium : Confidence.Low, where);
            }

            if (line.Price is { } price)
            {
                item.Set("BT-146", SemanticDocument.Format(price), amounts, where);
            }

            item.Set("BT-131", SemanticDocument.Format(line.Amount), gross ? Confidence.Low : sure, where);
            if (line.Rate is { } rate)
            {
                item.Set("BT-152", SemanticDocument.Format(rate), sure, where);
            }

            if (line is { Proven: true, Discount: { } percent, Quantity: { } count, Price: { } single } && Math.Round(count * single, 2, MidpointRounding.AwayFromZero) is var full && full > line.Amount)
            {
                var allowance = new SemanticItem();
                allowance.Set("BT-139", line.DiscountTitle, amounts, where);
                allowance.Set("BT-138", SemanticDocument.Format(percent), amounts, where);
                allowance.Set("BT-137", SemanticDocument.Format(full), amounts, "Berechnet: Menge × Preis");
                allowance.Set("BT-136", SemanticDocument.Format(full - line.Amount), amounts, "Berechnet: Menge × Preis − Betrag");
                item.EnsureGroup(SemanticCatalog.LineAllowances).Add(allowance);
            }

            items.Add(item);
        }

        if (items.Count > 0)
        {
            doc.Groups[SemanticCatalog.Lines] = items;
        }
    }
}
