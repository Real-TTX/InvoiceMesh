using System.Globalization;
using System.Text.RegularExpressions;
using InvoiceMesh.Core.Extraction;
using InvoiceMesh.Core.Semantics;

namespace InvoiceMesh.Core.Validation;

/// <summary>How the values of an invoice are to be judged.</summary>
/// <param name="Structured">
/// True for UBL and CII, where <see cref="StructuredValidator"/> applies the official rules and takes the words from here. False for the text of a PDF or a scan: only the rules about the content of
/// an invoice apply (number, date, parties, sums, taxes); a missing code that is never printed on paper (a unit code, a country code) is no error there.
/// </param>
/// <param name="Tolerance">How far a computed sum may differ from the stated one (rounding). It is meant for paper; an electronic invoice has to add up to the cent.</param>
public sealed record ValidationOptions(bool Structured, DateOnly Today, decimal Tolerance = 0.01m);

/// <summary>
/// The rules about the content of an invoice on the semantic model, under the ids they have in EN 16931: what has to be there, whether the sums add up, whether the codes exist; and checks of
/// plausibility (the check digit of an IBAN, a due date before the invoice date). For an invoice on paper they are the validation. For an electronic one the official rules decide, see
/// <see cref="StructuredValidator"/>.
/// </summary>
public static partial class SemanticValidator
{
    public static (List<Finding> Findings, List<CheckRun> Checks) Validate(SemanticDocument doc, ValidationOptions options)
    {
        var findings = new List<Finding>();
        var checks = new List<CheckRun>();

        var core = new Checker(doc, options, options.Structured ? CheckScope.En16931 : CheckScope.Content, findings);
        core.Run();
        checks.Add(new CheckRun(core.Scope, options.Structured ? "Inhalt der Rechnung (Summen, Steuern, Codes)" : "Inhalt der Rechnung (Pflichtangaben, Summen, Steuern)", core.Rules.Count, true) { Rules = [.. core.Rules.Order(StringComparer.Ordinal)] });
        if (!options.Structured)
        {
            checks.Add(new CheckRun(CheckScope.XRechnung, "XRechnung 3.0", 0, false, "Der Beleg ist keine E-Rechnung."));
            checks.Add(new CheckRun(CheckScope.Peppol, "Peppol BIS Billing 3.0", 0, false, "Der Beleg ist keine E-Rechnung."));
        }

        var plausibility = new Checker(doc, options, CheckScope.Plausibility, findings);
        plausibility.RunPlausibility();
        checks.Add(new CheckRun(CheckScope.Plausibility, "Plausibilität (IBAN, USt-IdNr., Datumsangaben, Positionen)", plausibility.Rules.Count, true) { Rules = [.. plausibility.Rules.Order(StringComparer.Ordinal)] });
        return (findings, checks);
    }

    /// <summary>
    /// A warning a person has to look at before the document counts as done: the totals of a paper invoice contradict each other, or its lines. Either the reader missed a row or somebody mistyped,
    /// and which of the two is right only the original says.
    /// </summary>
    public static bool NeedsAPerson(Finding finding)
        => finding is { Severity: Severity.Warning, RuleId: "BR-CO-10" or "BR-CO-14" or "BR-CO-15" or "BR-CO-16" or "BR-DEX-09" or "PLAUS-CREDIT" };

    /// <summary>
    /// A credit note from paper whose amounts are printed with a minus. In an electronic credit note (type 381) the amounts have none: there a minus says that the customer has to pay. Which of the two
    /// is right is not for the program to decide, so there is no XRechnung until a person changed the amounts or the kind. Null when nothing contradicts itself.
    /// </summary>
    public static Finding? CreditNoteWithMinus(SemanticDocument doc, Severity severity, CheckScope scope)
        => doc.Get("BT-3") is { } type && CodeLists.CreditNoteTypes.Contains(type) && new[] { "BT-112", "BT-115", "BT-109" }.FirstOrDefault(id => doc.Decimal(id) is < 0) is { } amount
            ? new Finding("PLAUS-CREDIT", severity, scope, "Die Beträge der Gutschrift haben ein Minus. In einer XRechnung hieße das, dass der Kunde zahlen muss. Trage sie ohne Minus ein oder wähle als Rechnungsart „Korrekturrechnung“ (384).", "BT-3", doc.Get(amount))
            : null;

    /// <summary>
    /// The findings about items with the place the item has in the corrected model: the rules see the document without the lines a person deleted
    /// (<see cref="SemanticDocument.WithoutEmptyItems()"/>), a page needs the key under which the value can be changed.
    /// </summary>
    public static IEnumerable<Finding> InPlace(IEnumerable<Finding> findings, IReadOnlyDictionary<string, IReadOnlyList<int>> places)
        => findings.Select(f => f.Location is null ? f : f with { Location = SemanticDocument.InPlace(f.Location, places) });

    /// <summary>The id EN 16931 has for a VAT category in the names of its rules: K is "IC" there, L and M are "AF" and "AG".</summary>
    private static string RuleName(string category) => category switch { "K" => "IC", "L" => "AF", "M" => "AG", _ => category };

    private sealed class Checker(SemanticDocument d, ValidationOptions o, CheckScope scope, List<Finding> findings)
    {
        private readonly bool _isPaper = !o.Structured;

        public CheckScope Scope => scope;

        /// <summary>The rules that were looked at, whether they found something or not.</summary>
        public HashSet<string> Rules { get; } = new(StringComparer.Ordinal);

        private IReadOnlyList<SemanticItem> Lines => d.Items(SemanticCatalog.Lines);

        private IReadOnlyList<SemanticItem> Vat => d.Items(SemanticCatalog.VatBreakdown);

        private IReadOnlyList<SemanticItem> Allowances => d.Items(SemanticCatalog.Allowances);

        private IReadOnlyList<SemanticItem> Charges => d.Items(SemanticCatalog.Charges);

        /// <summary>One rule: noted as checked, and a finding when it is broken.</summary>
        private void Rule(string id, bool isBroken, Severity severity, Func<string> message, string? location = null, string? value = null)
        {
            Rules.Add(id);
            if (isBroken)
            {
                findings.Add(new Finding(id, severity, scope, message(), location, value));
            }
        }

        private void Require(string id, string bt, Severity severity) => Rule(id, !d.Has(bt), severity, () => RuleTexts.Of(id, "").Text, bt);

        private bool Differs(decimal a, decimal b) => Math.Abs(a - b) > o.Tolerance;

        private static string Money(decimal v) => v.ToString("0.00##", CultureInfo.InvariantCulture);

        /// <summary>"Gesamtbetrag 100.00 ≠ Netto + Steuer = 119.00."</summary>
        private static string Sum(string what, decimal stated, string how, decimal expected) => $"{what} {Money(stated)} ≠ {how} = {Money(expected)}.";

        /// <summary>The label of a term with its id, as the page shows it above the message.</summary>
        private static string Named(string bt) => $"{SemanticCatalog.LabelOf(bt)} ({bt})";

        private static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

        // ------------------------------------------------------------------------------------------------ content

        public void Run()
        {
            if (_isPaper)
            {
                CheckRequired();
            }

            CheckLines();
            CheckVatBreakdown();
            CheckTotals();
            CheckCodes();
            CheckPeriods();
            CheckValues();
        }

        /// <summary>What even an invoice on paper has to say. For an electronic one the official rules ask for more.</summary>
        private void CheckRequired()
        {
            Require("BR-02", "BT-1", Severity.Error);
            Require("BR-03", "BT-2", Severity.Error);
            Require("BR-04", "BT-3", Severity.Info);
            Require("BR-05", "BT-5", Severity.Warning);
            Require("BR-06", "BT-27", Severity.Error);
            Require("BR-07", "BT-44", Severity.Warning);
            Require("BR-13", "BT-109", Severity.Warning);
            Require("BR-14", "BT-112", Severity.Error);
            Rule("BR-16", Lines.Count == 0, Severity.Warning, () => "Die Rechnung hat keine Position.", SemanticCatalog.Lines);
            Rule("BR-CO-18", Vat.Count == 0, Severity.Warning, () => "Die Steueraufschlüsselung fehlt.", SemanticCatalog.VatBreakdown);
        }

        private void CheckLines()
        {
            for (var i = 0; i < Lines.Count; i++)
            {
                var line = Lines[i];
                string Key(string bt) => SemanticDocument.ItemKey(SemanticCatalog.Lines, i, bt);
                var where = $"Position {i + 1}";
                if (_isPaper)
                {
                    Rule("BR-24", line.Get("BT-131") is null, Severity.Warning, () => $"{where}: Der Nettobetrag (BT-131) fehlt.", Key("BT-131"));
                    Rule("BR-25", line.Get("BT-153") is null, Severity.Warning, () => $"{where}: Die Bezeichnung (BT-153) fehlt.", Key("BT-153"));
                    Rule("BR-27", line.Decimal("BT-146") is < 0, Severity.Error, () => $"{where}: Der Nettopreis (BT-146) darf nicht negativ sein.", Key("BT-146"), line.Get("BT-146"));
                    Rule("BR-28", line.Decimal("BT-148") is < 0, Severity.Error, () => $"{where}: Der Bruttopreis (BT-148) darf nicht negativ sein.", Key("BT-148"), line.Get("BT-148"));
                }

                CheckCategoryRate(line.Get("BT-151"), line.Decimal("BT-152"), where, Key("BT-152"), "05");
                if (scope != CheckScope.Plausibility && !_isPaper && ExpectedNet(line) is { } expected && line.Decimal("BT-131") is { } net)
                {
                    Rule("PEPPOL-EN16931-R120", Differs(expected, net), Severity.Warning, () => $"{where}: " + Sum("Nettobetrag", net, "Menge × Preis", expected), Key("BT-131"), Money(net));
                }
            }
        }

        /// <summary>Quantity times price, with the allowances and charges of the line; null when one of the two is not there, or when they are so large that no amount comes out of them.</summary>
        private static decimal? ExpectedNet(SemanticItem line)
        {
            if (line.Decimal("BT-129") is not { } quantity || line.Decimal("BT-146") is not { } price)
            {
                return null;
            }

            var basis = line.Decimal("BT-149") is { } b && b > 0 ? b : 1m;
            if (Math.Abs((double)quantity * (double)price) / Math.Min(1, (double)basis) > 1e20)
            {
                return null;
            }

            return Round(quantity * price / basis) - line.Items(SemanticCatalog.LineAllowances).Sum(a => a.Decimal("BT-136") ?? 0) + line.Items(SemanticCatalog.LineCharges).Sum(c => c.Decimal("BT-141") ?? 0);
        }

        private void CheckCategoryRate(string? category, decimal? rate, string where, string location, string number)
        {
            if (category is null)
            {
                return;
            }

            var id = $"BR-{RuleName(category)}-{number}";
            var stated = rate is { } r ? SemanticDocument.Format(r) : null;
            switch (category)
            {
                case "S":
                    Rule(id, rate is not > 0, Severity.Error, () => $"{where}: Beim Normalsatz (S) muss der Steuersatz größer als 0 sein.", location, stated);
                    break;
                case "Z" or "E" or "AE" or "K" or "G":
                    Rule(id, rate is not null && rate != 0, Severity.Error, () => $"{where}: Bei Steuerkategorie {category} muss der Steuersatz 0 sein.", location, stated);
                    break;
                case "O":
                    Rule(id, rate is not null and not 0, Severity.Error, () => $"{where}: Bei nicht steuerbarem Umsatz (O) darf kein Steuersatz stehen.", location, stated);
                    break;
            }
        }

        private void CheckVatBreakdown()
        {
            for (var i = 0; i < Vat.Count; i++)
            {
                var row = Vat[i];
                string Key(string bt) => SemanticDocument.ItemKey(SemanticCatalog.VatBreakdown, i, bt);
                var where = $"Steuer {i + 1}";
                var category = row.Get("BT-118");
                if (_isPaper)
                {
                    Rule("BR-45", row.Decimal("BT-116") is null, Severity.Warning, () => $"{where}: Die Bemessungsgrundlage (BT-116) fehlt.", Key("BT-116"));
                    Rule("BR-46", row.Decimal("BT-117") is null, Severity.Warning, () => $"{where}: Der Steuerbetrag (BT-117) fehlt.", Key("BT-117"));
                    Rule("BR-48", category != "O" && row.Decimal("BT-119") is null, Severity.Warning, () => $"{where}: Der Steuersatz (BT-119) fehlt.", Key("BT-119"));
                    if (category is "E" or "AE" or "K" or "G" or "O")
                    {
                        Rule($"BR-{RuleName(category)}-10", row.Get("BT-120") is null && row.Get("BT-121") is null, Severity.Warning, () => $"{where}: Der Befreiungsgrund (BT-120) fehlt.", Key("BT-120"));
                    }

                    CheckCategoryRate(category, row.Decimal("BT-119"), where, Key("BT-119"), "05");
                }

                if (row.Decimal("BT-116") is { } basis && row.Decimal("BT-119") is { } rate && row.Decimal("BT-117") is { } tax)
                {
                    var expected = Round(basis * rate / 100m);
                    Rule("BR-CO-17", Differs(expected, tax), Severity.Error, () => $"{where}: " + Sum("Betrag (BT-117)", tax, "Bemessungsgrundlage × Satz", expected), Key("BT-117"), Money(tax));
                }

                // BR-x-08: the basis of a category and rate is the sum of the lines, minus allowances, plus charges of that category and rate.
                if (category is not null && Lines.Count > 0 && row.Decimal("BT-116") is { } stated && Lines.All(l => l.Get("BT-151") is not null))
                {
                    var rate119 = row.Decimal("BT-119") ?? 0;
                    bool Same(SemanticItem item, string cat, string rateId) => item.Get(cat) == category && (item.Decimal(rateId) ?? 0) == rate119;
                    var sum = Lines.Where(l => Same(l, "BT-151", "BT-152")).Sum(l => l.Decimal("BT-131") ?? 0)
                              - Allowances.Where(a => Same(a, "BT-95", "BT-96")).Sum(a => a.Decimal("BT-92") ?? 0)
                              + Charges.Where(c => Same(c, "BT-102", "BT-103")).Sum(c => c.Decimal("BT-99") ?? 0);
                    Rule($"BR-{RuleName(category)}-08", Differs(sum, stated), Severity.Error, () => $"{where}: " + Sum("Bemessungsgrundlage (BT-116)", stated, "Positionen − Nachlässe + Zuschläge", sum), Key("BT-116"), Money(stated));
                }
            }
        }

        private void CheckTotals()
        {
            var lines = d.Decimal("BT-106");
            var allowances = d.Decimal("BT-107") ?? 0;
            var charges = d.Decimal("BT-108") ?? 0;
            var net = d.Decimal("BT-109");
            var tax = d.Decimal("BT-110");
            var gross = d.Decimal("BT-112");
            var hasLineAmounts = Lines.Count > 0 && Lines.All(l => l.Decimal("BT-131") is not null);
            var ofLines = Lines.Sum(l => l.Decimal("BT-131") ?? 0);

            if (lines is { } statedLines && hasLineAmounts)
            {
                Rule("BR-CO-10", Differs(ofLines, statedLines), _isPaper ? Severity.Warning : Severity.Error, () => Sum(Named("BT-106"), statedLines, "Nettobeträge der Positionen", ofLines), "BT-106", Money(statedLines));
            }
            else if (_isPaper && net is { } total && hasLineAmounts && Allowances.Count == 0 && Charges.Count == 0)
            {
                // A paper invoice rarely states BT-106: the lines are compared with the net total instead, as a warning.
                Rule("BR-CO-10", Differs(ofLines, total), Severity.Warning,
                    () => $"Die erkannten Positionen ergeben {Money(ofLines)}, der Nettobetrag der Rechnung ist {Money(total)}. Wahrscheinlich wurden Positionen nicht oder falsch erkannt.", SemanticCatalog.Lines);
            }

            if (Allowances.Count > 0 && d.Decimal("BT-107") is { } statedAllowances)
            {
                var sum = Allowances.Sum(a => a.Decimal("BT-92") ?? 0);
                Rule("BR-CO-11", Differs(statedAllowances, sum), Severity.Error, () => Sum(Named("BT-107"), statedAllowances, "Nachlässe", sum), "BT-107", Money(statedAllowances));
            }

            if (Charges.Count > 0 && d.Decimal("BT-108") is { } statedCharges)
            {
                var sum = Charges.Sum(c => c.Decimal("BT-99") ?? 0);
                Rule("BR-CO-12", Differs(statedCharges, sum), Severity.Error, () => Sum(Named("BT-108"), statedCharges, "Zuschläge", sum), "BT-108", Money(statedCharges));
            }

            if (lines is { } l106 && net is { } l109)
            {
                var expected = l106 - allowances + charges;
                Rule("BR-CO-13", Differs(expected, l109), Severity.Error, () => Sum(Named("BT-109"), l109, "Positionen − Nachlässe + Zuschläge", expected), "BT-109", Money(l109));
            }

            if (tax is { } statedTax && Vat.Count > 0 && Vat.All(v => v.Decimal("BT-117") is not null))
            {
                var sum = Vat.Sum(v => v.Decimal("BT-117")!.Value);
                Rule("BR-CO-14", Differs(sum, statedTax), _isPaper ? Severity.Warning : Severity.Error, () => Sum(Named("BT-110"), statedTax, "Steuerbeträge", sum), "BT-110", Money(statedTax));
            }

            if (net is { } n109 && gross is { } g112)
            {
                var expected = n109 + (tax ?? 0);
                Rule("BR-CO-15", Differs(expected, g112), _isPaper ? Severity.Warning : Severity.Error,
                    () => _isPaper ? $"Netto und Umsatzsteuer ergeben {Money(expected)}, der Gesamtbetrag der Rechnung ist {Money(g112)}. {Unassigned()}" : Sum(Named("BT-112"), g112, "Netto + Umsatzsteuer", expected), "BT-112", Money(g112));
            }

            if (gross is { } t112 && d.Decimal("BT-115") is { } due)
            {
                var others = d.Items(SemanticCatalog.ThirdPartyPayments).Sum(p => p.Decimal("BT-DEX-002") ?? 0);
                var expected = t112 - (d.Decimal("BT-113") ?? 0) + (d.Decimal("BT-114") ?? 0) + others;
                Rule(others == 0 ? "BR-CO-16" : "BR-DEX-09", Differs(expected, due), _isPaper ? Severity.Warning : Severity.Error,
                    () => _isPaper ? $"Nach dem Gesamtbetrag sind {Money(expected)} zu zahlen, der Zahlbetrag der Rechnung ist {Money(due)}. {Unassigned()}" : Sum(Named("BT-115"), due, "Gesamtbetrag − Anzahlung + Rundung", expected), "BT-115", Money(due));
            }

            if (_isPaper)
            {
                Rules.Add("PLAUS-CREDIT");
                if (CreditNoteWithMinus(d, Severity.Warning, scope) is { } minus)
                {
                    findings.Add(minus);
                }
            }
        }

        /// <summary>
        /// Why the totals of a paper invoice do not add up: the invoice can be right and the reader did not understand one of its rows. So it is a warning, and it names the row when there is one.
        /// </summary>
        private string Unassigned() => d.Unassigned is { Count: > 0 } rows
            ? $"Nicht zugeordnet: {string.Join(", ", rows.Select(r => $"„{r.Words}“ {Money(r.Amount)} (Zeile {r.Line})"))}."
            : "Vielleicht wurde ein Betrag nicht oder falsch erkannt.";

        private void CheckCodes()
        {
            if (!_isPaper)
            {
                return; // The official lists decide, in the version of the standard.
            }

            void Code(string id, string bt, IReadOnlySet<string> list, Severity severity)
            {
                if (d.Get(bt) is { } code)
                {
                    Rule(id, !list.Contains(code), severity, () => RuleTexts.Of(id, "").Text, bt, code);
                }
            }

            Code("BR-CL-01", "BT-3", CodeLists.InvoiceTypes, Severity.Warning);
            Code("BR-CL-04", "BT-5", CodeLists.Currencies, Severity.Error);
            Code("BR-CL-05", "BT-6", CodeLists.Currencies, Severity.Error);
            Code("BR-CL-14", "BT-40", CodeLists.Countries, Severity.Error);
            Code("BR-CL-14", "BT-55", CodeLists.Countries, Severity.Error);
            Code("BR-CL-16", "BT-81", CodeLists.PaymentMeans, Severity.Error);
            foreach (var id in new[] { "BT-31", "BT-48" })
            {
                if (d.Get(id) is { } vat)
                {
                    Rule("BR-CO-09", !CodeLists.HasCountryPrefix(vat), Severity.Warning, () => "Die USt-IdNr. beginnt nicht mit einem Ländercode, etwa DE.", id, vat);
                }
            }

            for (var i = 0; i < Lines.Count; i++)
            {
                if (Lines[i].Get("BT-151") is { } category)
                {
                    Rule("BR-CL-18", !CodeLists.VatCategories.Contains(category), Severity.Error, () => $"Position {i + 1}: Die Steuerkategorie ist kein zulässiger Code, etwa S.", SemanticDocument.ItemKey(SemanticCatalog.Lines, i, "BT-151"), category);
                }

                if (Lines[i].Get("BT-130") is { } unit)
                {
                    Rule("BR-CL-23", !CodeLists.CommonUnits.Contains(unit), Severity.Info, () => $"Position {i + 1}: Die Einheit „{unit}“ ist kein gängiger Code.", SemanticDocument.ItemKey(SemanticCatalog.Lines, i, "BT-130"), unit);
                }
            }

            for (var i = 0; i < Vat.Count; i++)
            {
                if (Vat[i].Get("BT-118") is { } category)
                {
                    Rule("BR-CL-17", !CodeLists.VatCategories.Contains(category), Severity.Error, () => $"Steuer {i + 1}: Die Steuerkategorie ist kein zulässiger Code, etwa S.", SemanticDocument.ItemKey(SemanticCatalog.VatBreakdown, i, "BT-118"), category);
                }
            }
        }

        private void CheckPeriods()
        {
            void Period(string id, SemanticItem? line, string from, string to, string where, string location)
            {
                var start = line is null ? d.Date(from) : SemanticDocument.ParseDate(line.Get(from));
                var end = line is null ? d.Date(to) : SemanticDocument.ParseDate(line.Get(to));
                if (start is { } s && end is { } e)
                {
                    Rule(id, e < s, Severity.Error, () => $"{where}Das Ende des Zeitraums ({SemanticDocument.Format(e)}) liegt vor seinem Beginn ({SemanticDocument.Format(s)}).", location, SemanticDocument.Format(e));
                }
            }

            Period("BR-29", null, "BT-73", "BT-74", "", "BT-74");
            for (var i = 0; i < Lines.Count; i++)
            {
                Period("BR-30", Lines[i], "BT-134", "BT-135", $"Position {i + 1}: ", SemanticDocument.ItemKey(SemanticCatalog.Lines, i, "BT-135"));
            }
        }

        /// <summary>A date or a number that is none. The file of an electronic invoice breaks its schema with it; a value from paper or from a person has only this check.</summary>
        private void CheckValues()
        {
            foreach (var (key, value) in _isPaper ? d.All() : [])
            {
                var type = SemanticCatalog.Field(key[(key.LastIndexOf('/') + 1)..])?.Type;
                if (type == SemanticType.Date)
                {
                    Rule("VALUE-DATE", SemanticDocument.ParseDate(value.Value) is null, Severity.Error, () => $"{SemanticCatalog.LabelOfKey(key)}: „{value.Value}“ ist kein Datum.", key, value.Value);
                }
                else if (type is SemanticType.Amount or SemanticType.UnitPrice or SemanticType.Quantity or SemanticType.Percent)
                {
                    Rule("VALUE-NUMBER", SemanticDocument.ParseDecimal(value.Value) is null, Severity.Error, () => $"{SemanticCatalog.LabelOfKey(key)}: „{value.Value}“ ist keine Zahl.", key, value.Value);
                }
            }
        }

        // ------------------------------------------------------------------------------------------------ plausibility

        /// <summary>What no standard forbids but is probably wrong: warnings, never errors, so that they do not contradict the official validator.</summary>
        public void RunPlausibility()
        {
            foreach (var (key, iban) in d.All().Where(v => v.Key.EndsWith("BT-84", StringComparison.Ordinal) || v.Key == "BT-91").Select(v => (v.Key, v.Value.Value)))
            {
                Rule("PLAUS-IBAN", Regex.IsMatch(iban.Replace(" ", "", StringComparison.Ordinal), "^[A-Za-z]{2}[0-9]{2}") && !TextValues.IsValidIban(iban), Severity.Warning,
                    () => $"Die Prüfziffer der IBAN „{iban}“ stimmt nicht.", key, iban);
            }

            foreach (var id in new[] { "BT-31", "BT-48", "BT-63" })
            {
                if (d.Get(id) is { } vat)
                {
                    Rule("PLAUS-VATID", !HasFormOfItsCountry(vat), Severity.Warning, () => $"Die USt-IdNr. „{vat}“ hat nicht die Form, die sie in ihrem Land hat.", id, vat);
                }
            }

            if (d.Date("BT-2") is { } issued)
            {
                Rule("PLAUS-FUTURE", issued > o.Today.AddDays(1), Severity.Warning, () => $"Das Rechnungsdatum ({issued:yyyy-MM-dd}) liegt in der Zukunft.", "BT-2", d.Get("BT-2"));
                if (d.Date("BT-9") is { } due)
                {
                    Rule("PLAUS-DUE", due < issued, Severity.Warning, () => $"Das Fälligkeitsdatum ({due:yyyy-MM-dd}) liegt vor dem Rechnungsdatum ({issued:yyyy-MM-dd}).", "BT-9", d.Get("BT-9"));
                }
            }

            for (var i = 0; i < Lines.Count; i++)
            {
                if (ExpectedNet(Lines[i]) is { } expected && Lines[i].Decimal("BT-131") is { } net)
                {
                    Rule("PLAUS-LINE", Math.Abs(expected - net) > Math.Max(o.Tolerance, 0.02m), Severity.Warning, () => $"Position {i + 1}: " + Sum("Nettobetrag", net, "Menge × Preis", expected), SemanticDocument.ItemKey(SemanticCatalog.Lines, i, "BT-131"), Money(net));
                }
            }

            Unsure();
        }

        /// <summary>
        /// Every guessed value of the document gets a warning of its own; those of the lines and the VAT one for each group, since a table is compared as a whole. What was read
        /// from a text with its label is no doubt: one hint for all of it, so that the real doubts are seen.
        /// </summary>
        private void Unsure()
        {
            var unsure = d.Unsure().ToList();
            foreach (var (key, value) in unsure.Where(v => !IsOfItem(v.Key)))
            {
                Rule("PLAUS-UNSURE", true, Severity.Warning, () => $"{SemanticCatalog.LabelOfKey(key)}: unsicher erkannt („{value.Value}“, {value.Source}). Bitte prüfen.", key, value.Value);
            }

            foreach (var group in unsure.Where(v => IsOfItem(v.Key)).GroupBy(v => v.Key[..v.Key.IndexOf('[', StringComparison.Ordinal)]))
            {
                var name = group.Key switch { SemanticCatalog.Lines => "Positionen", SemanticCatalog.VatBreakdown => "Umsatzsteuer", SemanticCatalog.Allowances => "Nachlässe", _ => "Zuschläge" };
                Rule("PLAUS-UNSURE", true, Severity.Warning, () => group.Count() == 1 ? $"{name}: 1 Wert unsicher erkannt. Bitte prüfen." : $"{name}: {group.Count()} Werte unsicher erkannt. Bitte prüfen.", group.First().Key);
            }

            if (d.Uncertain().Count(v => v.Value.Confidence == Confidence.Medium) is var read and > 0)
            {
                Rule("PLAUS-READ", true, Severity.Info, () => read == 1 ? "1 Wert wurde aus Text gelesen. Vergleiche ihn mit dem Original." : $"{read} Werte wurden aus Text gelesen. Vergleiche sie mit dem Original.");
            }
        }

        private static bool IsOfItem(string key) => SemanticDocument.TryParseItemKey(key, out _, out _, out _);

        /// <summary>The form of a VAT number in the countries with a simple one; a number of another country, or one without a country code, is not judged here.</summary>
        private static bool HasFormOfItsCountry(string vat)
        {
            var id = vat.Replace(" ", "", StringComparison.Ordinal);
            var form = id.Length < 2 ? null : id[..2].ToUpperInvariant() switch
            {
                "DE" => "^DE[0-9]{9}$",
                "AT" => "^ATU[0-9]{8}$",
                "BE" => "^BE[01][0-9]{9}$",
                "DK" or "FI" or "HU" or "LU" or "MT" or "SI" => "^[A-Z]{2}[0-9]{8}$",
                "EE" or "EL" or "PT" => "^[A-Z]{2}[0-9]{9}$",
                "PL" or "SK" => "^[A-Z]{2}[0-9]{10}$",
                "IT" or "HR" or "LV" => "^[A-Z]{2}[0-9]{11}$",
                "FR" => "^FR[0-9A-Z]{2}[0-9]{9}$",
                "ES" => "^ES[0-9A-Z][0-9]{7}[0-9A-Z]$",
                "NL" => "^NL[0-9]{9}B[0-9]{2}$",
                "SE" => "^SE[0-9]{12}$",
                _ => null,
            };
            return form is null || Regex.IsMatch(id, form, RegexOptions.IgnoreCase);
        }
    }
}
