using System.Text.RegularExpressions;
using InvoiceMesh.Core.Semantics;

namespace InvoiceMesh.Core.Extraction;

/// <summary>What a label at the end of an invoice says about the amount beside it.</summary>
internal enum SumKind
{
    None,
    Net,

    /// <summary>A sum before discounts and charges, or simply the net total ("Zwischensumme").</summary>
    Subtotal,
    Tax,
    Gross,

    /// <summary>"Summe", "Total": net or gross, which only the arithmetic tells.</summary>
    Total,
    Due,
    Prepaid,
    Rounding,
    Discount,
    Charge,

    /// <summary>An amount for early payment: no sum of the invoice.</summary>
    Skonto,

    /// <summary>A sum carried from one page to the next.</summary>
    Carry,

    /// <summary>Income tax that the customer holds back and pays himself (Italy, Spain): the total to pay is lower than net + VAT.</summary>
    Withheld,

    /// <summary>An amount whose words are not known. Only the arithmetic can tell what it is.</summary>
    Unnamed,
}

/// <param name="Strength">3: the label and nothing else; 2: the label first, then other words; 1: a sentence that mentions it.</param>
internal readonly record struct SumLabel(SumKind Kind, int Strength);

/// <summary>
/// The totals of an invoice. Every amount outside the lines gets the meaning its label gives it; of all these candidates the ones that add up (net + VAT = gross,
/// gross − paid = due, sum − discount + charge = net) are taken and count as confirmed. Without such a proof the best label wins, and labels that contradict each other
/// make the values unsure.
/// </summary>
internal sealed partial class TextSums
{
    private static Regex Words(string pattern) => new($@"(?<!\p{{L}})(?:{pattern})(?!\p{{L}})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private const string TaxWords = @"mwst|m\.?\s?w\.?\s?st|ust|u\.\s?st|umsatzsteuer|mehrwertsteuer|steuerbetrag|steuer|vat|v\.a\.t|sales\s+tax|tax|gst|hst|tva|t\.v\.a|iva|i\.v\.a|btw|b\.t\.w|mva|moms|dph|podatek";

    public static readonly Regex Tax = Words(TaxWords);

    private static readonly Regex Skonto = Words(@"skonto|skontobetrag|skontiert\p{L}*|cash\s+discount|escompte|early\s+payment|kassarabatt|betalingskorting");

    private static readonly Regex Carry = new(@"^\W*(?:\p{L}*übertrag|uebertrag|seitensumme|seitenübertrag|carried\s+forward|brought\s+forward|amount\s+(?:carried|brought)|report|à\s+reporter|suma\s+y\s+sigue|a\s+riportare|riporto|transporteren|transport)(?!\p{L})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex Prepaid = Words(@"an-?zahlung(?:en)?|a-?konto(?:zahlung(?:en)?)?|a\s+conto|\p{L}*abschlag|abschlagszahlung(?:en)?|bereits\s+(?:ge|be)zahlt\p{L}*|bereits\s+geleistet\p{L}*|geleistete\s+zahlung(?:en)?|erhaltene\s+(?:zahlung|anzahlung)(?:en)?|vorauszahlung(?:en)?|zahlung\s+vom|deposit(?:\s+paid)?|prepaid|pre-?payment|amount\s+paid|paid|payments?\s+(?:received|made)|less\s+payments?|acomptes?|déjà\s+(?:payé|réglé|versé)|versement|anticipo|pagos?\s+recibidos?|acconto|già\s+(?:pagato|versato)|voorschot|aanbetaling|reeds\s+(?:betaald|voldaan)|forskud|förskott|forskudd|zaliczka|zapłacono|adiantamento");

    private static readonly Regex Due = Words(@"guthaben(?:betrag)?|credit\s+balance|zu\s+(?:be)?zahlen(?:de[rs]?\s+betrag)?|zu\s+zahlende[rs]?\s+(?:gesamt|rechnungs|end|rest)?betrag|zu\s+überweisen(?:der\s+betrag)?|zahlbetrag|rest(?:betrag|zahlung|summe)|offener\s+(?:rest)?betrag|noch\s+offen|amount\s+(?:due|payable)|balance(?:\s+due)?|(?:total\s+)?(?:amount\s+)?due|total\s+payable|payable\s+amount|net\s+[àa]\s+payer|reste\s+[àa]\s+payer|solde(?:\s+[àa]\s+payer)?|(?:total\s+|montant\s+)?[àa]\s+payer|(?:total|importe|líquido)\s+a\s+pagar|a\s+pagar|(?:totale\s+|netto\s+)?(?:da|a)\s+pagare|(?:totaal\s+)?te\s+betalen(?:\s+bedrag)?|att\s+betala|[åa]t?\s+betale|til\s+betaling|do\s+zapłaty|(?:celkem\s+)?k\s+(?:úhradě|zaplacení)");

    private static readonly Regex Withheld = Words(@"ritenuta|retenci[óo]n(?:es)?|irpf|retenue|withholding|quellensteuer|bauabzugsteuer");

    private static readonly Regex Exclusive = Words(@"exkl(?:usive)?|excl(?:uding|usive|usief)?|ohne|vor|hors\s+taxes?|hors|sin|senza|esclusa|sem|uden|utan|eks|ekskl|exkl|bez");

    private static readonly Regex Inclusive = Words(@"inkl(?:usive)?|incl(?:uding|usive|usief)?|einschl(?:ießlich)?|mit|enthaltene?|darin|toutes\s+taxes|con|incluido|inclusa|compresa|compris|com|med|inklusiv|included|z|vč|včetně");

    private static readonly Regex Plus = Words(@"zzgl|zuzüglich|zuzügl|plus|\+");

    private static readonly Regex NetCodes = Words(@"ht|h\.t");

    private static readonly Regex GrossCodes = Words(@"ttc|t\.t\.c");

    private static readonly Regex Net = Words(@"netto-?(?:gesamt|rechnungs)?-?(?:betrag|summe|wert|preis|total)?|netto(?!gewicht|fläche)\p{L}*|(?:gesamt|summe|total)-?\s?netto|net(?:\s+(?:amount|total|value|price))?|total\s+net|taxable\s+(?:amount|value)|montant\s+net|base\s+(?:imponible|imposable|ht)|importe\s+neto|neto|(?:totale\s+)?imponibile|grundbetrag|bemessungsgrundlage|základ\s+daně|wartość\s+netto|valor\s+tributável|nettosumma|netsum");

    private static readonly Regex Subtotal = Words(@"zwischen(?:summe|total|betrag|ergebnis)|warenwert|summe\s+(?:der\s+)?(?:positionen|leistungen|artikel)|positionssumme|sub\s*-?\s*total|sous\s*-?\s*total|subtotaal|subtotale|del(?:summa|sum)|mellansumma|total\s+marchandises|goods\s+total|suma\s+częściowa|mezisoučet");

    private static readonly Regex Gross = Words(@"gesamtbetrag|rechnungs(?:betrag|summe|endbetrag|total)|gutschrift(?:s)?(?:betrag|summe)|end(?:betrag|summe)|gesamt(?:summe|preis|rechnungsbetrag)|brutto(?!gewicht|fläche)\p{L}*|grand\s+total|invoice\s+(?:total|amount)|total\s+(?:invoice|credit|amount)|total\s+(?:de\s+la\s+)?(?:factura|facture)|importe\s+total|totale\s+(?:fattura|documento)|importo\s+totale|totaalbedrag|factuurbedrag|razem\s+brutto|wartość\s+brutto|fakturabel(?:opp|øb)|total\s+général");

    private static readonly Regex Total = Words(@"gesamt|summe|total|totale|totaal|razem|celkem|summa|sum|i\s+alt|insgesamt|suma|soma");

    private static readonly Regex Amount = Words(@"betrag|preis|amount|montant|importe|importo|bedrag|belopp|beløb|beløp");

    private static readonly Regex Discount = Words(@"\p{L}*rabatt|\p{L}*nachlass|\p{L}*nachlaß|discount|remise|descuento|dto|sconto|korting|rabat|sleva|desconto|gutschein");

    private static readonly Regex Charge = Words(@"lieferung|zustellung|transport(?:kosten)?|versand(?:kosten(?:pauschale|anteil)?|pauschale|gebühr)?|porto(?:kosten)?|fracht(?:kosten|pauschale)?|liefer(?:kosten|pauschale|gebühr)|verpackung(?:skosten)?|(?:porto|versand|fracht)\s*(?:und|&|\+|/)\s*verpackung|p\s*&\s*p|shipping(?:\s*(?:and|&)\s*handling)?|freight|postage|handling|delivery(?:\s+(?:charge|fee|cost)s?)?|carriage|frais\s+de\s+(?:port|livraison|transport)|gastos\s+de\s+env[íi]o|portes|spese\s+di\s+(?:spedizione|trasporto)|verzendkosten|frakt(?:kostnad)?|fragt|\p{L}*zuschlag|koszty\s+(?:dostawy|wysyłki)|doprava");

    private static readonly Regex Rounding = Words(@"rundung(?:sdifferenz|sbetrag|sausgleich)?|rounding|arrondi|redondeo|arrotondamento|afronding|öres(?:avrundning|utjämning)|avrundning|zaokrąglenie|zaokrouhlení");

    private static readonly Regex Fillers = Words(@"zzgl|zuzüglich|zuzügl|abzgl|abzüglich|inkl(?:usive)?|incl(?:uding|usive|usief)?|einschl(?:ießlich)?|enthaltene?|darin|exkl(?:usive)?|excl(?:uding|usive|usief)?|ohne|plus|less|minus|moins|auf|von|vom|aus|über|in|sur|over|su|on|of|at|the|der|die|das|des|den|de|la|le|les|du|à|al|del|di|da|av|og|für|for|pour|per|por|total|summe|gesamt|betrag|amount|montant|importe|importo|bedrag|netto|brutto|geleistet\p{L}*|erhalten\p{L}*|gezahlt\p{L}*|bereits|bisher\p{L}*|bis\s+(?:dato|heute)|positionen|artikel|leistungen|items|reverse|charge|satz|rate|ihr|ihre|ihrer|noch|now|today|und|and|et|rechnung|invoice|facture|factura|fattura|factuur|faktura|reduced|standard|ermäßigt|voll|euro?|gesetzl(?:iche)?|versé|totaal|totale|summa|sum|razem|celkem|suma|soma|insgesamt|sem|sin|senza|eks|ekskl|uden|utan|bez|hors|taxes?|" + TextNumbers.CurrencyCodes);

    private static readonly Regex OfBasis = new(@"(?<!\p{L})(?:auf|aus|von|sur|over|su|on|of|sobre|på|av|z|ze|basis)\W*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>What the words before (or in the row of) an amount say. <paramref name="behindAmount"/>: another amount stands before them in the same cell ("1.190,00 € inkl. 19 % MwSt. 190,00").</summary>
    public static SumLabel LabelOf(string words, bool behindAmount = false)
    {
        if (!words.Any(char.IsLetter))
        {
            return default;
        }

        var (kind, regex) = KindOf(words, behindAmount);
        if (kind == SumKind.None)
        {
            return default;
        }

        var rest = Fillers.Replace(regex!.Replace(words, " "), " ");
        rest = WithoutSums(rest);
        var left = rest.Count(char.IsLetter);
        var first = regex.Match(words) is { Success: true } m ? WithoutSums(Fillers.Replace(words[..m.Index], " ")).Count(char.IsLetter) : 0;
        return new SumLabel(kind, left <= 1 ? 3 : first == 0 && left <= 25 ? 2 : 1);
    }

    /// <summary>What is left of a label without the words that only name a sum: a name of an article, or part of a sentence.</summary>
    private static string WithoutSums(string words) => Tax.Replace(Net.Replace(Gross.Replace(Subtotal.Replace(Total.Replace(Amount.Replace(words, " "), " "), " "), " "), " "), " ");

    private static (SumKind Kind, Regex? Regex) KindOf(string w, bool behindAmount)
    {
        if (Carry.IsMatch(w))
        {
            return (SumKind.Carry, Carry);
        }

        if (Skonto.IsMatch(w))
        {
            return (SumKind.Skonto, Skonto);
        }

        if (Withheld.IsMatch(w))
        {
            return (SumKind.Withheld, Withheld);
        }

        if (Rounding.IsMatch(w))
        {
            return (SumKind.Rounding, Rounding);
        }

        // "Noch zu zahlen", "Net à payer" before "Anzahlung" and "net": what is due names what it is reduced by, and a net amount that is due is due.
        if (Due.IsMatch(w))
        {
            return (SumKind.Due, Due);
        }

        if (Prepaid.IsMatch(w))
        {
            return (SumKind.Prepaid, Prepaid);
        }

        var tax = Tax.Match(w);
        var net = Net.Match(w);
        var total = Gross.IsMatch(w) || Total.IsMatch(w) || Subtotal.IsMatch(w) || Amount.IsMatch(w);
        if (tax.Success && Exclusive.IsMatch(w) || NetCodes.IsMatch(w))
        {
            return (SumKind.Net, NetCodes.IsMatch(w) ? NetCodes : tax.Success ? Tax : Net);
        }

        if (GrossCodes.IsMatch(w))
        {
            return (SumKind.Gross, GrossCodes);
        }

        if (tax.Success && Inclusive.IsMatch(w))
        {
            return total && !behindAmount ? (SumKind.Gross, Gross.IsMatch(w) ? Gross : Total.IsMatch(w) ? Total : Tax) : (SumKind.Tax, Tax);
        }

        if (tax.Success)
        {
            // "Nettobetrag zzgl. MwSt." is the net amount, "19 % MwSt. auf Nettobetrag" the tax.
            var first = net.Success && net.Index < tax.Index || total && Plus.Match(w) is { Success: true } p && p.Index > 0 && p.Index < tax.Index;
            return first ? (SumKind.Net, net.Success ? Net : Total) : (SumKind.Tax, Tax);
        }

        if (net.Success)
        {
            return (SumKind.Net, Net);
        }

        foreach (var (kind, regex) in Simple)
        {
            if (regex.IsMatch(w))
            {
                return (kind, regex);
            }
        }

        return (SumKind.None, null);
    }

    private static readonly (SumKind, Regex)[] Simple =
        [(SumKind.Subtotal, Subtotal), (SumKind.Gross, Gross), (SumKind.Discount, Discount), (SumKind.Charge, Charge), (SumKind.Total, Total)];

    // ------------------------------------------------------------------------------------------------------------ the candidates

    /// <summary>An amount with what its label says it is.</summary>
    private sealed record Fact(SumKind Kind, int Strength, decimal Value, TextRow Row, string Words, decimal? Rate, string Where)
    {
        /// <summary>The taxable amount of a tax row, when the row says it.</summary>
        public decimal? Basis { get; init; }

        /// <summary>Basis × rate = tax, all three in one row.</summary>
        public bool Proven { get; init; }
    }

    private readonly TextPage _page;
    private readonly SemanticDocument _doc;
    private readonly decimal _tolerance;

    private TextSums(TextPage page, SemanticDocument doc)
    {
        _page = page;
        _doc = doc;

        // Switzerland rounds to five centimes.
        _tolerance = doc.Get("BT-5") == "CHF" ? 0.03m : 0.02m;
    }

    /// <summary>An amount that a label calls a sum of the invoice.</summary>
    public readonly record struct Sum(int Row, SumKind Kind, decimal Value);

    /// <summary>All sums of the text, against which the lines are checked.</summary>
    public static List<Sum> All(TextPage page, SemanticDocument doc)
    {
        var sums = new TextSums(page, doc);
        return [.. page.Rows.SelectMany(sums.FactsOf).Where(f => f.Kind is SumKind.Net or SumKind.Subtotal or SumKind.Total or SumKind.Gross or SumKind.Due).Select(f => new Sum(f.Row.Index, f.Kind, f.Value))];
    }

    /// <summary>The totals found, for the check of the lines.</summary>
    public sealed record Outcome(decimal? Net, decimal? Subtotal, decimal? Gross, bool HasTax, HashSet<decimal> Rates, int? FirstRow)
    {
        /// <summary>Whether the lines add up to what the invoice says they do.</summary>
        public bool Confirms(decimal sum) => sum != 0 && (Net == sum || Subtotal == sum || !HasTax && Net is null && Gross == sum);
    }

    /// <param name="itemRows">The rows of the lines and their head; they hold no totals.</param>
    /// <param name="lastItem">The index of the last row of the lines, -1 without lines.</param>
    /// <param name="sumOfLines">The sum of the line amounts, when every line has one.</param>
    public static Outcome Read(TextPage page, SemanticDocument doc, IReadOnlySet<int> itemRows, int lastItem, decimal? sumOfLines)
    {
        var sums = new TextSums(page, doc);
        var all = page.Rows.Where(r => !itemRows.Contains(r.Index)).SelectMany(r => sums.FactsOf(r)).ToList();

        // The totals stand below the lines; an invoice with its sums on the first page and the lines behind them is read from the whole text.
        var below = all.Where(f => f.Row.Index > lastItem).ToList();
        var facts = below.Any(f => f.Kind is SumKind.Gross or SumKind.Total or SumKind.Due && f.Strength >= 2) ? below : all;
        return sums.Solve(facts, sumOfLines);
    }

    private static IEnumerable<decimal> Readings(TextNumber n)
    {
        // "3 058,94" behind a label is one amount: a lone "3" would mean nothing there.
        if (n.Joined is { } joined)
        {
            yield return joined.Value;
        }

        yield return n.Value;
        if (n.Other is { } other)
        {
            yield return other;
        }
    }

    private List<Fact> FactsOf(TextRow row)
    {
        var facts = new List<Fact>();
        if (row.Numbers.Count == 0 || row.Numbers.All(n => n.IsPercent || n.IsGlued))
        {
            return facts;
        }

        if (Skonto.IsMatch(row.Text) && row.Words(0, row.Text.Length).Count(char.IsLetter) > 12)
        {
            return facts;
        }

        var rates = row.Numbers.Where(n => n.IsPercent && n.Value is >= 0 and < 100).ToList();

        // "... 1.200,00 € zuzüglich 7 % Umsatzsteuer (84,00 €), insgesamt also 1.284,00 €": a sentence that names all three amounts and the rate proves itself.
        if (row.Cells.Count == 1 && rates.Count == 1 && row.Words(0, row.Text.Length).Count(char.IsLetter) > 12 && Triple([.. row.Numbers.Where(n => n.IsMoney && !n.IsPercent)]) is { } said
            && Math.Abs(said.Net * rates[0].Value / 100 - said.Tax) <= _tolerance)
        {
            facts.Add(Of(SumKind.Net, 2, said.Net, row, row.Text, null));
            facts.Add(Of(SumKind.Tax, 2, said.Tax, row, row.Text, rates[0].Value) with { Basis = said.Net, Proven = true });
            facts.Add(Of(SumKind.Gross, 2, said.Gross, row, row.Text, null));
            return facts;
        }

        if (TaxRow(row, rates) is { } proven)
        {
            facts.Add(proven);
            return facts;
        }

        // Each amount belongs to the words right before it; an amount alone in its cell to the words left of it.
        string? label = null;
        var labelCell = row.Cells[0];
        var used = 0;
        var found = new List<(TextNumber Number, string Label, SumLabel Meaning, TextCell Cell, int Nth)>();
        foreach (var cell in row.Cells)
        {
            var from = cell.Start;
            var alone = row.IsNumeric(cell);
            var numbers = row.NumbersOf(cell).Where(n => !n.IsPercent && !n.IsGlued).ToList();
            var before = found.Count;
            foreach (var n in numbers)
            {
                var start = Math.Max(from, Math.Min(n.Start, n.Joined?.Start ?? n.Start));
                var words = row.Words(from, start);
                var hasWords = words.Any(char.IsLetter);
                var meaning = hasWords ? LabelOf(words, from > cell.Start) : default;
                if (!n.IsMoney && !alone && !(meaning.Strength == 3 && n == numbers[^1] && !row.Words(n.End, cell.End).Any(char.IsLetter)))
                {
                    continue;
                }

                if (numbers.Any(o => o.Joined is { } j && o != n && j.Start <= n.Start && j.End >= n.End))
                {
                    continue; // the "3" of "3 058,94"
                }

                if (hasWords)
                {
                    (label, labelCell, used) = (words, cell, 0);
                }
                else if (label is null && row.Words(n.End, cell.End) is var behind && behind.Any(char.IsLetter))
                {
                    (label, labelCell, used) = (behind, cell, 0);
                    meaning = LabelOf(behind);
                }

                if (label is not null)
                {
                    found.Add((n, label, hasWords ? meaning : LabelOf(label), cell, used++));
                }

                from = n.End;
            }

            // A cell without an amount is the label of what follows, also when a number stands in it ("1. Abschlagszahlung").
            if (found.Count == before && row.WordsOf(cell).Any(char.IsLetter))
            {
                (label, labelCell, used) = (row.WordsOf(cell), cell, 0);
            }
        }

        if (found.Count == 0)
        {
            FactsBelowHeads(row, facts);
            return facts;
        }

        foreach (var group in found.GroupBy(f => f.Label))
        {
            var members = group.ToList();
            var meaning = members[0].Meaning;
            if (meaning.Kind == SumKind.None)
            {
                if (members[^1].Number.IsMoney && group.Key.Count(char.IsLetter) >= 3)
                {
                    facts.Add(new Fact(SumKind.Unnamed, 1, members[^1].Number.Value, row, group.Key, rates.Count == 1 ? rates[0].Value : null, TextPage.Where(row, Quote(row, labelCell, members[^1].Cell))));
                }

                continue;
            }

            // "Gesamtbetrag   1.000,00   190,00   1.190,00": the row says net, VAT and gross in one.
            if (members.Count >= 3 && Triple([.. members.Select(m => m.Number)]) is { } t)
            {
                facts.Add(Of(SumKind.Net, 3, t.Net, row, group.Key, null));
                facts.Add(Of(SumKind.Tax, 3, t.Tax, row, group.Key, rates.Count == 1 ? rates[0].Value : null));
                facts.Add(Of(SumKind.Gross, 3, t.Gross, row, group.Key, null));
                continue;
            }

            for (var i = 0; i < members.Count; i++)
            {
                var (number, words, _, cell, _) = members[i];
                if (meaning.Kind == SumKind.Tax && members.Count > 1 && i < members.Count - 1 || meaning.Kind == SumKind.Tax && OfBasis.IsMatch(words) && members.Count > 1 && i == 0)
                {
                    continue; // the taxable amount before the tax
                }

                // With several amounts behind one label the last one is what the label means; the others are only possible.
                var strength = members.Count == 1 || i == members.Count - 1 ? meaning.Strength : 1;
                var rate = rates.Count == 1 ? rates[0].Value : rates.FirstOrDefault(r => r.Start >= cell.Start && r.End <= number.Start)?.Value;
                var first = true;
                foreach (var value in Readings(number))
                {
                    facts.Add(new Fact(meaning.Kind, first ? strength : 1, value, row, words, rate, TextPage.Where(row, Quote(row, labelCell, cell))));
                    first = false;
                }
            }
        }

        return facts;
    }

    private static string Quote(TextRow row, TextCell label, TextCell amount)
        => row.Cells.Count <= 3 && label.Index == 0 ? row.Text : label.Start < amount.Start ? row.Text[label.Start..amount.End] : amount.Text;

    private static Fact Of(SumKind kind, int strength, decimal value, TextRow row, string words, decimal? rate) => new(kind, strength, value, row, words, rate, TextPage.Where(row));

    /// <summary>"19 %   1.000,00   190,00   1.190,00": the arithmetic shows which amount is the basis and which the tax, whatever the columns are called.</summary>
    private Fact? TaxRow(TextRow row, List<TextNumber> rates)
    {
        var rate = rates.Count == 1 ? rates[0].Value : (decimal?)null;
        if (rate is null)
        {
            return null;
        }

        var amounts = row.Numbers.Where(n => !n.IsPercent && !n.IsGlued && (n.IsMoney || row.Cells.Any(c => c.Start <= n.Start && c.End >= n.End && row.IsNumeric(c)))).ToList();
        for (var b = 0; b < amounts.Count; b++)
        {
            for (var t = b + 1; t < amounts.Count; t++)
            {
                foreach (var basis in Readings(amounts[b]))
                {
                    foreach (var tax in Readings(amounts[t]))
                    {
                        if (Math.Abs(basis * rate.Value / 100 - tax) <= _tolerance && (basis != 0 || rate == 0) && Math.Abs(basis) >= Math.Abs(tax))
                        {
                            return new Fact(SumKind.Tax, 3, tax, row, row.Words(0, row.Text.Length), rate, TextPage.Where(row)) { Basis = basis, Proven = true };
                        }
                    }
                }
            }
        }

        return null;
    }

    private (decimal Net, decimal Tax, decimal Gross)? Triple(List<TextNumber> numbers)
    {
        for (var i = 0; i + 2 < numbers.Count; i++)
        {
            foreach (var net in Readings(numbers[i]))
            {
                foreach (var tax in Readings(numbers[i + 1]))
                {
                    foreach (var gross in Readings(numbers[i + 2]))
                    {
                        if (Math.Abs(net + tax - gross) <= 0.02m && Math.Abs(net) >= Math.Abs(tax))
                        {
                            return (net, tax, gross);
                        }
                    }
                }
            }
        }

        return null;
    }

    /// <summary>Amounts without words in their row, below a row of heads ("Netto   MwSt.   Brutto").</summary>
    private void FactsBelowHeads(TextRow row, List<Fact> facts)
    {
        var numbers = row.Numbers.Where(n => !n.IsPercent && !n.IsGlued).ToList();
        for (var i = row.Index - 1; i >= Math.Max(0, row.Index - 2); i--)
        {
            var heads = _page.Rows[i];
            if (heads.Numbers.Any(n => n.IsMoney))
            {
                continue;
            }

            var any = false;
            foreach (var cell in row.Cells)
            {
                var number = numbers.Where(n => n.Start >= cell.Start && n.End <= cell.End).ToList();
                var head = _page.InColumn(cell, heads) ?? (heads.Cells.Count == row.Cells.Count ? heads.Cells[cell.Index] : null);
                if (number.Count is 0 or > 2 || head is null || LabelOf(heads.WordsOf(head)) is not { Kind: not SumKind.None } meaning)
                {
                    continue;
                }

                any = true;
                var first = true;
                foreach (var value in Readings(number[^1]))
                {
                    facts.Add(new Fact(meaning.Kind, first ? Math.Min(2, meaning.Strength) : 1, value, row, heads.WordsOf(head), null, TextPage.Where(row, head.Text + "  " + cell.Text)));
                    first = false;
                }
            }

            if (any)
            {
                return;
            }
        }
    }

    // ------------------------------------------------------------------------------------------------------------ the arithmetic

    private sealed record TaxOption(decimal Value, int Strength, List<Fact> Facts);

    private bool Same(decimal a, decimal b) => Math.Abs(a - b) <= _tolerance;

    private Outcome Solve(List<Fact> facts, decimal? sumOfLines)
    {
        var nets = facts.Where(f => f.Kind is SumKind.Net or SumKind.Subtotal or SumKind.Total).ToList();
        var grosses = facts.Where(f => f.Kind is SumKind.Gross or SumKind.Total or SumKind.Due).ToList();
        var taxes = TaxOptions([.. facts.Where(f => f.Kind == SumKind.Tax)]);
        var prepaid = facts.Where(f => f.Kind == SumKind.Prepaid && f.Strength >= 2).GroupBy(f => f.Row.Index).Select(g => g.OrderByDescending(f => f.Strength).First()).ToList();
        var paid = prepaid.Sum(p => Math.Abs(p.Value));
        var rounding = facts.Where(f => f.Kind == SumKind.Rounding && f.Strength >= 2 && Math.Abs(f.Value) < 1).MaxBy(f => f.Strength);
        var dues = facts.Where(f => f.Kind == SumKind.Due).ToList();

        // A rounding is printed and explains the amount to pay exactly: then that amount is not the total before the rounding.
        if (rounding is not null && ByRounding(facts, nets, taxes, dues, rounding) is { } rounded)
        {
            return rounded;
        }

        if (facts.Where(f => f.Kind == SumKind.Withheld && f.Strength >= 1).ToList() is { Count: 1 } withheld && ByWithholding(facts, nets, taxes, grosses, withheld[0]) is { } reduced)
        {
            return reduced;
        }

        (Fact Net, TaxOption Tax, Fact Gross)? best = null;
        var bestScore = int.MinValue;
        foreach (var n in nets)
        {
            foreach (var t in taxes)
            {
                foreach (var g in grosses)
                {
                    if (ReferenceEquals(n, g) || !Same(n.Value + t.Value, g.Value) || t.Facts.Any(f => f.Row.Index == g.Row.Index && f.Value == g.Value && t.Value != 0))
                    {
                        continue;
                    }

                    var score = n.Strength + t.Strength + g.Strength + (n.Kind == SumKind.Net ? 2 : n.Kind == SumKind.Subtotal ? 1 : 0) + (g.Kind == SumKind.Gross ? 2 : g.Kind == SumKind.Total ? 1 : 0)
                                + (g.Row.Index >= n.Row.Index ? 2 : 0) + (t.Facts.All(f => f.Rate is not null) ? 1 : 0) + (Math.Abs(n.Value + t.Value - g.Value) < 0.005m ? 2 : 0);
                    if (score > bestScore)
                    {
                        (best, bestScore) = ((n, t, g), score);
                    }
                }
            }
        }

        if (best is { } b)
        {
            Put("BT-109", b.Net, Confidence.Medium);
            PutTax(b.Tax, Confidence.Medium);
            Put("BT-112", b.Gross, Confidence.Medium);
            PutBreakdown(b.Tax, b.Net);
            PutDue(b.Gross, dues, prepaid, paid, rounding, Confidence.Medium);
            var sub = PutAdjustments(facts, b.Net.Value, b.Net.Row.Index, sumOfLines);
            return new Outcome(b.Net.Value, sub, b.Gross.Value, b.Tax.Value != 0, Rates(taxes), facts.Min(f => (int?)f.Row.Index));
        }

        return Unproven(facts, nets, grosses, taxes, dues, prepaid, paid, rounding, sumOfLines);
    }

    /// <summary>Net + VAT + rounding = the amount to pay, without a gross total on the paper (Switzerland).</summary>
    private Outcome? ByRounding(List<Fact> facts, List<Fact> nets, List<TaxOption> taxes, List<Fact> dues, Fact rounding)
    {
        foreach (var n in nets.OrderByDescending(f => f.Strength))
        {
            foreach (var t in taxes)
            {
                if (dues.FirstOrDefault(d => n.Value + t.Value + rounding.Value == d.Value) is not { } due || facts.Any(f => f.Kind is SumKind.Gross or SumKind.Total && f.Value == n.Value + t.Value))
                {
                    continue;
                }

                Put("BT-109", n, Confidence.Medium);
                PutTax(t, Confidence.Medium);
                Put("BT-114", rounding, Confidence.Medium);
                Put("BT-115", due, Confidence.Medium);
                PutBreakdown(t, n);
                return new Outcome(n.Value, null, null, true, Rates(taxes), facts.Min(f => (int?)f.Row.Index));
            }
        }

        return null;
    }

    /// <summary>Net + VAT − the tax held back = the total, and net + VAT is not printed: the total is what is to pay, not the total with VAT.</summary>
    private Outcome? ByWithholding(List<Fact> facts, List<Fact> nets, List<TaxOption> taxes, List<Fact> totals, Fact withheld)
    {
        foreach (var n in nets.OrderByDescending(f => f.Strength))
        {
            foreach (var t in taxes)
            {
                if (totals.FirstOrDefault(d => Same(n.Value + t.Value - Math.Abs(withheld.Value), d.Value)) is not { } due || totals.Any(f => Same(n.Value + t.Value, f.Value)))
                {
                    continue;
                }

                Put("BT-109", n, Confidence.Medium);
                PutTax(t, Confidence.Medium);
                Put("BT-115", due, Confidence.Medium);
                PutBreakdown(t, n);
                return new Outcome(n.Value, null, null, true, Rates(taxes), facts.Min(f => (int?)f.Row.Index));
            }
        }

        return null;
    }

    /// <summary>No three amounts add up: the best label of each kind, checked against the sum of the lines where there is one.</summary>
    private Outcome Unproven(List<Fact> facts, List<Fact> nets, List<Fact> grosses, List<TaxOption> taxes, List<Fact> dues, List<Fact> prepaid, decimal paid, Fact? rounding, decimal? sumOfLines)
    {
        static Fact? Best(IEnumerable<Fact> of, Func<Fact, int> kind) => of.OrderByDescending(f => kind(f) + f.Strength * 2).ThenByDescending(f => f.Row.Index).FirstOrDefault();
        static bool Clear(IEnumerable<Fact> of, Fact fact) => !of.Any(f => f.Kind == fact.Kind && f.Strength >= fact.Strength && f.Value != fact.Value);

        var tax = taxes.OrderByDescending(t => t.Strength).ThenByDescending(t => t.Facts.Count).FirstOrDefault();
        var net = Best(nets.Where(f => f.Kind != SumKind.Total), f => f.Kind == SumKind.Net ? 1 : 0);
        var gross = Best(grosses, f => f.Kind == SumKind.Gross ? 2 : f.Kind == SumKind.Total ? 1 : 0);
        if (gross is { Kind: SumKind.Due } && prepaid.Count > 0)
        {
            gross = null; // what is left to pay is not the total
        }

        if (sumOfLines is { } lines)
        {
            net = nets.FirstOrDefault(f => f.Value == lines && f.Kind != SumKind.Total) ?? net;
            var proven = grosses.FirstOrDefault(g => Same(lines + (tax?.Value ?? 0), g.Value));
            if (proven is not null)
            {
                gross = proven;
                net = net is not null && net.Value == lines ? net : null;
            }
        }

        var byLines = sumOfLines is { } sum && gross is not null && Same(sum + (tax?.Value ?? 0), gross.Value);
        var contradiction = net is not null && gross is not null && tax is not null && !Same(net.Value + tax.Value, gross.Value) || net is not null && gross is not null && tax is null && Math.Abs(net.Value) > Math.Abs(gross.Value);
        Confidence Level(IEnumerable<Fact> of, Fact f) => byLines ? Confidence.Medium : contradiction || f.Strength < 3 || !Clear(of, f) ? Confidence.Low : Confidence.Medium;

        // A sentence that only mentions a sum is too little to take an amount from, unless the lines prove it.
        if (net is not null && (net.Strength > 1 || net.Value == sumOfLines))
        {
            Put("BT-109", net, net.Value == sumOfLines && !contradiction ? Confidence.Medium : Level(nets, net));
        }
        else
        {
            net = null;
        }

        if (tax is not null && (tax.Strength > 1 || byLines))
        {
            PutTax(tax, byLines ? Confidence.Medium : contradiction || tax.Strength < 3 || tax.Facts.Count > 1 ? Confidence.Low : Confidence.Medium);
            PutBreakdown(tax, net);
        }

        if (gross is not null && (gross.Strength > 1 || byLines || gross.Kind == SumKind.Gross && Clear(grosses, gross)))
        {
            var level = Level(grosses, gross);
            Put("BT-112", gross, level);
            PutDue(gross, dues, prepaid, paid, rounding, level);
        }
        else
        {
            gross = null;
            if (Best(dues, _ => 0) is { Strength: 3 } due)
            {
                Put("BT-115", due, Confidence.Low);
            }
        }

        var sub = net is null ? null : PutAdjustments(facts, net.Value, net.Row.Index, sumOfLines);
        return new Outcome(net?.Value, sub ?? facts.FirstOrDefault(f => f.Kind == SumKind.Subtotal)?.Value, gross?.Value, tax is not null && tax.Value != 0, Rates(taxes), facts.Min(f => (int?)f.Row.Index));
    }

    /// <summary>
    /// The taxable amount of each rate is not always printed. The lines of a rate give it, when their sum times the rate is the tax that is printed; so it is proven, not guessed.
    /// </summary>
    public static void CompleteBreakdown(SemanticDocument doc)
    {
        var lines = doc.Items(SemanticCatalog.Lines);
        if (lines.Count == 0 || lines.Any(l => l.Decimal("BT-152") is null || l.Decimal("BT-131") is null))
        {
            return;
        }

        // The rate is only printed in the lines, and it is the same in all of them: when net × rate gives the VAT, the three printed values belong together.
        if (doc.Items(SemanticCatalog.VatBreakdown).Count == 0 && lines.Select(l => l.Decimal("BT-152")).Distinct().Count() == 1 && doc.Value("BT-109") is { } net && doc.Value("BT-110") is { } vat
            && SemanticDocument.ParseDecimal(net.Value) is { } basis && SemanticDocument.ParseDecimal(vat.Value) is { } total && basis != 0 && Math.Abs(basis * lines[0].Decimal("BT-152")!.Value / 100 - total) <= 0.02m)
        {
            var item = new SemanticItem();
            item.Set("BT-119", lines[0].Get("BT-152"), Confidence.Medium, lines[0].Fields["BT-152"].Source);
            item.Set("BT-116", net.Value, Confidence.Medium, net.Source);
            item.Set("BT-117", vat.Value, Confidence.Medium, vat.Source);
            doc.EnsureGroup(SemanticCatalog.VatBreakdown).Add(item);
            return;
        }

        foreach (var item in doc.Items(SemanticCatalog.VatBreakdown).Where(i => i.Get("BT-116") is null))
        {
            var sum = lines.Where(l => l.Decimal("BT-152") == item.Decimal("BT-119")).Sum(l => l.Decimal("BT-131")!.Value);
            if (item.Decimal("BT-119") is { } rate && item.Decimal("BT-117") is { } tax && sum != 0 && Math.Abs(sum * rate / 100 - tax) <= 0.02m)
            {
                item.Set("BT-116", SemanticDocument.Format(sum), Confidence.Medium, $"Summe der Positionen mit {SemanticDocument.Format(rate).Replace('.', ',')} %, passend zum Steuerbetrag");
                foreach (var id in new[] { "BT-119", "BT-117" })
                {
                    item.Fields[id] = item.Fields[id] with { Confidence = Confidence.Medium };
                }
            }
        }
    }

    private static HashSet<decimal> Rates(List<TaxOption> taxes) => [.. taxes.SelectMany(t => t.Facts).Where(f => f.Rate is not null).Select(f => f.Rate!.Value)];

    /// <summary>What the tax can be: one row, or the sum of the rows of different rates (a row that is printed twice counts once).</summary>
    private static List<TaxOption> TaxOptions(List<Fact> taxes)
    {
        var options = new List<TaxOption>();
        var byRate = taxes.Where(t => t.Rate is not null && t.Strength >= 2).GroupBy(t => t.Rate).Select(g => g.OrderByDescending(f => f.Proven).ThenByDescending(f => f.Strength).ThenBy(f => f.Row.Index).First()).OrderBy(f => f.Row.Index).ToList();
        if (byRate.Count > 1)
        {
            options.Add(new TaxOption(byRate.Sum(f => f.Value), 3, byRate));
        }

        options.AddRange(taxes.OrderByDescending(t => t.Proven).ThenBy(t => t.Rate is null).Select(t => new TaxOption(t.Value, t.Strength, [t])));

        // The total of the VAT without a rate, beside rows that name the rates: the rows belong to the breakdown.
        foreach (var total in taxes.Where(t => t.Rate is null))
        {
            if (byRate.Count > 0 && Math.Abs(byRate.Sum(f => f.Value) - total.Value) <= 0.02m)
            {
                options.Insert(0, new TaxOption(total.Value, 3, byRate));
            }
        }

        return options;
    }

    private void Put(string id, Fact fact, Confidence confidence) => _doc.Set(id, SemanticDocument.Format(fact.Value), confidence, fact.Where);

    private void PutTax(TaxOption tax, Confidence confidence)
        => _doc.Set("BT-110", SemanticDocument.Format(tax.Value), confidence, tax.Facts.Count == 1 || tax.Facts.Any(f => f.Value == tax.Value)
            ? tax.Facts.First(f => tax.Facts.Count == 1 || f.Value == tax.Value).Where
            : $"Summe aus {tax.Facts.Count} Steuerzeilen ({string.Join(", ", tax.Facts.Select(f => "Zeile " + f.Row.Number))})");

    /// <summary>One item per rate that a row of the invoice names. With one rate the taxable amount is the net total, when net × rate gives the tax.</summary>
    private void PutBreakdown(TaxOption tax, Fact? net)
    {
        var items = new List<SemanticItem>();
        foreach (var f in tax.Facts.Where(f => f.Rate is not null))
        {
            var item = new SemanticItem();
            var byNet = f.Basis is null && net is not null && tax.Facts.Count == 1 && Math.Abs(net.Value * f.Rate!.Value / 100 - f.Value) <= _tolerance;
            var level = f.Proven || byNet ? Confidence.Medium : Confidence.Low;
            item.Set("BT-119", SemanticDocument.Format(f.Rate!.Value), level, f.Where);
            if (f.Basis is { } basis)
            {
                item.Set("BT-116", SemanticDocument.Format(basis), level, f.Where);
            }
            else if (byNet)
            {
                item.Set("BT-116", SemanticDocument.Format(net!.Value), level, net.Where);
            }

            item.Set("BT-117", SemanticDocument.Format(f.Value), level, f.Where);

            // The category (BT-118) is not on the paper; it is left to a correction rather than guessed from the rate.
            items.Add(item);
        }

        if (items.Count > 0)
        {
            _doc.Groups[SemanticCatalog.VatBreakdown] = items;
        }
    }

    private void PutDue(Fact gross, List<Fact> dues, List<Fact> prepaid, decimal paid, Fact? rounding, Confidence level)
    {
        var round = rounding?.Value ?? 0;
        var sign = gross.Value < 0 ? -1 : 1;
        if (prepaid.Count > 0)
        {
            // More was paid than asked for: what is left is a credit, which some invoices print without a minus.
            var left = gross.Value - sign * paid + round;
            var due = dues.FirstOrDefault(d => Same(left, d.Value)) ?? dues.FirstOrDefault(d => left < 0 && Same(-left, d.Value) && Regex.IsMatch(d.Words, "guthaben|credit", RegexOptions.IgnoreCase));
            if (due is not null)
            {
                var source = prepaid.Count == 1 ? prepaid[0].Where : $"Summe aus {prepaid.Count} Zahlungen ({string.Join(", ", prepaid.Select(f => "Zeile " + f.Row.Number))})";
                _doc.Set("BT-113", SemanticDocument.Format(paid), Confidence.Medium, source);
                Put("BT-115", due with { Value = Same(left, due.Value) ? due.Value : -due.Value }, Confidence.Medium);
                PutRounding();
                return;
            }

            if (prepaid.Count == 1)
            {
                _doc.Set("BT-113", SemanticDocument.Format(paid), prepaid[0].Strength == 3 && dues.Count == 0 ? Confidence.Medium : Confidence.Low, prepaid[0].Where);
            }

            if (dues.Where(d => d.Strength >= 2).MaxBy(d => d.Strength) is { } stated)
            {
                Put("BT-115", stated, Confidence.Low);
            }

            return;
        }

        var best = dues.FirstOrDefault(d => Same(gross.Value + round, d.Value)) ?? dues.Where(d => d.Strength >= 2).OrderByDescending(d => d.Strength).ThenByDescending(d => d.Row.Index).FirstOrDefault();
        if (best is not null)
        {
            Put("BT-115", best, Same(gross.Value + round, best.Value) ? level : best.Strength == 3 ? Confidence.Medium : Confidence.Low);
            PutRounding();
            return;
        }

        // Nothing was paid and no other amount is asked for: the total is what is to pay.
        Put("BT-115", gross, level);

        void PutRounding()
        {
            if (rounding is not null)
            {
                Put("BT-114", rounding, Confidence.Medium);
            }
        }
    }

    [GeneratedRegex(@"^\W+|\W+$")]
    private static partial Regex EdgesRegex();

    [GeneratedRegex(@"^(?:abzgl|abzüglich|zzgl|zuzüglich|less|minus|plus|moins)\b\W*", RegexOptions.IgnoreCase)]
    private static partial Regex LeadRegex();

    /// <summary>A discount or a charge between the sum of the lines and the net total; taken only when sum − discounts + charges = net.</summary>
    /// <returns>The sum before them, as the invoice or its lines say it.</returns>
    private decimal? PutAdjustments(List<Fact> facts, decimal net, int netRow, decimal? sumOfLines)
    {
        var named = facts.Where(f => f.Kind is SumKind.Discount or SumKind.Charge && f.Strength >= 2).GroupBy(f => f.Row.Index).Select(g => g.OrderByDescending(f => f.Strength).First()).ToList();

        // "Nebenkosten pauschal 5 %": words that are not known, but the sums before and after them are only right when they are added or taken off.
        var unnamed = facts.Where(f => f.Kind == SumKind.Unnamed && f.Value != 0).Select(f => f with { Kind = f.Value < 0 || OffRegex().IsMatch(f.Words) ? SumKind.Discount : SumKind.Charge });
        return (named.Count == 0 ? null : PutAdjustments(facts, named, net, netRow, sumOfLines)) ?? PutAdjustments(facts, [.. named.Concat(unnamed).OrderBy(f => f.Row.Index)], net, netRow, sumOfLines);
    }

    [GeneratedRegex(@"(?<!\p{L})(?:abzgl|abzüglich|less|minus|moins)(?!\p{L})|\./\.", RegexOptions.IgnoreCase)]
    private static partial Regex OffRegex();

    private decimal? PutAdjustments(List<Fact> facts, List<Fact> rows, decimal net, int netRow, decimal? sumOfLines)
    {
        if (rows.Count == 0)
        {
            return null;
        }

        foreach (var sum in facts.Where(f => f.Kind is SumKind.Subtotal or SumKind.Total or SumKind.Net && f.Value != net).OrderByDescending(f => f.Kind == SumKind.Subtotal))
        {
            var between = rows.Where(f => f.Row.Index > sum.Row.Index && (f.Row.Index < netRow || netRow < sum.Row.Index)).ToList();
            var discounts = between.Where(f => f.Kind == SumKind.Discount).ToList();
            var charges = between.Where(f => f.Kind == SumKind.Charge).ToList();
            var off = discounts.Sum(f => Math.Abs(f.Value));
            var on = charges.Sum(f => Math.Abs(f.Value));
            if (between.Count == 0 || !Same(sum.Value - off + on, net))
            {
                continue;
            }

            Put("BT-106", sum, Confidence.Medium);
            WriteBoth(discounts, off, charges, on, sum.Value);
            return sum.Value;
        }

        // No sum of the lines is printed: the lines themselves are the base. BT-106 stays empty, since it is not on the paper.
        if (sumOfLines is { } lines && lines != net)
        {
            var before = rows.Where(f => f.Row.Index < netRow).ToList();
            var discounts = before.Where(f => f.Kind == SumKind.Discount).ToList();
            var charges = before.Where(f => f.Kind == SumKind.Charge).ToList();
            var (off, on) = (discounts.Sum(f => Math.Abs(f.Value)), charges.Sum(f => Math.Abs(f.Value)));
            if (before.Count > 0 && Same(lines - off + on, net))
            {
                WriteBoth(discounts, off, charges, on, lines);
                return lines;
            }
        }

        return null;
    }

    private void WriteBoth(List<Fact> discounts, decimal off, List<Fact> charges, decimal on, decimal basis)
    {
        Write(discounts, SemanticCatalog.Allowances, "BT-107", off, "BT-97", "BT-94", "BT-92", basis);
        Write(charges, SemanticCatalog.Charges, "BT-108", on, "BT-104", "BT-101", "BT-99", basis);
    }

    private void Write(List<Fact> facts, string group, string total, decimal value, string reason, string percent, string amount, decimal basis)
    {
        if (facts.Count == 0)
        {
            return;
        }

        _doc.Set(total, SemanticDocument.Format(value), Confidence.Medium, facts.Count == 1 ? facts[0].Where : $"Summe aus {facts.Count} Zeilen ({string.Join(", ", facts.Select(f => "Zeile " + f.Row.Number))})");
        var items = _doc.EnsureGroup(group);
        foreach (var f in facts)
        {
            var item = new SemanticItem();
            var words = LeadRegex().Replace(EdgesRegex().Replace(f.Words, string.Empty), string.Empty);
            item.Set(amount, SemanticDocument.Format(Math.Abs(f.Value)), Confidence.Medium, f.Where);
            if (f.Rate is { } rate && Math.Abs(basis * rate / 100 - Math.Abs(f.Value)) <= _tolerance)
            {
                item.Set(percent, SemanticDocument.Format(rate), Confidence.Medium, f.Where);
            }

            item.Set(reason, GapRegex().Replace(words, " "), Confidence.Medium, f.Where);
            items.Add(item);
        }
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex GapRegex();
}
