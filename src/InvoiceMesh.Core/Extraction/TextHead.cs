using System.Globalization;
using System.Text.RegularExpressions;
using InvoiceMesh.Core.Semantics;

namespace InvoiceMesh.Core.Extraction;

/// <summary>
/// What stands around the lines and the sums of an invoice: its kind, number and dates, references, the ids, the bank account, the contact and the terms of payment.
/// A value belongs to the label right before it: in the same cell, in the next one, or below it in the same column.
/// </summary>
internal sealed partial class TextHead
{
    private static Regex Label(string pattern) => new($@"(?<![\p{{L}}])(?:{pattern})(?![\p{{L}}])\s*[:#.]*\s*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private const string Nr = @"(?:nummer|numer|number|num[ée]ro|n[úu]mero|numero|nr|no|n[úu]m|n[°ºo]|n\.\s?º|n(?=\.\s?[A-Z/\-]{0,6}\d)|č|#)(?!\p{L})";

    private static readonly Regex NumberLabel = Label(
        @"(?:rechnungs?|beleg|gutschrifts?|honorarnoten?|korrekturrechnungs?|faktura?)\s*-?\s*(?:nummer|nr|no)|" +
        @"(?:invoice|credit\s*note|credit\s*memo|inv)\.?\s*(?:number|no|nr|#|id|ref(?:erence)?)|" +
        @"(?:n[°ºo]\.?\s*(?:de\s+|d['’])?(?:facture|avoir))|(?:facture|avoir)\s*(?:n[°ºo]|num[ée]ro)|" +
        @"(?:n[úu]mero|n[°ºo])\s+de\s+(?:la\s+)?factura|factura\s*(?:n[°ºo]|n[úu]m(?:ero)?)|(?:numero|n[°ºo])\s+(?:di\s+|della\s+)?fattura|fattura\s*(?:n[°ºr]?|numero)|" +
        @"factuur\s*-?\s*(?:nummer|nr)|creditnota\s*-?\s*(?:nummer|nr)|numer\s+faktury|č[íi]slo\s+faktury|n[úu]mero\s+d[ae]\s+fatura|kreditnota\s*-?\s*(?:nummer|nr)");

    private static readonly Regex InvoiceDateLabel = Label(
        @"(?:rechnungs|beleg|ausstellungs|gutschrifts)-?datum|datum\s+der\s+rechnung|invoice\s+date|date\s+of\s+(?:invoice|issue)|issue\s+date|date\s+issued|" +
        @"date\s+(?:de\s+(?:la\s+)?)?(?:facture|facturation)|date\s+d['’]?[ée]mission|fecha\s+(?:de\s+(?:la\s+)?)?(?:factura|emisi[óo]n|expedici[óo]n)|data\s+(?:(?:della\s+|di\s+)?(?:fattura|emissione)|d[ae]\s+(?:fatura|emiss[ãa]o)|wystawienia)|" +
        @"factuurdatum|fakturadatum|fakturadato|datum\s+vystaven[íi]");

    private static readonly Regex PlainDateLabel = Label(@"datum|date|fecha|data|dato|dne");

    private static readonly Regex DueLabel = Label(
        @"f[äa]llig(?:keits?(?:datum)?)?(?:\s+(?:am|bis(?:\s+zum)?|zum))?|zahlbar\s+bis(?:\s+zum)?|zahlungsziel(?:\s+bis)?|zu\s+zahlen\s+bis(?:\s+zum)?|due(?:\s+(?:date|by|on)|(?=\s*:))|payment\s+due(?:\s+(?:date|by|on))?|payable\s+by|pay\s+by|" +
        @"(?:date\s+d['’]?)?[ée]ch[ée]ance(?:\s+(?:le|au))?|(?:fecha\s+de\s+)?vencimiento|(?:data\s+(?:di\s+)?)?scadenza|vervaldatum|te\s+betalen\s+(?:voor|v[óo][óo]r|uiterlijk)|f[öo]rfallodatum|forfaldsdato|forfallsdato|termin\s+p[łl]atno[śs]ci|datum\s+splatnosti|(?:data\s+de\s+)?vencimento");

    private static readonly Regex OrderLabel = Label(
        @"bestell(?:nummer|-?\s?nr|ung(?:\s*(?:nr|nummer))?)|ihre\s+bestell(?:ung|nummer|-?nr)(?:\s*nr)?|auftrags?-?\s?(?:nummer|nr)|purchase\s+order(?:\s+(?:number|no|#))?|p\.?o\.?\s*(?:number|no|nr|#)|your\s+p\.?o\.?|order\s*(?:number|no|nr|#|ref(?:erence)?)|" +
        @"(?:n[°ºo]\s*(?:de\s+)?)?(?:bon\s+de\s+)?commande(?:\s+n[°ºo])?|(?:(?:n[úu]mero|n[°ºo])\s+de\s+)?pedido|(?:vostro\s+)?ordine(?:\s*n[°ºr]?)?|bestelnummer|uw\s+bestelling|inkoop(?:order|nummer)(?:\s*nummer)?|ordernummer|ordrenummer|numer\s+zam[óo]wienia|č[íi]slo\s+objedn[áa]vky|encomenda");

    private static readonly Regex BuyerReferenceLabel = Label(@"leitweg\s*-?\s*id|buyer\s+reference|k[äa]uferreferenz|ihre\s+referenz|your\s+ref(?:erence)?|votre\s+r[ée]f(?:[ée]rence)?|su\s+referencia|vostro\s+riferimento|uw\s+referentie|er\s+referens");

    private static readonly Regex DeliveryLabel = Label(@"liefer-?\s?datum|leistungsdatum|liefer-?\s?/\s?leistungsdatum|geliefert\s+am|lieferung\s+am|delivery\s+date|date\s+of\s+(?:delivery|supply)|supply\s+date|date\s+de\s+(?:livraison|prestation)|fecha\s+de\s+(?:entrega|operaci[óo]n)|data\s+(?:di\s+)?consegna|leverdatum|leveransdatum|leveringsdato|data\s+(?:sprzeda[żz]y|dostawy)|datum\s+(?:dod[áa]n[íi]|zdaniteln[ée]ho\s+pln[ěe]n[íi])");

    private static readonly Regex TaxPointLabel = Label(@"tax\s+point(?:\s+date)?");

    private static readonly Regex PeriodLabel = Label(@"leistungs-?zeitraum|abrechnungszeitraum|lieferzeitraum|zeitraum|service\s+period|billing\s+period|period(?:\s+of\s+service)?|p[ée]riode(?:\s+de\s+facturation)?|periodo|okres(?:\s+rozliczeniowy)?");

    private static readonly Regex TaxNumberLabel = Label(@"steuer\s*-?\s*(?:nummer|nr)|st\.?\s*-?\s*nr|tax\s*(?:number|no)|ein|p\.?\s?iva|partita\s+iva|c\.?\s?f\.?|codice\s+fiscale|nif|cif|nip");

    private static readonly Regex BicLabel = Label(@"bic(?:\s*/\s*swift)?(?:\s*-?\s*code)?|swift(?:\s*/\s*bic)?(?:\s*-?\s*code)?");

    private static readonly Regex HolderLabel = Label(@"kontoinhaber(?:in)?|zahlungsempf[äa]nger|account\s+(?:holder|name)|titulaire(?:\s+du\s+compte)?|titular(?:\s+de\s+la\s+cuenta)?|intestatario|rekeninghouder|t\.n\.v");

    private static readonly Regex ContactLabel = Label(@"(?:ihre?\s+)?ansprechpartner(?:in)?|kontaktperson|(?:sach)?bearbeiter(?:in)?|contact(?:\s+(?:person|name))?|votre\s+contact|interlocuteur|persona\s+de\s+contacto|referente|contactpersoon|osoba\s+kontaktowa");

    private static readonly Regex TermsLabel = Label(
        @"zahlungs(?:bedingung(?:en)?|ziel|frist|konditionen|weise|art)|zahlung(?=\s*:)|payment\s+terms|terms(?:\s+of\s+payment)?|(?:conditions|modalit[ée]s|mode)\s+de\s+(?:paiement|r[èe]glement)|(?:condiciones|forma|t[ée]rminos)\s+de\s+pago|" +
        @"(?:termini|condizioni|modalit[àa])\s+di\s+pagamento|pagamento|betalings(?:voorwaarden|termijn|betingelser|villkor|vilk[åa]r|conditie)|(?:sposób|forma)\s+płatności|warunki\s+płatności|condi[çc][õo]es\s+de\s+pagamento");

    [GeneratedRegex(@"(?<!\p{L})(?:zahlbar|fällig|überweis(?:en|ung)\p{L}*|begleichen|zahlen\s+sie|zahlung\s+(?:innerhalb|bis|sofort|ohne)|payable(?!\s+to)|please\s+(?:pay|remit)(?!\s+(?:to|into)\s+(?:iban|account|our|the))|(?:bis|innerhalb)\s.{1,60}\szu\s+(?:be)?(?:zahlen|gleichen)|payment\s+(?:is\s+)?(?:due|within)|(?:payment|pay|settle\p{L}*|remit)\s[\p{L}\s]{0,40}within|due\s+(?:within|on)|règlement|à\s+régler|(?:de|veuillez)\s+r[ée]gler|paiement\s+(?:à|sous|dans|comptant)|[àa]\s+payer\s+(?:avant|jusqu|sous|dans)|payable\s+à|gelieve\s+\p{L}*\s*te\s+betalen|te\s+betalen\s+(?:binnen|voor)|betaling\s+binnen|binnen\s.{1,40}(?:overmaken|over\s+te\s+maken)|da\s+pagare\s+entro|pagadero|płatne|splatn[áé]|betalas|betales)(?!\p{L})", RegexOptions.IgnoreCase)]
    private static partial Regex PaymentSentenceRegex();

    [GeneratedRegex(@"\bwir\s+(?:überweisen|zahlen|erstatten)|\b(?:überweisen|zahlen|erstatten)\s+wir|^attn|accounts\s+payable|erhalten|abgebucht|eingezogen|checks?\s+payable|received\s+with", RegexOptions.IgnoreCase)]
    private static partial Regex NoTermsRegex();

    [GeneratedRegex(@"zahl|überweis|begleich|ausgleich|\bpay|settle|remit|r[èe]gl|payer|paiement|betal|\bpag[oa]|płat|zapłat|úhrad", RegexOptions.IgnoreCase)]
    private static partial Regex PayWordRegex();

    [GeneratedRegex(@"(?:bis(?:\s+(?:spätestens|zum|einschließlich|einschl\.|am))*|spätestens(?:\s+(?:am|zum|bis(?:\s+zum)?))?|\bby|before|no\s+later\s+than|avant\s+le|au\s+plus\s+tard\s+le|jusqu['’]au|voor|vóór|uiterlijk(?:\s+op)?|antes\s+del?|entro\s+il|senest(?:\s+den)?|senast(?:\s+den)?|do\s+dnia|do|até)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex UntilRegex();

    [GeneratedRegex(@"skonto|discount|escompte|korting|sconto|descuento|rabatt|abzug\s+von", RegexOptions.IgnoreCase)]
    private static partial Regex EarlyRegex();

    [GeneratedRegex(@"(?<!\b\d{1,2})\.(?=\s+\p{Lu})|;|,\s")]
    private static partial Regex ClauseRegex();

    [GeneratedRegex(@"^(?<v>(?:\p{Lu}{1,4}\s(?=\d))?[\p{L}\d]+(?:\s?/\s?[\p{L}\d]+|[-_.][\p{L}\d]+)*)(?<rest>.*)$")]
    private static partial Regex NumberValueRegex();

    // "9912 3345 78": a number in groups, when nothing else stands in the cell.
    [GeneratedRegex(@"^\d{2,}(?: \d{2,})+$")]
    private static partial Regex GroupedNumberRegex();

    [GeneratedRegex(@"^\s*,?\s*(?:vom|v\.|dated|date|of|from|du|del|di|van|af|av|am|den|z\s+dnia|ze\s+dne|de|–|-|/|\()?\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex BeforeDateRegex();

    private const string DocumentWord =
        @"(?:(?:schluss|teil|abschlags?|anzahlungs?|korrektur|korrigierte|storno|sammel|zwischen|monats|jahres|einzel|honorar|dauer|eigen|miet|end|nachtrags?|reparatur|pro-?forma)?[-\s]?rechnung|rechnungskorrektur|(?:rechnungs|waren)?gutschrift|honorarnote|" +
        @"(?:(?:tax|commercial|corrected|proforma|pro\s*-?\s*forma|final|sales|vat|partial)\s+)?invoice|credit\s*(?:note|memo)|facture(?:\s+(?:d['’](?:avoir|acompte)|pro\s*forma|rectificative|finale))?|avoir|note\s+de\s+crédit|" +
        @"factura(?:\s+(?:rectificativa|proforma))?|abono|nota\s+(?:de|di)\s+cr[ée]dito|fattura(?:\s+(?:proforma|immediata|accompagnatoria))?|(?:credit|verkoop)?factuur|creditnota|(?:kredit)?faktura(?:\s+(?:vat|korygująca|proforma))?|kreditnota|dobropis|fatura)";

    [GeneratedRegex(@"^(?:\d{1,2}\.\s?)?(?<word>" + DocumentWord + @")(?!\p{L})(?<rest>.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex HeadingRegex();

    [GeneratedRegex(@"^\s*[-:]?\s*(?<nr>" + Nr + @"\s*[.:]?)?\s*(?<value>.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex HeadingRestRegex();

    [GeneratedRegex(@"(?:(?<!\p{L})(?:zur?|korrektur(?:\s+(?:zu[r]?|der))?|gutschrift\s+(?:zu[r]?|für)|storno\s+(?:zu[r]?|der)|bezug(?:\s+auf)?|betrifft|betr\.|ursprüngliche|ursprungs-?|original|correction\s+(?:of|to)|credit\s+for|for|re|corrige\s+la|annule(?:\s+la)?|relatif\s+à\s+la|sur|rif\.?|rettifica|rectifica(?:\s+a)?(?:\s+la)?|betreft|do|k)(?:\s*:\s*|\s+))(?:rechnung|invoice|facture|factura|fattura|factuur|faktury?|fatura)(?:s?-?\s?" + Nr + @")?(?:\s+d['’]origine(?:\s+" + Nr + @")?)?[\s.:]*(?<value>\S.*)$|facture\s+d['’]origine\s*(?:" + Nr + @")?[\s.:]*(?<value>\S.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex ReferenceRegex();

    [GeneratedRegex(@"^\p{Lu}[\p{L} .()/\-]{1,40},?\s+(?:den\s+|am\s+|le\s+|the\s+|il\s+|a\s+|den\s+)?$", RegexOptions.IgnoreCase)]
    private static partial Regex DatelineRegex();

    [GeneratedRegex(@"(?<![\w.+\-])[\w.+\-]+@[\w\-]+(?:\.[\w\-]+)+")]
    private static partial Regex EmailRegex();

    [GeneratedRegex(@"^\(\d{3}\)\s?\d{3}-\d{4}$|^\d{3}-\d{3}-\d{4}$")]
    private static partial Regex AmericanPhoneRegex();

    // Five pairs of digits, the first one with a zero: nothing else is written like this.
    [GeneratedRegex(@"^0[1-9](?:[ .]\d\d){4}$")]
    private static partial Regex FrenchPhoneRegex();

    [GeneratedRegex(@"^([A-Z]{4}\s?[A-Z]{2}\s?[A-Z0-9]{2}(?:\s?[A-Z0-9]{3})?)(?![A-Za-z0-9])")]
    private static partial Regex BicRegex();

    [GeneratedRegex(@"(?:von|vom)\s+(?:ihrem|ihr)\s|from\s+your\s|de\s+votre\s|de\s+su\s|dal\s+vostro\s|van\s+uw\s|lastschrift|abgebucht|eingezogen|bankeinzug|abbuch|direct\s+debit|prélèvement|domiciliaci[óo]n|incasso|autogiro", RegexOptions.IgnoreCase)]
    private static partial Regex DebitRegex();

    [GeneratedRegex(@"(?:ihrem|ihres|ihr|your|votre|su|uw|vostro)\s+(?:bank)?(?:konto|account|compte|cuenta|rekening|conto)", RegexOptions.IgnoreCase)]
    private static partial Regex YourAccountRegex();

    [GeneratedRegex(@"^([\p{L}][\w\p{L} .\-/()°º#]{1,40}?)\s*:\s*(\S.*)?$")]
    private static partial Regex LabelValueRegex();

    /// <summary>Whether a line is the heading of the document ("Rechnung", "FACTURE N° 12"), not a name or a sentence.</summary>
    public static bool IsHeading(string text)
        => text.Trim() is { Length: <= 60 } t && HeadingRegex().Match(t) is { Success: true } m && !TextParties.HasLegalForm(t) && IsHeadingRest(m.Groups["rest"].Value);

    private static bool IsHeadingRest(string rest)
        => rest.Trim(' ', ':', '-', '–', '.').Length == 0 || HeadingRestRegex().Match(rest) is { Success: true } m && (NumberValueRegex().Match(m.Groups["value"].Value) is { Success: true } v && v.Groups["v"].Value.Any(char.IsDigit) || m.Groups["nr"].Success)
           || Regex.IsMatch(rest, @"^\s+(?:vom|du|dated|of|from|de|del|für|for|über|pour)\s", RegexOptions.IgnoreCase);

    private readonly TextPage _page;
    private readonly SemanticDocument _doc;
    private readonly List<ExtractionMessage> _messages;
    private readonly TextParties _parties;
    private readonly Func<int, bool> _skip;
    private readonly int _firstItem;

    /// <param name="skip">The rows of the lines.</param>
    /// <param name="firstItem">The first of them: a heading stands above it.</param>
    public TextHead(TextPage page, SemanticDocument doc, List<ExtractionMessage> messages, TextParties parties, Func<int, bool> skip, int firstItem)
        => (_page, _doc, _messages, _parties, _skip, _firstItem) = (page, doc, messages, parties, skip, firstItem);

    private IEnumerable<TextRow> Rows => _page.Rows.Where(r => !_skip(r.Index));

    // ------------------------------------------------------------------------------------------------------------ labels

    /// <param name="Before">What stands before the label in its cell.</param>
    /// <param name="Beside">The value stands in the same row as the label.</param>
    private sealed record Hit(TextRow Row, TextCell Value, string Text, string Before, bool Beside, bool Colon)
    {
        /// <summary>The label starts its cell, or stands behind a separator, or a colon makes it a label ("... DE123456789 Steuernummer: 22/123/45678").</summary>
        public bool IsLabel => Colon || Starts(Before);

        public string Source => TextPage.Where(Row, Beside ? null : Value.Text);
    }

    private IEnumerable<Hit> After(Regex label)
    {
        foreach (var row in Rows)
        {
            foreach (var cell in row.Cells)
            {
                foreach (Match m in label.Matches(cell.Text))
                {
                    var before = cell.Text[..m.Index].Trim();
                    var colon = m.Value.Contains(':', StringComparison.Ordinal);
                    var rest = cell.Text[(m.Index + m.Length)..];
                    if (rest.Trim().Length > 0)
                    {
                        yield return new Hit(row, cell, rest.TrimStart(), before, true, colon);
                        continue;
                    }

                    if (row.Cells.ElementAtOrDefault(cell.Index + 1) is { } next)
                    {
                        yield return new Hit(row, next, next.Text, before, true, colon);
                    }

                    if (_page.Next(cell, 1, _skip) is { } below)
                    {
                        yield return new Hit(_page.Rows[below.Row], below, below.Text, before, false, colon);
                    }
                }
            }
        }
    }

    private static bool Starts(string before) => before.Length == 0 || before[^1] is '·' or '•' or '|' or ',' or ';' or '/' or '(' or '-' or '–' or ':';

    // ------------------------------------------------------------------------------------------------------------ number, kind, dates

    public void Read(double? ocrConfidence)
    {
        ReadReference();
        ReadKindAndNumber();
        ReadInvoiceDate();
        ReadDueDate();
        ReadLabelledDate(DeliveryLabel, "BT-72");
        ReadLabelledDate(TaxPointLabel, "BT-7");
        ReadPeriod();
        ReadIdentifier(OrderLabel, "BT-13");
        ReadIdentifier(BuyerReferenceLabel, "BT-10", needsDigit: false);
        ReadTaxIds();
        ReadBank(ocrConfidence is not null);
        ReadContact();
        ReadTerms();
    }

    /// <summary>A number of a document at the start of a text, with what follows it. A date, a word or a postcode with a city is none.</summary>
    private bool TryNumber(string text, out string number, out string rest)
    {
        (number, rest) = (string.Empty, string.Empty);
        if (NumberValueRegex().Match(text.Trim()) is not { Success: true } m || !m.Groups["v"].Value.Any(char.IsDigit) || m.Groups["v"].Length > 40)
        {
            return false;
        }

        if (TextValues.FindDates(text.Trim(), _page.MonthFirst) is [{ Index: 0 }, ..])
        {
            return false;
        }

        (number, rest) = (m.Groups["v"].Value, m.Groups["rest"].Value);
        if (GroupedNumberRegex().IsMatch(text.Trim()))
        {
            (number, rest) = (text.Trim(), string.Empty);
        }

        return true;
    }

    private void ReadReference()
    {
        foreach (var row in Rows)
        {
            foreach (var cell in row.Cells)
            {
                if (ReferenceRegex().Match(cell.Text) is not { Success: true } m || !TryNumber(m.Groups["value"].Value, out var number, out var rest))
                {
                    continue;
                }

                _doc.Set("BT-25", number, Confidence.Medium, _page.Where(cell));
                if (TextValues.FindDates(rest, _page.MonthFirst) is [var date, ..] && BeforeDateRegex().IsMatch(rest[..date.Index]))
                {
                    SetDate("BT-26", date, Confidence.Medium, _page.Where(cell));
                }

                return;
            }
        }
    }

    private void ReadKindAndNumber()
    {
        (string Number, string Behind, string Source)? byLabel = null, byHeading = null;
        foreach (var hit in After(NumberLabel))
        {
            if (hit.IsLabel && TryNumber(hit.Text, out var number, out var rest) && number != _doc.Get("BT-25"))
            {
                byLabel = (number, rest, hit.Source);
                break;
            }
        }

        string? word = null, wordSource = null;
        foreach (var row in Rows.Where(r => r.Index < _firstItem).Take(60))
        {
            foreach (var cell in row.Cells)
            {
                if (HeadingRegex().Match(cell.Text.Trim()) is not { Success: true } m || !IsHeading(cell.Text) || ReferenceRegex().IsMatch(cell.Text) || TextParties.RoleOf(cell.Text).Role != TextParties.Role.None)
                {
                    continue;
                }

                if (word is null || KindOf(word).Code == "380" && KindOf(m.Groups["word"].Value).Code != "380")
                {
                    (word, wordSource) = (m.Groups["word"].Value, _page.Where(cell));
                }

                if (byHeading is not null || HeadingRestRegex().Match(m.Groups["rest"].Value) is not { Success: true } r)
                {
                    continue;
                }

                var value = r.Groups["value"].Value;
                var labelled = r.Groups["nr"].Success;
                if (value.Trim().Length == 0 && row.Cells.ElementAtOrDefault(cell.Index + 1) is { } next)
                {
                    // "RECHNUNG      Nr. RE-2026-0407"
                    var beside = HeadingRestRegex().Match(next.Text);
                    (value, labelled) = labelled ? (next.Text, true) : beside.Groups["nr"].Success ? (beside.Groups["value"].Value, true) : (string.Empty, false);
                }

                if (value.Trim().Length == 0 && _page.Next(cell, 1, _skip) is { } below && HeadingRestRegex().Match(below.Text) is { Success: true } under && under.Groups["nr"].Success)
                {
                    // "Rechnung" over "Nr.:   260044871"
                    (value, labelled) = (under.Groups["value"].Value.Trim(' ', ':') is { Length: > 0 } same ? same : _page.Rows[below.Row].Cells.ElementAtOrDefault(below.Index + 1)?.Text ?? string.Empty, true);
                }

                // Without columns the row below has the letterhead first: "Lakeshore Marine Supply   No. 55210".
                if (value.Trim().Length == 0 && !_page.HasColumns && row.Cells.Count == 1 && _page.Rows.ElementAtOrDefault(row.Index + 1) is { AfterGap: false, Cells.Count: 2 } two && HeadingRestRegex().Match(two.Cells[1].Text) is { Success: true } right && right.Groups["nr"].Success)
                {
                    (value, labelled) = (right.Groups["value"].Value.Trim(' ', ':'), true);
                }

                if (TryNumber(value, out var number, out var rest) && (labelled || number.Length >= 3 && (rest.Trim().Length == 0 || IsDateline(rest) || Regex.IsMatch(rest, @"^\s*(?:vom|du|dated|of|from|del|van|[,(·|–-])", RegexOptions.IgnoreCase))))
                {
                    byHeading = (number, rest, Source(number, cell));
                }
            }
        }

        if ((byLabel ?? byHeading) is { } found)
        {
            _doc.Set("BT-1", found.Number, Confidence.Medium, found.Source);
            if (TextValues.FindDates(found.Behind, _page.MonthFirst) is [var date, ..] && (BeforeDateRegex().IsMatch(found.Behind[..date.Index]) || IsDateline(found.Behind)))
            {
                SetDate("BT-2", date, Confidence.Medium, found.Source);
            }
        }

        if (word is null && byLabel is { } l)
        {
            (word, wordSource) = (Regex.IsMatch(l.Source, @"gutschrift|credit|avoir|creditnota|kreditnota", RegexOptions.IgnoreCase) ? "gutschrift" : "rechnung", l.Source);
        }

        if (word is not null && KindOf(word) is { Code.Length: > 0 } kind)
        {
            _doc.Set("BT-3", kind.Code, kind.Confidence, wordSource);
        }
    }

    /// <summary>"Augsburg, 04.12.2026"</summary>
    private bool IsDateline(string text)
        => TextValues.FindDates(text, _page.MonthFirst) is [var date] && text[(date.Index + date.Length)..].Trim().Length == 0 && DatelineRegex().IsMatch(text[..date.Index].TrimStart());

    /// <summary>Where a number stands that was found by the heading in a cell: in it, beside it or below it.</summary>
    private string Source(string number, TextCell heading)
        => _page.Rows.Skip(heading.Row).Take(4).SelectMany(r => r.Cells).FirstOrDefault(c => c.Text.Contains(number, StringComparison.Ordinal)) is { } cell ? _page.Where(cell) : _page.Where(heading);

    /// <summary>The code of the kind of document (UNTDID 1001). A pro forma invoice is none; a cancellation can be a correction or a credit note, so it is not sure.</summary>
    private static (string Code, Confidence Confidence) KindOf(string word)
    {
        bool Is(string pattern) => Regex.IsMatch(word, pattern, RegexOptions.IgnoreCase);
        return Is(@"pro\s*-?\s*forma") ? (string.Empty, Confidence.Low)
            : Is(@"storno") ? ("384", Confidence.Low)
            : Is(@"korr|corrected|rectificat|koryg") ? ("384", Confidence.Medium)
            : Is(@"gutschrift|credit|avoir|crédit|crédito|credito|abono|kredit|dobropis") ? ("381", Confidence.Medium)
            : Is(@"abschlag|teil|partial") ? ("326", Confidence.Medium)
            : Is(@"anzahlung|acompte") ? ("386", Confidence.Medium)
            : ("380", Confidence.Medium);
    }

    private void SetDate(string id, TextValues.FoundDate date, Confidence confidence, string source)
    {
        var ambiguous = date.Ambiguous && !_page.DateOrderKnown;
        _doc.Set(id, SemanticDocument.Format(date.Date), ambiguous ? Confidence.Low : confidence, source);
        if (ambiguous)
        {
            _messages.Add(new ExtractionMessage(MessageSeverity.Warning, "DATE-AMBIGUOUS", $"{SemanticCatalog.Describe(id)}: Tag und Monat sind nicht eindeutig ({source}).", Key: id));
        }
    }

    private bool TryDateAfter(Hit hit, out TextValues.FoundDate date)
    {
        date = default;
        if (TextValues.FindDates(hit.Text, _page.MonthFirst) is not [var first, ..] || first.Index > (hit.Beside ? 15 : 3))
        {
            return false;
        }

        date = first;
        return true;
    }

    private bool ReadLabelledDate(Regex label, string id, bool atStart = false)
    {
        foreach (var hit in After(label))
        {
            // "Rechnung Nr: 2026/0588 Datum: 30.11.2026": behind a number the colon makes it a label of its own.
            if ((!atStart || Starts(hit.Before) || hit.Colon && char.IsDigit(hit.Before[^1])) && TryDateAfter(hit, out var date))
            {
                SetDate(id, date, Confidence.Medium, hit.Source);
                return true;
            }
        }

        return false;
    }

    private void ReadInvoiceDate()
    {
        // The date that is named wins over the one behind the number; then "Datum:", then "Kiel, den 03.12.2026", at last a date that stands alone.
        var behindNumber = _doc.Value("BT-2");
        if (ReadLabelledDate(InvoiceDateLabel, "BT-2") || behindNumber is not null || ReadLabelledDate(PlainDateLabel, "BT-2", atStart: true))
        {
            return;
        }

        (TextValues.FoundDate Date, string Source)? alone = null;
        foreach (var cell in Rows.Where(r => r.Index < _firstItem).SelectMany(r => r.Cells))
        {
            if (TextValues.FindDates(cell.Text, _page.MonthFirst) is not [var date] || cell.Text[(date.Index + date.Length)..].Trim().Length > 0)
            {
                continue;
            }

            var before = cell.Text[..date.Index];
            if (DatelineRegex().IsMatch(before) && !PayWordRegex().IsMatch(before) && !DueLabel.IsMatch(before) && !DeliveryLabel.IsMatch(before) && (before.Contains(',', StringComparison.Ordinal) || Regex.IsMatch(before, @"\s(?:den|am|le)\s+$", RegexOptions.IgnoreCase)))
            {
                SetDate("BT-2", date, Confidence.Medium, _page.Where(cell));
                return;
            }

            // "du 27/11/2026" or only the date below "N° FA-000873". Below a number without its label the date has one as well, in the column beside it.
            if (BeforeDateRegex().IsMatch(before) && _doc.Get("BT-1") is { } number && _page.Next(cell, -1, _skip) is { } above && above.Text.EndsWith(number, StringComparison.Ordinal)
                && (before.Trim().Length > 0 || above.Text.Length > number.Length))
            {
                SetDate("BT-2", date, Confidence.Medium, _page.Where(cell));
                return;
            }

            // A date behind another cell has a label there, even when it is one that is not known ("Tax point").
            if (before.Trim().Length == 0 && cell.Index == 0)
            {
                alone ??= (date, _page.Where(cell));
            }
        }

        if (alone is { } a)
        {
            SetDate("BT-2", a.Date, Confidence.Low, a.Source);
        }
    }

    private static string ClauseAt(string text, int index)
    {
        var start = 0;
        foreach (Match m in ClauseRegex().Matches(text))
        {
            if (m.Index >= index)
            {
                return text[start..m.Index];
            }

            start = m.Index + m.Length;
        }

        return text[start..];
    }

    private void ReadDueDate()
    {
        foreach (var hit in After(DueLabel))
        {
            // "Zahlbar bis 08.12. mit 2 % Skonto": the date for early payment is not the date it is due.
            var at = hit.Row.Text.IndexOf(hit.Text, StringComparison.Ordinal);
            if (TryDateAfter(hit, out var date) && !(at >= 0 && EarlyRegex().IsMatch(ClauseAt(hit.Row.Text, at + date.Index))))
            {
                SetDate("BT-9", date, Confidence.Medium, hit.Source);
                return;
            }
        }

        foreach (var row in Rows)
        {
            foreach (var date in TextValues.FindDates(row.Text, _page.MonthFirst))
            {
                if (UntilRegex().IsMatch(row.Text[..date.Index]) && PayWordRegex().IsMatch(row.Text) && !EarlyRegex().IsMatch(ClauseAt(row.Text, date.Index)))
                {
                    SetDate("BT-9", date, Confidence.Medium, TextPage.Where(row));
                    return;
                }
            }
        }
    }

    private void ReadPeriod()
    {
        foreach (var hit in After(PeriodLabel))
        {
            if (TextValues.FindDates(hit.Text, _page.MonthFirst) is [var from, var to, ..] && from.Date <= to.Date && from.Index <= 12)
            {
                SetDate("BT-73", from, Confidence.Medium, hit.Source);
                SetDate("BT-74", to, Confidence.Medium, hit.Source);
                return;
            }
        }
    }

    private void ReadIdentifier(Regex label, string id, bool needsDigit = true)
    {
        foreach (var hit in After(label))
        {
            if (!hit.IsLabel)
            {
                continue;
            }

            if (TryNumber(hit.Text, out var number, out _))
            {
                _doc.Set(id, number, Confidence.Medium, hit.Source);
                return;
            }

            if (!needsDigit && hit.Beside && hit.Text.Trim() is { Length: > 1 and <= 40 } text && !text.Contains(':', StringComparison.Ordinal) && TextValues.FindDates(text, _page.MonthFirst).Count == 0)
            {
                _doc.Set(id, text, Confidence.Medium, hit.Source);
                return;
            }
        }
    }

    // ------------------------------------------------------------------------------------------------------------ ids, bank, contact

    private void ReadTaxIds()
    {
        var open = new List<(string Id, TextRow Row, bool Labelled)>();
        var known = new HashSet<string>(StringComparer.Ordinal);
        var byBlock = new List<(string Term, Confidence Party)>();
        foreach (var row in Rows)
        {
            foreach (var (index, _, id) in TextValues.FindVatIds(row.Text))
            {
                if (TextValues.IsValidIban(id) || Regex.IsMatch(row.Text[Math.Max(0, index - 12)..index], @"iban\W*$", RegexOptions.IgnoreCase))
                {
                    continue;
                }

                var cell = row.Cells.Last(c => c.Start <= index || c.Index == 0);
                var before = row.Text[cell.Start..Math.Max(cell.Start, index)];
                var level = before.Trim().Length > 0 ? Confidence.Medium : Confidence.Low;
                if (TextParties.OfBuyerRegex().IsMatch(before) || _parties.Belongs(_parties.Buyer, row, index))
                {
                    if (!_doc.Has("BT-48") && _doc.Get("BT-31") != id)
                    {
                        _doc.Set("BT-48", id, level, _page.Where(cell));
                        if (!TextParties.OfBuyerRegex().IsMatch(before))
                        {
                            byBlock.Add(("BT-48", _parties.BuyerConfidence));
                        }
                    }
                }
                else if (_parties.Belongs(_parties.Seller, row, index) && !_doc.Has("BT-31"))
                {
                    _doc.Set("BT-31", id, level, _page.Where(cell));
                    byBlock.Add(("BT-31", _parties.SellerConfidence));
                }
                else if (known.Add(id))
                {
                    open.Add((id, row, before.Any(char.IsLetter)));
                }
            }
        }

        // An id that no block claims is that of the sender, who has to print it. Of two different ones his is the one beside his bank and his register; the other one can only be the customer's.
        var confirmed = open.Any(o => o.Id == _doc.Get("BT-31"));
        open.RemoveAll(o => o.Id == _doc.Get("BT-31") || o.Id == _doc.Get("BT-48"));
        if (!_doc.Has("BT-31") && open.Count > 0)
        {
            var imprint = open.Count == 1 ? [] : open.Where(o => _parties.IsImprint(o.Row)).ToList();
            var own = imprint.Count == 1 ? imprint[0] : open[0];
            _doc.Set("BT-31", own.Id, open.Count == 1 && own.Labelled ? Confidence.Medium : Confidence.Low, TextPage.Where(own.Row));
            confirmed = open.Count == 1;
            if (imprint.Count == 1 && open.Count == 2 && !_doc.Has("BT-48"))
            {
                var other = open.First(o => o != own);
                _doc.Set("BT-48", other.Id, Confidence.Low, TextPage.Where(other.Row));
            }
        }

        // Whose id it is was decided by the block it stands in: it is not surer than whose block that is, unless the other id stands where only the sender's can.
        foreach (var (term, party) in byBlock.Where(b => b.Party == Confidence.Low && !confirmed))
        {
            _doc.Fields[term] = _doc.Fields[term] with { Confidence = party };
        }

        foreach (var hit in After(TaxNumberLabel))
        {
            if (hit.IsLabel && TryNumber(hit.Text, out var number, out _) && number.Count(char.IsDigit) >= 5 && !TextValues.LooksLikeVatId(TextValues.CompactId(number))
                && !TextValues.FindVatIds(hit.Text).Any(v => v.Index == 0) && !_parties.Belongs(_parties.Buyer, hit.Row, hit.Value.Start))
            {
                _doc.Set("BT-32", number, Confidence.Medium, hit.Source);
                break;
            }
        }
    }

    private void ReadBank(bool recognized)
    {
        foreach (var row in Rows)
        {
            foreach (var (index, iban) in TextValues.FindIbans(row.Text))
            {
                // "... von Ihrem Konto DE.. abgebucht": the account of the customer, not the one to pay to.
                var ofBuyer = DebitRegex().IsMatch(row.Text) && YourAccountRegex().IsMatch(row.Text) || _parties.Belongs(_parties.Buyer, row, index);
                var id = ofBuyer ? "BT-91" : "BT-84";
                if (!_doc.Has(id))
                {
                    _doc.Set(id, iban, Confidence.Medium, TextPage.Where(row) + " (Prüfziffer gültig)");
                }
            }
        }

        if (recognized && !_doc.Has("BT-84"))
        {
            foreach (var row in Rows)
            {
                if (TextValues.TryRepairIban(row.Text, out var iban, out var changed))
                {
                    _doc.Set("BT-84", iban, Confidence.Low, TextPage.Where(row) + $" (Lesefehler ersetzt: {changed}; danach stimmt die Prüfziffer)");
                    _messages.Add(new ExtractionMessage(MessageSeverity.Warning, "OCR-IBAN", $"In der IBAN wurden Lesefehler ersetzt ({changed}). Danach stimmt die Prüfziffer. Bitte mit dem Original vergleichen.", Key: "BT-84"));
                    break;
                }
            }
        }

        foreach (var hit in After(BicLabel))
        {
            if (BicRegex().Match(hit.Text.Trim()) is { Success: true } m && !_parties.Belongs(_parties.Buyer, hit.Row, hit.Value.Start))
            {
                _doc.Set("BT-86", TextValues.CompactId(m.Groups[1].Value), Confidence.Medium, hit.Source);
                break;
            }
        }

        foreach (var hit in After(HolderLabel))
        {
            if (hit.Beside && hit.Text.Trim() is { Length: > 2 and <= 70 } name && char.IsLetter(name[0]))
            {
                _doc.Set("BT-85", name, Confidence.Medium, hit.Source);
                break;
            }
        }

        // The payment means code (BT-81) is not written on a paper invoice. It is not guessed from the IBAN: a person sets it as a correction when needed.
    }

    private void ReadContact()
    {
        foreach (var hit in After(ContactLabel))
        {
            if (hit.Beside && hit.IsLabel && Regex.IsMatch(hit.Text.Trim(), @"^\p{Lu}[\p{L}.'’\-]*(?:\s[\p{L}.'’\-]+){1,4}$") && !_parties.Belongs(_parties.Buyer, hit.Row, hit.Value.Start))
            {
                _doc.Set("BT-41", hit.Text.Trim(), Confidence.Medium, hit.Source);
                break;
            }
        }

        foreach (var row in Rows)
        {
            if (TextValues.LabelledPhones(row.Text).FirstOrDefault(m => !_parties.Belongs(_parties.Buyer, row, m.Groups[1].Index)) is { } m)
            {
                _doc.Set("BT-42", m.Groups[1].Value.Trim(), Confidence.Medium, TextPage.Where(row));
                break;
            }
        }

        if (!_doc.Has("BT-42"))
        {
            foreach (var cell in Rows.SelectMany(r => r.Cells).Where(c => (_page.IsAmerican ? AmericanPhoneRegex() : FrenchPhoneRegex()).IsMatch(c.Text) && _parties.Belongs(_parties.Seller, _page.Rows[c.Row], c.Start)))
            {
                _doc.Set("BT-42", cell.Text, Confidence.Low, _page.Where(cell));
                break;
            }
        }

        var mails = Rows.SelectMany(r => EmailRegex().Matches(r.Text).Select(m => (Row: r, m.Index, m.Value))).Where(m => !_parties.Belongs(_parties.Buyer, m.Row, m.Index)).DistinctBy(m => m.Value.ToLowerInvariant()).ToList();
        if (mails.Count > 0)
        {
            var mail = mails.FirstOrDefault(m => _parties.Belongs(_parties.Seller, m.Row, m.Index));
            var one = mail.Value is not null || mails.Count == 1;
            mail = mail.Value is null ? mails[0] : mail;
            _doc.Set("BT-43", mail.Value, one ? Confidence.Medium : Confidence.Low, TextPage.Where(mail.Row));
        }
    }

    private void ReadTerms()
    {
        foreach (var hit in After(TermsLabel))
        {
            if (hit.Beside && hit.IsLabel && hit.Text.Trim() is { Length: > 3 } text && !(TextValues.FindDates(text, _page.MonthFirst) is [{ Index: 0 } date] && date.Length >= text.Length - 1) && Regex.IsMatch(text, @"^[\p{L}\d]") && !Regex.IsMatch(text, @"^(?:gelten|sind|siehe)\b", RegexOptions.IgnoreCase))
            {
                // "Pagamento a 60 giorni" is a sentence that begins with the word, "Pagamento: bonifico" a label.
                var sentence = !hit.Colon && char.IsLower(text[0]) && hit.Row.Cells.Count == 1 && Starts(hit.Before);
                _doc.Set("BT-20", sentence ? hit.Row.Text.Trim() : text, Confidence.Medium, hit.Source);
                return;
            }
        }

        foreach (var row in Rows)
        {
            var text = row.Text.Trim();
            if (row.Cells.Count > 1 || !PaymentSentenceRegex().IsMatch(text) || NoTermsRegex().IsMatch(text) || text.Length < 10 || HolderLabel.Match(text) is { Success: true } holder && holder.Index < PaymentSentenceRegex().Match(text).Index || TextValues.FindIbans(text).Any(i => i.Index == 0))
            {
                continue;
            }

            // "Fällig am 27.11.2026" is a date, no terms.
            if (DueLabel.Match(text) is { Success: true, Index: 0 } due && !due.Value.StartsWith("zahlbar", StringComparison.OrdinalIgnoreCase) && !due.Value.StartsWith("payment", StringComparison.OrdinalIgnoreCase)
                && TextValues.FindDates(text, _page.MonthFirst) is [var date] && text[(date.Index + date.Length)..].Trim(' ', '.').Length == 0 && date.Index <= due.Length + 2)
            {
                continue;
            }

            // The amount to pay is a sum, no sentence about it ("Noch zu zahlen 2.385,35").
            if (row.Numbers.Any(n => n.IsMoney) && !text.Contains(". ", StringComparison.Ordinal) && !text.EndsWith('.') && row.IsSum)
            {
                continue;
            }

            // The sentence can go on in the next row, and the next one can say what is taken off for early payment.
            var rows = new List<TextRow> { row };
            while (rows.Count < 4 && _page.Rows.ElementAtOrDefault(rows[^1].Index + 1) is { AfterGap: false, Cells.Count: 1 } next && !_skip(next.Index) && next.Text.Trim() is { } more
                   && (char.IsLower(more[0]) && !text.EndsWith('.') || (EarlyRegex().IsMatch(more) || PaymentSentenceRegex().IsMatch(more)) && !NoTermsRegex().IsMatch(more) && !next.Numbers.Any(n => n.IsMoney)))
            {
                rows.Add(next);
                text += " " + more;
            }

            _doc.Set("BT-20", text, Confidence.Medium, rows.Count == 1 ? TextPage.Where(row) : TextPage.Where(rows));
            return;
        }
    }

    // ------------------------------------------------------------------------------------------------------------ currency, raw fields

    [GeneratedRegex(@"(?<![\p{L}\d\-])(" + TextNumbers.CurrencyCodes + @")(?![\p{L}\d]|-\p{L})")]
    private static partial Regex CodeRegex();

    [GeneratedRegex(@"[€£$]|(?<!\p{L})(?:zł|Kč)(?!\p{L})")]
    private static partial Regex SignRegex();

    [GeneratedRegex(@"(?<!\p{L})(?:währung|currency|devise|moneda|valuta|waluta|měna|moeda)\s*:?\s*(?<c>" + TextNumbers.CurrencyCodes + @")(?!\p{L})", RegexOptions.IgnoreCase)]
    private static partial Regex NamedRegex();

    /// <summary>
    /// The currency stands beside amounts. Three capital letters elsewhere in the text ("CAD-Zeichnung") are none. <c>$</c> and <c>kr</c> are signs of several currencies:
    /// without other evidence they are unsure or left out.
    /// </summary>
    public static void ReadCurrency(TextPage page, SemanticDocument doc)
    {
        var votes = new Dictionary<string, (int Weight, TextRow Row, string Sign)>(StringComparer.Ordinal);
        void Vote(string sign, int weight, TextRow row)
        {
            var old = votes.GetValueOrDefault(sign);
            votes[sign] = (old.Weight + weight, old.Row ?? row, sign);
        }

        foreach (var row in page.Rows)
        {
            if (NamedRegex().Match(row.Text) is { Success: true } named)
            {
                Vote(named.Groups["c"].Value.ToUpperInvariant(), 20, row);
            }

            var sum = row is { IsSum: true, Label.Kind: SumKind.Gross or SumKind.Due or SumKind.Total or SumKind.Net };
            foreach (var n in row.Numbers.Where(n => n.Currency is not null && !n.IsPercent))
            {
                Vote(Sign(n.Currency!), sum ? 4 : 1, row);
            }

            // "Rechnungsbetrag in EUR   575,25" and "Betrag CHF" over a column.
            if (row.Numbers.All(n => n.Currency is null) && (sum || TextItems.IsHead(page, row.Index)))
            {
                if (CodeRegex().Match(row.Text) is { Success: true } code)
                {
                    Vote(code.Value, sum ? 4 : 3, row);
                }
                else if (SignRegex().Match(row.Text) is { Success: true } sign)
                {
                    Vote(Sign(sign.Value), sum ? 4 : 3, row); // "Price £"
                }
            }
        }

        if (votes.Count == 0)
        {
            return;
        }

        var best = votes.Values.OrderByDescending(v => v.Weight).First();
        var clear = votes.Count == 1 || best.Weight >= 2 * votes.Values.Where(v => v.Sign != best.Sign).Max(v => v.Weight);
        var (currency, confidence, note) = best.Sign switch
        {
            "$" => ("USD", page.IsAmerican ? Confidence.Medium : Confidence.Low, page.IsAmerican ? "Zeichen $ und eine Anschrift in den USA" : "Zeichen $ (mehrdeutig)"),
            "kr" => (Krone(page), Confidence.Low, "Zeichen kr, Land nach USt-IdNr. oder IBAN"),
            _ => (best.Sign, Confidence.Medium, (string?)null),
        };
        if (currency is not null)
        {
            doc.Set("BT-5", currency, clear ? confidence : Confidence.Low, TextPage.Where(best.Row) + (note is null ? string.Empty : $" ({note})"));
        }

        static string Sign(string written) => written.TrimEnd('.') switch
        {
            "€" => "EUR", "£" => "GBP", "zł" => "PLN", "Kč" => "CZK", "Ft" => "HUF", "Fr" or "SFr" => "CHF", "¥" => "JPY", "US$" => "USD", "C$" or "CA$" => "CAD", "A$" => "AUD", var other => other,
        };
    }

    /// <summary>Sweden, Norway and Denmark all write "kr": the country of the VAT id or of the account tells which.</summary>
    private static string? Krone(TextPage page)
    {
        var countries = page.Rows.SelectMany(r => TextValues.FindVatIds(r.Text).Select(v => v.Id[..2]).Concat(TextValues.FindIbans(r.Text).Select(i => i.Iban[..2])))
            .Select(c => c switch { "SE" => "SEK", "NO" => "NOK", "DK" => "DKK", _ => null }).OfType<string>().Distinct().ToList();
        return countries.Count == 1 ? countries[0] : null;
    }

    /// <summary>More fields than anybody can look through; the text of a form has some dozens.</summary>
    private const int MaxRawFields = 5000;

    /// <summary>Every "Label: Wert" becomes a raw field that a mapping can use, whether or not it is known.</summary>
    public static void ReadRaw(TextPage page, List<SourceField> raw)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in page.Rows)
        {
            foreach (var cell in row.Cells)
            {
                if (raw.Count == MaxRawFields)
                {
                    return;
                }

                if (LabelValueRegex().Match(cell.Text) is not { Success: true } m)
                {
                    continue;
                }

                var value = m.Groups[2].Success ? m.Groups[2].Value : row.Cells.ElementAtOrDefault(cell.Index + 1)?.Text;
                var label = Regex.Replace(m.Groups[1].Value.Trim(), @"\s+", " ");
                if (value is not null && label.Length >= 2 && seen.Add(TextInvoiceExtractor.RawPrefix + label))
                {
                    raw.Add(new SourceField(TextInvoiceExtractor.RawPrefix + label, value.Trim(), Confidence.Medium));
                }
            }
        }
    }
}
