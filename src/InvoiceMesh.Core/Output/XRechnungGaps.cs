using System.Globalization;
using InvoiceMesh.Core.Semantics;
using InvoiceMesh.Core.Validation;

namespace InvoiceMesh.Core.Output;

/// <summary>A value an XRechnung still needs, as one field of a form.</summary>
/// <param name="Id">The business term ("BT-130").</param>
/// <param name="Keys">Where the value belongs. Several when more than one line lacks the same: the unit is asked for once and not for every line.</param>
/// <param name="Current">What the invoice says now; null when it says nothing.</param>
/// <param name="Proposal">What the value is according to the rest of the invoice; null when that does not say it.</param>
/// <param name="Reason">What the proposal follows from, as a part of a sentence.</param>
/// <param name="Rule">What the check says; null for a value that is only one of several ways to answer it.</param>
/// <param name="IsConditional">True when it is only needed with a certain answer in another field (the account belongs to a transfer).</param>
public sealed record XRechnungGap(string Id, IReadOnlyList<string> Keys, string? Current, string? Proposal, string? Reason, Finding? Rule, bool IsConditional = false);

/// <summary>A value a person entered for an earlier invoice, and that this one may need as well.</summary>
/// <param name="Reason">Where it comes from, as a part of a sentence.</param>
public sealed record KnownValue(string Value, string Reason);

/// <summary>
/// Everything an XRechnung of an invoice still needs, at once. The official check names one thing after the other (first the category of a line, and only when it is there its rate), so it is asked
/// again with what follows from the invoice laid over it. A proposal is never more than that: arithmetic with the amounts of the invoice, its only VAT rate, the country in front of a VAT number.
/// </summary>
/// <param name="Values">The values, in the order of the document.</param>
/// <param name="Others">What cannot be answered with a value: the invoice has no line, or the tax rows do not fit the lines.</param>
/// <param name="IsAnswered">True when nothing is missing any more once every proposal is taken as it is.</param>
public sealed record XRechnungGaps(IReadOnlyList<XRechnungGap> Values, IReadOnlyList<Finding> Others, bool IsAnswered = false)
{
    private const int Rounds = 6;

    /// <summary>Terms that are as a rule the same in every line.</summary>
    private static readonly HashSet<string> SameForLines = ["BT-130", "BT-151", "BT-152"];

    /// <summary>Rules about more than one value: any of them answers it, or (the contact person) all of them belong to it and would be asked for one after the other.</summary>
    private static readonly Dictionary<string, string[]> Alternatives = new(StringComparer.Ordinal)
    {
        ["BR-DE-2"] = ["BT-41", "BT-42", "BT-43"],
        ["BR-CO-25"] = ["BT-9", "BT-20"], ["BR-CO-26"] = ["BT-31", "BT-30"], ["BR-DE-16"] = ["BT-31", "BT-32"], ["BR-S-02"] = ["BT-31", "BT-32"], ["BR-S-03"] = ["BT-31", "BT-32"], ["BR-S-04"] = ["BT-31", "BT-32"],
    };

    /// <summary>Answers that lead to another question, to ask both at once: an electronic address that is no e-mail address needs its kind, a transfer its account.</summary>
    private static readonly Dictionary<string, string> Answers = new(StringComparer.Ordinal)
    {
        ["BT-34"] = "1", ["BT-49"] = "1", ["BT-81"] = "58", ["BT-130"] = "C62", ["BT-40"] = "DE", ["BT-55"] = "DE", ["BT-10"] = "x",
    };

    /// <param name="document">The invoice with its corrections.</param>
    /// <param name="problems">What keeps its XRechnung from being valid; the places are those of the document.</param>
    /// <param name="check">The same check with more values laid over the document.</param>
    /// <param name="known">What is known from earlier invoices, by key. It comes before what follows from the invoice, except in a line or a tax row: there the invoice itself decides.</param>
    public static async Task<XRechnungGaps> OfAsync(
        SemanticDocument document, IReadOnlyList<Finding> problems, Func<IReadOnlyDictionary<string, string?>, Task<IReadOnlyList<Finding>>> check, Func<string, KnownValue?>? known = null)
    {
        var needed = new Dictionary<string, (Finding? Rule, bool IsConditional)>(StringComparer.OrdinalIgnoreCase);
        var proposals = new Dictionary<string, (string Value, string Reason)>(StringComparer.OrdinalIgnoreCase);
        var found = Relevant(problems);
        for (var round = 0; round < Rounds; round++)
        {
            Add(found.Where(IsMissing), isConditional: false);
            if (!Propose())
            {
                break;
            }

            found = Relevant(await check(Extra()));
        }

        var isAnswered = found.Count == 0 && proposals.Count > 0;

        // What follows from an answer nobody has given yet.
        var asked = needed.Keys.Where(k => !proposals.ContainsKey(k) && document.Lookup(k) is null && Answers.ContainsKey(TermOf(k))).ToList();
        if (asked.Count > 0)
        {
            var extra = Extra();
            foreach (var key in asked)
            {
                extra[key] = Answers[TermOf(key)];
            }

            var then = Relevant(await check(extra));
            Add(then.Where(IsMissing), isConditional: true);
            Propose();
            found = [.. found.Where(f => then.Any(t => t.RuleId == f.RuleId && t.Location == f.Location))]; // the rest goes away with the answers
        }

        // A value that is there and wrong is said last: with what was missing it may be right.
        Add(found, isConditional: false);
        var others = found.Where(f => f.Location is null || !needed.ContainsKey(f.Location)).Where(f => !IsAnswered(f)).DistinctBy(f => (f.RuleId, f.Location)).ToList();
        return new XRechnungGaps(Fields(), others, isAnswered);

        // Without a tax row the only tax amount looks like the one in a second currency, which nobody has to give for an invoice that has none.
        IReadOnlyList<Finding> Relevant(IReadOnlyList<Finding> all) => document.Get("BT-6") is null ? [.. all.Where(f => f.Location != "BT-111" || document.Get("BT-111") is not null)] : all;

        bool IsMissing(Finding f) => f.Location is null || document.Lookup(f.Location) is null;

        Dictionary<string, string?> Extra() => proposals.ToDictionary(p => p.Key, p => (string?)p.Value.Value, StringComparer.OrdinalIgnoreCase);

        bool IsAnswered(Finding f) => (f.Location == SemanticCatalog.VatBreakdown && needed.Keys.Any(k => k.StartsWith(SemanticCatalog.VatBreakdown + "[", StringComparison.OrdinalIgnoreCase) && document.Lookup(k) is null))
                                      || (Alternatives.TryGetValue(f.RuleId, out var terms) && terms.Any(needed.ContainsKey));

        void Add(IEnumerable<Finding> findings, bool isConditional)
        {
            foreach (var f in findings)
            {
                if (Alternatives.TryGetValue(f.RuleId, out var terms))
                {
                    foreach (var term in terms.Where(t => document.Lookup(t) is null))
                    {
                        needed.TryAdd(term, (f, isConditional));
                    }
                }
                else if (f.Location == SemanticCatalog.VatBreakdown && !document.Items(SemanticCatalog.VatBreakdown).Any(i => i.All("").Any()))
                {
                    foreach (var key in MissingTaxRows())
                    {
                        needed.TryAdd(key, (f, isConditional));
                    }
                }
                else if (f.Location is { } key && IsField(key) && !(needed.TryGetValue(key, out var known) && known.Rule?.Message.Contains("fehlt", StringComparison.Ordinal) == true))
                {
                    // Of several rules about one value the one that says that it is missing explains the others.
                    needed[key] = needed.ContainsKey(key) && !f.Message.Contains("fehlt", StringComparison.Ordinal) ? needed[key] : (f, isConditional);
                }
            }
        }

        bool Propose()
        {
            var facts = new Facts(Over(document, proposals.Select(p => (p.Key, p.Value.Value))));
            var before = proposals.Count;
            foreach (var key in needed.Keys.Where(k => !proposals.ContainsKey(k) && document.Lookup(k) is null).ToList())
            {
                if (ProposalOf(key) is { } proposal)
                {
                    proposals[key] = proposal;
                    facts = new Facts(Over(document, proposals.Select(p => (p.Key, p.Value.Value)))); // the next one may follow from this one: the total from the net amount
                }
            }

            return proposals.Count > before;

            (string Value, string Reason)? ProposalOf(string key)
            {
                (string, string)? remembered = known?.Invoke(key) is { } k ? (k.Value, k.Reason) : null;
                return key.Contains('/', StringComparison.Ordinal) ? facts.Of(key) ?? remembered : remembered ?? facts.Of(key);
            }
        }

        // One row for every rate the lines have; one empty row when they do not say it. No tax row has a value here, so one that is there is an empty place: with a number of its own the next one
        // would come back by itself after a person emptied it.
        IEnumerable<string> MissingTaxRows()
        {
            var rows = Math.Max(1, new Facts(document).LineRates.Count);
            return Enumerable.Range(1, rows).SelectMany(n => new[] { "BT-119", "BT-118", "BT-116", "BT-117" }.Select(t => $"{SemanticCatalog.VatBreakdown}[{n}]/{t}"));
        }

        List<XRechnungGap> Fields()
        {
            var order = SemanticCatalog.Fields.Select((f, i) => (f.Id, Index: i)).DistinctBy(f => f.Id).ToDictionary(f => f.Id, f => f.Index, StringComparer.OrdinalIgnoreCase);
            var single = needed.Select(n => new XRechnungGap(TermOf(n.Key), [n.Key], document.Lookup(n.Key)?.Value, proposals.TryGetValue(n.Key, out var p) ? p.Value : null, proposals.TryGetValue(n.Key, out p) ? p.Reason : null, n.Value.Rule, n.Value.IsConditional))
                .OrderBy(g => PlaceOf(g.Keys[0])).ThenBy(g => order.GetValueOrDefault(g.Id, int.MaxValue)).ToList();
            var result = new List<XRechnungGap>();
            foreach (var gap in single)
            {
                var same = SameForLines.Contains(gap.Id) && gap.Current is null && gap.Keys[0].StartsWith(SemanticCatalog.Lines + "[", StringComparison.OrdinalIgnoreCase)
                    ? result.FindIndex(g => g.Id == gap.Id && g.Current is null && g.Proposal == gap.Proposal && g.Keys[0].Count(c => c == '/') == gap.Keys[0].Count(c => c == '/')) : -1;
                if (same < 0)
                {
                    result.Add(gap);
                }
                else
                {
                    result[same] = result[same] with { Keys = [.. result[same].Keys, .. gap.Keys] };
                }
            }

            return result;
        }
    }

    /// <summary>What a value is according to the rest of the invoice; null when that does not say it.</summary>
    public static string? FollowsFrom(SemanticDocument document, string key) => new Facts(document).Of(key)?.Value;

    /// <summary>The number of the row, so that the fields of a line stay together; a term of the document comes first.</summary>
    private static int PlaceOf(string key) => SemanticDocument.TryParseItemKey(key, out _, out var index, out _) ? index + 1 : 0;

    private static string TermOf(string key) => key[(key.LastIndexOf('/') + 1)..];

    private static bool IsField(string key) => SemanticCatalog.Field(TermOf(key)) is { } field && (field.Group is null || key.Contains('/', StringComparison.Ordinal));

    private static SemanticDocument Over(SemanticDocument document, IEnumerable<(string Key, string Value)> values)
    {
        var result = document.Clone();
        foreach (var (key, value) in values)
        {
            result.Put(key, value, Confidence.High, "Vorschlag");
        }

        return result;
    }

    /// <summary>What follows from the values an invoice has. Everything here can be checked by hand; what is only likely is not here.</summary>
    private sealed class Facts
    {
        private readonly SemanticDocument _doc;
        private readonly List<SemanticItem> _lines;
        private readonly List<SemanticItem> _taxes;
        private readonly decimal? _onlyRate;
        private readonly bool _isOneRow;

        public Facts(SemanticDocument doc)
        {
            _doc = doc;
            _lines = [.. doc.Items(SemanticCatalog.Lines).Where(i => i.All("").Any())];
            _taxes = [.. doc.Items(SemanticCatalog.VatBreakdown).Where(i => i.All("").Any())];
            LineRates = [.. _lines.Select(l => l.Decimal("BT-152")).OfType<decimal>().Distinct().OrderDescending()];
            var rates = LineRates.Concat(_taxes.Select(t => t.Decimal("BT-119")).OfType<decimal>()).Distinct().ToList();
            _isOneRow = _taxes.Count <= 1 && LineRates.Count <= 1;
            _onlyRate = rates.Count == 1 ? rates[0] : rates.Count == 0 ? RateOfTotals() : null;
        }

        public IReadOnlyList<decimal> LineRates { get; }

        public (string Value, string Reason)? Of(string key)
        {
            var id = TermOf(key);
            var item = SemanticDocument.TryParseItemKey(key, out var group, out var index, out var inner) && inner == id && index < _doc.Items(group).Count ? _doc.Items(group)[index] : null;
            return id switch
            {
                "BT-151" => Category(item?.Decimal("BT-152") ?? _onlyRate),
                "BT-118" => Category(item?.Decimal("BT-119") ?? _onlyRate),
                "BT-95" => Category(item?.Decimal("BT-96") ?? _onlyRate),
                "BT-102" => Category(item?.Decimal("BT-103") ?? _onlyRate),
                "BT-152" => Rate(item?.Get("BT-151")),
                "BT-96" => Rate(item?.Get("BT-95")),
                "BT-103" => Rate(item?.Get("BT-102")),
                "BT-119" => RateOfRow(index, item?.Get("BT-118")),
                "BT-116" => Amount(BaseOf(item), _isOneRow ? "der Gesamtbetrag ohne USt" : "die Positionen mit diesem Steuersatz"),
                "BT-117" => _isOneRow && _doc.Decimal("BT-110") is { } tax ? Amount(tax, "die Umsatzsteuer der Rechnung") : Amount(item?.Decimal("BT-116") * item?.Decimal("BT-119") / 100, "Bemessungsgrundlage mal Steuersatz"),
                "BT-106" => Amount(SumOf(_lines, "BT-131"), "die Summe der Positionen"),
                "BT-107" => Amount(SumOf(_doc.Items(SemanticCatalog.Allowances), "BT-92"), "die Summe der Nachlässe"),
                "BT-108" => Amount(SumOf(_doc.Items(SemanticCatalog.Charges), "BT-99"), "die Summe der Zuschläge"),
                "BT-109" => Amount(Net(), "Positionen, Nachlässe und Zuschläge") ?? Amount(_doc.Decimal("BT-112") - _doc.Decimal("BT-110"), "Gesamtbetrag minus Umsatzsteuer"),
                "BT-110" => Amount(SumOf(_taxes, "BT-117"), "die Summe der Steuerbeträge") ?? Amount(_doc.Decimal("BT-112") - _doc.Decimal("BT-109"), "Gesamtbetrag minus Nettobetrag"),
                "BT-112" => Amount(_doc.Decimal("BT-109") + _doc.Decimal("BT-110"), "Nettobetrag und Umsatzsteuer"),
                "BT-115" => Amount(_doc.Decimal("BT-112") - (_doc.Decimal("BT-113") ?? 0) + (_doc.Decimal("BT-114") ?? 0), "Gesamtbetrag minus Anzahlung"),
                "BT-131" => Amount(LineAmount(item), "Menge mal Preis"),
                "BT-146" => Price(item),
                "BT-126" => ((index + 1).ToString(CultureInfo.InvariantCulture), "gezählt"),
                "BT-40" => Country(_doc.Get("BT-31")),
                "BT-55" => Country(_doc.Get("BT-48")),
                "BT-81" => _doc.Get("BT-84") is not null && _doc.Get("BT-89") is null ? ("58", "weil ein Konto auf der Rechnung steht") : null,
                "BT-34" => _doc.Get("BT-43") is { } mail ? (mail, "die E-Mail-Adresse des Verkäufers") : null,
                "BT-49" => _doc.Get("BT-58") is { } mail ? (mail, "die E-Mail-Adresse des Käufers") : null,
                _ => null,
            };
        }

        private static (string, string)? Amount(decimal? value, string reason) => value is { } v ? (SemanticDocument.Format(Math.Round(v, 2, MidpointRounding.AwayFromZero)), reason) : null;

        /// <summary>A rate above zero is the standard category; without one the reason for that decides, and the invoice has to say it.</summary>
        private static (string, string)? Category(decimal? rate) => rate > 0 ? ("S", $"steuerpflichtig mit {rate.Value.ToString("0.##", CultureInfo.GetCultureInfo("de-DE"))} %") : null;

        private (string, string)? Rate(string? category)
            => category is "Z" or "E" or "AE" or "K" or "G" ? ("0", "ohne Umsatzsteuer") : category is "O" ? null : _onlyRate is { } rate ? (SemanticDocument.Format(rate), "der einzige Steuersatz der Rechnung") : null;

        private (string, string)? RateOfRow(int index, string? category)
        {
            var free = LineRates.Except(_taxes.Select(t => t.Decimal("BT-119")).OfType<decimal>()).ToList();
            return free.Count > 0 && LineRates.Count > 1 ? (SemanticDocument.Format(free[0]), "ein Steuersatz der Positionen") : Rate(category);
        }

        /// <summary>The rate when the invoice only has its totals: 190 on 1.000 is 19 %, and nothing else.</summary>
        private decimal? RateOfTotals()
        {
            if (_doc.Decimal("BT-109") is not > 0 || _doc.Decimal("BT-110") is not > 0)
            {
                return null;
            }

            var (net, tax) = (_doc.Decimal("BT-109")!.Value, _doc.Decimal("BT-110")!.Value);
            var rate = Math.Round(tax / net * 100, 0);
            return rate is > 0 and < 30 && Math.Round(net * rate / 100, 2, MidpointRounding.AwayFromZero) == tax && net >= 10 ? rate : null; // below that several rates give the same cents
        }

        /// <summary>The sum of a value of all items; null as soon as one of them does not have it.</summary>
        private static decimal? SumOf(IReadOnlyList<SemanticItem> items, string id)
            => items.Where(i => i.All("").Any()).ToList() is { Count: > 0 } all && all.All(i => i.Decimal(id) is not null) ? all.Sum(i => i.Decimal(id)!.Value) : null;

        private decimal? Net() => (_doc.Decimal("BT-106") ?? SumOf(_lines, "BT-131")) - (_doc.Decimal("BT-107") ?? SumOf(_doc.Items(SemanticCatalog.Allowances), "BT-92") ?? 0)
                                  + (_doc.Decimal("BT-108") ?? SumOf(_doc.Items(SemanticCatalog.Charges), "BT-99") ?? 0);

        private decimal? BaseOf(SemanticItem? row)
        {
            if (_isOneRow)
            {
                return _doc.Decimal("BT-109") ?? Net();
            }

            if (row?.Decimal("BT-119") is not { } rate || _lines.Any(l => l.Decimal("BT-152") is null || l.Decimal("BT-131") is null))
            {
                return null;
            }

            decimal Of(string group, string amount, string rateId) => _doc.Items(group).Where(i => i.Decimal(rateId) == rate).Sum(i => i.Decimal(amount) ?? 0);
            return _lines.Where(l => l.Decimal("BT-152") == rate).Sum(l => l.Decimal("BT-131")!.Value) - Of(SemanticCatalog.Allowances, "BT-92", "BT-96") + Of(SemanticCatalog.Charges, "BT-99", "BT-103");
        }

        private static decimal Extras(SemanticItem line) => line.Items(SemanticCatalog.LineCharges).Sum(c => c.Decimal("BT-141") ?? 0) - line.Items(SemanticCatalog.LineAllowances).Sum(a => a.Decimal("BT-136") ?? 0);

        private static decimal? LineAmount(SemanticItem? line)
            => line?.Decimal("BT-129") is { } quantity && line.Decimal("BT-146") is { } price && (line.Decimal("BT-149") ?? 1) is var per and > 0 ? quantity * price / per + Extras(line) : null;

        /// <summary>The price of one, when it has an end: 100,00 for 3 has none, and a rounded price would make the line wrong.</summary>
        private static (string, string)? Price(SemanticItem? line)
        {
            if (line?.Decimal("BT-131") is not { } amount || line.Decimal("BT-129") is not { } quantity || quantity == 0 || line.Decimal("BT-149") is not (null or 1))
            {
                return null;
            }

            var price = Math.Round((amount - Extras(line)) / quantity, 4, MidpointRounding.AwayFromZero);
            return price >= 0 && price * quantity == amount - Extras(line) ? (SemanticDocument.Format(price), "Nettobetrag durch Menge") : null;
        }

        private static (string, string)? Country(string? vat)
            => vat?.Trim() is { Length: > 2 } number && number[..2].ToUpperInvariant() is var code && (code == "EL" ? "GR" : code) is var country && CodeLists.Countries.Contains(country) ? (country, "laut USt-IdNr.") : null;
    }
}
