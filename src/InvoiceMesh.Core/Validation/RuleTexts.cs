using System.Text.RegularExpressions;
using InvoiceMesh.Core.Semantics;

namespace InvoiceMesh.Core.Validation;

/// <summary>What a rule of a standard says, in a short German sentence, and the business term a person has to look at.</summary>
public sealed record RuleText(string? Term, string Text);

/// <summary>
/// The rules of EN 16931, XRechnung and Peppol in German. The official files explain them in the language of the standard, half of them in English; a person who has to put an invoice
/// right gets one sentence instead. The official sentence is the fallback for a rule that is not in the table.
/// </summary>
public static partial class RuleTexts
{
    /// <summary>Rule ids, the term, the sentence. "1x" stands for "may be there only once".</summary>
    private const string Table = """
        BR-01|BT-24|Die Spezifikationskennung (BT-24) fehlt.
        BR-02|BT-1|Die Rechnungsnummer (BT-1) fehlt.
        BR-03|BT-2|Das Rechnungsdatum (BT-2) fehlt.
        BR-04|BT-3|Die Rechnungsart (BT-3) fehlt.
        BR-05|BT-5|Die Währung (BT-5) fehlt.
        BR-06|BT-27|Der Name des Verkäufers (BT-27) fehlt.
        BR-07|BT-44|Der Name des Käufers (BT-44) fehlt.
        BR-08|BT-35|Die Anschrift des Verkäufers fehlt.
        BR-09|BT-40|Das Land des Verkäufers (BT-40) fehlt.
        BR-10|BT-50|Die Anschrift des Käufers fehlt.
        BR-11|BT-55|Das Land des Käufers (BT-55) fehlt.
        BR-12|BT-106|Die Summe der Positionen (BT-106) fehlt.
        BR-13|BT-109|Der Gesamtbetrag ohne USt (BT-109) fehlt.
        BR-14|BT-112|Der Gesamtbetrag mit USt (BT-112) fehlt.
        BR-15|BT-115|Der Zahlbetrag (BT-115) fehlt.
        BR-16|BG-25|Die Rechnung hat keine Position.
        BR-17|BT-59|Der Name des Zahlungsempfängers (BT-59) fehlt oder ist der des Verkäufers.
        BR-18|BT-62|Der Name des Steuervertreters (BT-62) fehlt.
        BR-19|BT-64|Die Anschrift des Steuervertreters fehlt.
        BR-20|BT-69|Das Land des Steuervertreters (BT-69) fehlt.
        BR-21|BT-126|Die Positionsnummer (BT-126) fehlt.
        BR-22|BT-129|Die Menge (BT-129) fehlt.
        BR-23|BT-130|Die Mengeneinheit (BT-130) fehlt.
        BR-24|BT-131|Der Nettobetrag (BT-131) fehlt.
        BR-25|BT-153|Die Bezeichnung (BT-153) fehlt.
        BR-26|BT-146|Der Nettopreis (BT-146) fehlt.
        BR-27|BT-146|Der Nettopreis (BT-146) darf nicht negativ sein.
        BR-28|BT-148|Der Bruttopreis (BT-148) darf nicht negativ sein.
        BR-29|BT-74|Das Ende des Abrechnungszeitraums (BT-74) liegt vor seinem Beginn (BT-73).
        BR-30|BT-135|Das Ende des Zeitraums (BT-135) liegt vor seinem Beginn (BT-134).
        BR-31|BT-92|Der Betrag (BT-92) fehlt.
        BR-32|BT-95|Die Steuerkategorie (BT-95) fehlt.
        BR-33 BR-CO-21|BT-97|Der Grund (BT-97) fehlt.
        BR-36|BT-99|Der Betrag (BT-99) fehlt.
        BR-37|BT-102|Die Steuerkategorie (BT-102) fehlt.
        BR-38 BR-CO-22|BT-104|Der Grund (BT-104) fehlt.
        BR-41|BT-136|Der Betrag (BT-136) fehlt.
        BR-42 BR-CO-23|BT-139|Der Grund (BT-139) fehlt.
        BR-43|BT-141|Der Betrag (BT-141) fehlt.
        BR-44 BR-CO-24|BT-144|Der Grund (BT-144) fehlt.
        BR-45|BT-116|Die Bemessungsgrundlage (BT-116) fehlt.
        BR-46|BT-117|Der Steuerbetrag (BT-117) fehlt.
        BR-47|BT-118|Die Steuerkategorie (BT-118) fehlt.
        BR-48 BR-DE-14|BT-119|Der Steuersatz (BT-119) fehlt.
        BR-49|BT-81|Die Zahlungsart (BT-81) fehlt.
        BR-50 BR-61 BR-DE-23-a|BT-84|Zur Überweisung fehlt das Konto (BT-84).
        BR-51|BT-87|Von der Kartennummer (BT-87) dürfen höchstens die ersten sechs und die letzten vier Ziffern in der Rechnung stehen.
        BR-52|BT-122|Die Kennung der Anlage (BT-122) fehlt.
        BR-53|BT-111|Die Umsatzsteuer in der Abrechnungswährung (BT-111) fehlt.
        BR-54|BT-161|Zu einer Artikeleigenschaft gehören Name (BT-160) und Wert (BT-161).
        BR-55 UBL-SR-07|BT-25|Die Nummer der vorausgegangenen Rechnung (BT-25) fehlt.
        BR-56|BT-63|Die USt-IdNr. des Steuervertreters (BT-63) fehlt.
        BR-57|BT-80|Das Land der Lieferanschrift (BT-80) fehlt.
        BR-62|BT-34-scheme|Zur elektronischen Adresse des Verkäufers (BT-34) fehlt ihre Art, etwa EM für E-Mail.
        BR-63|BT-49-scheme|Zur elektronischen Adresse des Käufers (BT-49) fehlt ihre Art, etwa EM für E-Mail.
        BR-64|BT-157-scheme|Zur Artikelkennung (BT-157) fehlt ihre Art, etwa 0160 für GTIN.
        BR-65|BT-158-scheme|Zur Klassifizierung (BT-158) fehlt ihr Schema.
        BR-CO-03|BT-8|Datum der Steuerfälligkeit (BT-7) und Code dafür (BT-8) schließen einander aus.
        BR-CO-04|BT-151|Die Steuerkategorie (BT-151) fehlt.
        BR-CO-05|BT-98|Grund (BT-97) und Code (BT-98) müssen dasselbe sagen.
        BR-CO-06|BT-105|Grund (BT-104) und Code (BT-105) müssen dasselbe sagen.
        BR-CO-07|BT-140|Grund (BT-139) und Code (BT-140) müssen dasselbe sagen.
        BR-CO-08|BT-145|Grund (BT-144) und Code (BT-145) müssen dasselbe sagen.
        BR-CO-09|BT-31|Eine USt-IdNr. beginnt nicht mit einem Ländercode, etwa DE.
        BR-CO-10|BT-106|Die Summe der Positionen (BT-106) stimmt nicht mit den Positionen überein.
        BR-CO-11|BT-107|Die Summe der Nachlässe (BT-107) stimmt nicht mit den Nachlässen überein.
        BR-CO-12|BT-108|Die Summe der Zuschläge (BT-108) stimmt nicht mit den Zuschlägen überein.
        BR-CO-13|BT-109|Der Gesamtbetrag ohne USt (BT-109) passt nicht zu Positionen, Nachlässen und Zuschlägen.
        BR-CO-14|BT-110|Die Umsatzsteuer (BT-110) stimmt nicht mit der Steueraufschlüsselung überein.
        BR-CO-15|BT-112|Der Gesamtbetrag mit USt (BT-112) ist nicht die Summe aus Nettobetrag (BT-109) und Umsatzsteuer (BT-110).
        BR-CO-16 BR-DEX-09|BT-115|Der Zahlbetrag (BT-115) passt nicht zu Gesamtbetrag, Anzahlung und Rundung.
        BR-CO-17|BT-117|Der Steuerbetrag (BT-117) ist nicht Bemessungsgrundlage mal Steuersatz.
        BR-CO-18|BG-23|Die Steueraufschlüsselung fehlt.
        BR-CO-19|BT-73|Zum Abrechnungszeitraum fehlen Beginn (BT-73) und Ende (BT-74).
        BR-CO-20|BT-134|Zum Zeitraum der Position fehlen Beginn (BT-134) und Ende (BT-135).
        BR-CO-25|BT-9|Es fehlen Fälligkeit (BT-9) oder Zahlungsbedingungen (BT-20).
        BR-CO-26|BT-31|Der Verkäufer braucht eine USt-IdNr. (BT-31), eine Registernummer (BT-30) oder eine Kennung (BT-29).
        BR-CL-01|BT-3|Die Rechnungsart (BT-3) ist kein zulässiger Code.
        BR-CL-03|BT-5|Eine Währung an einem Betrag ist kein gültiger Code.
        BR-CL-04|BT-5|Die Währung (BT-5) ist kein gültiger Code, etwa EUR.
        BR-CL-05|BT-6|Die Abrechnungswährung der Umsatzsteuer (BT-6) ist kein gültiger Code, etwa EUR.
        BR-CL-06|BT-8|Der Code der Steuerfälligkeit (BT-8) ist nicht zulässig.
        BR-CL-07||Die Art der Kennung ist kein zulässiger Code.
        BR-CL-08|BT-22|Der Betreff einer Bemerkung ist kein zulässiger Code.
        BR-CL-10 BR-CL-11 BR-CL-21 BR-CL-26 BR-DEX-04 BR-DEX-05 BR-DEX-06 BR-DEX-08||Die Art der Kennung steht nicht auf der Liste ISO 6523, etwa 0088 für GLN.
        BR-CL-13 BR-TMP-CVD-01|BT-158-scheme|Das Schema der Klassifizierung (BT-158) ist nicht zulässig.
        BR-CL-14||Das Land ist kein gültiger Code, etwa DE.
        BR-CL-15|BT-159|Das Ursprungsland (BT-159) ist kein gültiger Code, etwa DE.
        BR-CL-16|BT-81|Die Zahlungsart (BT-81) ist kein zulässiger Code.
        BR-CL-17 BR-CL-18||Die Steuerkategorie ist kein zulässiger Code, etwa S.
        BR-CL-19||Der Grund des Nachlasses ist kein zulässiger Code.
        BR-CL-20||Der Grund des Zuschlags ist kein zulässiger Code.
        BR-CL-22|BT-121|Der Code des Befreiungsgrundes (BT-121) ist nicht zulässig.
        BR-CL-23|BT-130|Die Mengeneinheit (BT-130) ist kein zulässiger Code, etwa H87 für Stück.
        BR-CL-24 BR-DEX-01|BT-125-mime|Die Art der Anlage ist nicht zulässig; erlaubt sind PDF, PNG, JPEG, CSV, Excel und OpenDocument.
        BR-CL-25 BR-DEX-07||Die Art der elektronischen Adresse ist kein zulässiger Code, etwa EM.
        BR-B-01|BG-23|Split Payment gibt es nur zwischen italienischen Firmen.
        BR-B-02|BG-23|Split Payment (B) und Normalsatz (S) dürfen nicht in einer Rechnung stehen.
        BR-DE-1|BT-81|Eine XRechnung braucht eine Zahlungsart (BT-81).
        BR-DE-2|BT-41|Eine XRechnung braucht einen Ansprechpartner des Verkäufers.
        BR-DE-3|BT-37|Eine XRechnung braucht den Ort des Verkäufers (BT-37).
        BR-DE-4|BT-38|Eine XRechnung braucht die Postleitzahl des Verkäufers (BT-38).
        BR-DE-5|BT-41|Eine XRechnung braucht den Namen des Ansprechpartners (BT-41).
        BR-DE-6|BT-42|Eine XRechnung braucht die Telefonnummer des Ansprechpartners (BT-42).
        BR-DE-7|BT-43|Eine XRechnung braucht die E-Mail-Adresse des Ansprechpartners (BT-43).
        BR-DE-8|BT-52|Eine XRechnung braucht den Ort des Käufers (BT-52).
        BR-DE-9|BT-53|Eine XRechnung braucht die Postleitzahl des Käufers (BT-53).
        BR-DE-10|BT-77|Zur Lieferanschrift fehlt der Ort (BT-77).
        BR-DE-11|BT-78|Zur Lieferanschrift fehlt die Postleitzahl (BT-78).
        BR-DE-15|BT-10|Eine XRechnung braucht eine Käuferreferenz (BT-10), bei Behörden die Leitweg-ID.
        BR-DE-16|BT-31|Der Verkäufer braucht eine USt-IdNr. (BT-31) oder eine Steuernummer (BT-32).
        BR-DE-17|BT-3|Diese Rechnungsart (BT-3) soll in einer XRechnung nicht stehen.
        BR-DE-18|BT-20|Das Skonto in den Zahlungsbedingungen (BT-20) hat nicht die Form der XRechnung, etwa #SKONTO#TAGE=14#PROZENT=2.00#.
        BR-DE-19|BT-84|Das Konto (BT-84) ist keine gültige IBAN.
        BR-DE-20|BT-91|Das belastete Konto (BT-91) ist keine gültige IBAN.
        BR-DE-21|BT-24|Die Spezifikationskennung (BT-24) ist nicht die der XRechnung.
        BR-DE-22|BT-125|Zwei Anlagen haben denselben Dateinamen (BT-125).
        BR-DE-23-b|BT-81|Bei einer Überweisung dürfen keine Angaben zu Karte oder Lastschrift stehen.
        BR-DE-24-a|BT-87|Zur Kartenzahlung fehlen die Angaben zur Karte (BT-87).
        BR-DE-24-b|BT-81|Bei Kartenzahlung dürfen keine Angaben zu Überweisung oder Lastschrift stehen.
        BR-DE-25-a|BT-89|Zur Lastschrift fehlen die Angaben zum Mandat (BT-89).
        BR-DE-25-b|BT-81|Bei einer Lastschrift dürfen keine Angaben zu Überweisung oder Karte stehen.
        BR-DE-26|BT-25|Eine Korrekturrechnung sollte die vorausgegangene Rechnung (BT-25) nennen.
        BR-DE-27|BT-42|Die Telefonnummer (BT-42) sollte mindestens drei Ziffern haben.
        BR-DE-28|BT-43|Die E-Mail-Adresse (BT-43) sieht nicht richtig aus.
        BR-DE-30|BT-90|Zur Lastschrift fehlt die Gläubiger-Identifikationsnummer (BT-90).
        BR-DE-31|BT-91|Zur Lastschrift fehlt das belastete Konto (BT-91).
        BR-DE-TMP-32|BT-72|Lieferdatum (BT-72) oder Abrechnungszeitraum fehlt.
        BR-TMP-2|BT-124|Der Link zur Anlage (BT-124) ist keine vollständige Adresse.
        BR-TMP-3|BT-149|Die Basismenge (BT-149) ist bei Brutto- und Nettopreis verschieden.
        BR-TMP-4|BT-123|1x
        BR-TMP-5|BT-125|1x
        BR-TMP-6 PEPPOL-EN16931-F001||Ein Datum hat nicht die Form JJJJ-MM-TT.
        BR-TMP-7 CII-DT-097||Ein Datum hat nicht die Form JJJJMMTT.
        BR-DEX-02|BT-131|Der Nettobetrag (BT-131) ist nicht die Summe der Unterpositionen.
        BR-DEX-03|BT-151|Zur Unterposition fehlt die Steuerkategorie (BT-151).
        BR-DEX-10|BT-DEX-001|Die Art der Fremdforderung (BT-DEX-001) fehlt.
        BR-DEX-11|BT-DEX-002|Der Betrag der Fremdforderung (BT-DEX-002) fehlt.
        BR-DEX-12|BT-DEX-003|Die Beschreibung der Fremdforderung (BT-DEX-003) fehlt.
        BR-DEX-13|BT-DEX-002|Ein Betrag darf höchstens zwei Nachkommastellen haben.
        BR-DEX-14|BT-DEX-002|Die Fremdforderung steht nicht in der Währung der Rechnung.
        BR-DEX-15|BG-25|Unterpositionen gibt es in einer XRechnung im Format CII nicht.
        BR-DE-CVD-01|BT-12|Die Vertragsnummer (BT-12) fehlt.
        BR-DE-CVD-02|BT-17|Die Vergabenummer (BT-17) fehlt.
        BR-DE-CVD-03|BG-25|Keine Position nennt ein sauberes Fahrzeug.
        BR-DE-CVD-04|BT-158|Die Fahrzeugkategorie (BT-158) ist nicht zulässig.
        BR-DE-CVD-05|BT-161|Der Wert zu „cva“ (BT-161) ist nicht zulässig.
        BR-DE-CVD-06-a BR-DE-CVD-06-b|BT-158|Fahrzeugkategorie und „cva“ gehören zusammen in eine Position.
        PEPPOL-EN16931-R001|BT-23|Der Geschäftsprozess (BT-23) fehlt.
        PEPPOL-EN16931-R005|BT-6|Die Abrechnungswährung der Umsatzsteuer (BT-6) darf nicht die Währung der Rechnung sein.
        PEPPOL-EN16931-R008||Ein Feld ist leer.
        PEPPOL-EN16931-R010|BT-49|Die elektronische Adresse des Käufers (BT-49) fehlt.
        PEPPOL-EN16931-R020|BT-34|Die elektronische Adresse des Verkäufers (BT-34) fehlt.
        PEPPOL-EN16931-R040||Der Betrag ist nicht Grundbetrag mal Prozentsatz.
        PEPPOL-EN16931-R041||Zum Prozentsatz fehlt der Grundbetrag.
        PEPPOL-EN16931-R042||Zum Grundbetrag fehlt der Prozentsatz.
        PEPPOL-EN16931-R043 PEPPOL-EN16931-R043-1 PEPPOL-EN16931-R043-2 CII-SR-463||Es ist nicht erkennbar, ob das ein Nachlass oder ein Zuschlag ist.
        PEPPOL-EN16931-R044|BT-147|Ein Zuschlag auf den Preis ist nicht erlaubt.
        PEPPOL-EN16931-R046|BT-146|Der Nettopreis (BT-146) ist nicht Bruttopreis minus Nachlass.
        PEPPOL-EN16931-R053|BT-110|Die Umsatzsteuer (BT-110) fehlt oder steht mehrfach in der Rechnung.
        PEPPOL-EN16931-R054|BT-111|Die Umsatzsteuer in der Abrechnungswährung (BT-111) passt nicht zur Abrechnungswährung (BT-6).
        PEPPOL-EN16931-R055|BT-111|Die beiden Beträge der Umsatzsteuer (BT-110 und BT-111) haben verschiedene Vorzeichen.
        PEPPOL-EN16931-R061|BT-89|Zur Lastschrift fehlt die Mandatsreferenz (BT-89).
        PEPPOL-EN16931-R101||Ein Verweis ist nur auf ein abgerechnetes Objekt erlaubt.
        PEPPOL-EN16931-R110|BT-134|Der Zeitraum der Position beginnt vor dem der Rechnung.
        PEPPOL-EN16931-R111|BT-135|Der Zeitraum der Position endet nach dem der Rechnung.
        PEPPOL-EN16931-R120|BT-131|Der Nettobetrag (BT-131) ist nicht Menge mal Preis.
        PEPPOL-EN16931-R121|BT-149|Die Basismenge (BT-149) muss größer als 0 sein.
        PEPPOL-EN16931-R130|BT-150|Die Einheit der Basismenge (BT-150) ist nicht die der Menge.
        UBL-SR-01|BT-12|1x
        UBL-SR-02|BT-15|1x
        UBL-SR-03|BT-16|1x
        UBL-SR-04|BT-18|1x
        UBL-SR-05|BT-20|1x
        UBL-SR-06|BT-25|1x
        UBL-SR-08|BT-73|Der Abrechnungszeitraum darf nur einmal vorkommen.
        UBL-SR-09|BT-27|1x
        UBL-SR-10|BT-28|1x
        UBL-SR-11|BT-30|1x
        UBL-SR-12|BT-31|1x
        UBL-SR-13|BT-32|1x
        UBL-SR-14|BT-33|1x
        UBL-SR-15|BT-44|1x
        UBL-SR-16|BT-46|1x
        UBL-SR-17|BT-47|1x
        UBL-SR-18|BT-48|1x
        UBL-SR-19|BT-59|1x
        UBL-SR-20|BT-60|1x
        UBL-SR-21|BT-61|1x
        UBL-SR-22|BT-62|1x
        UBL-SR-23|BT-63|1x
        UBL-SR-24|BT-72|Die Lieferung darf nur einmal vorkommen.
        UBL-SR-25|BT-70|1x
        UBL-SR-26 UBL-SR-44 CII-SR-469|BT-83|1x
        UBL-SR-27 UBL-SR-46 CII-SR-468|BT-82|1x
        UBL-SR-28|BT-89|1x
        UBL-SR-29|BT-90|1x
        UBL-SR-30|BT-97|1x
        UBL-SR-31|BT-104|1x
        UBL-SR-32|BT-120|1x
        UBL-SR-33|BT-123|1x
        UBL-SR-34|BT-127|1x
        UBL-SR-35|BT-132|1x
        UBL-SR-36|BT-134|Der Zeitraum der Position darf nur einmal vorkommen.
        UBL-SR-37|BT-147|1x
        UBL-SR-39|BT-11|1x
        UBL-SR-40|BT-45|1x
        UBL-SR-42|BT-31|Der Verkäufer darf höchstens eine USt-IdNr. (BT-31) und eine Steuernummer (BT-32) haben.
        UBL-SR-43||Eine Kennungsart darf nur bei einem abgerechneten Objekt stehen.
        UBL-SR-45|BT-9|1x
        UBL-SR-47 CII-SR-467|BT-81|Alle Zahlungswege müssen dieselbe Zahlungsart (BT-81) haben.
        UBL-SR-48|BT-151|Eine Position braucht genau eine Steuerkategorie (BT-151).
        UBL-SR-49 CII-SR-461|BT-7|1x
        UBL-SR-50|BT-154|1x
        UBL-SR-51||Eine Anschrift darf höchstens drei Zeilen haben.
        UBL-SR-52|BT-128|1x
        UBL-SR-53||Zu einer Steuerangabe fehlt die USt-IdNr.
        UBL-SR-54|BT-87|1x
        UBL-SR-55|BT-89|1x
        UBL-SR-56|BT-17|1x
        UBL-DT-01||Ein Betrag darf höchstens zwei Nachkommastellen haben.
        UBL-DT-06|BT-125-mime|Zur Anlage fehlt ihre Art.
        UBL-DT-07|BT-125|Zur Anlage fehlt der Dateiname (BT-125).
        UBL-CR-666 UBL-CR-673|BT-18|Eine Anlage und ein abgerechnetes Objekt dürfen nicht in einem Eintrag stehen.
        CII-SR-009 CII-SR-010|BT-24|Die Spezifikationskennung (BT-24) fehlt oder steht mehrfach in der Rechnung.
        CII-SR-014||Der Typ fehlt oder steht mehrfach.
        CII-SR-046||Zu einer Kennung fehlt ihre Art.
        CII-SR-119|BT-147|Auf den Preis ist nur ein Nachlass erlaubt.
        CII-SR-449|BT-71|Der Lieferort darf nur eine Kennung (BT-71) haben.
        CII-SR-450|BT-46|Der Käufer darf nur eine Kennung (BT-46) haben.
        CII-SR-451|BT-60|Der Zahlungsempfänger darf nur eine Kennung (BT-60) haben.
        CII-SR-452|BT-20|Die Zahlungsbedingungen dürfen nur einmal vorkommen.
        CII-SR-453|BT-20|1x
        CII-SR-454|BT-151|Eine Position braucht genau eine Steuerkategorie (BT-151).
        CII-SR-465|BT-41|1x
        CII-SR-466|BT-56|1x
        CII-SR-474|BT-128|1x
        CII-SR-475|BT-123|Mehr als eine Anlage hat eine Beschreibung (BT-123).
        CII-SR-476|BT-125|Mehr als eine Anlage enthält eine Datei (BT-125).
        CII-DT-037||Die Steuerart ist nicht Umsatzsteuer („VAT“).
        CII-SR-455|BT-41|Der Ansprechpartner des Verkäufers darf nur einmal vorkommen.
        CII-SR-456|BT-56|Der Ansprechpartner des Käufers darf nur einmal vorkommen.
        CII-SR-459|BT-34|1x
        CII-SR-460|BT-49|1x
        CII-SR-462|BT-8|1x
        CII-SR-470|BT-84|Zum Konto (BT-84) darf nur eine Nummer angegeben sein, die IBAN oder eine andere.
        CII-SR-471||Die Steuerkategorie fehlt.
        CII-SR-472||Der Steuersatz fehlt.
        """;

    /// <summary>The terms of the rules BR-DEC-nn, all of which say that an amount has at most two decimals.</summary>
    private const string Decimals = "01=BT-92 02=BT-93 05=BT-99 06=BT-100 09=BT-106 10=BT-107 11=BT-108 12=BT-109 13=BT-110 14=BT-112 15=BT-111 16=BT-113 17=BT-114 18=BT-115 19=BT-116 20=BT-117 23=BT-131 24=BT-136 25=BT-137 27=BT-141 28=BT-142";

    private static readonly Dictionary<string, string> Categories = new()
    {
        ["S"] = "Normalsatz", ["Z"] = "Nullsatz", ["E"] = "Steuerbefreiung", ["AE"] = "Umkehr der Steuerschuld", ["IC"] = "innergemeinschaftlicher Lieferung", ["G"] = "Ausfuhr",
        ["O"] = "nicht steuerbarem Umsatz", ["AF"] = "IGIC (Kanaren)", ["AG"] = "IPSI (Ceuta, Melilla)",
    };

    private static readonly Dictionary<string, RuleText> Texts = Read();

    [GeneratedRegex(@"^BR-(S|Z|E|AE|IC|G|O|AF|AG)-(\d{2})$")]
    private static partial Regex CategoryRule();

    [GeneratedRegex(@"^(?:A UBL (?:invoice|credit note) (?:should|shall) not include (?:the |an? )?(?<name>.+?)|(?<name>.+?) ?(?:should not be present|shall not be used))\.?$")]
    private static partial Regex Unknown();

    [GeneratedRegex(@"^(?<name>.+?) (?:must exist exactly once|(?:shall|should) (?:occur|exist) (?:at most|maximum) once.*?)\.?$")]
    private static partial Regex Once();

    [GeneratedRegex(@"^\s*\[[^\]]+\]\s*-?\s*")]
    private static partial Regex Prefix();

    /// <summary>The sentence of a rule.</summary>
    /// <param name="official">The sentence of the official file, for a rule without one here.</param>
    public static RuleText Of(string id, string official)
    {
        if (Texts.TryGetValue(id, out var text))
        {
            return text;
        }

        if (CategoryRule().Match(id) is { Success: true } rule && OfCategory(rule.Groups[1].Value, rule.Groups[2].Value) is { } category)
        {
            return category;
        }

        var sentence = Prefix().Replace(official, "").Trim();
        return Unknown().Match(sentence) is { Success: true } unknown ? new RuleText(null, $"Das Feld „{unknown.Groups["name"].Value}“ ist in einer E-Rechnung nicht vorgesehen.")
            : Once().Match(sentence) is { Success: true } once ? new RuleText(null, $"Das Feld „{once.Groups["name"].Value}“ darf nur einmal vorkommen.")
            : new RuleText(null, sentence.Length > 0 ? sentence : $"Die Regel {id} ist nicht erfüllt.");
    }

    /// <summary>The rules every VAT category has under the same number: what holds for the standard rate, for the exemptions and for what is not subject to VAT.</summary>
    private static RuleText? OfCategory(string category, string number)
    {
        var name = Categories[category];
        var isTaxed = category is "S" or "AF" or "AG";
        var needsBuyer = category is "AE" or "IC";
        string Rate(string term) => category == "O" ? $"Bei {name} darf kein Steuersatz ({term}) stehen."
            : category == "S" ? $"Bei {name} muss der Steuersatz ({term}) größer als 0 sein."
            : isTaxed ? $"Bei {name} darf der Steuersatz ({term}) nicht negativ sein."
            : $"Bei {name} muss der Steuersatz ({term}) 0 sein.";
        return number switch
        {
            "01" => new RuleText("BG-23", $"Die Steueraufschlüsselung passt bei {name} nicht zu den Positionen."),
            "02" or "03" or "04" when category == "O" => new RuleText("BT-31", $"Bei {name} darf keine USt-IdNr. in der Rechnung stehen."),
            "02" or "03" or "04" when needsBuyer => new RuleText("BT-48", $"Bei {name} braucht die Rechnung die USt-IdNr. von Verkäufer (BT-31) und Käufer (BT-48)."),
            "02" or "03" or "04" => new RuleText("BT-31", $"Bei {name} braucht der Verkäufer eine USt-IdNr. (BT-31){(category == "G" ? "" : " oder Steuernummer (BT-32)")}."),
            "05" => new RuleText("BT-152", Rate("BT-152")),
            "06" => new RuleText("BT-96", Rate("BT-96")),
            "07" => new RuleText("BT-103", Rate("BT-103")),
            "08" => new RuleText("BT-116", $"Die Bemessungsgrundlage (BT-116) passt bei {name} nicht zu Positionen, Nachlässen und Zuschlägen."),
            "09" => new RuleText("BT-117", isTaxed ? "Der Steuerbetrag (BT-117) ist nicht Bemessungsgrundlage mal Steuersatz." : $"Bei {name} muss der Steuerbetrag (BT-117) 0 sein."),
            "10" => isTaxed || category == "Z" ? new RuleText("BT-120", $"Bei {name} darf kein Befreiungsgrund (BT-120) stehen.") : new RuleText("BT-120", $"Bei {name} fehlt der Befreiungsgrund (BT-120)."),
            "11" when category == "IC" => new RuleText("BT-72", $"Bei {name} fehlt das Lieferdatum (BT-72) oder der Abrechnungszeitraum."),
            "12" when category == "IC" => new RuleText("BT-80", $"Bei {name} fehlt das Land der Lieferanschrift (BT-80)."),
            "11" or "12" or "13" or "14" => new RuleText("BG-23", $"Neben {name} darf keine andere Steuerkategorie in der Rechnung stehen."),
            _ => null,
        };
    }

    private static Dictionary<string, RuleText> Read()
    {
        var texts = new Dictionary<string, RuleText>(StringComparer.Ordinal);
        foreach (var line in Table.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split('|');
            var term = parts[1].Length == 0 ? null : parts[1];
            var text = parts[2] == "1x" ? $"„{SemanticCatalog.LabelOf(term!)}“ ({term}) darf nur einmal vorkommen." : parts[2];
            foreach (var id in parts[0].Split(' '))
            {
                texts.Add(id, new RuleText(term, text));
            }
        }

        foreach (var pair in Decimals.Split(' ').Select(p => p.Split('=')))
        {
            texts.Add("BR-DEC-" + pair[0], new RuleText(pair[1], $"Der Betrag ({pair[1]}) darf höchstens zwei Nachkommastellen haben."));
        }

        return texts;
    }
}
