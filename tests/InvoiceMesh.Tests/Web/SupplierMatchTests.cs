using InvoiceMesh.Core.Semantics;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services.Suppliers;

namespace InvoiceMesh.Tests.Web;

/// <summary>When two invoices are from the same supplier, and what is worth remembering.</summary>
public class SupplierMatchTests
{
    private static InvoiceParties Of(string? vat = null, string? tax = null, string? name = null, string? postCode = null)
    {
        var doc = new SemanticDocument();
        foreach (var (key, value) in new[] { ("BT-31", vat), ("BT-32", tax), ("BT-27", name), ("BT-38", postCode) })
        {
            doc.Set(key, value);
        }

        return InvoiceParties.Of(doc, doc, null);
    }

    private static readonly Supplier Known = new() { Name = "Muster & Söhne GmbH", NameKey = "mustersöhnegmbh", VatId = "DE123456789", TaxNumber = "1234567890", PostCode = "10115" };

    [Theory]
    [InlineData("DE 123 456 789", null, "MUSTER & SÖHNE GmbH", null, true)]
    [InlineData("DE123456789", null, "Muster und Söhne", "10115", true)]
    [InlineData("DE123456789", null, null, null, true)]
    [InlineData("DE123456789", null, "Ganz Anders AG", "80331", false)] // a reader that took the number of the buyer
    [InlineData("DE999999999", null, "Muster & Söhne GmbH", "10115", false)]
    [InlineData(null, "12/345/67890", "Muster & Söhne GmbH", null, true)]
    [InlineData(null, "12/345/67891", "Muster & Söhne GmbH", "10115", false)]
    [InlineData(null, null, "Muster & Söhne GmbH", "10115", true)]
    [InlineData(null, null, "Muster & Söhne GmbH", "10117", false)]
    [InlineData(null, null, "Muster & Söhne GmbH", null, false)]
    public void A_supplier_is_known_by_what_is_certain(string? vat, string? tax, string? name, string? postCode, bool isSame)
        => Assert.Equal(isSame, Of(vat, tax, name, postCode).SamenessWith(Known) > 0);

    [Theory]
    [InlineData("DE123456789", "Muster & Sohne GmbH", null, true)] // read a little differently
    [InlineData("DE123456789", null, "99999", true)]
    [InlineData("DE123456789", "Ganz Anders AG", null, false)]
    [InlineData("DE999999999", "Muster & Söhne GmbH", null, false)]
    [InlineData(null, "Muster & Söhne GmbH", null, false)]
    public void What_was_filled_in_for_a_supplier_is_about_that_one(string? vat, string? name, string? postCode, bool isSame)
        => Assert.Equal(isSame, Of(vat, null, name, postCode).IsPair(Of("DE 123 456 789").PairOf("mustersöhnegmbh")));

    [Fact]
    public void Without_a_number_only_the_very_name_is_the_same()
    {
        var pair = Of(name: "Muster & Söhne GmbH", postCode: "10115").PairOf(null);
        Assert.True(Of(name: "MUSTER & Söhne GmbH", postCode: "10115").IsPair(pair));
        Assert.False(Of(name: "Muster & Sohne GmbH", postCode: "10115").IsPair(pair));
        Assert.False(Of(name: "Muster & Söhne GmbH", postCode: "10117").IsPair(pair));
    }

    [Theory]
    [InlineData("a@b.example", null, true)]
    [InlineData("a@b.example", "EM", true)]
    [InlineData("a@b.example", "0088", false)]
    [InlineData("4012345000009", "0088", true)]
    [InlineData("4012345000009", "EM", false)]
    [InlineData("4012345000009", null, false)]
    public void An_electronic_address_and_its_kind_belong_together(string address, string? kind, bool isKind) => Assert.Equal(isKind, SupplierTerms.IsKindOf(address, kind));

    [Fact]
    public void A_buyer_is_what_the_invoice_says()
    {
        var read = new SemanticDocument();
        read.Set("BT-44", "Hansen & Söhne KG");
        read.Set("BT-53", "24103");
        var corrected = read.Clone();
        var buyer = InvoiceParties.Of(read, read, null);
        Assert.Equal("Hansen & Söhne KG, 24103", buyer.BuyerName);
        Assert.Equal(buyer.Buyer, InvoiceParties.Of(corrected, read, null).Buyer);
        corrected.Set("BT-50", "Am Markt 3"); // added by a person: the next invoice lacks it again
        Assert.Equal(buyer.Buyer, InvoiceParties.Of(corrected, read, null).Buyer);
        corrected.Set("BT-44", "Petersen OHG");
        Assert.NotEqual(buyer.Buyer, InvoiceParties.Of(corrected, read, null).Buyer);
        Assert.Equal(("", null), (InvoiceParties.Of(new SemanticDocument(), new SemanticDocument(), null).Buyer, InvoiceParties.Of(new SemanticDocument(), new SemanticDocument(), null).BuyerName));
    }

    [Fact]
    public void An_account_on_the_pages_counts_also_when_no_value_has_it()
    {
        var doc = new SemanticDocument();
        doc.Set("BT-84", "DE75 5121 0800 1245 1261 99");
        const string text = "IBAN: DE75 5121 0800 1245 1261 99\nAchtung, neues Konto: DE02 1203 0000 0000 2020 51";
        Assert.Equal(["DE75512108001245126199", "DE02120300000000202051"], InvoiceParties.Of(doc, doc, text).Accounts);
        doc.Set("BT-91", "DE02120300000000202051"); // the account of the buyer, for a direct debit
        Assert.Equal(["DE75512108001245126199"], InvoiceParties.Of(doc, doc, text).Accounts);
    }

    [Theory]
    [InlineData("Muster & Söhne GmbH", "Muster & Söhne GmbH & Co. KG", true)]
    [InlineData("Muster & Söhne GmbH", "Muster & Sohne GmbH", true)] // read by OCR
    [InlineData("Muster & Söhne GmbH", null, true)]
    [InlineData("Muster Handel GmbH", "Muster Technik GmbH", false)]
    [InlineData("Muster Nord GmbH", "Muster Süd GmbH", false)]
    [InlineData("ABC", "ABD", false)]
    public void A_name_can_be_read_a_little_differently(string one, string? other, bool isSame) => Assert.Equal(isSame, InvoiceParties.IsSameName(InvoiceParties.Plain(one), InvoiceParties.Plain(other)));

    [Theory]
    [InlineData("BT-41", "Anna Probe", true)]
    [InlineData("BT-10", "K-1", true)]
    [InlineData("BT-10", "991-12345-67", false)]
    [InlineData("BT-10", "04011000-1234512345-06", false)]
    [InlineData("BT-130", "C62", true)]
    [InlineData("BT-130", "H87", true)]
    [InlineData("BT-130", "HUR", false)]
    [InlineData("BT-20", "30 Tage netto", false)]
    [InlineData("BT-151", "E", false)]
    [InlineData("BT-84", "DE02120300000000202051", false)]
    public void What_decides_about_money_is_never_filled_in(string id, string value, bool isCertain) => Assert.Equal(isCertain, SupplierTerms.IsCertain(id, value));

    [Theory]
    [InlineData("30 Tage netto", true)]
    [InlineData("14 Tage 2 % Skonto, 30 Tage netto", true)]
    [InlineData("Zahlbar bis 31.12.2026", false)]
    [InlineData("Zahlbar bis 5. Januar 2027", false)]
    [InlineData("Bis 24.12. abzüglich 2 %", false)]
    [InlineData("Bitte 142,80 € überweisen", false)]
    public void Terms_of_payment_with_a_day_or_an_amount_belong_to_one_invoice(string terms, bool isKept) => Assert.Equal(isKept, SupplierTerms.IsWorthKeeping("BT-20", terms));

    [Fact]
    public void Every_term_is_one_of_the_catalog() => Assert.All(SupplierTerms.All, t => Assert.NotNull(SemanticCatalog.Field(t.Id)));
}
