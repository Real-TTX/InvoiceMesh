using System.Globalization;

namespace InvoiceMesh.Core.Semantics;

/// <summary>
/// The codes of the standard in words: an invoice says "HUR", "AE" or "58", a person reads "Stunden", "Steuerschuld beim Empfänger" or "SEPA-Überweisung". A code that is not in these
/// lists has no name here and is shown as it is; nothing is guessed.
/// </summary>
public static class CodeNames
{
    /// <summary>The kinds of invoice of UNCL 1001 that occur in practice.</summary>
    public static readonly IReadOnlyList<(string Code, string Name)> InvoiceTypes =
    [
        ("380", "Rechnung"), ("381", "Gutschrift"), ("384", "Korrekturrechnung"), ("389", "Selbst ausgestellte Rechnung"), ("326", "Teilrechnung"), ("386", "Anzahlungsrechnung"),
        ("875", "Bau: Abschlagsrechnung"), ("876", "Bau: Teilschlussrechnung"), ("877", "Bau: Schlussrechnung"), ("261", "Gutschrift im Gutschriftverfahren"), ("751", "Rechnung nur zur Buchung"),
    ];

    /// <summary>The VAT categories of UNCL 5305 that EN 16931 allows.</summary>
    public static readonly IReadOnlyList<(string Code, string Name)> VatCategories =
    [
        ("S", "Steuerpflichtig"), ("Z", "Nullsatz"), ("E", "Steuerbefreit"), ("AE", "Steuerschuld beim Empfänger"), ("K", "Innergemeinschaftliche Lieferung"), ("G", "Ausfuhr"), ("O", "Nicht steuerbar"),
        ("L", "Kanarische Inseln (IGIC)"), ("M", "Ceuta und Melilla (IPSI)"),
    ];

    /// <summary>What an electronic address is: the kinds that occur in Germany.</summary>
    public static readonly IReadOnlyList<(string Code, string Name)> AddressKinds = [("EM", "E-Mail"), ("0204", "Leitweg-ID"), ("0088", "GLN"), ("9930", "USt-IdNr. (Deutschland)")];

    /// <summary>The means of payment of UNCL 4461 that occur in practice.</summary>
    public static readonly IReadOnlyList<(string Code, string Name)> PaymentMeans =
    [
        ("58", "SEPA-Überweisung"), ("30", "Überweisung"), ("59", "SEPA-Lastschrift"), ("49", "Lastschrift"), ("48", "Karte"), ("54", "Kreditkarte"), ("55", "Debitkarte"), ("10", "Bar"), ("20", "Scheck"), ("42", "Zahlung auf ein Bankkonto"),
        ("57", "Dauerauftrag"), ("68", "Online-Zahlung"), ("97", "Verrechnung"), ("1", "Nicht festgelegt"),
    ];

    /// <summary>The units of UN/ECE recommendation 20 and 21 that occur in practice.</summary>
    public static readonly IReadOnlyList<(string Code, string Name)> Units =
    [
        ("C62", "Stück"), ("H87", "Stück"), ("EA", "Stück"), ("XPP", "Stück"), ("NAR", "Artikel"), ("HUR", "Std."), ("MIN", "Min."), ("SEC", "Sek."), ("DAY", "Tage"), ("WEE", "Wochen"), ("MON", "Monate"), ("ANN", "Jahre"),
        ("KGM", "kg"), ("GRM", "g"), ("TNE", "t"), ("MTR", "m"), ("CMT", "cm"), ("MMT", "mm"), ("KMT", "km"), ("LM", "lfm"), ("MTK", "m²"), ("MTQ", "m³"), ("LTR", "l"), ("MLT", "ml"), ("HLT", "hl"), ("KWH", "kWh"),
        ("SET", "Satz"), ("PR", "Paar"), ("LS", "pauschal"), ("E48", "Leistungseinheit"), ("XBX", "Karton"), ("XPK", "Paket"), ("XPX", "Palette"), ("XCT", "Karton"), ("P1", "%"),
    ];

    /// <summary>Why there is an allowance: the codes of UNCL 5189 that EN 16931 allows, all of them.</summary>
    public static readonly IReadOnlyList<(string Code, string Name)> AllowanceReasons =
    [
        ("95", "Rabatt"), ("100", "Sonderrabatt"), ("64", "Sondervereinbarung"), ("105", "Jahresumsatz"), ("104", "Standardnachlass"), ("103", "Zeitlich begrenzter Nachlass"), ("102", "Langfristiger Festpreis"),
        ("41", "Bonus für vorzeitige Fertigstellung"), ("42", "Anderer Bonus"), ("60", "Herstellerrabatt"), ("62", "Militärangehörige"), ("63", "Arbeitsunfall"), ("65", "Produktionsfehler"), ("66", "Neueröffnung"),
        ("67", "Musterrabatt"), ("68", "Auslaufware"), ("70", "Incoterm-Nachlass"), ("71", "Umsatzschwelle"), ("88", "Materialzuschlag oder -abzug"),
    ];

    /// <summary>The reasons for a charge of UNCL 7161 that occur in practice.</summary>
    public static readonly IReadOnlyList<(string Code, string Name)> ChargeReasons =
    [
        ("FC", "Fracht"), ("PC", "Verpackung"), ("ABL", "Zusätzliche Verpackung"), ("ADT", "Abholung"), ("SH", "Sonderbehandlung"), ("LA", "Etikettierung"), ("FI", "Finanzierung"), ("AA", "Werbung"), ("ADR", "Andere Leistungen"),
    ];

    /// <summary>When the VAT becomes due (UNCL 2005, as UBL writes it).</summary>
    public static readonly IReadOnlyList<(string Code, string Name)> TaxPoints = [("3", "Rechnungsdatum"), ("35", "Lieferdatum"), ("432", "Zahlungsdatum")];

    /// <summary>The lists a value of this term is chosen from (null: it is typed).</summary>
    public static IReadOnlyList<(string Code, string Name)>? ChoicesOf(string id) => id switch
    {
        "BT-3" => InvoiceTypes,
        "BT-81" => PaymentMeans,
        "BT-8" => TaxPoints,
        "BT-130" or "BT-150" => Units,
        "BT-98" or "BT-140" => AllowanceReasons,
        "BT-105" or "BT-145" => ChargeReasons,
        "BT-95" or "BT-102" or "BT-118" or "BT-151" => VatCategories,
        "BT-34-scheme" or "BT-49-scheme" => AddressKinds,
        _ => null,
    };

    /// <summary>The name of a code, or null.</summary>
    public static string? Of(string id, string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return null;
        }

        if (id is "BT-40" or "BT-55" or "BT-69" or "BT-80" or "BT-159")
        {
            return Country(code);
        }

        return ChoicesOf(id)?.FirstOrDefault(c => string.Equals(c.Code, code, StringComparison.OrdinalIgnoreCase)).Name;
    }

    /// <summary>The unit in words, or the code itself.</summary>
    public static string Unit(string? code) => Of("BT-130", code) ?? code ?? "";

    private static string? Country(string code)
    {
        if (code.Length != 2 || !code.All(char.IsAsciiLetter))
        {
            return null;
        }

        try
        {
            // The culture decides the language of the name; the app formats invariantly, so it is set for this one call.
            var before = CultureInfo.CurrentUICulture;
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("de-DE");
            try
            {
                var name = new RegionInfo(code.ToUpperInvariant()).DisplayName;
                return string.Equals(name, code, StringComparison.OrdinalIgnoreCase) ? null : name;
            }
            finally
            {
                CultureInfo.CurrentUICulture = before;
            }
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
