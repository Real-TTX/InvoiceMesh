using InvoiceMesh.Core.Extraction;
using InvoiceMesh.Core.Formats;
using InvoiceMesh.Core.Semantics;

namespace InvoiceMesh.Tests.Core;

public class ReaderTests
{
    private static readonly InvoiceReader Reader = new(new SpecificationRegistry());

    [Fact]
    public async Task XRechnung_in_UBL_is_recognised_by_content_not_by_name()
    {
        var result = await Reader.ReadAsync(Samples.Bytes("xrechnung-ubl.xml"), "irgendwas.pdf");

        Assert.Equal(FileKind.Xml, result.Format.Kind);
        Assert.Equal(InvoiceSyntax.Ubl, result.Format.Syntax);
        Assert.Equal("UBL 2.1", result.Format.SyntaxVersion);
        Assert.Equal("XRechnung", result.Format.Standard);
        Assert.Equal("3.0", result.Format.Version);
        Assert.True(result.Format.Rules.HasFlag(RuleSets.XRechnung));
        Assert.Contains(result.Format.Evidence, e => e.Contains("Endung", StringComparison.Ordinal));
        Assert.Equal(ExtractionMethod.Xml, result.Method);
    }

    [Fact]
    public async Task UBL_business_terms_are_read_with_their_paths()
    {
        var d = (await Reader.ReadAsync(Samples.Bytes("xrechnung-ubl.xml"), "x.xml")).Semantic;

        Assert.Equal("RE-2026-0815", d.Get("BT-1"));
        Assert.Equal("2026-10-01", d.Get("BT-2"));
        Assert.Equal("Nordlicht IT GmbH", d.Get("BT-27"));
        Assert.Equal("Nordlicht IT", d.Get("BT-28"));
        Assert.Equal("DE123456789", d.Get("BT-31"));
        Assert.Equal("EM", d.Get("BT-34-scheme"));
        Assert.Equal("1243.5", d.Get("BT-112"));
        Assert.Equal("193.5", d.Get("BT-110"));
        Assert.Equal("/Invoice/cbc:ID", d.Value("BT-1")!.Source);
        Assert.Equal(2, d.Items(SemanticCatalog.Lines).Count);
        Assert.Equal("HUR", d.Items(SemanticCatalog.Lines)[0].Get("BT-130"));
        Assert.Equal("Fachbuch", d.Items(SemanticCatalog.Lines)[1].Get("BT-153"));
        Assert.Equal(2, d.Items(SemanticCatalog.VatBreakdown).Count);
        Assert.Equal("7", d.Items(SemanticCatalog.VatBreakdown)[1].Get("BT-119"));
    }

    [Fact]
    public async Task CII_dates_become_iso_and_the_profile_EN16931_is_named()
    {
        var result = await Reader.ReadAsync(Samples.Bytes("facturx-en16931.xml"), "facture.xml");
        var d = result.Semantic;

        Assert.Equal(InvoiceSyntax.Cii, result.Format.Syntax);
        Assert.Equal("EN 16931", result.Format.Standard);
        Assert.Equal("2026-10-05", d.Get("BT-2"));
        Assert.Equal("2026-11-04", d.Get("BT-9"));
        Assert.Equal("FR32123456789", d.Get("BT-31"));
        Assert.Equal("DE987654321", d.Get("BT-48"));
        Assert.Equal("5.5", d.Items(SemanticCatalog.Lines)[0].Get("BT-152"));
        Assert.Equal("233.35", d.Get("BT-115"));
    }

    [Fact]
    public async Task A_UBL_credit_note_reads_its_lines()
    {
        var result = await Reader.ReadAsync(Samples.Bytes("peppol-creditnote.xml"), "cn.xml");

        Assert.Equal("CreditNote", result.Format.DocumentKind);
        Assert.Equal("Peppol BIS Billing", result.Format.Standard);
        Assert.Equal("381", result.Semantic.Get("BT-3"));
        Assert.Equal("4", result.Semantic.Items(SemanticCatalog.Lines)[0].Get("BT-129"));
        Assert.Equal("INV-8800", result.Semantic.Get("BT-25"));
    }

    [Fact]
    public async Task Raw_fields_carry_indexes_for_repeated_elements()
    {
        var raw = (await Reader.ReadAsync(Samples.Bytes("xrechnung-ubl.xml"), "x.xml")).SourceFields;

        Assert.Contains(raw, f => f.Path == "/Invoice/cac:InvoiceLine[2]/cac:Item/cbc:Name" && f.Value == "Fachbuch");
        Assert.Contains(raw, f => f.Path == "/Invoice/cbc:DocumentCurrencyCode" && f.Value == "EUR");
        Assert.Contains(raw, f => f.Path == "/Invoice/cac:InvoiceLine[1]/cbc:InvoicedQuantity/@unitCode" && f.Value == "HUR");
        Assert.Equal("/Invoice/cac:InvoiceLine/cac:Item/cbc:Name", new SourceField("/Invoice/cac:InvoiceLine[2]/cac:Item/cbc:Name", "x").Pattern);
    }

    [Fact]
    public async Task Unsupported_and_broken_files_are_reported_in_words()
    {
        var zip = await Reader.ReadAsync([0x50, 0x4B, 0x03, 0x04, 1, 2, 3], "rechnung.xml");
        Assert.Equal(FileKind.Unknown, zip.Format.Kind);
        Assert.Contains(zip.Messages, m => m.Code == "FORMAT-UNSUPPORTED");

        var broken = await Reader.ReadAsync("<Invoice><cbc:ID>"u8.ToArray(), "x.xml");
        Assert.Contains(broken.Messages, m => m.Code == "XML-MALFORMED" && m.Severity == MessageSeverity.Error);

        var other = await Reader.ReadAsync("<order><id>1</id></order>"u8.ToArray(), "x.xml");
        Assert.Contains(other.Messages, m => m.Code == "XML-NOT-INVOICE");
        Assert.Contains(other.SourceFields, f => f.Path == "/order/id");
    }

    [Fact]
    public async Task A_DTD_is_refused()
    {
        var xxe = "<?xml version=\"1.0\"?><!DOCTYPE x [<!ENTITY e SYSTEM \"file:///etc/passwd\">]><x>&e;</x>"u8.ToArray();
        var result = await Reader.ReadAsync(xxe, "x.xml");
        Assert.Contains(result.Messages, m => m.Code == "XML-MALFORMED");
    }

    [Fact]
    public async Task A_scan_without_ocr_says_so()
    {
        var png = new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, 0, 0 };
        var result = await Reader.ReadAsync(png, "scan.png");
        Assert.Equal(FileKind.Image, result.Format.Kind);
        Assert.Contains(result.Messages, m => m.Code == "OCR-UNAVAILABLE");
    }

    [Fact]
    public async Task A_custom_specification_is_found_before_the_built_in_ones()
    {
        var registry = new SpecificationRegistry([new Specification("urn:cen.eu:en16931:2017#compliant#urn:xeinkauf.de:kosit:xrechnung_3.0", false, "Mein Standard", "Mein Profil", "9.9", RuleSets.En16931, [])]);
        var result = await new InvoiceReader(registry).ReadAsync(Samples.Bytes("xrechnung-ubl.xml"), "x.xml");
        Assert.Equal("Mein Standard", result.Format.Standard);
        Assert.Contains(result.Format.Evidence, e => e.Contains("eigener Eintrag", StringComparison.Ordinal));
    }

    /// <summary>The official sample that has every group of the standard, in both syntaxes.</summary>
    [Theory]
    [InlineData("xrechnung/comprehensive-ubl.xml")]
    [InlineData("xrechnung/comprehensive-cii.xml")]
    public async Task Every_group_of_the_standard_is_read(string sample)
    {
        var result = await Reader.ReadAsync(Samples.Bytes(sample), "x.xml");
        var d = result.Semantic;

        // Payee, tax representative, place of delivery.
        Assert.Equal(("[Payee name]", "74"), (d.Get("BT-59"), d.Get("BT-60")));
        Assert.Equal(("[Seller tax representative name]", "DE124567"), (d.Get("BT-62"), d.Get("BT-63")));
        Assert.Equal(("[Deliver to party name]", "[Deliver to city]"), (d.Get("BT-70"), d.Get("BT-77")));

        // The accounting currency has a total of its own.
        Assert.Equal(("GBP", "2048.44", "2048.44"), (d.Get("BT-6"), d.Get("BT-110"), d.Get("BT-111")));

        // The second bank account.
        Assert.Equal("DE79000000001234567890", d.Get("BT-84"));
        var account = Assert.Single(d.Items(SemanticCatalog.FurtherAccounts));
        Assert.Equal(("DE16000000002345678901", "[Payment account name 2]"), (account.Get("BT-84"), account.Get("BT-85")));

        // The attachments, with the size of the file but without its content.
        Assert.Equal(2, d.Items(SemanticCatalog.Attachments).Count);
        var attachment = d.Items(SemanticCatalog.Attachments)[0];
        Assert.Equal(("01_15_Anhang_01.pdf", "application/pdf", "39"), (attachment.Get("BT-125"), attachment.Get("BT-125-mime"), attachment.Get(SemanticCatalog.AttachmentSize)));

        // Allowances and charges of the document and of a line, the properties and classes of the article.
        Assert.Equal(["Fixed long term", "Fixed long term 2"], d.Items(SemanticCatalog.Allowances).Select(a => a.Get("BT-97")));
        var line = d.Items(SemanticCatalog.Lines)[0];
        Assert.Equal(["20", "20"], line.Items(SemanticCatalog.LineAllowances).Select(a => a.Get("BT-136")));
        Assert.Equal(["Testing", "Testing 2"], line.Items(SemanticCatalog.LineCharges).Select(a => a.Get("BT-144")));
        Assert.Equal(["[Value]", "[Value 2]"], line.Items(SemanticCatalog.Attributes).Select(a => a.Get("BT-161")));
        Assert.Equal(["0721-880X", "0721-880XYZ"], line.Items(SemanticCatalog.Classifications).Select(a => a.Get("BT-158")));
        Assert.Equal("ABZ", line.Get("BT-128-scheme"));

        // Two notes are one text with both of them.
        Assert.Contains("Invoice Note Description 2", d.Get("BT-22"));
        Assert.DoesNotContain(result.Messages, m => m.Severity == MessageSeverity.Error);
    }

    private static async Task<SemanticDocument> ReadChangedAsync(string sample, Func<string, string> change)
    {
        var text = Samples.Text(sample);
        var changed = change(text);
        Assert.NotEqual(text, changed);
        return (await Reader.ReadAsync(System.Text.Encoding.UTF8.GetBytes(changed), "x.xml")).Semantic;
    }

    [Theory]
    [InlineData("EUR", "2048.44", "GBP", "1800.10")]
    [InlineData("GBP", "1800.10", "EUR", "2048.44")]
    public async Task The_tax_total_is_the_one_in_the_currency_of_the_invoice_whichever_stands_first(string first, string firstAmount, string second, string secondAmount)
    {
        var d = await ReadChangedAsync("xrechnung/comprehensive-cii.xml", t => t
            .Replace("currencyID=\"EUR\">2048.44</ram:TaxTotalAmount>", $"currencyID=\"{first}\">{firstAmount} </ram:TaxTotalAmount>", StringComparison.Ordinal)
            .Replace("currencyID=\"GBP\">2048.44</ram:TaxTotalAmount>", $"currencyID=\"{second}\">{secondAmount} </ram:TaxTotalAmount>", StringComparison.Ordinal));

        Assert.Equal(("EUR", "2048.44", "GBP", "1800.1"), (d.Get("BT-5"), d.Get("BT-110"), d.Get("BT-6"), SemanticDocument.Format(d.Decimal("BT-111")!.Value)));
    }

    [Theory]
    [InlineData("xrechnung/comprehensive-ubl.xml")]
    [InlineData("xrechnung/comprehensive-cii.xml")]
    public async Task An_indicator_may_be_a_number(string sample)
    {
        var d = await ReadChangedAsync(sample, t => t.Replace("Indicator>true<", "Indicator>1<", StringComparison.Ordinal).Replace("Indicator>false<", "Indicator>0<", StringComparison.Ordinal));

        Assert.Equal((2, 2), (d.Items(SemanticCatalog.Allowances).Count, d.Items(SemanticCatalog.Charges).Count));
        var line = d.Items(SemanticCatalog.Lines)[0];
        Assert.Equal((2, 2), (line.Items(SemanticCatalog.LineAllowances).Count, line.Items(SemanticCatalog.LineCharges).Count));
    }

    [Fact]
    public async Task The_creditor_id_is_no_identifier_of_the_seller()
    {
        const string sepa = "<cac:PartyIdentification><cbc:ID schemeID=\"SEPA\">DE98ZZZ09999999999</cbc:ID></cac:PartyIdentification>";
        const string gln = "<cac:PartyIdentification><cbc:ID schemeID=\"0088\">4012345000009</cbc:ID></cac:PartyIdentification>";
        const string before = "seller@email.de</cbc:EndpointID>";

        var both = await ReadChangedAsync("xrechnung/simple-ubl.xml", t => t.Replace(before, before + sepa + gln, StringComparison.Ordinal));
        Assert.Equal(("4012345000009", "0088", "DE98ZZZ09999999999"), (both.Get("BT-29"), both.Get("BT-29-scheme"), both.Get("BT-90")));

        var alone = await ReadChangedAsync("xrechnung/simple-ubl.xml", t => t.Replace(before, before + sepa, StringComparison.Ordinal));
        Assert.Equal((null, "DE98ZZZ09999999999"), (alone.Get("BT-29"), alone.Get("BT-90")));
    }

    [Fact]
    public async Task The_lines_below_a_line_are_read()
    {
        var d = (await Reader.ReadAsync(Samples.Bytes("xrechnung/sub-lines-ubl.xml"), "x.xml")).Semantic;
        var below = d.Items(SemanticCatalog.Lines)[0].Items(SemanticCatalog.SubLines);
        Assert.Equal(2, below.Count);
        Assert.Equal("1 1", below[0].Get("BT-126"));
        Assert.Equal("28", d.Lookup("BG-25[1]/BG-DEX-01[1]/BT-129")?.Value);
    }

    [Fact]
    public async Task What_is_said_about_a_value_names_the_value()
    {
        var text = Samples.Text("xrechnung/simple-ubl.xml").Replace("<cbc:IssueDate>2016-04-04<", "<cbc:IssueDate>4. April<", StringComparison.Ordinal)
            .Replace("<cbc:LineExtensionAmount currencyID=\"EUR\">26.07<", "<cbc:LineExtensionAmount currencyID=\"EUR\">26,07<", StringComparison.Ordinal);

        var messages = (await Reader.ReadAsync(System.Text.Encoding.UTF8.GetBytes(text), "x.xml")).Messages;

        Assert.Equal("BT-2", messages.Single(m => m.Code == "DATE-FORMAT").Key);
        Assert.Equal("BG-25[2]/BT-131", messages.Single(m => m.Code == "NUMBER-FORMAT").Key);
    }

    [Fact]
    public async Task What_the_model_has_no_place_for_is_said()
    {
        var text = Samples.Text("xrechnung/simple-ubl.xml").Replace("<cac:PaymentTerms>", "<cac:PaymentTerms><cbc:ID>30T</cbc:ID>", StringComparison.Ordinal);
        var result = await Reader.ReadAsync(System.Text.Encoding.UTF8.GetBytes(text), "x.xml");
        var left = Assert.Single(result.Messages, m => m.Code == XmlInvoiceReader.LeftCode);
        Assert.Contains("PaymentTerms/ID „30T“", left.Text);

        // The official samples have nothing that is not read.
        Assert.DoesNotContain((await Reader.ReadAsync(Samples.Bytes("xrechnung/comprehensive-ubl.xml"), "x.xml")).Messages, m => m.Code == XmlInvoiceReader.LeftCode);
    }
}
