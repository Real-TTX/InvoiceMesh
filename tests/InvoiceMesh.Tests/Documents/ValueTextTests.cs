using InvoiceMesh.Services.Documents;

namespace InvoiceMesh.Tests.Documents;

/// <summary>Values between the model (ISO dates, a decimal point) and a person (German dates and numbers).</summary>
public class ValueTextTests
{
    [Theory]
    [InlineData("BT-2", "2026-10-01", "01.10.2026")]
    [InlineData("BT-112", "1243.5", "1.243,50 €")]
    [InlineData("BT-146", "158.125", "158,125 €")]
    [InlineData("BT-129", "3", "3")]
    [InlineData("BT-129", "1234.5", "1.234,5")]
    [InlineData("BT-152", "19", "19 %")]
    [InlineData("BT-152", "5.5", "5,5 %")]
    [InlineData("BT-130", "HUR", "Std. (HUR)")]
    [InlineData("BT-81", "58", "SEPA-Überweisung (58)")]
    [InlineData("BT-84", "DE02120300000000202051", "DE02 1203 0000 0000 2020 51")]
    [InlineData("BT-1", "RE-1", "RE-1")]
    [InlineData("BT-2", "31.02.2026", "31.02.2026")]
    [InlineData("BT-112", "viel", "viel")]
    public void A_value_as_a_person_reads_it(string id, string value, string expected) => Assert.Equal(expected, ValueText.Of(id, value, "EUR"));

    [Theory]
    [InlineData("BT-20", "#SKONTO#TAGE=14#PROZENT=2.25#\n#SKONTO#TAGE=7#PROZENT=3.00#BASISBETRAG=1500.00#\nSonst netto.", "2,25 % Skonto bei Zahlung in 14 Tagen\n3 % Skonto auf 1.500,00 bei Zahlung in 7 Tagen\nSonst netto.")]
    [InlineData("BT-20", "#VERZUG#TAGE=30#PROZENT=5.00#", "5 % Verzugszinsen nach 30 Tagen")]
    [InlineData("BT-20", "Zahlbar #sofort#", "Zahlbar #sofort#")]
    [InlineData("BT-22", "#REG#Amtsgericht Kiel\n#1 der Region", "Amtsgericht Kiel\n#1 der Region")]
    [InlineData("BT-69", "at", "Österreich (at)")]
    [InlineData("BT-140", "95", "Rabatt (95)")]
    [InlineData("BT-8", "35", "Lieferdatum (35)")]
    public void Codes_and_signs_for_machines_are_words(string id, string value, string expected) => Assert.Equal(expected, ValueText.Of(id, value, "EUR"));

    [Fact]
    public void An_amount_in_another_currency_names_it()
    {
        Assert.Equal("10,00 CHF", ValueText.Of("BT-112", "10", "CHF"));
        Assert.Equal("10,00", ValueText.Of("BT-112", "10", null));
        Assert.Equal("", ValueText.Of("BT-112", null, "EUR"));
    }

    [Theory]
    [InlineData("BT-2", "01.10.2026", "2026-10-01")]
    [InlineData("BT-2", "1.10.26", "2026-10-01")]
    [InlineData("BT-2", "2026-10-01", "2026-10-01")]
    [InlineData("BT-112", "1.234,50", "1234.5")]
    [InlineData("BT-112", "1234,50 €", "1234.5")]
    [InlineData("BT-112", "1234.50", "1234.5")]
    [InlineData("BT-112", "1,234.50", "1234.5")]
    [InlineData("BT-146", "0.125", "0.125")]
    [InlineData("BT-129", "0.500", "0.5")]
    [InlineData("BT-129", ".125", "0.125")]
    [InlineData("BT-146", "1234.567", "1234.567")]
    [InlineData("BT-146", "158,125", "158.125")]
    [InlineData("BT-146", "158.125,00", "158125")]
    [InlineData("BT-112", "1.234.567", "1234567")]
    [InlineData("BT-112", "-12,5", "-12.5")]
    [InlineData("BT-152", "19 %", "19")]
    [InlineData("BT-129", "0,125", "0.125")]
    [InlineData("BT-5", "eur", "EUR")]
    [InlineData("BT-84", "de02 1203 0000 0000 2020 51", "DE02120300000000202051")]
    [InlineData("BT-1", "  RE-1  ", "RE-1")]
    public void What_a_person_types_becomes_a_value_of_the_model(string id, string typed, string expected)
    {
        Assert.Equal(expected, ValueText.Parse(id, typed, out var problem));
        Assert.Null(problem);
    }

    [Theory]
    [InlineData("BT-2", "31.02.2026", "Datum")]
    [InlineData("BT-2", "morgen", "Datum")]
    [InlineData("BT-112", "zwölf", "Zahl")]
    [InlineData("BT-112", "12,3,4", "Zahl")]
    public void What_has_not_the_form_of_the_field_is_refused(string id, string typed, string word)
    {
        Assert.Null(ValueText.Parse(id, typed, out var problem));
        Assert.Contains(word, problem);
    }

    [Theory]
    [InlineData("158.125", "Meinst du 158,125 oder 158.125,00?")]
    [InlineData("1.250", "Meinst du 1,250 oder 1.250,00?")]
    [InlineData("-1.250 €", "Meinst du 1,250 oder 1.250,00?")]
    public void A_number_that_can_mean_two_things_is_asked_back(string typed, string question)
    {
        Assert.Null(ValueText.Parse("BT-146", typed, out var problem));
        Assert.Equal(question, problem);
    }

    [Theory]
    [InlineData("BT-154", "eine Zeile\nund noch eine", "eine Zeile\r\nund noch eine", true)]
    [InlineData("BT-153", "Schraube", " Schraube ", true)]
    [InlineData("BT-146", "1234.5", "1234,50", true)]
    [InlineData("BT-146", "zwölf", "zwölf", true)]
    [InlineData("BT-84", "DE02 1203", "DE02 1203", true)]
    [InlineData("BT-153", null, "", true)]
    [InlineData("BT-153", "Schraube", "", false)]
    [InlineData("BT-146", "1234.5", "1234,51", false)]
    public void A_field_is_untouched_as_long_as_it_says_what_the_form_showed(string id, string? shown, string typed, bool untouched) => Assert.Equal(untouched, ValueText.IsUntouched(id, shown, typed));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void An_empty_field_takes_the_value_away(string? typed)
    {
        Assert.Null(ValueText.Parse("BT-112", typed, out var problem));
        Assert.Null(problem);
    }

    [Theory]
    [InlineData("BT-112", "1234.5")]
    [InlineData("BT-112", "1234")]
    [InlineData("BT-146", "0.12345")]
    [InlineData("BT-129", "1.234")]
    [InlineData("BT-129", "1234")]
    [InlineData("BT-152", "5.5")]
    [InlineData("BT-2", "2026-10-01")]
    [InlineData("BT-131", "-1234.567")]
    public void A_field_that_nobody_touches_gives_its_value_back(string id, string value) => Assert.Equal(value, ValueText.Parse(id, ValueText.ForInput(id, value), out _));

    [Fact]
    public void The_label_does_not_repeat_the_section()
    {
        Assert.Equal("Name", ValueText.ShortLabel("BT-27"));
        Assert.Equal("Land", ValueText.ShortLabel("BT-40"));
        Assert.Equal("Rechnungsart", ValueText.ShortLabel("BT-3"));
        Assert.Equal(("Grund", "Grund (Auswahl)"), (ValueText.ShortLabel("BT-139"), ValueText.ShortLabel("BT-140"))); // both stand in one form
    }
}
