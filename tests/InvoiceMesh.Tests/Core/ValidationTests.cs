using System.Text;
using InvoiceMesh.Core.Extraction;
using InvoiceMesh.Core.Formats;
using InvoiceMesh.Core.Output;
using InvoiceMesh.Core.Semantics;
using InvoiceMesh.Core.Validation;

namespace InvoiceMesh.Tests.Core;

public class ValidationTests
{
    private static readonly DateOnly Today = new(2026, 10, 18);

    private static readonly SpecificationRegistry Registry = new();

    private static async Task<ExtractionResult> ReadAsync(byte[] xml) => await new InvoiceReader(Registry).ReadAsync(xml, "rechnung.xml");

    /// <summary>The validation of a sample with corrections laid over it, as the application does it.</summary>
    private static async Task<(List<Finding> Findings, List<CheckRun> Checks)> ValidateAsync(string sample, params (string Key, string? Value)[] corrections)
    {
        var xml = Samples.Bytes(sample);
        return Correct(xml, corrections).Validate((await ReadAsync(xml)).Format, Registry, Today);
    }

    private static ElectronicInvoice Correct(byte[] xml, params (string Key, string? Value)[] corrections) => new(xml, read =>
    {
        foreach (var (key, value) in corrections)
        {
            read.Put(key, value, Confidence.High, "Korrektur");
        }

        return read;
    });

    [Theory]
    [InlineData("xrechnung-ubl.xml")]
    [InlineData("facturx-en16931.xml")]
    [InlineData("peppol-creditnote.xml")]
    public async Task The_samples_are_valid(string sample) => Assert.DoesNotContain((await ValidateAsync(sample)).Findings, f => f.Severity == Severity.Error);

    [Fact]
    public async Task Sums_that_do_not_add_up_are_errors_and_say_both_amounts()
    {
        var (findings, _) = await ValidateAsync("xrechnung-ubl.xml", ("BT-112", "1300.00"), ("BG-25[1]/BT-131", "999.00"));

        var gross = Assert.Single(findings, f => f.RuleId == "BR-CO-15");
        Assert.Equal(("BT-112", Severity.Error), (gross.Location, gross.Severity));
        Assert.Contains("1300.00 ≠", gross.Message);
        Assert.Contains(findings, f => f.RuleId == "BR-CO-10");
        Assert.Contains(findings, f => f.RuleId == "BR-S-08" && f.Location == "BG-23[1]/BT-116");
        var line = Assert.Single(findings, f => f.RuleId == "PEPPOL-EN16931-R120");
        Assert.Equal(("BG-25[1]/BT-131", Severity.Warning), (line.Location, line.Severity));
    }

    [Fact]
    public async Task A_finding_after_a_deleted_line_points_at_the_line_the_page_shows()
    {
        // Line 1 is deleted, line 2 gets a wrong amount: the check sees one line, the page still calls it 2.
        var xml = Samples.Bytes("xrechnung-ubl.xml");
        var first = (await ReadAsync(xml)).Semantic.Items(SemanticCatalog.Lines)[0].All("BG-25[1]").Select(v => (v.Key, (string?)null));

        var (findings, _) = await ValidateAsync("xrechnung-ubl.xml", [.. first, ("BG-25[2]/BT-146", "1.00")]);

        Assert.Contains(findings, f => f.RuleId == "PEPPOL-EN16931-R120" && f.Location == "BG-25[2]/BT-131");
        Assert.DoesNotContain(findings, f => f.Location?.StartsWith("BG-25[1]", StringComparison.Ordinal) == true);
    }

    [Fact]
    public async Task XRechnung_rules_apply_only_to_XRechnung()
    {
        var (findings, _) = await ValidateAsync("xrechnung-ubl.xml", ("BT-10", null), ("BT-43", null));
        Assert.Contains(findings, f => f.RuleId == "BR-DE-15" && f.Location == "BT-10");
        Assert.Contains(findings, f => f.RuleId == "BR-DE-7" && f.Location == "BT-43");

        var facturx = await ValidateAsync("facturx-en16931.xml");
        Assert.Contains(facturx.Checks, c => c.Scope == CheckScope.XRechnung && !c.Performed);
        Assert.DoesNotContain(facturx.Findings, f => f.Scope == CheckScope.XRechnung);
    }

    [Fact]
    public async Task The_report_names_the_rules_that_were_checked()
    {
        var (_, checks) = await ValidateAsync("xrechnung-ubl.xml");

        Assert.Contains("BR-CO-26", checks.Single(c => c.Scope == CheckScope.En16931).Rules!);
        Assert.Contains("BR-DE-15", checks.Single(c => c.Scope == CheckScope.XRechnung).Rules!);
        Assert.Contains("PLAUS-IBAN", checks.Single(c => c.Scope == CheckScope.Plausibility).Rules!);
    }

    [Fact]
    public async Task A_correction_of_a_broken_file_can_make_it_valid()
    {
        // "500,00" breaks the schema of the original for ever; the invoice with the corrected amount does not.
        var broken = Encoding.UTF8.GetBytes(Samples.Text("xrechnung/simple-ubl.xml").Replace("<cbc:TaxExclusiveAmount currencyID=\"EUR\">314.86<", "<cbc:TaxExclusiveAmount currencyID=\"EUR\">314,86<", StringComparison.Ordinal));
        var format = (await ReadAsync(broken)).Format;

        var before = Correct(broken).Validate(format, Registry, Today).Findings;
        Assert.Contains(before, f => f.RuleId == InvoiceReader.Xsd && f.Severity == Severity.Error);

        var corrected = Correct(broken, ("BT-109", "314.86"));
        var after = corrected.Validate(format, Registry, Today).Findings;
        Assert.DoesNotContain(after, f => f.Severity == Severity.Error);
        Assert.Contains(after, f => f.RuleId == "XSD-ORIGINAL" && f.Severity == Severity.Info);
        Assert.NotNull(corrected.ToXRechnung(null, Today).Xml);
    }

    [Fact]
    public void Confirming_a_value_is_no_correction()
    {
        var xml = Samples.Bytes("xrechnung/simple-ubl.xml");
        Assert.False(Correct(xml, ("BT-109", "314.86")).IsCorrected);
        Assert.True(Correct(xml, ("BT-109", "314.87")).IsCorrected);
    }

    [Theory]
    [InlineData("DE12345", true)]
    [InlineData("DE123456788", false)]
    [InlineData("DE 123456788", false)]
    [InlineData("ATU12345678", false)]
    [InlineData("AT12345678", true)]
    [InlineData("CHE123456789MWST", false)]
    public void A_VAT_number_without_the_form_of_its_country_is_a_warning(string vat, bool isOdd)
    {
        var d = new SemanticDocument();
        d.Set("BT-31", vat);
        var finding = SemanticValidator.Validate(d, new ValidationOptions(false, Today)).Findings.SingleOrDefault(f => f.RuleId == "PLAUS-VATID");
        Assert.Equal(isOdd ? Severity.Warning : null, finding?.Severity);
    }

    [Fact]
    public void A_wrong_check_digit_of_an_IBAN_is_a_warning_as_in_the_official_rules()
    {
        var d = new SemanticDocument();
        d.Set("BT-84", "DE02120300000000202052");
        d.Put("BG-17[1]/BT-84", "DE02120300000000202053", Confidence.High, null);
        var findings = SemanticValidator.Validate(d, new ValidationOptions(false, Today)).Findings.Where(f => f.RuleId == "PLAUS-IBAN").ToList();
        Assert.Equal(["BT-84", "BG-17[1]/BT-84"], findings.Select(f => f.Location));
        Assert.All(findings, f => Assert.Equal(Severity.Warning, f.Severity));
    }

    [Fact]
    public void Codes_and_values_on_paper()
    {
        var d = new SemanticDocument();
        d.Set("BT-5", "EURO");
        d.Set("BT-40", "XX");
        d.Set("BT-31", "123456789");
        d.Set("BT-2", "31.02.2026");
        d.Set("BT-112", "1.234,50");
        var findings = SemanticValidator.Validate(d, new ValidationOptions(false, Today)).Findings;

        Assert.Contains(findings, f => f.RuleId == "BR-CL-04" && f.Location == "BT-5");
        Assert.Contains(findings, f => f.RuleId == "BR-CL-14" && f.Location == "BT-40");
        Assert.Contains(findings, f => f.RuleId == "BR-CO-09");
        Assert.Contains(findings, f => f.RuleId == "VALUE-DATE" && f.Severity == Severity.Error);
        Assert.Contains(findings, f => f.RuleId == "VALUE-NUMBER" && f.Location == "BT-112");
    }

    [Fact]
    public void The_net_amount_of_a_line_includes_its_allowances_and_charges()
    {
        var d = new SemanticDocument();
        d.Put("BG-25[1]/BT-129", "10", Confidence.High, null);
        d.Put("BG-25[1]/BT-146", "100", Confidence.High, null);
        d.Put("BG-25[1]/BT-131", "950", Confidence.High, null);
        bool IsOdd() => SemanticValidator.Validate(d, new ValidationOptions(false, Today)).Findings.Any(f => f.RuleId == "PLAUS-LINE");

        Assert.True(IsOdd());
        d.Put("BG-25[1]/BG-27[1]/BT-136", "60", Confidence.High, null);
        d.Put("BG-25[1]/BG-28[1]/BT-141", "10", Confidence.High, null);
        Assert.False(IsOdd());
    }

    [Fact]
    public void A_row_of_a_paper_invoice_that_was_not_understood_is_a_warning_that_names_it()
    {
        var d = TextInvoiceExtractor.Extract("Nettobetrag   1.000,00 €\nMusterposten A   20,00 €\nPrämie B   3,00 €\n19 % MwSt.   190,00 €\nGesamtbetrag   1.215,00 €\nAnzahlung   100,00 €\nZu zahlen   1.100,00 €").Semantic;
        var findings = SemanticValidator.Validate(d, new ValidationOptions(false, Today)).Findings;

        var gross = Assert.Single(findings, f => f.RuleId == "BR-CO-15");
        Assert.Equal((Severity.Warning, "BT-112"), (gross.Severity, gross.Location));
        Assert.Contains("„Musterposten A“ 20.00 (Zeile 2)", gross.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("≠", gross.Message, StringComparison.Ordinal);

        // The same totals in an electronic invoice are wrong, whoever reads them.
        Assert.Equal(Severity.Error, Assert.Single(SemanticValidator.Validate(d, new ValidationOptions(true, Today)).Findings, f => f.RuleId == "BR-CO-15").Severity);
    }

    [Theory]
    [InlineData("381", "-532.53", true)]
    [InlineData("381", "532.53", false)]
    [InlineData("384", "-532.53", false)]
    [InlineData("380", "-532.53", false)]
    public void A_credit_note_on_paper_with_minus_amounts_is_said(string type, string total, bool isSaid)
    {
        var d = new SemanticDocument();
        d.Set("BT-3", type);
        d.Set("BT-112", total);
        var finding = SemanticValidator.Validate(d, new ValidationOptions(false, Today)).Findings.SingleOrDefault(f => f.RuleId == "PLAUS-CREDIT");

        Assert.Equal(isSaid ? Severity.Warning : null, finding?.Severity);
        Assert.DoesNotContain(SemanticValidator.Validate(d, new ValidationOptions(true, Today)).Findings, f => f.RuleId == "PLAUS-CREDIT");
    }

    [Fact]
    public void Numbers_without_end_do_not_stop_the_validation()
    {
        var d = new SemanticDocument();
        foreach (var (id, value) in new[] { ("BT-129", "79228162514264337593543950335"), ("BT-146", "79228162514264337593543950335"), ("BT-149", "0.0000000001"), ("BT-131", "1") })
        {
            d.Put($"BG-25[1]/{id}", value, Confidence.High, null);
        }

        Assert.NotEmpty(SemanticValidator.Validate(d, new ValidationOptions(false, Today)).Findings);
    }

    [Fact]
    public void A_paper_invoice_is_not_failed_for_codes_that_are_never_printed()
    {
        var r = TextInvoiceExtractor.Extract(Samples.Text("paper-de.txt"));
        var report = SemanticValidator.Validate(r.Semantic, new ValidationOptions(false, Today));

        Assert.DoesNotContain(report.Findings, f => f.RuleId is "BR-01" or "BR-09" or "BR-23" or "BR-21");
        Assert.DoesNotContain(report.Findings, f => f.Severity == Severity.Error);
        Assert.Contains(report.Findings, f => f.RuleId == "PLAUS-READ" && f.Severity == Severity.Info);
        Assert.Contains(report.Checks, c => c.Scope == CheckScope.Content);
    }
}
