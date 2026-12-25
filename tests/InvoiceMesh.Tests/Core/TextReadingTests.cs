using InvoiceMesh.Core.Extraction;
using InvoiceMesh.Core.Formats;
using InvoiceMesh.Core.Semantics;
using InvoiceMesh.Core.Validation;

namespace InvoiceMesh.Tests.Core;

/// <summary>What the reader of plain text once got wrong, each in the smallest text that shows it. Whole invoices are in <see cref="TextCorpusTests"/>.</summary>
public class TextReadingTests
{
    private const string Head = "Birkental Elektro GmbH\nGewerbepark 9\n22113 Oststeinbek\nUSt-IdNr. DE123456789\n\nBackstube Wendt AG\nHolstenstraße 88\n24103 Kiel\n\nRechnungsnummer: RE-7001\nRechnungsdatum: 03.12.2026\n\n";

    private const string Sums = "Nettobetrag   1.000,00 €\n19 % MwSt.   190,00 €\nGesamtbetrag   1.190,00 €\n";

    private static SemanticDocument Read(string text, double? ocr = null) => TextInvoiceExtractor.Extract(text, ocr).Semantic;

    private static void Is(SemanticDocument d, string id, string? value, Confidence confidence = Confidence.Medium)
    {
        Assert.Equal((id, value), (id, d.Get(id)));
        Assert.True(value is null || d.Value(id)!.Confidence == confidence, $"{id}: {d.Value(id)?.Confidence} ({d.Value(id)?.Source})");
    }

    // ------------------------------------------------------------------------------------------------------------ totals

    [Theory]
    [InlineData("Bitte überweisen Sie den Gesamtbetrag bis zum 17.12.2026.")]
    [InlineData("Der Rechnungsbetrag ist fällig am 17.12.2026.")]
    [InlineData("Der Gesamtbetrag wird am 28.12.2026 abgebucht.")]
    [InlineData("Der Gesamtbetrag von 1.190,00 € ist bis zum 17.12.2026 zu zahlen.")]
    [InlineData("Bitte überweisen Sie den Gesamtbetrag bis zum 17.12.")]
    public void A_date_in_a_closing_sentence_is_no_amount(string sentence)
    {
        var d = Read(Head + Sums + "\n" + sentence);

        Is(d, "BT-112", "1190");
        Is(d, "BT-115", "1190");
    }

    [Theory]
    [InlineData(" ")]
    [InlineData("\u00A0")]
    [InlineData("\u202F")]
    public void A_space_between_thousands_belongs_to_the_amount(string space)
    {
        var d = Read($"FACTURE\n\nDésignation   Qté   P.U. HT   Montant HT\nMeuble sur mesure   2   1{space}400,00   2{space}800,00\n\nTotal HT   2{space}800,00 €\nTVA 20 %   560,00 €\nTotal TTC   3{space}360,00 €");

        Is(d, "BT-109", "2800");
        Is(d, "BT-112", "3360");
        var line = Assert.Single(d.Items(SemanticCatalog.Lines));
        Assert.Equal(("2", "1400", "2800"), (line.Get("BT-129"), line.Get("BT-146"), line.Get("BT-131")));
    }

    [Fact]
    public void A_quantity_before_a_price_is_not_taken_for_thousands()
    {
        var line = Assert.Single(Read("Bezeichnung Menge Einzelpreis Betrag\nStuhl 2 400,00 800,00\n\nNettobetrag 800,00 €").Items(SemanticCatalog.Lines));

        Assert.Equal(("Stuhl", "2", "400", "800"), (line.Get("BT-153"), line.Get("BT-129"), line.Get("BT-146"), line.Get("BT-131")));
    }

    [Theory]
    [InlineData("Nettobetrag   1.000,00 €\nGesamtbetrag   1.190,00 € (inkl. 19 % MwSt.: 190,00 €)")]
    [InlineData("Nettobetrag   1.000,00 €\n19 % MwSt.   190,00 €\nGesamtbetrag inkl. 19 % MwSt.   1.190,00 €")]
    [InlineData("Nettobetrag   1.000,00 €\n19 % MwSt.   190,00 €\nGesamt   1.190,00 €\n\n2 % Skonto bei Zahlung in 8 Tagen (Zahlbetrag 1.166,20 €)")]
    [InlineData("Summe   1.000,00 €\nMwSt. 19 %   190,00 €\nSumme   1.190,00 €")]
    [InlineData("      Netto   MwSt.   Brutto\nGesamtbetrag   1.000,00   190,00   1.190,00")]
    public void Net_and_VAT_and_gross_are_told_apart_by_what_adds_up(string sums)
    {
        var d = Read(Head + sums);

        Is(d, "BT-109", "1000");
        Is(d, "BT-110", "190");
        Is(d, "BT-112", "1190");
        Is(d, "BT-115", "1190");
        Assert.True(d.Items(SemanticCatalog.VatBreakdown).Count <= 1);
    }

    [Theory]
    [InlineData("Anzahlung   -500,00 €\nZu zahlender Betrag   690,00 €")]
    [InlineData("abzgl. geleisteter Abschlag   500,00 €\nRestbetrag   690,00 €")]
    [InlineData("Amount paid   500,00 €\nBalance due   690,00 €")]
    public void What_was_paid_before_is_no_total(string paid)
    {
        var d = Read(Head + Sums + paid);

        Is(d, "BT-112", "1190");
        Is(d, "BT-113", "500");
        Is(d, "BT-115", "690");
    }

    [Fact]
    public void Several_VAT_rates_are_added_and_an_article_about_VAT_is_not()
    {
        var d = Read(Head + "Pos   Bezeichnung   Menge   Einzelpreis   Betrag\n1   Handbuch Umsatzsteuer   8   100,00   800,00\n2   Brötchen   100   2,00   200,00\n\nNettobetrag   1.000,00 €\n19 % MwSt.   152,00 €\n7 % MwSt.   14,00 €\nGesamtbetrag   1.166,00 €");

        Is(d, "BT-110", "166");
        Is(d, "BT-112", "1166");
        Assert.Equal(["19", "7"], d.Items(SemanticCatalog.VatBreakdown).Select(i => i.Get("BT-119")));
        Assert.Equal(["Handbuch Umsatzsteuer", "Brötchen"], d.Items(SemanticCatalog.Lines).Select(i => i.Get("BT-153")));
    }

    [Fact]
    public void Totals_that_contradict_each_other_are_marked()
    {
        var d = Read(Head + "Nettobetrag   1.000,00 €\n19 % MwSt.   190,00 €\nGesamtbetrag   1.250,00 €");

        Is(d, "BT-112", "1250", Confidence.Low);
        Is(d, "BT-109", "1000", Confidence.Low);
    }

    [Theory]
    [InlineData("650,- €", "650")]
    [InlineData("650,-- €", "650")]
    [InlineData("650 €", "650")]
    [InlineData("1.650,– €", "1650")]
    public void An_amount_without_cents_is_read(string written, string value)
    {
        var d = Read(Head + $"Gartenpflege pauschal   {written}\n\nGesamtbetrag   {written}\n\nKein Ausweis von Umsatzsteuer nach § 19 UStG.");

        Is(d, "BT-112", value);
        Assert.Equal(value, Assert.Single(d.Items(SemanticCatalog.Lines)).Get("BT-131"));
    }

    [Fact]
    public void Tax_that_the_customer_holds_back_is_no_part_of_the_total()
    {
        var d = Read("Factura 2026/019\n\nBase imponible   800,00 €\nIVA (21 %)   168,00 €\nRetención IRPF (15 %)   -120,00 €\nTotal   848,00 €");

        Is(d, "BT-112", null);
        Is(d, "BT-115", "848");
    }

    // ------------------------------------------------------------------------------------------------------------ number, kind, dates

    [Theory]
    [InlineData("Kunden-Nr.   Datum   Rechnungs-Nr.\nK-5512   03.12.2026   NK-6900")]
    [InlineData("Rechnungsnummer   Kundennummer   Rechnungsdatum\nNK-6900   K-5512   03.12.2026")]
    [InlineData("Rechnung NK-6900\nKiel, den 03.12.2026")]
    [InlineData("Rechnung Nr. NK-6900 vom 03.12.2026")]
    [InlineData("INVOICE\nInvoice No: NK-6900\nInvoice date: 03-Dec-2026")]
    public void The_number_and_the_date_are_found_in_common_heads(string head)
    {
        var d = Read(head + "\n\n" + Sums);

        Is(d, "BT-1", "NK-6900");
        Is(d, "BT-2", "2026-12-03");
    }

    [Theory]
    [InlineData("Rechnung 2026-0815", "2026-0815")]
    [InlineData("Rechnungsnummer: 2026 / 0815", "2026 / 0815")]
    [InlineData("Rechnungsnummer: NK 2026", "NK 2026")]
    [InlineData("Rechnungsnummer   9912 3345 78", "9912 3345 78")]
    public void A_number_is_not_cut(string line, string number) => Is(Read(line + "\n\n" + Sums), "BT-1", number);

    [Theory]
    [InlineData("Gutschrift Nr.: GS-31\nzur Rechnung Nr. NK-6900 vom 01.10.2026")]
    [InlineData("GUTSCHRIFT\nGutschriftsnummer: GS-31\nzur Rechnung Nr. NK-6900 vom 01.10.2026")]
    public void The_invoice_that_a_credit_note_corrects_is_not_its_number(string head)
    {
        var d = Read(head + "\n\n" + Sums);

        Is(d, "BT-1", "GS-31");
        Is(d, "BT-3", "381");
        Is(d, "BT-25", "NK-6900");
        Is(d, "BT-26", "2026-10-01");
    }

    [Theory]
    [InlineData("Facture\n\nNous vous remercions d’avoir choisi notre atelier.")]
    [InlineData("Facture\n\nVous pouvez avoir une copie sur demande.")]
    [InlineData("Rechnung\n\nEine Gutschrift über das Leergut folgt separat.")]
    public void A_sentence_does_not_make_an_invoice_a_credit_note(string text) => Is(Read(text + "\n\n" + Sums), "BT-3", "380");

    [Fact]
    public void A_date_that_can_be_read_in_two_ways_is_marked()
    {
        Is(Read("Invoice No: 7\nInvoice date: 03/04/2026\nBill to: Alpine Trading\n\nAmount due   10.00\n\nThank you for your payment."), "BT-2", "2026-04-03", Confidence.Low);
        Is(Read("Invoice No: 7\nInvoice date: 03/04/2026\nDue date: 25/04/2026\n\nTotal   10.00 GBP"), "BT-2", "2026-04-03");
    }

    [Fact]
    public void The_day_of_early_payment_is_not_the_day_it_is_due()
        => Is(Read(Head + Sums + "2 % Skonto bei Zahlung bis 11.12.2026, netto bis 02.01.2027"), "BT-9", "2027-01-02");

    [Fact]
    public void The_terms_of_payment_go_on_in_the_next_row()
    {
        var d = Read(Head + Sums + "\nBitte überweisen Sie den Betrag bis zum 22.12.2026 auf das unten\ngenannte Konto.\nBei Zahlung innerhalb von 7 Tagen gewähren wir 2 % Skonto.\nVielen Dank für Ihren Auftrag!");

        Is(d, "BT-20", "Bitte überweisen Sie den Betrag bis zum 22.12.2026 auf das unten genannte Konto. Bei Zahlung innerhalb von 7 Tagen gewähren wir 2 % Skonto.");
        Assert.Equal("Text Zeile 17, Zeile 18, Zeile 19", d.Value("BT-20")!.Source);
        Is(d, "BT-9", "2026-12-22");
    }

    // ------------------------------------------------------------------------------------------------------------ parties

    [Fact]
    public void The_address_window_holds_the_customer_and_the_foot_the_sender()
    {
        var d = Read("Birkental Elektro GmbH · Gewerbepark 9 · 22113 Oststeinbek\n\nLindhof Verwaltung AG         Rechnungsnummer: RE-7\nAm Park 4                     Datum: 03.12.2026\n24103 Kiel\n\n" + Sums
                     + "\nBirkental Elektro GmbH   IBAN DE02 1203 0000 0000 2020 51   USt-IdNr. DE123456789");

        Is(d, "BT-27", "Birkental Elektro GmbH");
        Is(d, "BT-37", "Oststeinbek");
        Is(d, "BT-44", "Lindhof Verwaltung AG");
        Is(d, "BT-50", "Am Park 4");
        Is(d, "BT-52", "Kiel");
        Is(d, "BT-31", "DE123456789");
    }

    [Fact]
    public void A_label_whose_space_was_lost_by_the_OCR_is_still_a_label()
    {
        var d = Read("Cascade Bike Works LLC\n77 Dock Road\nPortland, OR 97210\n\nBILLTO   SHIPTO\nGreen Valley Schools   Green Valley Middle School\n900 Elm Street   12 Oak Ave\nSalem, OR 97301   Salem, OR 97302\n\nInvoice #: CB-5521\nTotal   $100.00", 90);

        Assert.Equal(("Cascade Bike Works LLC", "Green Valley Schools", "900 Elm Street"), (d.Get("BT-27"), d.Get("BT-44"), d.Get("BT-50")));
    }

    [Fact]
    public void Two_blocks_side_by_side_are_two_parties()
    {
        var d = Read("Backstube Wendt AG            Nordlicht Kälte GmbH\nHolstenstraße 88              Eisweg 2\n24103 Kiel                    24768 Rendsburg\n                              Tel. 04331 555010\n                              USt-IdNr. DE123456789\n\nRechnung Nr. 12\n\n" + Sums);

        Assert.Equal("Nordlicht Kälte GmbH", d.Get("BT-27"));
        Assert.Equal("Rendsburg", d.Get("BT-37"));
        Assert.Equal("Backstube Wendt AG", d.Get("BT-44"));
        Assert.Equal("Kiel", d.Get("BT-52"));
    }

    [Fact]
    public void The_VAT_id_in_the_block_of_the_customer_is_his()
    {
        var d = Read("Harbour Tools Ltd\n4 Quay Road\nHull HU1 1AA\n\nBill to:\nAtelier Boisclair SARL\n14 rue des Ébénistes\n69003 Lyon\nVAT No. FR32123456789\n\nInvoice No: 9\n\nNet total   100.00 GBP\nVAT 0%   0.00 GBP\nTotal   100.00 GBP\n\nVAT Reg No: GB123456789");

        Is(d, "BT-31", "GB123456789");
        Is(d, "BT-48", "FR32123456789");
        Is(d, "BT-44", "Atelier Boisclair SARL");
    }

    [Fact]
    public void Two_addresses_without_any_evidence_stay_unsure()
    {
        var d = Read("Hofladen Sonnenacker\nAm Feldrain 2\n29227 Celle\n\nHotel Heidekrug\nHeerstraße 40\n29223 Celle\n\nRechnung 12\n\n" + Sums);

        Is(d, "BT-27", "Hofladen Sonnenacker", Confidence.Low);
        Is(d, "BT-44", "Hotel Heidekrug", Confidence.Low);
    }

    // ------------------------------------------------------------------------------------------------------------ lines

    [Theory]
    [InlineData("Pos   Bezeichnung   Menge   Einzelpreis   Betrag\n1   Schraube M4   1.500 Stk   0,10   150,00", "Schraube M4", "1500", "0.1", "150")]
    [InlineData("Pos   Bezeichnung   Menge   Einzelpreis   Betrag\n1   Schraube M4   2000   0,125   250,00", "Schraube M4", "2000", "0.125", "250")]
    [InlineData("Pos   Bezeichnung   Menge   Einzelpreis   Betrag\n1   Ökostrom   4000 kWh   0,2500   1.000,00", "Ökostrom", "4000", "0.25", "1000")]
    [InlineData("Description   Qty   Unit price   Total\nTorque wrench 40-200 Nm   4   £312.50   £1,250.00", "Torque wrench 40-200 Nm", "4", "312.5", "1250")]
    [InlineData("Menge   Artikel   Preis   Betrag\n3   Tablet Modell 15   200,00   600,00", "Tablet Modell 15", "3", "200", "600")]
    [InlineData("Pos   Bezeichnung   Menge   Einzelpreis   Rabatt   Betrag\n1   Lampe   10   50,00   10 %   450,00", "Lampe", "10", "50", "450")]
    [InlineData("Pos   Bezeichnung   Menge   Einzelpreis   Betrag\n1   Beratung am 03.11.2026   2 Std   90,00   180,00", "Beratung am 03.11.2026", "2", "90", "180")]
    public void Quantity_and_price_come_from_the_column_and_prove_the_amount(string table, string name, string quantity, string price, string amount)
    {
        var line = Assert.Single(Read(Head + table).Items(SemanticCatalog.Lines));

        Assert.Equal((name, quantity, price, amount), (line.Get("BT-153"), line.Get("BT-129"), line.Get("BT-146"), line.Get("BT-131")));
        Assert.All(new[] { "BT-153", "BT-129", "BT-146", "BT-131" }, id => Assert.Equal(Confidence.Medium, line.Fields[id].Confidence));
        Assert.Null(line.Get("BT-152")); // a discount is no VAT rate
    }

    [Fact]
    public void Carried_sums_and_the_head_of_the_next_page_are_no_lines()
    {
        const string head = "Pos   Bezeichnung   Menge   Einzelpreis   Betrag\n";
        var d = Read(Head + head + "1   Netto-Marker   2   10,00   20,00\n     für Whiteboards\nÜbertrag   20,00\n\nSeite 2 von 2\n" + head + "Übertrag   20,00\n2   Stift   3   1,00   3,00\nZwischensumme   23,00\n3   Block   1   7,00   7,00\n\nNettobetrag   30,00");

        Assert.Equal(["Netto-Marker", "Stift", "Block"], d.Items(SemanticCatalog.Lines).Select(l => l.Get("BT-153")));
        Assert.Equal("für Whiteboards", d.Items(SemanticCatalog.Lines)[0].Get("BT-154"));
        Is(d, "BT-109", "30");
    }

    [Fact]
    public void Lines_that_do_not_add_up_are_marked_and_said()
    {
        var r = TextInvoiceExtractor.Extract(Head + "Pos   Bezeichnung   Betrag\n1   Montage   100,00\n2   Material   50,00\n\nNettobetrag   175,00 €");

        Assert.All(r.Semantic.Items(SemanticCatalog.Lines), l => Assert.Equal(Confidence.Low, l.Fields["BT-131"].Confidence));
        Assert.Contains(r.Messages, m => m is { Code: "TEXT-LINES", Severity: MessageSeverity.Warning });
    }

    [Fact]
    public void Amounts_with_VAT_in_them_are_no_net_amounts()
    {
        var r = TextInvoiceExtractor.Extract(Head + "Artikel   Menge   Preis   Summe\nLeselampe   2   23,80   47,60\n\nGesamtbetrag   47,60 €\nenthaltene MwSt. 19 %   7,60 €");

        Assert.Equal(Confidence.Low, Assert.Single(r.Semantic.Items(SemanticCatalog.Lines)).Fields["BT-131"].Confidence);
        Assert.Contains(r.Messages, m => m.Code == "TEXT-LINES" && m.Text.Contains("enthalten die Umsatzsteuer", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(" €")]
    [InlineData("")]
    public void Thousands_are_not_split_into_a_quantity_that_the_paper_does_not_show(string currency)
    {
        // The OCR lost the quantity 2. "400 × 2 = 800" is right, but it is made of the halves of two amounts.
        var d = Read($"Référence   Désignation   Qté   P.U. HT   Total HT\nTB-240   Table en chêne   1 400,00{currency}   2 800,00{currency}\nCH-01   Chaise   12   128,50{currency}   1 542,00{currency}\n\nTotal HT : 4 342,00 €");

        var lines = d.Items(SemanticCatalog.Lines);
        Assert.Equal([(null, "2800"), ("12", "1542")], lines.Select(l => (l.Get("BT-129"), l.Get("BT-131"))));
        Assert.True(lines[0].Get("BT-146") is null or "1400");
    }

    [Fact]
    public void A_description_over_several_rows_names_all_of_them()
    {
        var line = Assert.Single(Read("Pos.   Beschreibung   Menge   Einzelpreis   Gesamt\n1   Wartung der Kühlanlage   1   480,00   480,00\n    einschließlich Dichtheitsprüfung nach\n    Vorschrift und Protokoll\n\nSumme netto   480,00").Items(SemanticCatalog.Lines));

        Assert.Equal(("Wartung der Kühlanlage", "einschließlich Dichtheitsprüfung nach Vorschrift und Protokoll"), (line.Get("BT-153"), line.Get("BT-154")));
        Assert.Equal("Text Zeile 3, Zeile 4", line.Fields["BT-154"].Source);
    }

    [Fact]
    public void An_article_code_has_a_column_of_its_own()
    {
        var lines = Read("Référence   Désignation   Qté   P.U. HT   Total HT\nCH-01   Chaise   2   100,00   200,00\nLIV   Livraison   1   50,00   50,00").Items(SemanticCatalog.Lines);

        Assert.Equal([("CH-01", "Chaise"), ("LIV", "Livraison")], lines.Select(l => (l.Get("BT-155"), l.Get("BT-153"))));
    }

    [Theory]
    [InlineData("230,00", 1)]
    [InlineData("80,00", 0)] // net × rate does not give this, so the rate of the lines says nothing about it
    public void A_rate_that_stands_only_in_the_lines_is_the_breakdown_when_it_gives_the_VAT(string vat, int count)
    {
        var d = Read($"Lp.   Nazwa   Ilość   Cena netto   Wartość netto   VAT\n1   Stół   2   400,00   800,00   23%\n2   Krzesło   1   200,00   200,00   23%\n\nRazem netto   1 000,00 zł\nVAT   {vat} zł");

        var breakdown = d.Items(SemanticCatalog.VatBreakdown);
        Assert.Equal(count, breakdown.Count);
        Assert.All(breakdown, b => Assert.Equal(("23", "1000", "230"), (b.Get("BT-119"), b.Get("BT-116"), b.Get("BT-117"))));
    }

    // ------------------------------------------------------------------------------------------------------------ currency, bank, contact

    [Fact]
    public void Three_letters_in_the_text_are_no_currency()
        => Is(Read(Head + "Pos   Bezeichnung   Menge   Einzelpreis   Betrag\n1   CAD-Zeichnung Kühlraum   1   100,00 €   100,00 €\n\nNettobetrag   100,00 €"), "BT-5", "EUR");

    [Theory]
    [InlineData("Do zapłaty   1 230,00 zł", "PLN", Confidence.Medium)]
    [InlineData("Celkem k úhradě   1 230,00 Kč", "CZK", Confidence.Medium)]
    [InlineData("Rechnungsbetrag   Fr. 1'230.00", "CHF", Confidence.Medium)]
    [InlineData("Rechnungsbetrag CHF   1'230.00", "CHF", Confidence.Medium)]
    [InlineData("Att betala   1 230,00 kr\nMomsreg.nr SE556677889901", "SEK", Confidence.Low)]
    [InlineData("Total   $1,230.00", "USD", Confidence.Low)]
    [InlineData("Att betala   1 230,00 kr", null, Confidence.Low)]
    public void The_sign_beside_the_amounts_is_the_currency(string text, string? currency, Confidence confidence) => Is(Read(text), "BT-5", currency, confidence);

    [Fact]
    public void An_IBAN_with_a_misread_letter_is_repaired_when_the_check_digits_fit()
    {
        var r = TextInvoiceExtractor.Extract(Head + Sums + "IBAN DEO2 1203 0000 0000 2020 51", 90);

        Is(r.Semantic, "BT-84", "DE02120300000000202051", Confidence.Low);
        Assert.Contains("O → 0", r.Semantic.Value("BT-84")!.Source, StringComparison.Ordinal);
        Assert.Contains(r.Messages, m => m.Code == "OCR-IBAN");
    }

    [Theory]
    [InlineData("IBAN DEO3 1203 0000 0000 2020 51", 90.0)] // the check digits do not fit after the repair
    [InlineData("IBAN DEO2 1203 0000 0000 2020 51", null)] // a printed text has no misreadings
    public void An_IBAN_is_not_guessed(string line, double? ocr) => Is(Read(Head + Sums + line, ocr), "BT-84", null);

    [Fact]
    public void The_account_a_direct_debit_is_taken_from_is_not_the_one_to_pay_to()
    {
        var d = Read(Head + Sums + "Der Betrag wird von Ihrem Konto DE02 1203 0000 0000 2020 51 abgebucht.");

        Is(d, "BT-84", null);
        Is(d, "BT-91", "DE02120300000000202051");
    }

    [Theory]
    [InlineData("Projekt 2026-0815-22", null)]
    [InlineData("Tel. 0431 / 555 010", "0431 / 555 010")]
    [InlineData("T +49 431 555010", "+49 431 555010")]
    public void A_telephone_number_needs_its_label(string line, string? phone) => Is(Read(line + "\n" + Head + Sums), "BT-42", phone);

    // ------------------------------------------------------------------------------------------------------------ what the confidence is good for

    [Fact]
    public void A_clean_invoice_has_no_doubts_and_one_hint_for_all_that_was_read()
    {
        var d = Read(Samples.Text("paper-de.txt"));
        var findings = SemanticValidator.Validate(d, new ValidationOptions(RuleSets.None, false, new DateOnly(2026, 11, 1))).Findings;

        Assert.Empty(d.Unsure());
        Assert.DoesNotContain(findings, f => f.RuleId == "PLAUS-UNSURE");
        Assert.Contains($"{d.Uncertain().Count()} Werte", Assert.Single(findings, f => f.RuleId == "PLAUS-READ").Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_guessed_value_has_a_warning_of_its_own_and_the_lines_one_for_all()
    {
        var d = Read(Head.Replace("Rechnungsdatum: ", "\n", StringComparison.Ordinal) + "Pos   Bezeichnung   Betrag\n1   Montage   100,00\n2   Material   50,00\n\nNettobetrag   175,00 €");
        var findings = SemanticValidator.Validate(d, new ValidationOptions(RuleSets.None, false, new DateOnly(2026, 12, 4))).Findings.Where(f => f.RuleId == "PLAUS-UNSURE").ToList();

        Assert.Contains(findings, f => f.Location == "BT-2" && f.Severity == Severity.Warning);
        Assert.Contains("6 Werte", Assert.Single(findings, f => f.Location?.StartsWith("BG-25", StringComparison.Ordinal) == true).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Nothing_read_from_text_is_called_sure() => Assert.All(Read(Samples.Text("paper-de.txt")).Uncertain(), v => Assert.NotEqual(Confidence.High, v.Value.Confidence));
}
