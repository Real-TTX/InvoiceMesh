using System.Globalization;
using InvoiceMesh.Core.Semantics;

namespace InvoiceMesh.Core.Extraction;

/// <summary>
/// Reads the business terms out of the text of an invoice: the text layer of a PDF, or what text recognition made of a scan. It knows the words of the invoices of Europe and
/// the United States, but it decides by evidence: a label right before a value, the column a value stands in, and above all the arithmetic (quantity × price = amount, the
/// lines add up to the net amount, net + VAT = gross). It only takes what it finds: every value names the line it came from; nothing is computed or filled in to make the
/// invoice look complete (the one exception is the number of a line, BT-126, which is counted when none is printed and marked as such). When the evidence contradicts itself
/// a value is left out or marked.
/// <para><see cref="Confidence.Medium"/>: a label stands right before the value, or the arithmetic confirms it. <see cref="Confidence.Low"/>: guessed from its shape or place, or
/// contradicted. <see cref="Confidence.High"/> is left to structured data: text can always be misread.</para>
/// Every "Label: Wert" also becomes a raw field (<c>text:Label</c>) that a mapping can use.
/// </summary>
public static class TextInvoiceExtractor
{
    public const string RawPrefix = "text:";

    public sealed record Result(SemanticDocument Semantic, List<SourceField> RawFields, List<ExtractionMessage> Messages);

    /// <summary>Reads a text. <paramref name="ocrConfidence"/> (0 to 100) says that it comes from text recognition; that of a poor scan lowers every value to <see cref="Confidence.Low"/>.</summary>
    public static Result Extract(string text, double? ocrConfidence = null)
    {
        var page = TextPage.Of(text);
        var doc = new SemanticDocument();
        var raw = new List<SourceField>();
        var messages = new List<ExtractionMessage>();
        TextHead.ReadRaw(page, raw);
        TextHead.ReadCurrency(page, doc);

        // The lines first: what stands in the table is no date, no number and no sum of the invoice. Then the sums, which can confirm the lines.
        var totals = new TextSums(page, doc);
        var items = TextItems.Read(page, totals.All());
        var sums = totals.Read(items.Rows, items.LastRow, items.Sum);
        var confirmed = items.Sum is { } sum && sums.Confirms(sum);
        var gross = !confirmed && sums.HasTax && items.Sum is { } total && total == sums.Gross;
        items.Write(doc, confirmed, gross);
        TextSums.CompleteBreakdown(doc);

        var sumRows = page.Rows.Where(r => r.IsSum).Select(r => r.Index).ToHashSet();
        var parties = TextParties.Read(page, i => items.Rows.Contains(i) || sumRows.Contains(i));
        parties.Write(doc);
        new TextHead(page, doc, messages, parties, items.Rows.Contains, items.FirstRow).Read(ocrConfidence);
        Report(items, confirmed, gross, messages);
        if (page.LeftOut.Count > 0)
        {
            messages.Add(new ExtractionMessage(MessageSeverity.Warning, "TEXT-LIMIT", $"Nicht ausgewertet sind {string.Join("; ", page.LeftOut)}. Prüfe, ob dort Angaben der Rechnung stehen."));
        }

        if (ocrConfidence is { } c && c < 70)
        {
            messages.Add(new ExtractionMessage(MessageSeverity.Warning, "OCR-QUALITY", $"Die Texterkennung war unsicher (mittlere Konfidenz {c.ToString("0", CultureInfo.InvariantCulture)} %). Alle Werte sind als unsicher markiert."));
            Lower(doc);
        }

        if (doc.Fields.Count == 0)
        {
            messages.Add(new ExtractionMessage(MessageSeverity.Error, "TEXT-NOTHING", "Im Text wurden keine Rechnungsangaben gefunden."));
        }
        else
        {
            messages.Add(new ExtractionMessage(MessageSeverity.Info, "TEXT-HEURISTIC",
                "Die Werte wurden aus dem Text gelesen, nicht aus strukturierten Daten. Unsicher erkannte Werte sind markiert und sollten geprüft werden."));
        }

        return new Result(doc, raw, messages);
    }

    private static void Report(TextItems items, bool confirmed, bool gross, List<ExtractionMessage> messages)
    {
        if (items.Count == 0)
        {
            messages.Add(new ExtractionMessage(MessageSeverity.Warning, "TEXT-NO-LINES", items.HasHead
                ? "Unter dem Kopf der Positionstabelle wurden keine Positionen erkannt."
                : "Im Text wurde keine Positionstabelle erkannt; die Positionen fehlen."));
            return;
        }

        var count = items.Count == 1 ? "1 Position wurde" : $"{items.Count} Positionen wurden";
        messages.Add(confirmed
            ? new ExtractionMessage(MessageSeverity.Info, "TEXT-LINES", $"{count} aus dem Text gelesen. Zusammen ergeben sie die Summe der Rechnung.")
            : gross
                ? new ExtractionMessage(MessageSeverity.Warning, "TEXT-LINES", $"{count} aus dem Text gelesen. Die Beträge enthalten die Umsatzsteuer; bitte die Nettobeträge eintragen.")
                : new ExtractionMessage(MessageSeverity.Warning, "TEXT-LINES", $"{count} aus dem Text gelesen. Die Summe ist nicht bestätigt; bitte Mengen, Preise und Beträge prüfen."));
    }

    /// <summary>The code of UN/ECE Recommendation 20 for a unit written in words; null when the word is not clear.</summary>
    public static string? UnitCode(string? unit) => (unit ?? string.Empty).Trim().TrimEnd('.').ToLowerInvariant() switch
    {
        "stk" or "st" or "stck" or "stück" or "pc" or "pcs" or "piece" or "pieces" or "x" or "pièce" or "pièces" or "pz" or "pezzi" or "uds" or "ud" or "stuks" or "szt" or "ks" or "ea" => "H87",
        "h" or "std" or "stunde" or "stunden" or "hour" or "hours" or "hrs" or "heure" or "heures" or "ore" or "ora" or "horas" or "uur" or "tim" or "timmar" or "timer" or "godz" or "hod" => "HUR",
        "min" or "minuten" or "minutes" => "MIN",
        "tag" or "tage" or "day" or "days" or "jour" or "jours" or "giorni" or "días" or "dagen" => "DAY",
        "woche" or "wochen" or "week" or "weeks" => "WEE",
        "monat" or "monate" or "month" or "months" or "mois" => "MON",
        "g" => "GRM",
        "kg" => "KGM",
        "t" or "to" or "tonne" or "tonnen" => "TNE",
        "m" or "lfm" or "lfdm" or "meter" => "MTR",
        "km" => "KMT",
        "cm" => "CMT",
        "mm" => "MMT",
        "qm" or "m²" or "m2" => "MTK",
        "cbm" or "m³" or "m3" => "MTQ",
        "l" or "ltr" or "liter" or "litre" or "litres" => "LTR",
        "kwh" => "KWH",
        "psch" or "pausch" or "pauschal" or "pauschale" or "forfait" => "LS",
        "karton" or "kartons" or "ktn" or "carton" or "cartons" => "XCT",
        "fl" or "flasche" or "flaschen" or "bottle" or "bottles" => "XBO",
        "paar" or "pair" or "pairs" => "PR",
        "satz" or "set" or "sets" => "SET",
        "pal" or "palette" or "paletten" => "XPX",
        "rolle" or "rollen" => "XRO",
        "sack" or "säcke" => "XSA",
        "pkt" or "paket" or "pakete" or "packung" => "XPK",
        _ => null,
    };

    private static void Lower(SemanticDocument doc)
    {
        foreach (var fields in doc.Groups.Values.SelectMany(g => g).Select(i => i.Fields).Prepend(doc.Fields))
        {
            foreach (var key in fields.Keys.ToList())
            {
                fields[key] = fields[key] with { Confidence = Confidence.Low };
            }
        }
    }
}
