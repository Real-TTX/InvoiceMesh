using InvoiceMesh.Core.Validation;
using InvoiceMesh.Services.Documents;

namespace InvoiceMesh.Tests.Documents;

/// <summary>What the validation finds, in the words of the page: no ids of terms, amounts and dates in the German way.</summary>
public class FindingTextTests
{
    private static string Plain(string message) => FindingText.Plain(new Finding("X", Severity.Error, CheckScope.En16931, message));

    [Theory]
    [InlineData("Das Rechnungsdatum (BT-2) fehlt.", "Das Rechnungsdatum fehlt.")]
    [InlineData("Eine XRechnung braucht eine Käuferreferenz (BT-10), bei Behörden die Leitweg-ID.", "Eine XRechnung braucht eine Käuferreferenz, bei Behörden die Leitweg-ID.")]
    [InlineData("Das Ende (BT-74) liegt vor dem Beginn (BT-73).", "Das Ende liegt vor dem Beginn.")]
    [InlineData("Das Schema (BT-34-scheme, BT-49-scheme) fehlt.", "Das Schema fehlt.")]
    [InlineData("Der Betrag (BT-DEX-002) fehlt.", "Der Betrag fehlt.")]
    [InlineData("Der Dateityp (BT-125-mime) ist nicht erlaubt.", "Der Dateityp ist nicht erlaubt.")]
    [InlineData("BT-9 liegt vor BT-2.", "Fälligkeitsdatum liegt vor Rechnungsdatum.")]
    public void Ids_of_terms_disappear(string message, string expected) => Assert.Equal(expected, Plain(message));

    [Theory]
    [InlineData("Gesamtbetrag mit USt (BT-112) 1234.50 ≠ Netto + Umsatzsteuer = 1240.00.", "Gesamtbetrag mit USt: In der Rechnung steht 1.234,50, gerechnet sind es 1.240,00.")]
    [InlineData("Position 2: Nettobetrag 999.00 ≠ Menge × Preis = 1000.00.", "Position 2: Nettobetrag: In der Rechnung steht 999,00, gerechnet sind es 1.000,00.")]
    [InlineData("Zahlbetrag (BT-115) -10.00 ≠ Gesamtbetrag − Anzahlung + Rundung = 0.00.", "Zahlbetrag: In der Rechnung steht -10,00, gerechnet sind es 0,00.")]
    public void A_sum_that_does_not_add_up_says_both_amounts(string message, string expected) => Assert.Equal(expected, Plain(message));

    [Theory]
    [InlineData("Das Fälligkeitsdatum (2026-10-01) liegt vor dem Rechnungsdatum (2026-10-31).", "Das Fälligkeitsdatum (01.10.2026) liegt vor dem Rechnungsdatum (31.10.2026).")]
    [InlineData("Die Positionen ergeben 1234.5678, der Nettobetrag ist 1000.00.", "Die Positionen ergeben 1.234,5678, der Nettobetrag ist 1.000,00.")]
    public void Dates_and_amounts_are_written_in_the_German_way(string message, string expected) => Assert.Equal(expected, Plain(message));

    [Theory]
    [InlineData("Die Rechnung „RE-2026.0001“ ist da.")]
    [InlineData("Die IP-Adresse 192.168.10.20 bleibt.")]
    [InlineData("XRechnung 3.0 bleibt XRechnung 3.0.")]
    [InlineData("Die Prüfziffer der IBAN „DE02120300000000202053“ stimmt nicht.")]
    public void What_is_no_amount_stays_as_it_is(string message) => Assert.Equal(message, Plain(message));

    [Fact]
    public void No_rule_of_the_standards_leaves_an_id_or_an_English_sentence_on_the_page()
    {
        // Every rule an XRechnung can break, as a finding of the validation would say it.
        var ids = new[] { InvoiceMesh.Core.Formats.InvoiceSyntax.Ubl, InvoiceMesh.Core.Formats.InvoiceSyntax.Cii }
            .SelectMany(s => new[] { CheckScope.En16931, CheckScope.XRechnung }.SelectMany(scope => Core.OfficialRuleIds.Of(s, scope))).Distinct()
            .Where(id => id.StartsWith("BR-", StringComparison.Ordinal) || id.StartsWith("PEPPOL-", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(ids);
        var odd = ids.Select(id => (id, Text: Plain(RuleTexts.Of(id, "OFFICIAL").Text)))
            .Where(r => r.Text.Contains("OFFICIAL", StringComparison.Ordinal) || r.Text.Contains("BT-", StringComparison.Ordinal) || r.Text.Contains("BG-", StringComparison.Ordinal) || !r.Text.EndsWith('.')).ToList();
        Assert.True(odd.Count == 0, string.Join(Environment.NewLine, odd));
    }
}
