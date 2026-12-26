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

        Is(d, "BT-112", "968");
        Assert.StartsWith("Berechnet: ", d.Value("BT-112")!.Source, StringComparison.Ordinal);
        Is(d, "BT-115", "848");
    }

    [Theory]
    [InlineData("Rundung   0,02\nTotal CHF   1'190,02", "1190", "0.02", "1190.02")]
    [InlineData("Rundungsdifferenz   -0,02\nRechnungsbetrag   1'189,98", "1190", "-0.02", "1189.98")]
    [InlineData("Rounding   0,02\nTotal   1'189,98", "1190", "-0.02", "1189.98")]
    [InlineData("Gesamtbetrag   1'190,00\nRundung   0,02\nZu bezahlen   1'190,02", "1190", "0.02", "1190.02")]
    public void A_rounding_stands_between_the_total_and_what_is_to_pay(string end, string gross, string rounding, string due)
    {
        var d = Read(Head + "Nettobetrag   1'000,00\n19 % MwSt.   190,00\n" + end);

        Is(d, "BT-112", gross);
        Is(d, "BT-114", rounding);
        Is(d, "BT-115", due);
        Assert.DoesNotContain(SemanticValidator.Validate(d, new ValidationOptions(false, new DateOnly(2026, 12, 26))).Findings, f => f.Severity == Severity.Error);
    }

    [Theory]
    [InlineData("Subtotal   1.000,00\nShipping   100,00\nSales Tax (10 %)   110,00\nTotal   1.210,00", "1100", "110", "1210")]
    [InlineData("Zwischensumme   1.000,00\nRabatt 5 %   -50,00\nVersandkosten   10,00\nUSt. 19 %   182,40\nRechnungsbetrag   1.142,40", "960", "182.4", "1142.4")]
    [InlineData("Sous-total HT   1.000,00\nFrais de port   10,00\nTVA 20 %   202,00\nTotal TTC   1.212,00", "1010", "202", "1212")]
    public void A_net_amount_that_is_not_printed_is_the_subtotal_with_what_was_added(string sums, string net, string vat, string gross)
    {
        var d = Read(Head + sums);

        Is(d, "BT-106", "1000");
        Is(d, "BT-109", net);
        Assert.StartsWith("Berechnet: Zwischensumme", d.Value("BT-109")!.Source, StringComparison.Ordinal);
        Is(d, "BT-110", vat);
        Is(d, "BT-112", gross);
        Assert.Null(d.Unassigned);
    }

    [Fact]
    public void A_row_that_nobody_understands_is_named_when_the_totals_do_not_add_up()
    {
        var d = Read(Head + "Nettobetrag   1.000,00 €\nMusterposten A   20,00 €\nGutschein 4711   -7,00 €\n19 % MwSt.   190,00 €\nGesamtbetrag   1.219,00 €");

        Assert.All(new[] { "BT-109", "BT-112" }, id => Assert.Equal(Confidence.Low, d.Value(id)!.Confidence));
        Assert.Contains(d.Unassigned!, r => r is { Amount: 20m, Words: "Musterposten A" });
        Assert.Equal(d.Unassigned, d.Clone().Unassigned);
        Assert.Equal(d.Unassigned, System.Text.Json.JsonSerializer.Deserialize<SemanticDocument>(System.Text.Json.JsonSerializer.Serialize(d))!.Unassigned);
    }

    [Theory]
    [InlineData("Netzteil 4006381333931 00340434161094042557 2 10,00 20,00", "2", "10", "20")]
    [InlineData("SIM 89490200001234567890 356938035643809 1 9,99 9,99", "1", "9.99", "9.99")]
    [InlineData("SIM 89490200001234567890   356938035643809   1   9,99   9,99", "1", "9.99", "9.99")]
    public void A_number_too_long_for_an_amount_is_a_name(string line, string quantity, string price, string amount)
    {
        var read = Assert.Single(Read("Bezeichnung   Menge   Einzelpreis   Betrag\n" + line + "\n\nNettobetrag   " + amount.Replace('.', ',')).Items(SemanticCatalog.Lines));

        Assert.Equal((quantity, price, amount), (read.Get("BT-129"), read.Get("BT-146"), read.Get("BT-131")));
    }

    [Theory]
    [InlineData("SSCC 340123450000000018 340123450000000025 340123450000000032")]
    [InlineData("Betrag 999999999999999999999999999999,99 999999999999999999999999999999,99 999999999999999999999999999999,99")]
    [InlineData("1 Teil 123.456.789.012.345.678 123.456.789.012.345.678 123.456.789.012.345.678")]
    [InlineData("99999999999 99999999999,99 99999999999,99 99999999999 99999999999")]
    [InlineData("19 % MwSt. auf 99999999999999999999999999999 99999999999999999999999999999")]
    [InlineData("79228162514264337593543950335 % 79228162514264337593543950335 €")]
    public void Digits_without_end_are_no_amount_and_stop_nothing(string row)
    {
        var d = Read(Head + "Bezeichnung   Menge   Einzelpreis   Betrag\n" + row + "\n" + row + "\n\n" + Sums + row);

        Is(d, "BT-1", "RE-7001");
        Assert.DoesNotContain(d.All(), v => v.Key is "BT-109" or "BT-110" or "BT-112" && v.Value.Value.Length > 14);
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

    [Theory]
    [InlineData("UID: ATU12345678", "Hanse Testbank · IBAN DE39 9999 9999 0012 3456 78 · USt-IdNr. DE123456789", "ATU12345678")]
    [InlineData("USt-IdNr.: DE987654321", "USt-IdNr.: DE123456789 | IBAN: DE39 9999 9999 0012 3456 78", "DE987654321")]
    [InlineData("USt-IdNr.: DE987654321", "Birkental Elektro GmbH · Geschäftsführer Max Muster · USt-IdNr. DE123456789", "DE987654321")]
    [InlineData("USt-IdNr.: DE987654321", "Hanse Testbank   IBAN DE39 9999 9999 0012 3456 78\nUSt-IdNr. DE123456789", "DE987654321")]
    public void A_VAT_id_in_an_address_does_not_make_it_the_sender_when_another_one_stands_in_the_foot(string buyerId, string foot, string id)
    {
        var d = Read($"Birkental Elektro GmbH\nGewerbepark 9\n22113 Oststeinbek\n\nBackstube Wendt AG\nHolstenstraße 88\n24103 Kiel\n{buyerId}\n\nRechnungsnummer: RE-7001\n\n{Sums}\n{foot}");

        Is(d, "BT-27", "Birkental Elektro GmbH", Confidence.Low);
        Is(d, "BT-44", "Backstube Wendt AG", Confidence.Low);
        Is(d, "BT-31", "DE123456789");
        Is(d, "BT-48", id);
    }

    [Fact]
    public void The_only_VAT_id_is_not_surer_than_the_block_it_stands_in()
    {
        // The sender names only his tax number: whose the VAT id is depends on which of the two addresses is his.
        var d = Read($"Birkental Elektro GmbH\nGewerbepark 9\n22113 Oststeinbek\n\nBackstube Wendt AG\nHolstenstraße 88\n24103 Kiel\nUSt-IdNr.: DE987654321\n\nRechnungsnummer: RE-7001\n\n{Sums}\nHanse Testbank · Steuernummer 12/345/67890");

        Is(d, "BT-27", "Birkental Elektro GmbH", Confidence.Low);
        Is(d, "BT-31", null);
        Is(d, "BT-48", "DE987654321", Confidence.Low);
    }

    [Fact]
    public void An_address_with_the_id_of_somebody_else_than_the_sender_is_that_of_the_customer()
    {
        // The letterhead is a picture.
        var d = Read($"Backstube Wendt AG\nHolstenstraße 88\n24103 Kiel\nUSt-IdNr.: DE987654321\n\nRechnungsnummer: RE-7001\n\n{Sums}\nHanse Testbank · USt-IdNr. DE123456789");

        Is(d, "BT-27", null);
        Is(d, "BT-44", "Backstube Wendt AG", Confidence.Low);
        Is(d, "BT-31", "DE123456789");
        Is(d, "BT-48", "DE987654321");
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

    // Printed with the numbers in the middle of the cell: beside a name of two rows they stand between them.
    private const string Middle = "Pos.   Bezeichnung                  Menge   Einzelpreis     Betrag\n";

    [Theory]
    [InlineData(Middle + "1      Anfahrt                          1         45,00      45,00\n       Wartung Heizung\n2                                       2        180,00     360,00\n       Jahresinspektion\n", "Anfahrt||Wartung Heizung|Jahresinspektion")]
    [InlineData(Middle + "       Wartung Heizung\n1                                       2        180,00     360,00\n       Jahresinspektion\n       Filter\n2                                       4         12,50      50,00\n       Luftfilter G4\n", "Wartung Heizung|Jahresinspektion|Filter|Luftfilter G4")]
    [InlineData(Middle + "\n       Wartung Heizung\n1                                       2        180,00     360,00\n\n2      Anfahrt                          1         45,00      45,00\n       pauschal\n", "Wartung Heizung||Anfahrt|pauschal")]
    [InlineData("Artikel                    Menge   Einzelpreis     Betrag\n\nTee\nBeutel 500 g                   4         14,90      59,60\nErnte 2026\n\nDuschgel\nKanister 5 Liter               2         31,50      63,00\nmit Pumpe\n", "Tee|Beutel 500 g Ernte 2026|Duschgel|Kanister 5 Liter mit Pumpe")]
    public void A_name_around_its_numbers_belongs_to_them(string table, string expected)
        => Assert.Equal(expected, string.Join('|', Read(table).Items(SemanticCatalog.Lines).Select(l => l.Get("BT-153") + "|" + l.Get("BT-154"))));

    [Fact]
    public void Text_that_belongs_to_one_of_two_lines_is_given_to_none()
    {
        var d = Read(Middle + "1      Anfahrt                          1         45,00      45,00\n       pauschal\n       Wartung Heizung\n2                                       2        180,00     360,00\n       Jahresinspektion\n\nNettobetrag                                              405,00\n");

        Assert.Equal([("1", "Anfahrt", null, "45"), ("2", null, null, "360")], d.Items(SemanticCatalog.Lines).Select(l => (l.Get("BT-126"), l.Get("BT-153"), l.Get("BT-154"), l.Get("BT-131"))));
        Assert.Contains(SemanticValidator.Validate(d, new ValidationOptions(false, new DateOnly(2026, 12, 26))).Findings, f => f is { RuleId: "BR-25", Severity: Severity.Warning, Location: "BG-25[2]/BT-153" });
    }

    [Fact]
    public void A_transport_with_a_quantity_is_a_line_and_no_carried_sum()
    {
        var d = Read("Omschrijving   Aantal   Prijs   Totaal\nStalen balken   2   100,00   200,00\nTransport   1   75,00   75,00\n\nSubtotaal   275,00");

        Assert.Equal(["Stalen balken", "Transport"], d.Items(SemanticCatalog.Lines).Select(l => l.Get("BT-153")));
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
        var findings = SemanticValidator.Validate(d, new ValidationOptions(false, new DateOnly(2026, 11, 1))).Findings;

        Assert.Empty(d.Unsure());
        Assert.DoesNotContain(findings, f => f.RuleId == "PLAUS-UNSURE");
        Assert.Contains($"{d.Uncertain().Count()} Werte", Assert.Single(findings, f => f.RuleId == "PLAUS-READ").Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_guessed_value_has_a_warning_of_its_own_and_the_lines_one_for_all()
    {
        var d = Read(Head.Replace("Rechnungsdatum: ", "\n", StringComparison.Ordinal) + "Pos   Bezeichnung   Betrag\n1   Montage   100,00\n2   Material   50,00\n\nNettobetrag   175,00 €");
        var findings = SemanticValidator.Validate(d, new ValidationOptions(false, new DateOnly(2026, 12, 4))).Findings.Where(f => f.RuleId == "PLAUS-UNSURE").ToList();

        Assert.Contains(findings, f => f.Location == "BT-2" && f.Severity == Severity.Warning);
        Assert.Contains("6 Werte", Assert.Single(findings, f => f.Location?.StartsWith("BG-25", StringComparison.Ordinal) == true).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Nothing_read_from_text_is_called_sure() => Assert.All(Read(Samples.Text("paper-de.txt")).Uncertain(), v => Assert.NotEqual(Confidence.High, v.Value.Confidence));

    // ------------------------------------------------------------------------------------------------------------ streets and names

    [Theory]
    [InlineData("Lindenallee 7", TextStreets.Kind.Street)]
    [InlineData("Hafenstr.12", TextStreets.Kind.Street)]
    [InlineData("LINDENALLEE 7", TextStreets.Kind.Street)]
    [InlineData("Bad Nauheimer Straße 12-14", TextStreets.Kind.Street)]
    [InlineData("Karl-Marx-Allee 5a", TextStreets.Kind.Street)]
    [InlineData("Dr.-Külz-Ring 40/12", TextStreets.Kind.Street)]
    [InlineData("An der alten Mühle 3", TextStreets.Kind.Street)]
    [InlineData("Unter den Linden 5", TextStreets.Kind.Street)]
    [InlineData("Große Bleichen 21", TextStreets.Kind.Street)]
    [InlineData("Alte Dorfstraße Nr. 3", TextStreets.Kind.Street)]
    [InlineData("Lindenallee 7, Hinterhaus", TextStreets.Kind.Street)]
    [InlineData("Gewerbepark Nord", TextStreets.Kind.Street)]
    [InlineData("12, rue de la Paix", TextStreets.Kind.Street)]
    [InlineData("c/ Mayor 5", TextStreets.Kind.Street)]
    [InlineData("88 Harbor Dr SE", TextStreets.Kind.Street)]
    [InlineData("Unit 4, Mill Lane", TextStreets.Kind.Street)]
    [InlineData("Molenstraat 7", TextStreets.Kind.Street)]
    [InlineData("Storgatan 19", TextStreets.Kind.Street)]
    [InlineData("ul. Polna 22/4", TextStreets.Kind.Street)]
    [InlineData("Postfach 10 20 30", TextStreets.Kind.PostBox)]
    [InlineData("P.O. Box 77", TextStreets.Kind.PostBox)]
    [InlineData("Hinterhaus", TextStreets.Kind.Addition)]
    [InlineData("2. OG links", TextStreets.Kind.Addition)]
    [InlineData("Dorfstraße", TextStreets.Kind.Perhaps)]
    [InlineData("Am Anger", TextStreets.Kind.Perhaps)]
    [InlineData("School Road", TextStreets.Kind.Perhaps)]
    [InlineData("Lände 7", TextStreets.Kind.Perhaps)]
    [InlineData("Hansen Seidenweg 12", TextStreets.Kind.Perhaps)]
    [InlineData("WEG Lindenallee 7", TextStreets.Kind.None)]
    [InlineData("Stockwerkeigentümer Seidenweg 12", TextStreets.Kind.None)]
    [InlineData("Hausgemeinschaft Hauptstraße 5", TextStreets.Kind.None)]
    [InlineData("Kita Am Ring 5", TextStreets.Kind.None)]
    [InlineData("Zum Goldenen Hirsch", TextStreets.Kind.None)]
    [InlineData("Straßenbau Wegener GmbH", TextStreets.Kind.None)]
    [InlineData("Lindenweg Apotheke", TextStreets.Kind.None)]
    [InlineData("Studio 54", TextStreets.Kind.None)]
    [InlineData("Allee-Center Verwaltung", TextStreets.Kind.None)]
    [InlineData("c/o Hausverwaltung Sorglos", TextStreets.Kind.None)]
    [InlineData("Petra Ring", TextStreets.Kind.Perhaps)]
    [InlineData("Galerie Nord, Lindenallee 7", TextStreets.Kind.None)]
    [InlineData("Straße der Einheit 5", TextStreets.Kind.Street)]
    [InlineData("Lindenallee 7 Hinterhaus", TextStreets.Kind.Street)]
    [InlineData("Hafenstr. 12 Gebäude C", TextStreets.Kind.Street)]
    [InlineData("Straße des 17. Juni 118", TextStreets.Kind.Street)]
    [InlineData("Top 11", TextStreets.Kind.Addition)]
    [InlineData("Halle 4 Tor C", TextStreets.Kind.Addition)]
    [InlineData("Top Reinigung", TextStreets.Kind.None)]
    [InlineData("Tor Hansen", TextStreets.Kind.None)]
    [InlineData("Block House", TextStreets.Kind.None)]
    [InlineData("Riva Costruzioni snc", TextStreets.Kind.Perhaps)]
    [InlineData("Clos des Peupliers, 9B", TextStreets.Kind.Street)]
    [InlineData("al. Jana Pawła II 7", TextStreets.Kind.Street)]
    [InlineData("Alejandro García López", TextStreets.Kind.None)]
    [InlineData("Placido Conti", TextStreets.Kind.None)]
    [InlineData("Claudia Rosenberg", TextStreets.Kind.None)]
    [InlineData("Gemeinde Schönberg", TextStreets.Kind.None)]
    [InlineData("Emma Green", TextStreets.Kind.None)]
    [InlineData("Arbeiten in der Lindenallee 7", TextStreets.Kind.None)]
    public void A_line_is_a_street_a_name_or_something_beside_a_street(string line, object kind)
        => Assert.Equal(kind, TextStreets.KindOf(line));

    [Theory]
    [InlineData("Lindenallee 7\n80331 München", "Lindenallee 7", null)]
    [InlineData("Lindenallee 7, 80331 München", "Lindenallee 7", null)]
    [InlineData("Lindenallee 7 · 80331 München", "Lindenallee 7", null)]
    [InlineData("Lindenallee 7\nHinterhaus\n80331 München", "Lindenallee 7", "Hinterhaus")]
    [InlineData("Hinterhaus\nLindenallee 7\n80331 München", "Lindenallee 7", "Hinterhaus")]
    [InlineData("Lindenallee 7\nPostfach 12 34\n80331 München", "Lindenallee 7", "Postfach 12 34")]
    [InlineData("Dorfstraße\n80331 München", "Dorfstraße", null)]
    [InlineData("Lände 7\n80331 München", "Lände 7", null)]
    public void The_street_of_a_seller_whose_name_is_a_picture_is_no_name(string address, string street, string? addition)
    {
        var d = Read($"{address}\nTel. 089 555 01 20\n\nRechnungsempfänger\nBackstube Wendt AG\nHolstenstraße 88\n24103 Kiel\n\nRechnungsnummer: RE-1\nRechnungsdatum: 03.12.2026\n\n{Sums}USt-IdNr. DE123456789");

        Is(d, "BT-27", null);
        Is(d, "BT-35", street);
        Is(d, "BT-36", addition);
        Is(d, "BT-38", "80331");
        Is(d, "BT-44", "Backstube Wendt AG");
        Is(d, "BT-50", "Holstenstraße 88");
    }

    [Theory]
    [InlineData("Penny Lane\nLindenallee 7\n", "Penny Lane", null)]
    [InlineData("Autohaus 24\nLindenallee 7\n", "Autohaus 24", null)]
    [InlineData("Petra Ring\nLindenallee 7\n2. OG\n", "Petra Ring", "2. OG")]
    [InlineData("Muster GmbH\nPostfach 12 34\nLindenallee 7\n", "Muster GmbH", "Postfach 12 34")]
    [InlineData("WEG Lindenallee 7\nLindenallee 7\n", "WEG Lindenallee 7", null)]
    public void A_name_that_looks_like_a_street_stays_a_name(string above, string name, string? addition)
    {
        var d = Read($"{above}80331 München\nTel. 089 555 01 20\n\nRechnungsempfänger\nBackstube Wendt AG\nHolstenstraße 88\n24103 Kiel\n\nRechnungsnummer: RE-1\n\n{Sums}USt-IdNr. DE123456789");

        Is(d, "BT-27", name);
        Is(d, "BT-35", "Lindenallee 7");
        Is(d, "BT-36", addition);
    }

    [Theory]
    [InlineData("Bauvorhaben:\nLindenallee 7\n80331 München")]
    [InlineData("Baustelle\nLindenallee 7\n80331 München")]
    [InlineData("Bauvorhaben Lindenallee 7, 80331 München")]
    [InlineData("Arbeiten in der Lindenallee 7, 80331 München")]
    [InlineData("Leistungsort: Lindenallee 7")]
    [InlineData("Lieferung an: Lindenallee 7")]
    public void The_place_of_the_work_is_neither_the_seller_nor_a_name(string place)
    {
        var d = Read($"Rechnung RE-1\n\nKunde:\nBackstube Wendt AG\nHolstenstraße 88\n24103 Kiel\n\n{place}\n\n{Sums}USt-IdNr. DE123456789");

        Assert.All(["BT-27", "BT-35", "BT-38", "BT-70"], id => Assert.Null(d.Get(id)));
        Is(d, "BT-44", "Backstube Wendt AG");
    }

    /// <summary>One of the addresses in Samples/addresses.txt.</summary>
    private sealed record Address(List<string> Lines, string Name, string Street, string PostCode);

    private static List<Address> Addresses()
        => [.. File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Samples", "addresses.txt")).ReplaceLineEndings("\n").Split("\n\n", StringSplitOptions.RemoveEmptyEntries).Where(b => !b.StartsWith('#')).Select(b =>
        {
            var lines = b.Trim().Split('\n').ToList();
            var said = lines[^1][2..].Split(" | ");
            return new Address(lines[..^1], said[0], said[1], said[2]);
        })];

    [Fact]
    public void The_street_is_never_the_name_of_the_seller_in_any_country()
    {
        var addresses = Addresses();
        var problems = new List<string>();
        foreach (var a in addresses)
        {
            var d = Read($"{string.Join('\n', a.Lines)}\nTel. 089 555 01 20\n\nRechnungsempfänger\nBackstube Wendt AG\nHolstenstraße 88\n24103 Kiel\n\nRechnungsnummer: RE-1\n\n{Sums}USt-IdNr. DE123456789");
            Check(a, "BT-27", a.Name, d);
            Check(a, "BT-35", a.Street, d);
            Check(a, "BT-38", a.PostCode, d);
            Check(a, "BT-44", "Backstube Wendt AG", d);
        }

        Assert.True(addresses.Count >= 180);
        Assert.True(problems.Count == 0, string.Join('\n', problems));

        void Check(Address a, string id, string expected, SemanticDocument d)
        {
            var isRight = d.Get(id) is { } value ? value == expected : expected is "-" or "?" || a.Street == "?";
            if (!isRight)
            {
                problems.Add($"{string.Join(" / ", a.Lines)}: {id} expected \"{expected}\", read \"{d.Get(id)}\"");
            }
        }
    }

    /// <summary>The name of a customer is always there as text. So a line that only has the form of a street is read as the name when a post office box stands below it, but as a doubt.</summary>
    [Fact]
    public void The_street_is_never_the_name_of_the_customer_in_any_country()
    {
        var problems = new List<string>();
        foreach (var a in Addresses().Where(a => a.Street != "?"))
        {
            var d = Read($"Muster GmbH\nGerberweg 12\n04229 Leipzig\n\nKunde:\n{string.Join('\n', a.Lines)}\n\nRechnungsnummer: RE-1\n\n{Sums}USt-IdNr. DE123456789");
            if (d.Value("BT-44") is { Confidence: Confidence.Low } name && name.Value == a.Street && TextStreets.KindOf(a.Street) == TextStreets.Kind.None && TextStreets.KindOf(a.Lines[^2]) == TextStreets.Kind.PostBox)
            {
                continue;
            }

            if (d.Get("BT-27") != "Muster GmbH" || d.Get("BT-50") != a.Street || d.Get("BT-53") != a.PostCode || (d.Get("BT-44") ?? "-") != a.Name && a.Name != "?")
            {
                problems.Add($"{string.Join(" / ", a.Lines)}: read \"{d.Get("BT-44")}\", \"{d.Get("BT-50")}\", {d.Get("BT-53")}, seller \"{d.Get("BT-27")}\"");
            }
        }

        Assert.True(problems.Count == 0, string.Join('\n', problems));
    }

    [Theory]
    [InlineData("Bauvorhaben:     Lindenallee 7, 80331 München")]
    [InlineData("Objektadresse:\nLindenallee 7, 80331 München")]
    [InlineData("Einsatzort:\nLindenallee 7\n80331 München")]
    [InlineData("Lindenallee 7, 80331 München")]
    [InlineData("Reparatur vom 03.12.2026\nLindenallee 7\n80331 München")]
    [InlineData("Einsatzort:     Holstenstraße 88, 24103 Kiel")]
    [InlineData("Verbrauchsstelle: Altendorfer Tor 6, EG rechts, 37574 Einbeck")]
    public void A_seller_with_a_name_is_not_replaced_by_the_place_of_the_work(string place)
    {
        var d = Read($"Birkental Elektro GmbH\nGewerbepark 9\n22113 Oststeinbek\n\nRechnung an:\nBackstube Wendt AG\nHolstenstraße 88\n24103 Kiel\n\n{place}\n\nRechnungsnummer: RE-1\n\n{Sums}");

        Is(d, "BT-27", "Birkental Elektro GmbH");
        Is(d, "BT-35", "Gewerbepark 9");
        Is(d, "BT-44", "Backstube Wendt AG");
        Is(d, "BT-50", "Holstenstraße 88");
    }

    [Fact]
    public void The_place_of_the_work_does_not_change_who_is_the_seller()
    {
        foreach (var telephone in new[] { "", "Tel. 040 555 01 20\n" })
        {
            var d = Read($"Birkental Elektro GmbH\nGewerbepark 9\n22113 Oststeinbek\n{telephone}\nBackstube Wendt AG\nHolstenstraße 88\n24103 Kiel\n\nRechnungsnummer: RE-1\n\nEinsatzort:     Holstenstraße 88, 24103 Kiel\n\n{Sums}USt-IdNr. DE123456789");

            Assert.Equal(("Birkental Elektro GmbH", "Backstube Wendt AG"), (d.Get("BT-27"), d.Get("BT-44")));
            Assert.Equal(telephone.Length > 0 ? Confidence.Medium : Confidence.Low, d.Value("BT-27")!.Confidence);
        }
    }

    [Theory]
    [InlineData("Reparatur vom 03.12.2026\nLindenallee 7\n80331 München")]
    [InlineData("Wir berechnen für die Arbeiten im Objekt\nLindenallee 7\n80331 München")]
    [InlineData("Lindenallee 7, 80331 München")]
    public void A_place_nobody_names_is_not_the_address_of_a_seller_that_is_not_there(string place)
    {
        var d = Read($"Rechnung RE-1\n\nKunde:\nBackstube Wendt AG\nHolstenstraße 88\n24103 Kiel\n\n{place}\n\n{Sums}USt-IdNr. DE123456789");

        Assert.All(["BT-27", "BT-35", "BT-37", "BT-38"], id => Assert.Null(d.Get(id)));
        Is(d, "BT-44", "Backstube Wendt AG");
    }

    [Fact]
    public void The_seller_with_the_tax_id_in_the_foot_keeps_its_name_when_a_branch_stands_at_the_top()
    {
        var d = Read($"Gerberweg 12 · 04229 Leipzig · Tel. 0341 555 01 20\n\nBackstube Wendt AG\nHolstenstraße 88\n24103 Kiel\n\nRechnungsnummer: RE-1\n\n{Sums}\nMuster GmbH · Hauptstraße 1 · 04109 Leipzig\nUSt-IdNr. DE123456789");

        Assert.Equal(("Muster GmbH", "Hauptstraße 1", "Backstube Wendt AG"), (d.Get("BT-27"), d.Get("BT-35"), d.Get("BT-44")));
    }

    [Fact]
    public void The_address_in_the_foot_is_that_of_the_seller_also_without_a_name()
    {
        var d = Read($"Rechnung RE-1\n\nKunde:\nBackstube Wendt AG\nHolstenstraße 88\n24103 Kiel\n\n{Sums}\nHausanschrift\nGerberweg 12\n04229 Leipzig");

        Is(d, "BT-27", null);
        Is(d, "BT-35", "Gerberweg 12", Confidence.Low);
        Is(d, "BT-38", "04229", Confidence.Low);
        Is(d, "BT-44", "Backstube Wendt AG");
    }

    [Theory]
    [InlineData("\nBackstube Wendt AG                     Tel. 0341 555 01 20")]
    [InlineData("\n\nBackstube Wendt AG")]
    public void A_label_with_an_address_below_it_is_not_that_of_the_cell_beside_it(string below)
    {
        var d = Read($"Rechnungsempfänger:                    Muster GmbH, Gerberweg 12, 04229 Leipzig{below}\nHolstenstraße 88\n24103 Kiel\n\nRechnungsnummer: RE-1\n\n{Sums}USt-IdNr. DE123456789");

        Is(d, "BT-27", "Muster GmbH");
        Is(d, "BT-35", "Gerberweg 12");
        Is(d, "BT-44", "Backstube Wendt AG");
        Is(d, "BT-50", "Holstenstraße 88");
    }

    [Theory]
    [InlineData("Lindenallee 7 Hinterhaus\n3. OG links\n10999 Berlin", "Lindenallee 7 Hinterhaus", "3. OG links")]
    [InlineData("Hafenstr. 12 Gebäude C\nPostfach 10 20 30\n80331 München", "Hafenstr. 12 Gebäude C", "Postfach 10 20 30")]
    public void A_street_with_its_building_in_one_line_is_no_name(string address, string street, string addition)
    {
        var d = Read($"{address}\nTel. 030 555 01 20\n\nKunde:\nBackstube Wendt AG\nHolstenstraße 88\n24103 Kiel\n\nRechnungsnummer: RE-1\n\n{Sums}USt-IdNr. DE123456789");

        Is(d, "BT-27", null);
        Is(d, "BT-35", street);
        Is(d, "BT-36", addition);
    }

    [Theory]
    [InlineData("Petra Damm\n24103 Kiel", "Petra Damm", null)]
    [InlineData("John Lane\nLudlow SY8 1XX", "John Lane", null)]
    [InlineData("Peter Steinweg\n24103 Kiel", "Peter Steinweg", null)]
    [InlineData("Jan van der Laan\nPostbus 2093\n5600 CB Eindhoven", "Jan van der Laan", "Postbus 2093")]
    [InlineData("John Lane\nRose Cottage\nLudlow SY8 1XX", "John Lane", "Rose Cottage")]
    [InlineData("Kulturhaus 7\nPostfach 12 34\n55116 Mainz", "Kulturhaus 7", "Postfach 12 34")]
    [InlineData("Feuerwehr Mainz 1951\n55116 Mainz", "Feuerwehr Mainz 1951", null)]
    public void A_customer_with_a_name_like_a_street_keeps_it_as_a_doubt(string address, string name, string? street)
    {
        foreach (var head in new[] { "Muster GmbH\nGerberweg 12\n04229 Leipzig\n\nKunde:\n", "Muster GmbH · Gerberweg 12 · 04229 Leipzig\n\n" })
        {
            var d = Read($"{head}{address}\n\nRechnungsnummer: RE-1\n\n{Sums}");

            Is(d, "BT-27", "Muster GmbH");
            Is(d, "BT-44", name, Confidence.Low);
            Is(d, "BT-50", street);
        }
    }

    [Theory]
    [InlineData("Sportverein Mainz 05\nPostfach 12 34\n55116 Mainz", "Sportverein Mainz 05", "Postfach 12 34")]
    [InlineData("Grupo Desportivo Os Unidos 1951\n4700-123 Braga", "Grupo Desportivo Os Unidos 1951", null)]
    [InlineData("Brf Kungsparken 7\nBox 3042\n400 10 Göteborg", "Brf Kungsparken 7", "Box 3042")]
    [InlineData("The Steak House, 14 Harbour Road, Leeds LS2 8JT", "The Steak House", "14 Harbour Road")]
    [InlineData("The Steak House\nLeeds LS2 8JT", "The Steak House", null)]
    [InlineData("Mr Smith\n14 Harbour Road\nLeeds LS2 8JT", "Mr Smith", "14 Harbour Road")]
    public void The_address_of_a_customer_begins_with_the_name(string address, string name, string? street)
    {
        var d = Read($"Muster GmbH\nGerberweg 12\n04229 Leipzig\n\nBill to:\n{address}\n\nInvoice number: RE-1\n\n{Sums}");

        Is(d, "BT-27", "Muster GmbH");
        Is(d, "BT-44", name);
        Is(d, "BT-50", street);
    }

    [Theory]
    [InlineData("Madame Coco\n12 rue des Lilas\n69003 Lyon", "Madame Coco", "12 rue des Lilas")]
    [InlineData("Mr Plumber\n12 Mill Lane\nLeeds LS1 4AB", "Mr Plumber", "12 Mill Lane")]
    [InlineData("Studio 47 · Querstraße 47 · 04103 Leipzig", "Studio 47", "Querstraße 47")]
    [InlineData("Sportunion 1952 Haselbruck, Sportplatzweg 2, 4850 Timelkam", "Sportunion 1952 Haselbruck", "Sportplatzweg 2")]
    public void A_seller_keeps_its_name_as_it_is_printed(string address, string name, string street)
    {
        var d = Read($"{address}\n\nKunde:\nBackstube Wendt AG\nHolstenstraße 88\n24103 Kiel\n\nRechnungsnummer: RE-1\n\n{Sums}");

        Is(d, "BT-27", name);
        Is(d, "BT-35", street);
        Is(d, "BT-44", "Backstube Wendt AG");
    }

    [Theory]
    [InlineData("Postfach 10 20 30 · 04205 Leipzig · Tel. 0341 555 01 20")]
    [InlineData("From: 14 Harbour Road, Leeds LS2 8JT\nTo: 82 Station Road, York YO24 1AB")]
    [InlineData("Van: Rotterdam          Naar: Duisburg")]
    public void The_letterhead_with_a_name_is_the_seller_whatever_stands_below(string line)
    {
        foreach (var head in new[] { "Muster GmbH\nGerberweg 12\n04229 Leipzig\n\nKunde:\n", "Muster GmbH · Gerberweg 12 · 04229 Leipzig\n\n" })
        {
            var d = Read($"{head}Backstube Wendt AG\nHolstenstraße 88\n24103 Kiel\n\nRechnungsnummer: RE-1\n\n{Sums}\n{line}\nUSt-IdNr. DE123456789");

            Assert.Equal(("Muster GmbH", "Gerberweg 12", "04229"), (d.Get("BT-27"), d.Get("BT-35"), d.Get("BT-38")));
            Assert.Equal(("Backstube Wendt AG", "Holstenstraße 88"), (d.Get("BT-44"), d.Get("BT-50")));
        }
    }

    [Theory]
    [InlineData("Zwembad De Waterlelie\nT.a.v. mevrouw I. Roelofs\nSportlaan 4\n7041 HK 's-Heerenberg", "Zwembad De Waterlelie", "Sportlaan 4", "7041 HK")]
    [InlineData("Andelsforeningen Solbakken\nAtt.: Mette Krogh\nSkovvej 18\n5230 Odense M", "Andelsforeningen Solbakken", "Skovvej 18", "5230")]
    [InlineData("Egregio Signor\nFabio Ceresa\nFrazione Piano 12\n6672 Gordevio", "Fabio Ceresa", "Frazione Piano 12", "6672")]
    [InlineData("Madame Hélène Courcelle\n4 rue des Lilas\n69003 Lyon", "Hélène Courcelle", "4 rue des Lilas", "69003")]
    public void Salutations_and_attention_lines_of_other_countries_are_no_names(string address, string name, string street, string postCode)
    {
        var d = Read($"Muster GmbH\nGerberweg 12\n04229 Leipzig\n\nKunde:\n{address}\n\nRechnungsnummer: RE-1\n\n{Sums}");

        Assert.Equal((name, street, postCode), (d.Get("BT-44"), d.Get("BT-50"), d.Get("BT-53")));
    }

    [Fact]
    public void The_label_of_the_other_column_says_nothing_about_an_address()
    {
        var d = Read("Muster GmbH\n                                   Rechnungsempfänger:\nLindenallee 7\n                                   Backstube Wendt AG\n80331 München\n                                   Holstenstraße 88\n                                   24103 Kiel\n\nRechnungsnummer: RE-1\n\n" + Sums);

        Is(d, "BT-27", "Muster GmbH");
        Is(d, "BT-35", "Lindenallee 7");
        Is(d, "BT-44", "Backstube Wendt AG");
        Is(d, "BT-50", "Holstenstraße 88");
    }

    [Theory]
    [InlineData("Gemeinde Schönberg\n24217 Schönberg", "Gemeinde Schönberg", null, null)]
    [InlineData("Claudia Rosenberg\n79100 Freiburg", "Claudia Rosenberg", null, null)]
    [InlineData("Freiwillige Feuerwehr Schönberg\n24217 Schönberg", "Freiwillige Feuerwehr Schönberg", null, null)]
    [InlineData("Erbengemeinschaft Wendt\nLindenallee 7\nc/o Hausverwaltung Sorglos\nOberdorf 12\n24103 Kiel", "Erbengemeinschaft Wendt", "Oberdorf 12", null)]
    [InlineData("Backstube Wendt AG\nPostfach 12 34\nOberdorf 12\n24103 Kiel", "Backstube Wendt AG", "Oberdorf 12", "Postfach 12 34")]
    [InlineData("TSV Neuhausen 1898\nPostfach 12 34\n73765 Neuhausen", "TSV Neuhausen 1898", "Postfach 12 34", null)]
    [InlineData("Sport 2000\nMarktplatz\n28195 Bremen", "Sport 2000", "Marktplatz", null)]
    [InlineData("Top Reinigung\nLindenallee 7\n80331 München", "Top Reinigung", "Lindenallee 7", null)]
    [InlineData("Riva Costruzioni snc\nVia Roma 5\n20121 Milano", "Riva Costruzioni snc", "Via Roma 5", null)]
    public void The_street_of_a_customer_is_the_one_above_the_city(string address, string name, string? street, string? addition)
    {
        var d = Read($"Muster GmbH\nGerberweg 12\n04229 Leipzig\n\nKunde:\n{address}\n\nRechnungsnummer: RE-1\n\n{Sums}");

        Is(d, "BT-27", "Muster GmbH");
        Is(d, "BT-44", name);
        Is(d, "BT-50", street);
        Is(d, "BT-51", addition);
    }

    [Theory]
    [InlineData("Claudia Rosenberg · Oberdorf 12 · 79100 Freiburg", "Claudia Rosenberg", "Oberdorf 12")]
    [InlineData("Emma Green, Mill Lane, Ludlow SY8 1XX", "Emma Green", "Mill Lane")]
    [InlineData("Alejandro García López\nGran Vía 12\n28013 Madrid", "Alejandro García López", "Gran Vía 12")]
    [InlineData("Straße der Einheit 5\nHinterhaus\n01067 Dresden", null, "Straße der Einheit 5")]
    public void The_line_of_a_sender_keeps_its_name(string sender, string? name, string street)
    {
        var d = Read($"{sender}\n\nBackstube Wendt AG\nHolstenstraße 88\n24103 Kiel\n\nRechnungsnummer: RE-1\n\n{Sums}");

        Assert.Equal((name, street), (d.Get("BT-27"), d.Get("BT-35")));
        Assert.Equal("Backstube Wendt AG", d.Get("BT-44"));
    }

    /// <summary>Every line is the address of another house: the text must not be searched again for each of them.</summary>
    [Fact]
    public void Thousands_of_houses_do_not_keep_the_reader_busy()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Read(string.Join('\n', Enumerable.Range(0, 12_000).Select(i => $"{string.Concat(i.ToString("D5", System.Globalization.CultureInfo.InvariantCulture).Select(c => (char)('a' + c - '0'))).ToUpperInvariant()} House, Mill Lane, Leeds LS1 4AB")));

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), watch.Elapsed.ToString());
    }

    [Fact]
    public void The_first_line_is_no_name_when_it_is_a_street_without_a_city()
    {
        Is(Read("Lindenallee 7\n\nRechnungsnummer: RE-1\n\n" + Sums), "BT-27", null);
        Is(Read("Lände 7\n\nRechnungsnummer: RE-1\n\n" + Sums), "BT-27", null);
        Is(Read("Seite 1 von 2\n\nRechnungsnummer: RE-1\n\n" + Sums), "BT-27", null);
        Is(Read("Kräuterhof Sonnwald\n\nRechnungsnummer: RE-1\n\n" + Sums), "BT-27", "Kräuterhof Sonnwald", Confidence.Low);
    }

    [Fact]
    public void A_name_far_from_its_address_is_a_guess_and_the_address_is_read_as_well()
    {
        var d = Read($"Kräuterhof Sonnwald\n\nLindenallee 7\n80331 München\nTel. 089 555 01 20\n\nKunde:\nBackstube Wendt AG\nHolstenstraße 88\n24103 Kiel\n\n{Sums}USt-IdNr. DE123456789");

        Is(d, "BT-27", "Kräuterhof Sonnwald", Confidence.Low);
        Is(d, "BT-35", "Lindenallee 7");
    }

    [Fact]
    public void A_label_in_a_cell_of_its_own_says_whose_address_stands_beside_it()
    {
        var d = Read($"Birkental Elektro GmbH\nGewerbepark 9\n22113 Oststeinbek\n\nRechnung an:     Backstube Wendt AG, Holstenstraße 88, 24103 Kiel\nRechnungsnummer: RE-1\n\n{Sums}");

        Is(d, "BT-27", "Birkental Elektro GmbH");
        Is(d, "BT-44", "Backstube Wendt AG");
        Is(d, "BT-50", "Holstenstraße 88");
    }
}
