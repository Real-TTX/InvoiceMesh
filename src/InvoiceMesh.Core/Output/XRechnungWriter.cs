using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using InvoiceMesh.Core.Extraction;
using InvoiceMesh.Core.Formats;
using InvoiceMesh.Core.Semantics;
using InvoiceMesh.Core.Xml;
using XmlText = InvoiceMesh.Core.Xml.XmlText;

namespace InvoiceMesh.Core.Output;

/// <summary>
/// Writes an XRechnung 3.0 from the semantic model, in UBL 2.1 (Invoice or CreditNote) or in UN/CEFACT CII D16B, in the order of elements the schemas
/// prescribe. It writes only what the model holds: nothing is filled in, and a value that is no number or no date is written as it is, so that the check that follows refuses it.
/// Whether the result is valid is decided by <see cref="XRechnungMaker"/>; the user's own schema plays no part in it.
/// </summary>
public static class XRechnungWriter
{
    /// <summary>The identifier of the Extension of XRechnung: lines below lines, payments for others, XML files as attachments. It exists for a UBL invoice and for CII, not for a UBL credit note.</summary>
    public const string Extension = SpecificationRegistry.XRechnung30 + "#conformant#urn:xeinkauf.de:kosit:extension:xrechnung_3.0";

    /// <summary>The identifier of the XRechnung about clean vehicles.</summary>
    public const string CleanVehicles = SpecificationRegistry.XRechnung30 + "#compliant#urn:xeinkauf.de:kosit:xrechnung:cvd_0.9";

    private static readonly XNamespace Cbc = XmlNames.Cbc;
    private static readonly XNamespace Cac = XmlNames.Cac;
    private static readonly XNamespace Rsm = XmlNames.Rsm;
    private static readonly XNamespace Ram = XmlNames.Ram;
    private static readonly XNamespace Udt = XmlNames.Udt;
    private static readonly XNamespace Qdt = XmlNames.Qdt;

    /// <summary>What one document is written with.</summary>
    /// <param name="Source">The XML the model was read from: the attached files are taken from there, the model only knows their names.</param>
    /// <param name="IsCopy">
    /// True to write the document as what the source is (its specification, its process, its kind of address), to check a corrected invoice by the rules that hold for it. False to make an XRechnung.
    /// </param>
    private sealed record Writing(SemanticDocument Doc, InvoiceSyntax Syntax, XElement? Source, bool IsCopy)
    {
        /// <summary>The currency of the amounts. An invoice that names none gets none: the check afterwards says that it is missing.</summary>
        public string Currency => Doc.Get("BT-5") ?? "";

        public bool IsCreditNote { get; init; }

        public string? Specification => IsCopy ? Doc.Get("BT-24") : SpecificationOf(Doc, Syntax);

        public string? Process => Doc.Get("BT-23") ?? (IsCopy ? null : SpecificationRegistry.PeppolProcess);

        /// <summary>The kind of an electronic address; an address with an @ and without a kind is an e-mail address (EM).</summary>
        public XAttribute? AddressScheme(string bt)
            => Doc.Get(bt + "-scheme") is { } scheme ? new XAttribute("schemeID", scheme) : !IsCopy && Doc.Get(bt)?.Contains('@', StringComparison.Ordinal) == true ? new XAttribute("schemeID", "EM") : null;

        public byte[]? File(SemanticItem attachment) => Source is null || attachment.Get(SemanticCatalog.AttachmentSize) is null ? null : XmlInvoiceReader.AttachedFile(Source, attachment.Origin);
    }

    /// <summary>Writes an XRechnung.</summary>
    /// <param name="source">The XML the model was read from (null for a scan), for the attached files.</param>
    public static byte[] Write(SemanticDocument d, InvoiceSyntax syntax, XElement? source = null) => Bytes(new Writing(d, syntax, source, false) { IsCreditNote = IsCreditNote(d) });

    /// <summary>Writes a corrected invoice as what it was before, in its own specification: for the check, not for anybody to send.</summary>
    public static byte[] WriteCopy(SemanticDocument d, InvoiceSyntax syntax, XElement source)
    {
        // UBL has a document of its own for a credit note. The source keeps the one it is, unless the correction is about exactly this.
        var type = (source.Element(Cbc + "InvoiceTypeCode") ?? source.Element(Cbc + "CreditNoteTypeCode"))?.Value.Trim();
        return Bytes(new Writing(d, syntax, source, true) { IsCreditNote = type == d.Get("BT-3") ? source.Name.LocalName == "CreditNote" : IsCreditNote(d) });
    }

    private static bool IsCreditNote(SemanticDocument d) => d.Get("BT-3") is { } type && Validation.CodeLists.CreditNoteTypes.Contains(type);

    /// <summary>The specification an XRechnung of this model needs: the Extension when something in it only exists there, the one of the source when it is a special one, else the plain one.</summary>
    public static string SpecificationOf(SemanticDocument d, InvoiceSyntax syntax)
    {
        if (string.Equals(d.Get("BT-24"), CleanVehicles, StringComparison.OrdinalIgnoreCase))
        {
            return CleanVehicles;
        }

        var hasExtension = syntax == InvoiceSyntax.Cii || !IsCreditNote(d);
        var needsExtension = d.Get("BT-24") == Extension
                             || syntax == InvoiceSyntax.Ubl && (d.Items(SemanticCatalog.ThirdPartyPayments).Count > 0 || d.Items(SemanticCatalog.Lines).Any(l => l.Items(SemanticCatalog.SubLines).Count > 0))
                             || d.Items(SemanticCatalog.Attachments).Any(a => a.Get("BT-125-mime") == "application/xml");
        return hasExtension && needsExtension ? Extension : SpecificationRegistry.XRechnung30;
    }

    private static byte[] Bytes(Writing w)
    {
        var xml = w.Syntax == InvoiceSyntax.Cii ? Cii(w) : Ubl(w);
        var settings = new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = true, IndentChars = "  ", NewLineChars = "\n" };
        using var stream = new MemoryStream();
        using (var writer = XmlWriter.Create(stream, settings))
        {
            xml.Save(writer);
        }

        return stream.ToArray();
    }

    // ------------------------------------------------------------------------------------------------------------ helpers

    /// <summary>An amount with at least two decimals. It is never rounded: an amount with more than two decimals violates the standard, and the check has to see it.</summary>
    private static string? Amount(string? value) => SemanticDocument.ParseDecimal(value) is { } d ? d.ToString("0.00##########", CultureInfo.InvariantCulture) : value;

    private static string? Number(string? value) => SemanticDocument.ParseDecimal(value) is { } d ? SemanticDocument.Format(d) : value;

    private static string? Date102(string? iso) => iso?.Replace("-", "", StringComparison.Ordinal);

    /// <summary>The terms of payment. A line with "#" in front is a discount for early payment in the notation of XRechnung, which wants a line break after the last one (BR-DE-18).</summary>
    private static string? Terms(string? text) => text is not null && text.Split('\n').Any(l => l.TrimStart().StartsWith('#')) ? text.TrimEnd('\n') + "\n" : text;

    /// <summary>An element with text, or nothing when there is no value (XElement leaves a null child out).</summary>
    private static XElement? E(XName name, string? value, params object?[] attributes)
        => string.IsNullOrWhiteSpace(value) ? null : new XElement(name, attributes.Where(a => a is not null), XmlText.Clean(value));

    /// <summary>An element with children, or nothing when none of them has a value.</summary>
    private static XElement? G(XName name, params object?[] content)
    {
        var children = content.Where(c => c is not null).ToList();
        return children.Any(c => c is XElement or IEnumerable<XElement?> && (c as IEnumerable<XElement?>)?.Any(e => e is not null) != false) ? new XElement(name, children) : null;
    }

    private static XAttribute? Attribute(string name, string? value) => string.IsNullOrWhiteSpace(value) ? null : new XAttribute(name, value);

    // ------------------------------------------------------------------------------------------------------------ UBL

    private static XDocument Ubl(Writing w)
    {
        var d = w.Doc;
        var credit = w.IsCreditNote;
        XNamespace root = credit ? XmlNames.UblCreditNote : XmlNames.UblInvoice;
        XAttribute Cur() => new("currencyID", w.Currency);
        XElement? Money(XName name, string bt) => E(name, Amount(d.Get(bt)), Cur());
        XElement? Reference(string name, string bt) => G(Cac + name, E(Cbc + "ID", d.Get(bt)));

        var body = new XElement(root + (credit ? "CreditNote" : "Invoice"),
            new XAttribute(XNamespace.Xmlns + "cac", XmlNames.Cac),
            new XAttribute(XNamespace.Xmlns + "cbc", XmlNames.Cbc),
            E(Cbc + "CustomizationID", w.Specification),
            E(Cbc + "ProfileID", w.Process),
            E(Cbc + "ID", d.Get("BT-1")),
            E(Cbc + "IssueDate", d.Get("BT-2")),
            credit ? null : E(Cbc + "DueDate", d.Get("BT-9")),
            credit ? E(Cbc + "TaxPointDate", d.Get("BT-7")) : null,
            E(Cbc + (credit ? "CreditNoteTypeCode" : "InvoiceTypeCode"), d.Get("BT-3")),
            E(Cbc + "Note", d.Get("BT-22")),
            credit ? null : E(Cbc + "TaxPointDate", d.Get("BT-7")),
            E(Cbc + "DocumentCurrencyCode", d.Get("BT-5")),
            E(Cbc + "TaxCurrencyCode", d.Get("BT-6")),
            E(Cbc + "AccountingCost", d.Get("BT-19")),
            E(Cbc + "BuyerReference", d.Get("BT-10")),
            G(Cac + "InvoicePeriod", E(Cbc + "StartDate", d.Get("BT-73")), E(Cbc + "EndDate", d.Get("BT-74")), E(Cbc + "DescriptionCode", d.Get("BT-8"))),
            d.Get("BT-13") is null && d.Get("BT-14") is null ? null : new XElement(Cac + "OrderReference", new XElement(Cbc + "ID", d.Get("BT-13") ?? "NA"), E(Cbc + "SalesOrderID", d.Get("BT-14"))),
            UblInvoiceReference(d.Get("BT-25"), d.Get("BT-26")),
            d.Items(SemanticCatalog.FurtherInvoices).Select(i => UblInvoiceReference(i.Get("BT-25"), i.Get("BT-26"))),
            Reference("DespatchDocumentReference", "BT-16"),
            Reference("ReceiptDocumentReference", "BT-15"),
            credit ? null : Reference("OriginatorDocumentReference", "BT-17"),
            Reference("ContractDocumentReference", "BT-12"),
            G(Cac + "AdditionalDocumentReference", E(Cbc + "ID", d.Get("BT-18"), Attribute("schemeID", d.Get("BT-18-scheme"))), d.Get("BT-18") is null ? null : new XElement(Cbc + "DocumentTypeCode", "130")),
            credit && d.Get("BT-11") is not null ? new XElement(Cac + "AdditionalDocumentReference", E(Cbc + "ID", d.Get("BT-11")), new XElement(Cbc + "DocumentTypeCode", "50")) : null,
            d.Items(SemanticCatalog.Attachments).Select(a => UblAttachment(w, a)),
            credit ? Reference("OriginatorDocumentReference", "BT-17") : Reference("ProjectReference", "BT-11"),
            new XElement(Cac + "AccountingSupplierParty", UblParty(w, seller: true)),
            new XElement(Cac + "AccountingCustomerParty", UblParty(w, seller: false)),
            G(Cac + "PayeeParty",
                G(Cac + "PartyIdentification", E(Cbc + "ID", d.Get("BT-60"), Attribute("schemeID", d.Get("BT-60-scheme")))),
                G(Cac + "PartyName", E(Cbc + "Name", d.Get("BT-59"))),
                G(Cac + "PartyLegalEntity", E(Cbc + "CompanyID", d.Get("BT-61"), Attribute("schemeID", d.Get("BT-61-scheme"))))),
            G(Cac + "TaxRepresentativeParty",
                G(Cac + "PartyName", E(Cbc + "Name", d.Get("BT-62"))),
                UblAddress(Cac + "PostalAddress", d, "BT-64", "BT-65", "BT-164", "BT-66", "BT-67", "BT-68", "BT-69"),
                UblTaxScheme(d.Get("BT-63"), "VAT")),
            G(Cac + "Delivery",
                E(Cbc + "ActualDeliveryDate", d.Get("BT-72")),
                G(Cac + "DeliveryLocation",
                    E(Cbc + "ID", d.Get("BT-71"), Attribute("schemeID", d.Get("BT-71-scheme"))),
                    UblAddress(Cac + "Address", d, "BT-75", "BT-76", "BT-165", "BT-77", "BT-78", "BT-79", "BT-80")),
                G(Cac + "DeliveryParty", G(Cac + "PartyName", E(Cbc + "Name", d.Get("BT-70"))))),
            UblMeans(w, d.Get, isFirst: true),
            d.Items(SemanticCatalog.FurtherAccounts).Select(a => UblMeans(w, a.Get, isFirst: false)),
            G(Cac + "PaymentTerms", E(Cbc + "Note", Terms(d.Get("BT-20")))),
            credit ? null : d.Items(SemanticCatalog.ThirdPartyPayments).Select(p => new XElement(Cac + "PrepaidPayment",
                E(Cbc + "ID", p.Get("BT-DEX-001")), E(Cbc + "PaidAmount", Amount(p.Get("BT-DEX-002")), Cur()), E(Cbc + "InstructionID", p.Get("BT-DEX-003")))),
            d.Items(SemanticCatalog.Allowances).Select(a => UblAllowance(a, false, w.Currency)),
            d.Items(SemanticCatalog.Charges).Select(c => UblAllowance(c, true, w.Currency)),
            d.Get("BT-110") is null && d.Items(SemanticCatalog.VatBreakdown).Count == 0 ? null : new XElement(Cac + "TaxTotal",
                Money(Cbc + "TaxAmount", "BT-110") ?? (w.IsCopy ? null : new XElement(Cbc + "TaxAmount", Cur(), "0.00")),
                d.Items(SemanticCatalog.VatBreakdown).Select(v => new XElement(Cac + "TaxSubtotal",
                    E(Cbc + "TaxableAmount", Amount(v.Get("BT-116")), Cur()),
                    E(Cbc + "TaxAmount", Amount(v.Get("BT-117")), Cur()),
                    UblCategory(Cac + "TaxCategory", v.Get("BT-118"), BreakdownRate(w, v), v.Get("BT-121"), v.Get("BT-120"))))),
            G(Cac + "TaxTotal", E(Cbc + "TaxAmount", Amount(d.Get("BT-111")), Attribute("currencyID", d.Get("BT-6")))),
            new XElement(Cac + "LegalMonetaryTotal",
                Money(Cbc + "LineExtensionAmount", "BT-106"),
                Money(Cbc + "TaxExclusiveAmount", "BT-109"),
                Money(Cbc + "TaxInclusiveAmount", "BT-112"),
                Money(Cbc + "AllowanceTotalAmount", "BT-107"),
                Money(Cbc + "ChargeTotalAmount", "BT-108"),
                Money(Cbc + "PrepaidAmount", "BT-113"),
                Money(Cbc + "PayableRoundingAmount", "BT-114"),
                Money(Cbc + "PayableAmount", "BT-115")),
            Numbered(w, d.Items(SemanticCatalog.Lines)).Select(l => UblLine(w, l.Line, l.Number, credit ? "CreditNoteLine" : "InvoiceLine")));
        return new XDocument(new XDeclaration("1.0", "UTF-8", null), body);
    }

    /// <summary>The rate of a row of the breakdown. "Not subject to VAT" (O) has none in EN 16931, but XRechnung wants one in every row (BR-DE-14): it is 0.</summary>
    private static string? BreakdownRate(Writing w, SemanticItem row) => row.Get("BT-119") ?? (!w.IsCopy && row.Get("BT-118") == "O" ? "0" : null);

    private static XElement? UblInvoiceReference(string? number, string? date)
        => G(Cac + "BillingReference", G(Cac + "InvoiceDocumentReference", E(Cbc + "ID", number), E(Cbc + "IssueDate", date)));

    private static XElement UblAttachment(Writing w, SemanticItem a)
    {
        var file = w.File(a);
        return new XElement(Cac + "AdditionalDocumentReference",
            E(Cbc + "ID", a.Get("BT-122")),
            E(Cbc + "DocumentDescription", a.Get("BT-123")),
            G(Cac + "Attachment",
                file is null ? null : new XElement(Cbc + "EmbeddedDocumentBinaryObject", Attribute("mimeCode", a.Get("BT-125-mime")), Attribute("filename", a.Get("BT-125")), Convert.ToBase64String(file)),
                G(Cac + "ExternalReference", E(Cbc + "URI", a.Get("BT-124")))));
    }

    private static XElement? UblAddress(XName name, SemanticDocument d, string street, string more, string third, string city, string zone, string region, string country)
        => G(name,
            E(Cbc + "StreetName", d.Get(street)),
            E(Cbc + "AdditionalStreetName", d.Get(more)),
            E(Cbc + "CityName", d.Get(city)),
            E(Cbc + "PostalZone", d.Get(zone)),
            E(Cbc + "CountrySubentity", d.Get(region)),
            G(Cac + "AddressLine", E(Cbc + "Line", d.Get(third))),
            G(Cac + "Country", E(Cbc + "IdentificationCode", d.Get(country))));

    private static XElement? UblTaxScheme(string? number, string scheme)
        => number is null ? null : new XElement(Cac + "PartyTaxScheme", E(Cbc + "CompanyID", number), new XElement(Cac + "TaxScheme", new XElement(Cbc + "ID", scheme)));

    private static XElement UblParty(Writing w, bool seller)
    {
        var d = w.Doc;
        string Id(int sellerBt, int buyerBt) => "BT-" + (seller ? sellerBt : buyerBt);
        string? V(int sellerBt, int buyerBt) => d.Get(Id(sellerBt, buyerBt));
        XElement? Identification(string? id, string? scheme) => G(Cac + "PartyIdentification", E(Cbc + "ID", id, Attribute("schemeID", scheme)));
        var endpoint = Id(34, 49);
        return new XElement(Cac + "Party",
            E(Cbc + "EndpointID", d.Get(endpoint), w.AddressScheme(endpoint)),
            Identification(V(29, 46), d.Get(Id(29, 46) + "-scheme")),
            seller ? d.Items(SemanticCatalog.FurtherSellerIds).Select(i => Identification(i.Get("BT-29"), i.Get("BT-29-scheme"))) : null,
            seller ? Identification(d.Get("BT-90"), "SEPA") : null,
            G(Cac + "PartyName", E(Cbc + "Name", V(28, 45))),
            UblAddress(Cac + "PostalAddress", d, Id(35, 50), Id(36, 51), Id(162, 163), Id(37, 52), Id(38, 53), Id(39, 54), Id(40, 55)),
            UblTaxScheme(V(31, 48), "VAT"),
            seller ? UblTaxScheme(d.Get("BT-32"), "FC") : null,
            G(Cac + "PartyLegalEntity",
                E(Cbc + "RegistrationName", V(27, 44)),
                E(Cbc + "CompanyID", V(30, 47), Attribute("schemeID", d.Get(Id(30, 47) + "-scheme"))),
                seller ? E(Cbc + "CompanyLegalForm", d.Get("BT-33")) : null),
            G(Cac + "Contact", E(Cbc + "Name", V(41, 56)), E(Cbc + "Telephone", V(42, 57)), E(Cbc + "ElectronicMail", V(43, 58))));
    }

    /// <summary>A way to pay. A UBL file repeats the code and the reference for every further account.</summary>
    private static XElement? UblMeans(Writing w, Func<string, string?> value, bool isFirst)
    {
        var d = w.Doc;
        var code = value("BT-81") ?? d.Get("BT-81");
        if (code is null)
        {
            return null;
        }

        return new XElement(Cac + "PaymentMeans",
            E(Cbc + "PaymentMeansCode", code, isFirst ? Attribute("name", d.Get("BT-82")) : null),
            isFirst && w.IsCreditNote ? E(Cbc + "PaymentDueDate", d.Get("BT-9")) : null,
            E(Cbc + "PaymentID", d.Get("BT-83")),
            value("BT-87") is null && value("BT-88") is null ? null : new XElement(Cac + "CardAccount",
                E(Cbc + "PrimaryAccountNumberID", value("BT-87")),
                new XElement(Cbc + "NetworkID", "NA"), // The schema wants a card network, EN 16931 has no term for one.
                E(Cbc + "HolderName", value("BT-88"))),
            G(Cac + "PayeeFinancialAccount", E(Cbc + "ID", value("BT-84")), E(Cbc + "Name", value("BT-85")), G(Cac + "FinancialInstitutionBranch", E(Cbc + "ID", value("BT-86")))),
            isFirst ? G(Cac + "PaymentMandate", E(Cbc + "ID", d.Get("BT-89")), G(Cac + "PayerFinancialAccount", E(Cbc + "ID", d.Get("BT-91")))) : null);
    }

    private static XElement UblAllowance(SemanticItem a, bool charge, string currency)
    {
        string? V(int allowanceBt, int chargeBt) => a.Get("BT-" + (charge ? chargeBt : allowanceBt));
        return UblAllowance(charge, currency, V(98, 105), V(97, 104), V(94, 101), V(92, 99), V(93, 100), UblCategory(Cac + "TaxCategory", V(95, 102), V(96, 103), null, null));
    }

    private static XElement UblAllowance(bool charge, string currency, string? code, string? reason, string? percent, string? amount, string? basis, XElement? category)
        => new(Cac + "AllowanceCharge",
            new XElement(Cbc + "ChargeIndicator", charge ? "true" : "false"),
            E(Cbc + "AllowanceChargeReasonCode", code),
            E(Cbc + "AllowanceChargeReason", reason),
            E(Cbc + "MultiplierFactorNumeric", Number(percent)),
            E(Cbc + "Amount", Amount(amount), new XAttribute("currencyID", currency)),
            E(Cbc + "BaseAmount", Amount(basis), new XAttribute("currencyID", currency)),
            category);

    private static XElement? UblCategory(XName name, string? category, string? rate, string? exemptionCode, string? exemptionReason)
        => category is null && rate is null ? null : new XElement(name,
            E(Cbc + "ID", category),
            E(Cbc + "Percent", Number(rate)),
            E(Cbc + "TaxExemptionReasonCode", exemptionCode),
            E(Cbc + "TaxExemptionReason", exemptionReason),
            new XElement(Cac + "TaxScheme", new XElement(Cbc + "ID", "VAT")));

    /// <summary>
    /// The lines with the number each is written with. A line without one, or with the number of another line, gets the next free number: the standard wants a number that names one line, and the
    /// receiver refers to it. A copy says what the invoice says, so that the check sees what is missing.
    /// </summary>
    private static IEnumerable<(SemanticItem Line, string? Number)> Numbered(Writing w, IReadOnlyList<SemanticItem> lines)
    {
        var numbers = w.IsCopy ? null : LineNumbers.Unique(lines);
        return lines.Select((l, i) => (l, numbers is null ? l.Get(LineNumbers.Term) : numbers[i]));
    }

    private static XElement UblLine(Writing w, SemanticItem l, string? number, string name)
    {
        XAttribute Cur() => new("currencyID", w.Currency);
        var unit = l.Get("BT-130");
        var allowances = l.Items(SemanticCatalog.LineAllowances).Select(a => UblAllowance(false, w.Currency, a.Get("BT-140"), a.Get("BT-139"), a.Get("BT-138"), a.Get("BT-136"), a.Get("BT-137"), null))
            .Concat(l.Items(SemanticCatalog.LineCharges).Select(c => UblAllowance(true, w.Currency, c.Get("BT-145"), c.Get("BT-144"), c.Get("BT-143"), c.Get("BT-141"), c.Get("BT-142"), null)));
        return new XElement(Cac + name,
            E(Cbc + "ID", number),
            E(Cbc + "Note", l.Get("BT-127")),
            E(Cbc + (w.IsCreditNote ? "CreditedQuantity" : "InvoicedQuantity"), Number(l.Get("BT-129")), Attribute("unitCode", unit)),
            E(Cbc + "LineExtensionAmount", Amount(l.Get("BT-131")), Cur()),
            E(Cbc + "AccountingCost", l.Get("BT-133")),
            G(Cac + "InvoicePeriod", E(Cbc + "StartDate", l.Get("BT-134")), E(Cbc + "EndDate", l.Get("BT-135"))),
            G(Cac + "OrderLineReference", E(Cbc + "LineID", l.Get("BT-132"))),
            l.Get("BT-128") is null ? null : new XElement(Cac + "DocumentReference", E(Cbc + "ID", l.Get("BT-128"), Attribute("schemeID", l.Get("BT-128-scheme"))), new XElement(Cbc + "DocumentTypeCode", "130")),
            allowances,
            new XElement(Cac + "Item",
                E(Cbc + "Description", l.Get("BT-154")),
                E(Cbc + "Name", l.Get("BT-153")),
                G(Cac + "BuyersItemIdentification", E(Cbc + "ID", l.Get("BT-156"))),
                G(Cac + "SellersItemIdentification", E(Cbc + "ID", l.Get("BT-155"))),
                G(Cac + "StandardItemIdentification", E(Cbc + "ID", l.Get("BT-157"), Attribute("schemeID", l.Get("BT-157-scheme")))),
                G(Cac + "OriginCountry", E(Cbc + "IdentificationCode", l.Get("BT-159"))),
                l.Items(SemanticCatalog.Classifications).Select(c => G(Cac + "CommodityClassification",
                    E(Cbc + "ItemClassificationCode", c.Get("BT-158"), Attribute("listID", c.Get("BT-158-scheme")), Attribute("listVersionID", c.Get("BT-158-version"))))),
                UblCategory(Cac + "ClassifiedTaxCategory", l.Get("BT-151"), l.Get("BT-152"), null, null),
                l.Items(SemanticCatalog.Attributes).Select(a => G(Cac + "AdditionalItemProperty", E(Cbc + "Name", a.Get("BT-160")), E(Cbc + "Value", a.Get("BT-161"))))),
            G(Cac + "Price",
                E(Cbc + "PriceAmount", Number(l.Get("BT-146")), Cur()),
                E(Cbc + "BaseQuantity", Number(l.Get("BT-149")), Attribute("unitCode", l.Get("BT-150") ?? (w.IsCopy ? null : unit))),
                l.Get("BT-147") is null && l.Get("BT-148") is null ? null : new XElement(Cac + "AllowanceCharge",
                    new XElement(Cbc + "ChargeIndicator", "false"),
                    new XElement(Cbc + "Amount", Cur(), Number(l.Get("BT-147")) ?? "0"),
                    E(Cbc + "BaseAmount", Number(l.Get("BT-148")), Cur()))),
            w.IsCreditNote ? null : Numbered(w, l.Items(SemanticCatalog.SubLines)).Select(s => UblLine(w, s.Line, s.Number, "SubInvoiceLine")));
    }

    // ------------------------------------------------------------------------------------------------------------ CII

    private static XElement? CiiDate(XName name, string? iso)
        => iso is null ? null : new XElement(name, new XElement(Udt + "DateTimeString", new XAttribute("format", "102"), Date102(iso)));

    private static XDocument Cii(Writing w)
    {
        var d = w.Doc;
        XElement? Money(XName name, string bt, string? currency = null) => E(name, Amount(d.Get(bt)), Attribute("currencyID", currency));
        XElement? Reference(string name, string bt) => G(Ram + name, E(Ram + "IssuerAssignedID", d.Get(bt)));
        XElement? Typed(string bt, string type) => d.Get(bt) is null ? null : new XElement(Ram + "AdditionalReferencedDocument",
            E(Ram + "IssuerAssignedID", d.Get(bt)), new XElement(Ram + "TypeCode", type), E(Ram + "ReferenceTypeCode", d.Get(bt + "-scheme")));

        var body = new XElement(Rsm + "CrossIndustryInvoice",
            new XAttribute(XNamespace.Xmlns + "rsm", XmlNames.Rsm),
            new XAttribute(XNamespace.Xmlns + "ram", XmlNames.Ram),
            new XAttribute(XNamespace.Xmlns + "qdt", XmlNames.Qdt),
            new XAttribute(XNamespace.Xmlns + "udt", XmlNames.Udt),
            new XElement(Rsm + "ExchangedDocumentContext",
                G(Ram + "BusinessProcessSpecifiedDocumentContextParameter", E(Ram + "ID", w.Process)),
                G(Ram + "GuidelineSpecifiedDocumentContextParameter", E(Ram + "ID", w.Specification))),
            new XElement(Rsm + "ExchangedDocument",
                E(Ram + "ID", d.Get("BT-1")),
                E(Ram + "TypeCode", d.Get("BT-3")),
                CiiDate(Ram + "IssueDateTime", d.Get("BT-2")),
                Notes(d.Get("BT-22")).Select(n => new XElement(Ram + "IncludedNote", E(Ram + "Content", n.Text), E(Ram + "SubjectCode", n.Subject)))),
            new XElement(Rsm + "SupplyChainTradeTransaction",
                Numbered(w, d.Items(SemanticCatalog.Lines)).Select(l => CiiLine(w, l.Line, l.Number)),
                new XElement(Ram + "ApplicableHeaderTradeAgreement",
                    E(Ram + "BuyerReference", d.Get("BT-10")),
                    CiiParty(w, seller: true),
                    CiiParty(w, seller: false),
                    G(Ram + "SellerTaxRepresentativeTradeParty",
                        E(Ram + "Name", d.Get("BT-62")),
                        CiiAddress(d, "BT-64", "BT-65", "BT-164", "BT-66", "BT-67", "BT-68", "BT-69"),
                        G(Ram + "SpecifiedTaxRegistration", E(Ram + "ID", d.Get("BT-63"), new XAttribute("schemeID", "VA")))),
                    Reference("SellerOrderReferencedDocument", "BT-14"),
                    Reference("BuyerOrderReferencedDocument", "BT-13"),
                    Reference("ContractReferencedDocument", "BT-12"),
                    d.Items(SemanticCatalog.Attachments).Select(a => CiiAttachment(w, a)),
                    Typed("BT-17", "50"),
                    Typed("BT-18", "130"),
                    d.Get("BT-11") is null ? null : new XElement(Ram + "SpecifiedProcuringProject", E(Ram + "ID", d.Get("BT-11")), new XElement(Ram + "Name", "Project reference"))),
                new XElement(Ram + "ApplicableHeaderTradeDelivery",
                    G(Ram + "ShipToTradeParty",
                        CiiId(d, "BT-71"),
                        E(Ram + "Name", d.Get("BT-70")),
                        CiiAddress(d, "BT-75", "BT-76", "BT-165", "BT-77", "BT-78", "BT-79", "BT-80")),
                    G(Ram + "ActualDeliverySupplyChainEvent", CiiDate(Ram + "OccurrenceDateTime", d.Get("BT-72"))),
                    Reference("DespatchAdviceReferencedDocument", "BT-16"),
                    Reference("ReceivingAdviceReferencedDocument", "BT-15")),
                new XElement(Ram + "ApplicableHeaderTradeSettlement",
                    E(Ram + "CreditorReferenceID", d.Get("BT-90")),
                    E(Ram + "PaymentReference", d.Get("BT-83")),
                    E(Ram + "TaxCurrencyCode", d.Get("BT-6")),
                    E(Ram + "InvoiceCurrencyCode", d.Get("BT-5")),
                    G(Ram + "PayeeTradeParty",
                        CiiId(d, "BT-60"),
                        E(Ram + "Name", d.Get("BT-59")),
                        G(Ram + "SpecifiedLegalOrganization", E(Ram + "ID", d.Get("BT-61"), Attribute("schemeID", d.Get("BT-61-scheme"))))),
                    CiiMeans(d, d.Get, isFirst: true),
                    d.Items(SemanticCatalog.FurtherAccounts).Select(a => CiiMeans(d, a.Get, isFirst: false)),
                    d.Items(SemanticCatalog.VatBreakdown).Select((v, i) => new XElement(Ram + "ApplicableTradeTax",
                        E(Ram + "CalculatedAmount", Amount(v.Get("BT-117"))),
                        new XElement(Ram + "TypeCode", "VAT"),
                        E(Ram + "ExemptionReason", v.Get("BT-120")),
                        E(Ram + "BasisAmount", Amount(v.Get("BT-116"))),
                        E(Ram + "CategoryCode", v.Get("BT-118")),
                        E(Ram + "ExemptionReasonCode", v.Get("BT-121")),
                        i > 0 || d.Get("BT-7") is null ? null : new XElement(Ram + "TaxPointDate", new XElement(Udt + "DateString", new XAttribute("format", "102"), Date102(d.Get("BT-7")))),
                        i > 0 ? null : E(Ram + "DueDateTypeCode", d.Get("BT-8") switch { "3" => "5", "35" => "29", "432" => "72", var c => c }),
                        E(Ram + "RateApplicablePercent", Number(BreakdownRate(w, v))))),
                    G(Ram + "BillingSpecifiedPeriod", CiiDate(Ram + "StartDateTime", d.Get("BT-73")), CiiDate(Ram + "EndDateTime", d.Get("BT-74"))),
                    d.Items(SemanticCatalog.Allowances).Select(a => CiiAllowance(a, false)),
                    d.Items(SemanticCatalog.Charges).Select(c => CiiAllowance(c, true)),
                    G(Ram + "SpecifiedTradePaymentTerms", E(Ram + "Description", Terms(d.Get("BT-20"))), CiiDate(Ram + "DueDateDateTime", d.Get("BT-9")), E(Ram + "DirectDebitMandateID", d.Get("BT-89"))),
                    new XElement(Ram + "SpecifiedTradeSettlementHeaderMonetarySummation",
                        Money(Ram + "LineTotalAmount", "BT-106"),
                        Money(Ram + "ChargeTotalAmount", "BT-108"),
                        Money(Ram + "AllowanceTotalAmount", "BT-107"),
                        Money(Ram + "TaxBasisTotalAmount", "BT-109"),
                        Money(Ram + "TaxTotalAmount", "BT-110", w.Currency),
                        Money(Ram + "TaxTotalAmount", "BT-111", d.Get("BT-6")),
                        Money(Ram + "RoundingAmount", "BT-114"),
                        Money(Ram + "GrandTotalAmount", "BT-112"),
                        Money(Ram + "TotalPrepaidAmount", "BT-113"),
                        Money(Ram + "DuePayableAmount", "BT-115")),
                    CiiInvoiceReference(d.Get("BT-25"), d.Get("BT-26")), // The schema of CII has room for one; the maker names the others as lost.
                    G(Ram + "ReceivableSpecifiedTradeAccountingAccount", E(Ram + "ID", d.Get("BT-19"))))));
        return new XDocument(new XDeclaration("1.0", "UTF-8", null), body);
    }

    /// <summary>The notes of the invoice: CII has an element for the subject (BT-21), the model and UBL write it in front of the text ("#AAI#..."). A line without a subject belongs to the note above it.</summary>
    private static IEnumerable<(string? Subject, string Text)> Notes(string? text)
    {
        string? subject = null;
        var lines = new List<string>();
        foreach (var line in (text ?? "").Split('\n'))
        {
            var end = line.StartsWith('#') ? line.IndexOf('#', 1) : -1;
            if (end is > 1 and <= 4 && line[1..end].All(char.IsAsciiLetterOrDigit))
            {
                if (string.Join('\n', lines).Trim() is { Length: > 0 } before)
                {
                    yield return (subject, before);
                }

                subject = line[1..end];
                lines = [line[(end + 1)..]];
            }
            else
            {
                lines.Add(line);
            }
        }

        if (string.Join('\n', lines).Trim() is { Length: > 0 } last)
        {
            yield return (subject, last);
        }
    }

    /// <summary>An identifier with a scheme is a GlobalID in CII, one without is an ID.</summary>
    private static XElement? CiiId(string? id, string? scheme) => scheme is null ? E(Ram + "ID", id) : E(Ram + "GlobalID", id, new XAttribute("schemeID", scheme));

    private static XElement? CiiId(SemanticDocument d, string bt) => CiiId(d.Get(bt), d.Get(bt + "-scheme"));

    private static XElement? CiiAddress(SemanticDocument d, string street, string more, string third, string city, string zone, string region, string country)
        => G(Ram + "PostalTradeAddress",
            E(Ram + "PostcodeCode", d.Get(zone)),
            E(Ram + "LineOne", d.Get(street)),
            E(Ram + "LineTwo", d.Get(more)),
            E(Ram + "LineThree", d.Get(third)),
            E(Ram + "CityName", d.Get(city)),
            E(Ram + "CountryID", d.Get(country)),
            E(Ram + "CountrySubDivisionName", d.Get(region)));

    private static XElement? CiiInvoiceReference(string? number, string? date)
        => number is null && date is null ? null : new XElement(Ram + "InvoiceReferencedDocument",
            E(Ram + "IssuerAssignedID", number),
            date is null ? null : new XElement(Ram + "FormattedIssueDateTime", new XElement(Qdt + "DateTimeString", new XAttribute("format", "102"), Date102(date))));

    private static XElement CiiAttachment(Writing w, SemanticItem a)
    {
        var file = w.File(a);
        return new XElement(Ram + "AdditionalReferencedDocument",
            E(Ram + "IssuerAssignedID", a.Get("BT-122")),
            E(Ram + "URIID", a.Get("BT-124")),
            new XElement(Ram + "TypeCode", "916"),
            E(Ram + "Name", a.Get("BT-123")),
            file is null ? null : new XElement(Ram + "AttachmentBinaryObject", Attribute("mimeCode", a.Get("BT-125-mime")), Attribute("filename", a.Get("BT-125")), Convert.ToBase64String(file)));
    }

    private static XElement? CiiMeans(SemanticDocument d, Func<string, string?> value, bool isFirst)
    {
        var code = value("BT-81") ?? d.Get("BT-81");
        if (code is null)
        {
            return null;
        }

        // Only an IBAN belongs into the element for one; the number of any other account has its own.
        var account = value("BT-84");
        var isIban = account is { Length: > 4 } && char.IsAsciiLetter(account[0]) && char.IsAsciiLetter(account[1]) && char.IsAsciiDigit(account[2]) && char.IsAsciiDigit(account[3]);
        return new XElement(Ram + "SpecifiedTradeSettlementPaymentMeans",
            E(Ram + "TypeCode", code),
            E(Ram + "Information", d.Get("BT-82")),
            G(Ram + "ApplicableTradeSettlementFinancialCard", E(Ram + "ID", value("BT-87")), E(Ram + "CardholderName", value("BT-88"))),
            isFirst ? G(Ram + "PayerPartyDebtorFinancialAccount", E(Ram + "IBANID", d.Get("BT-91"))) : null,
            G(Ram + "PayeePartyCreditorFinancialAccount", isIban ? E(Ram + "IBANID", account) : null, E(Ram + "AccountName", value("BT-85")), isIban ? null : E(Ram + "ProprietaryID", account)),
            G(Ram + "PayeeSpecifiedCreditorFinancialInstitution", E(Ram + "BICID", value("BT-86"))));
    }

    private static XElement CiiParty(Writing w, bool seller)
    {
        var d = w.Doc;
        string Id(int sellerBt, int buyerBt) => "BT-" + (seller ? sellerBt : buyerBt);
        string? V(int sellerBt, int buyerBt) => d.Get(Id(sellerBt, buyerBt));
        var endpoint = Id(34, 49);
        var ids = new[] { CiiId(d, Id(29, 46)) }.Concat(seller ? d.Items(SemanticCatalog.FurtherSellerIds).Select(i => CiiId(i.Get("BT-29"), i.Get("BT-29-scheme"))) : []).Where(i => i is not null);
        return new XElement(Ram + (seller ? "SellerTradeParty" : "BuyerTradeParty"),
            ids.OrderBy(i => i!.Name.LocalName == "GlobalID"),
            E(Ram + "Name", V(27, 44)),
            seller ? E(Ram + "Description", d.Get("BT-33")) : null,
            G(Ram + "SpecifiedLegalOrganization", E(Ram + "ID", V(30, 47), Attribute("schemeID", d.Get(Id(30, 47) + "-scheme"))), E(Ram + "TradingBusinessName", V(28, 45))),
            G(Ram + "DefinedTradeContact",
                E(Ram + "PersonName", V(41, 56)),
                G(Ram + "TelephoneUniversalCommunication", E(Ram + "CompleteNumber", V(42, 57))),
                G(Ram + "EmailURIUniversalCommunication", E(Ram + "URIID", V(43, 58)))),
            CiiAddress(d, Id(35, 50), Id(36, 51), Id(162, 163), Id(37, 52), Id(38, 53), Id(39, 54), Id(40, 55)),
            G(Ram + "URIUniversalCommunication", E(Ram + "URIID", d.Get(endpoint), w.AddressScheme(endpoint))),
            G(Ram + "SpecifiedTaxRegistration", E(Ram + "ID", V(31, 48), new XAttribute("schemeID", "VA"))),
            seller ? G(Ram + "SpecifiedTaxRegistration", E(Ram + "ID", d.Get("BT-32"), new XAttribute("schemeID", "FC"))) : null);
    }

    private static XElement CiiAllowance(SemanticItem a, bool charge)
    {
        string? V(int allowanceBt, int chargeBt) => a.Get("BT-" + (charge ? chargeBt : allowanceBt));
        return CiiAllowance(charge, V(98, 105), V(97, 104), V(94, 101), V(92, 99), V(93, 100), new XElement(Ram + "CategoryTradeTax",
            new XElement(Ram + "TypeCode", "VAT"),
            E(Ram + "CategoryCode", V(95, 102)),
            E(Ram + "RateApplicablePercent", Number(V(96, 103)))));
    }

    private static XElement CiiAllowance(bool charge, string? code, string? reason, string? percent, string? amount, string? basis, XElement? category)
        => new(Ram + "SpecifiedTradeAllowanceCharge",
            new XElement(Ram + "ChargeIndicator", new XElement(Udt + "Indicator", charge ? "true" : "false")),
            E(Ram + "CalculationPercent", Number(percent)),
            E(Ram + "BasisAmount", Amount(basis)),
            E(Ram + "ActualAmount", Amount(amount)),
            E(Ram + "ReasonCode", code),
            E(Ram + "Reason", reason),
            category);

    private static XElement CiiLine(Writing w, SemanticItem l, string? number)
    {
        var unit = l.Get("BT-130");

        // CII has no discount on a price without the price before it, which by its definition is the net price and the discount together.
        var gross = l.Get("BT-148") ?? (l.Decimal("BT-146") is { } net && l.Decimal("BT-147") is { } discount && discount != 0 ? SemanticDocument.Format(net + discount) : null);
        return new XElement(Ram + "IncludedSupplyChainTradeLineItem",
            new XElement(Ram + "AssociatedDocumentLineDocument",
                E(Ram + "LineID", number),
                G(Ram + "IncludedNote", E(Ram + "Content", l.Get("BT-127")))),
            new XElement(Ram + "SpecifiedTradeProduct",
                E(Ram + "GlobalID", l.Get("BT-157"), Attribute("schemeID", l.Get("BT-157-scheme"))),
                E(Ram + "SellerAssignedID", l.Get("BT-155")),
                E(Ram + "BuyerAssignedID", l.Get("BT-156")),
                E(Ram + "Name", l.Get("BT-153")),
                E(Ram + "Description", l.Get("BT-154")),
                l.Items(SemanticCatalog.Attributes).Select(a => G(Ram + "ApplicableProductCharacteristic", E(Ram + "Description", a.Get("BT-160")), E(Ram + "Value", a.Get("BT-161")))),
                l.Items(SemanticCatalog.Classifications).Select(c => G(Ram + "DesignatedProductClassification",
                    E(Ram + "ClassCode", c.Get("BT-158"), Attribute("listID", c.Get("BT-158-scheme")), Attribute("listVersionID", c.Get("BT-158-version"))))),
                G(Ram + "OriginTradeCountry", E(Ram + "ID", l.Get("BT-159")))),
            new XElement(Ram + "SpecifiedLineTradeAgreement",
                G(Ram + "BuyerOrderReferencedDocument", E(Ram + "LineID", l.Get("BT-132"))),
                gross is null ? null : new XElement(Ram + "GrossPriceProductTradePrice",
                    E(Ram + "ChargeAmount", Number(gross)),
                    l.Get("BT-147") is null ? null : new XElement(Ram + "AppliedTradeAllowanceCharge",
                        new XElement(Ram + "ChargeIndicator", new XElement(Udt + "Indicator", "false")),
                        E(Ram + "ActualAmount", Number(l.Get("BT-147"))))),
                G(Ram + "NetPriceProductTradePrice",
                    E(Ram + "ChargeAmount", Number(l.Get("BT-146"))),
                    E(Ram + "BasisQuantity", Number(l.Get("BT-149")), Attribute("unitCode", l.Get("BT-150") ?? (w.IsCopy ? null : unit))))),
            new XElement(Ram + "SpecifiedLineTradeDelivery",
                E(Ram + "BilledQuantity", Number(l.Get("BT-129")), Attribute("unitCode", unit))),
            new XElement(Ram + "SpecifiedLineTradeSettlement",
                l.Get("BT-151") is null && l.Get("BT-152") is null ? null : new XElement(Ram + "ApplicableTradeTax",
                    new XElement(Ram + "TypeCode", "VAT"),
                    E(Ram + "CategoryCode", l.Get("BT-151")),
                    E(Ram + "RateApplicablePercent", Number(l.Get("BT-152")))),
                G(Ram + "BillingSpecifiedPeriod", CiiDate(Ram + "StartDateTime", l.Get("BT-134")), CiiDate(Ram + "EndDateTime", l.Get("BT-135"))),
                l.Items(SemanticCatalog.LineAllowances).Select(a => CiiAllowance(false, a.Get("BT-140"), a.Get("BT-139"), a.Get("BT-138"), a.Get("BT-136"), a.Get("BT-137"), null)),
                l.Items(SemanticCatalog.LineCharges).Select(c => CiiAllowance(true, c.Get("BT-145"), c.Get("BT-144"), c.Get("BT-143"), c.Get("BT-141"), c.Get("BT-142"), null)),
                new XElement(Ram + "SpecifiedTradeSettlementLineMonetarySummation", E(Ram + "LineTotalAmount", Amount(l.Get("BT-131")))),
                l.Get("BT-128") is null ? null : new XElement(Ram + "AdditionalReferencedDocument", E(Ram + "IssuerAssignedID", l.Get("BT-128")), new XElement(Ram + "TypeCode", "130"), E(Ram + "ReferenceTypeCode", l.Get("BT-128-scheme"))),
                G(Ram + "ReceivableSpecifiedTradeAccountingAccount", E(Ram + "ID", l.Get("BT-133")))));
    }
}
