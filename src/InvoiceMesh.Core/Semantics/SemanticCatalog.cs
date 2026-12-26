namespace InvoiceMesh.Core.Semantics;

/// <summary>What kind of value a business term holds; it decides how a reader normalises it and how a rule reads it.</summary>
public enum SemanticType
{
    Text,
    Code,
    Identifier,
    Date,
    Amount,
    UnitPrice,
    Quantity,
    Percent,
}

/// <summary>
/// A business term of EN 16931 and where it is in each syntax. <see cref="Ubl"/> and <see cref="Cii"/> are paths of <see cref="Xml.XPathLite"/>, relative to
/// the root of the document, or to the element of the item when the term belongs to a <see cref="Group"/>. <c>$BT-5</c> in a path stands for the value of that term.
/// </summary>
/// <param name="Section">The part of the invoice it belongs to, for the pages ("Rechnung", "Verkäufer", "Käufer" ...).</param>
public sealed record SemanticField(string Id, string Label, SemanticType Type, string Section, string? Group, string? Ubl, string? Cii);

/// <summary>A repeating business group: the path of its elements in each syntax.</summary>
/// <param name="ItemLabel">What one of them is called ("Position", "Nachlass").</param>
/// <param name="Parent">The group whose items it is inside of (BG-25 for the allowances of a line), or null.</param>
/// <param name="IsFurther">
/// True when the first element is not an item but stands in the fields of the document: most invoices have one bank account and one preceding invoice, and a mapping should find them under one
/// name (BT-84, BT-25). The items are the second and all others.
/// </param>
public sealed record SemanticGroup(string Id, string Label, string ItemLabel, string? Ubl, string? Cii, string? Parent = null, bool IsFurther = false);

/// <summary>
/// The business terms InvoiceMesh reads, with their bindings to UBL 2.1 (Invoice and CreditNote) and to UN/CEFACT CII D16B, as EN 16931-3-2 and -3-3 define
/// them. This table is the one place that knows the syntaxes: the readers, the source picker of the mapping and the pages read it. A term that is missing
/// here is still available as a raw field of its XML path.
/// </summary>
public static class SemanticCatalog
{
    public const string Lines = "BG-25";
    public const string VatBreakdown = "BG-23";
    public const string Allowances = "BG-20";
    public const string Charges = "BG-21";
    public const string Attachments = "BG-24";
    public const string FurtherAccounts = "BG-17";
    public const string FurtherInvoices = "BG-3";
    public const string FurtherSellerIds = "BG-4";
    public const string LineAllowances = "BG-27";
    public const string LineCharges = "BG-28";
    public const string Classifications = "BG-31";
    public const string Attributes = "BG-32";

    /// <summary>Lines below a line; only the Extension of XRechnung in UBL has them.</summary>
    public const string SubLines = "BG-DEX-01";

    /// <summary>What the seller collects for somebody else (Extension of XRechnung in UBL).</summary>
    public const string ThirdPartyPayments = "BG-DEX-09";

    private const string CiiAgreement = "rsm:SupplyChainTradeTransaction/ram:ApplicableHeaderTradeAgreement";
    private const string CiiDelivery = "rsm:SupplyChainTradeTransaction/ram:ApplicableHeaderTradeDelivery";
    private const string CiiSettlement = "rsm:SupplyChainTradeTransaction/ram:ApplicableHeaderTradeSettlement";
    private const string CiiSeller = CiiAgreement + "/ram:SellerTradeParty";
    private const string CiiBuyer = CiiAgreement + "/ram:BuyerTradeParty";
    private const string CiiTotals = CiiSettlement + "/ram:SpecifiedTradeSettlementHeaderMonetarySummation";
    private const string CiiMeans = CiiSettlement + "/ram:SpecifiedTradeSettlementPaymentMeans";
    private const string CiiTerms = CiiSettlement + "/ram:SpecifiedTradePaymentTerms";
    private const string CiiPayee = CiiSettlement + "/ram:PayeeTradeParty";
    private const string CiiAgent = CiiAgreement + "/ram:SellerTaxRepresentativeTradeParty";
    private const string CiiShipTo = CiiDelivery + "/ram:ShipToTradeParty";
    private const string CiiLineSettlement = "ram:SpecifiedLineTradeSettlement";
    private const string UblSeller = "cac:AccountingSupplierParty/cac:Party";
    private const string UblBuyer = "cac:AccountingCustomerParty/cac:Party";
    private const string UblPayee = "cac:PayeeParty";
    private const string UblAgent = "cac:TaxRepresentativeParty";
    private const string UblPlace = "cac:Delivery/cac:DeliveryLocation";
    private const string UblInvoiceReference = "cac:BillingReference[cac:InvoiceDocumentReference]";
    private const string UblMeans = "cac:PaymentMeans";
    private const string UblTotals = "cac:LegalMonetaryTotal";

    /// <summary>The groups of the document. Those inside of an item are in <see cref="NestedGroups"/>.</summary>
    public static readonly IReadOnlyList<SemanticGroup> Groups =
    [
        new(Lines, "Rechnungspositionen", "Position", "cac:InvoiceLine|cac:CreditNoteLine", "rsm:SupplyChainTradeTransaction/ram:IncludedSupplyChainTradeLineItem"),
        new(VatBreakdown, "Umsatzsteueraufschlüsselung", "Steuer", "cac:TaxTotal[cbc:TaxAmount/@currencyID='$BT-5']/cac:TaxSubtotal|cac:TaxTotal/cac:TaxSubtotal", CiiSettlement + "/ram:ApplicableTradeTax"),
        new(Allowances, "Nachlässe auf Dokumentebene", "Nachlass", "cac:AllowanceCharge[cbc:ChargeIndicator='false']", CiiSettlement + "/ram:SpecifiedTradeAllowanceCharge[ram:ChargeIndicator/udt:Indicator='false']"),
        new(Charges, "Zuschläge auf Dokumentebene", "Zuschlag", "cac:AllowanceCharge[cbc:ChargeIndicator='true']", CiiSettlement + "/ram:SpecifiedTradeAllowanceCharge[ram:ChargeIndicator/udt:Indicator='true']"),
        new(Attachments, "Anhänge und Belege", "Anhang", "cac:AdditionalDocumentReference[cbc:DocumentTypeCode!='130'][cbc:DocumentTypeCode!='50']", CiiAgreement + "/ram:AdditionalReferencedDocument[ram:TypeCode!='130'][ram:TypeCode!='50']"),
        new(FurtherAccounts, "Weitere Bankverbindungen", "Bankverbindung", UblMeans, CiiMeans, IsFurther: true),
        new(FurtherInvoices, "Weitere vorausgegangene Rechnungen", "Vorausgegangene Rechnung", UblInvoiceReference, CiiSettlement + "/ram:InvoiceReferencedDocument", IsFurther: true),
        new(FurtherSellerIds, "Weitere Kennungen des Verkäufers", "Kennung des Verkäufers", UblSeller + "/cac:PartyIdentification/cbc:ID[@schemeID!='SEPA']", CiiSeller + "/ram:ID+" + CiiSeller + "/ram:GlobalID", IsFurther: true),
        new(ThirdPartyPayments, "Zahlungen für Dritte", "Zahlung für Dritte", "cac:PrepaidPayment", null),
    ];

    /// <summary>The groups inside of an item.</summary>
    public static readonly IReadOnlyList<SemanticGroup> NestedGroups =
    [
        new(LineAllowances, "Nachlässe der Position", "Nachlass", "cac:AllowanceCharge[cbc:ChargeIndicator='false']", CiiLineSettlement + "/ram:SpecifiedTradeAllowanceCharge[ram:ChargeIndicator/udt:Indicator='false']", Lines),
        new(LineCharges, "Zuschläge der Position", "Zuschlag", "cac:AllowanceCharge[cbc:ChargeIndicator='true']", CiiLineSettlement + "/ram:SpecifiedTradeAllowanceCharge[ram:ChargeIndicator/udt:Indicator='true']", Lines),
        new(Attributes, "Eigenschaften des Artikels", "Eigenschaft", "cac:Item/cac:AdditionalItemProperty", "ram:SpecifiedTradeProduct/ram:ApplicableProductCharacteristic", Lines),
        new(Classifications, "Klassifizierungen des Artikels", "Klassifizierung", "cac:Item/cac:CommodityClassification", "ram:SpecifiedTradeProduct/ram:DesignatedProductClassification", Lines),
        new(SubLines, "Unterpositionen", "Unterposition", "cac:SubInvoiceLine", null, Lines),
    ];

    public static readonly IReadOnlyList<SemanticField> Fields =
    [
        // ---------------------------------------------------------------------------------------------------- the invoice
        new("BT-1", "Rechnungsnummer", SemanticType.Identifier, "Rechnung", null, "cbc:ID", "rsm:ExchangedDocument/ram:ID"),
        new("BT-2", "Rechnungsdatum", SemanticType.Date, "Rechnung", null, "cbc:IssueDate", "rsm:ExchangedDocument/ram:IssueDateTime/udt:DateTimeString"),
        new("BT-3", "Rechnungsart (Code)", SemanticType.Code, "Rechnung", null, "cbc:InvoiceTypeCode|cbc:CreditNoteTypeCode", "rsm:ExchangedDocument/ram:TypeCode"),
        new("BT-5", "Währung", SemanticType.Code, "Rechnung", null, "cbc:DocumentCurrencyCode", CiiSettlement + "/ram:InvoiceCurrencyCode"),
        new("BT-6", "Währung der Umsatzsteuer", SemanticType.Code, "Rechnung", null, "cbc:TaxCurrencyCode", CiiSettlement + "/ram:TaxCurrencyCode"),
        new("BT-7", "Steuerdatum", SemanticType.Date, "Rechnung", null, "cbc:TaxPointDate", CiiSettlement + "/ram:ApplicableTradeTax/ram:TaxPointDate/udt:DateString"),
        new("BT-8", "Zeitpunkt der Steuerentstehung (Code)", SemanticType.Code, "Rechnung", null, "cac:InvoicePeriod/cbc:DescriptionCode", CiiSettlement + "/ram:ApplicableTradeTax/ram:DueDateTypeCode"),
        new("BT-9", "Fälligkeitsdatum", SemanticType.Date, "Zahlung", null, "cbc:DueDate|cac:PaymentMeans/cbc:PaymentDueDate", CiiTerms + "/ram:DueDateDateTime/udt:DateTimeString"),
        new("BT-10", "Käuferreferenz (Leitweg-ID)", SemanticType.Identifier, "Rechnung", null, "cbc:BuyerReference", CiiAgreement + "/ram:BuyerReference"),
        new("BT-11", "Projektreferenz", SemanticType.Identifier, "Referenzen", null, "cac:ProjectReference/cbc:ID|cac:AdditionalDocumentReference[cbc:DocumentTypeCode='50']/cbc:ID", CiiAgreement + "/ram:SpecifiedProcuringProject/ram:ID"),
        new("BT-12", "Vertragsreferenz", SemanticType.Identifier, "Referenzen", null, "cac:ContractDocumentReference/cbc:ID", CiiAgreement + "/ram:ContractReferencedDocument/ram:IssuerAssignedID"),
        new("BT-13", "Bestellnummer", SemanticType.Identifier, "Referenzen", null, "cac:OrderReference/cbc:ID", CiiAgreement + "/ram:BuyerOrderReferencedDocument/ram:IssuerAssignedID"),
        new("BT-14", "Auftragsnummer des Verkäufers", SemanticType.Identifier, "Referenzen", null, "cac:OrderReference/cbc:SalesOrderID", CiiAgreement + "/ram:SellerOrderReferencedDocument/ram:IssuerAssignedID"),
        new("BT-15", "Wareneingangsmeldung", SemanticType.Identifier, "Referenzen", null, "cac:ReceiptDocumentReference/cbc:ID", CiiDelivery + "/ram:ReceivingAdviceReferencedDocument/ram:IssuerAssignedID"),
        new("BT-16", "Lieferscheinnummer", SemanticType.Identifier, "Referenzen", null, "cac:DespatchDocumentReference/cbc:ID", CiiDelivery + "/ram:DespatchAdviceReferencedDocument/ram:IssuerAssignedID"),
        new("BT-17", "Vergabenummer oder Los", SemanticType.Identifier, "Referenzen", null, "cac:OriginatorDocumentReference/cbc:ID", CiiAgreement + "/ram:AdditionalReferencedDocument[ram:TypeCode='50']/ram:IssuerAssignedID"),
        new("BT-18", "Abgerechnetes Objekt", SemanticType.Identifier, "Referenzen", null, "cac:AdditionalDocumentReference[cbc:DocumentTypeCode='130']/cbc:ID", CiiAgreement + "/ram:AdditionalReferencedDocument[ram:TypeCode='130']/ram:IssuerAssignedID"),
        new("BT-18-scheme", "Schema des abgerechneten Objekts", SemanticType.Code, "Referenzen", null, "cac:AdditionalDocumentReference[cbc:DocumentTypeCode='130']/cbc:ID/@schemeID", CiiAgreement + "/ram:AdditionalReferencedDocument[ram:TypeCode='130']/ram:ReferenceTypeCode"),
        new("BT-19", "Buchungsreferenz des Käufers", SemanticType.Identifier, "Referenzen", null, "cbc:AccountingCost", CiiSettlement + "/ram:ReceivableSpecifiedTradeAccountingAccount/ram:ID"),
        new("BT-20", "Zahlungsbedingungen", SemanticType.Text, "Zahlung", null, "cac:PaymentTerms/cbc:Note", CiiTerms + "/ram:Description"),
        new("BT-22", "Bemerkung zur Rechnung", SemanticType.Text, "Rechnung", null, "cbc:Note", "rsm:ExchangedDocument/ram:IncludedNote/ram:Content"),
        new("BT-23", "Geschäftsprozess", SemanticType.Identifier, "Rechnung", null, "cbc:ProfileID", "rsm:ExchangedDocumentContext/ram:BusinessProcessSpecifiedDocumentContextParameter/ram:ID"),
        new("BT-24", "Spezifikationskennung", SemanticType.Identifier, "Rechnung", null, "cbc:CustomizationID", "rsm:ExchangedDocumentContext/ram:GuidelineSpecifiedDocumentContextParameter/ram:ID"),
        new("BT-25", "Vorausgegangene Rechnung", SemanticType.Identifier, "Referenzen", null, UblInvoiceReference + "[1]/cac:InvoiceDocumentReference/cbc:ID", CiiSettlement + "/ram:InvoiceReferencedDocument[1]/ram:IssuerAssignedID"),
        new("BT-26", "Datum der vorausgegangenen Rechnung", SemanticType.Date, "Referenzen", null, UblInvoiceReference + "[1]/cac:InvoiceDocumentReference/cbc:IssueDate", CiiSettlement + "/ram:InvoiceReferencedDocument[1]/ram:FormattedIssueDateTime/qdt:DateTimeString"),

        // ---------------------------------------------------------------------------------------------------- the seller
        new("BT-27", "Verkäufer: Name", SemanticType.Text, "Verkäufer", null, UblSeller + "/cac:PartyLegalEntity/cbc:RegistrationName", CiiSeller + "/ram:Name"),
        new("BT-28", "Verkäufer: Handelsname", SemanticType.Text, "Verkäufer", null, UblSeller + "/cac:PartyName/cbc:Name", CiiSeller + "/ram:SpecifiedLegalOrganization/ram:TradingBusinessName"),
        new("BT-29", "Verkäufer: Kennung", SemanticType.Identifier, "Verkäufer", null, UblSeller + "/cac:PartyIdentification/cbc:ID[@schemeID!='SEPA']", CiiSeller + "/ram:ID|" + CiiSeller + "/ram:GlobalID"),
        new("BT-29-scheme", "Verkäufer: Schema der Kennung", SemanticType.Code, "Verkäufer", null, UblSeller + "/cac:PartyIdentification/cbc:ID[@schemeID!='SEPA'][1]/@schemeID", CiiSeller + "/ram:ID[1]/@schemeID|" + CiiSeller + "/ram:GlobalID[1]/@schemeID"),
        new("BT-30", "Verkäufer: Registernummer", SemanticType.Identifier, "Verkäufer", null, UblSeller + "/cac:PartyLegalEntity/cbc:CompanyID", CiiSeller + "/ram:SpecifiedLegalOrganization/ram:ID"),
        new("BT-30-scheme", "Verkäufer: Schema der Registernummer", SemanticType.Code, "Verkäufer", null, UblSeller + "/cac:PartyLegalEntity/cbc:CompanyID/@schemeID", CiiSeller + "/ram:SpecifiedLegalOrganization/ram:ID/@schemeID"),
        new("BT-31", "Verkäufer: USt-IdNr.", SemanticType.Identifier, "Verkäufer", null, UblSeller + "/cac:PartyTaxScheme[cac:TaxScheme/cbc:ID='VAT']/cbc:CompanyID", CiiSeller + "/ram:SpecifiedTaxRegistration/ram:ID[@schemeID='VA']"),
        new("BT-32", "Verkäufer: Steuernummer", SemanticType.Identifier, "Verkäufer", null, UblSeller + "/cac:PartyTaxScheme[cac:TaxScheme/cbc:ID!='VAT']/cbc:CompanyID", CiiSeller + "/ram:SpecifiedTaxRegistration/ram:ID[@schemeID='FC']"),
        new("BT-33", "Verkäufer: Rechtliche Informationen", SemanticType.Text, "Verkäufer", null, UblSeller + "/cac:PartyLegalEntity/cbc:CompanyLegalForm", CiiSeller + "/ram:Description"),
        new("BT-34", "Verkäufer: Elektronische Adresse", SemanticType.Identifier, "Verkäufer", null, UblSeller + "/cbc:EndpointID", CiiSeller + "/ram:URIUniversalCommunication/ram:URIID"),
        new("BT-34-scheme", "Verkäufer: Art der elektronischen Adresse", SemanticType.Code, "Verkäufer", null, UblSeller + "/cbc:EndpointID/@schemeID", CiiSeller + "/ram:URIUniversalCommunication/ram:URIID/@schemeID"),
        new("BT-35", "Verkäufer: Straße", SemanticType.Text, "Verkäufer", null, UblSeller + "/cac:PostalAddress/cbc:StreetName", CiiSeller + "/ram:PostalTradeAddress/ram:LineOne"),
        new("BT-36", "Verkäufer: Adresszusatz", SemanticType.Text, "Verkäufer", null, UblSeller + "/cac:PostalAddress/cbc:AdditionalStreetName", CiiSeller + "/ram:PostalTradeAddress/ram:LineTwo"),
        new("BT-162", "Verkäufer: Weiterer Adresszusatz", SemanticType.Text, "Verkäufer", null, UblSeller + "/cac:PostalAddress/cac:AddressLine/cbc:Line", CiiSeller + "/ram:PostalTradeAddress/ram:LineThree"),
        new("BT-37", "Verkäufer: Ort", SemanticType.Text, "Verkäufer", null, UblSeller + "/cac:PostalAddress/cbc:CityName", CiiSeller + "/ram:PostalTradeAddress/ram:CityName"),
        new("BT-38", "Verkäufer: Postleitzahl", SemanticType.Text, "Verkäufer", null, UblSeller + "/cac:PostalAddress/cbc:PostalZone", CiiSeller + "/ram:PostalTradeAddress/ram:PostcodeCode"),
        new("BT-39", "Verkäufer: Region", SemanticType.Text, "Verkäufer", null, UblSeller + "/cac:PostalAddress/cbc:CountrySubentity", CiiSeller + "/ram:PostalTradeAddress/ram:CountrySubDivisionName"),
        new("BT-40", "Verkäufer: Land (Code)", SemanticType.Code, "Verkäufer", null, UblSeller + "/cac:PostalAddress/cac:Country/cbc:IdentificationCode", CiiSeller + "/ram:PostalTradeAddress/ram:CountryID"),
        new("BT-41", "Verkäufer: Kontaktperson", SemanticType.Text, "Verkäufer", null, UblSeller + "/cac:Contact/cbc:Name", CiiSeller + "/ram:DefinedTradeContact/ram:PersonName|" + CiiSeller + "/ram:DefinedTradeContact/ram:DepartmentName"),
        new("BT-42", "Verkäufer: Telefon", SemanticType.Text, "Verkäufer", null, UblSeller + "/cac:Contact/cbc:Telephone", CiiSeller + "/ram:DefinedTradeContact/ram:TelephoneUniversalCommunication/ram:CompleteNumber"),
        new("BT-43", "Verkäufer: E-Mail", SemanticType.Text, "Verkäufer", null, UblSeller + "/cac:Contact/cbc:ElectronicMail", CiiSeller + "/ram:DefinedTradeContact/ram:EmailURIUniversalCommunication/ram:URIID"),

        // ---------------------------------------------------------------------------------------------------- the buyer
        new("BT-44", "Käufer: Name", SemanticType.Text, "Käufer", null, UblBuyer + "/cac:PartyLegalEntity/cbc:RegistrationName", CiiBuyer + "/ram:Name"),
        new("BT-45", "Käufer: Handelsname", SemanticType.Text, "Käufer", null, UblBuyer + "/cac:PartyName/cbc:Name", CiiBuyer + "/ram:SpecifiedLegalOrganization/ram:TradingBusinessName"),
        new("BT-46", "Käufer: Kennung", SemanticType.Identifier, "Käufer", null, UblBuyer + "/cac:PartyIdentification/cbc:ID", CiiBuyer + "/ram:ID|" + CiiBuyer + "/ram:GlobalID"),
        new("BT-46-scheme", "Käufer: Schema der Kennung", SemanticType.Code, "Käufer", null, UblBuyer + "/cac:PartyIdentification/cbc:ID/@schemeID", CiiBuyer + "/ram:ID[1]/@schemeID|" + CiiBuyer + "/ram:GlobalID/@schemeID"),
        new("BT-47", "Käufer: Registernummer", SemanticType.Identifier, "Käufer", null, UblBuyer + "/cac:PartyLegalEntity/cbc:CompanyID", CiiBuyer + "/ram:SpecifiedLegalOrganization/ram:ID"),
        new("BT-47-scheme", "Käufer: Schema der Registernummer", SemanticType.Code, "Käufer", null, UblBuyer + "/cac:PartyLegalEntity/cbc:CompanyID/@schemeID", CiiBuyer + "/ram:SpecifiedLegalOrganization/ram:ID/@schemeID"),
        new("BT-48", "Käufer: USt-IdNr.", SemanticType.Identifier, "Käufer", null, UblBuyer + "/cac:PartyTaxScheme/cbc:CompanyID", CiiBuyer + "/ram:SpecifiedTaxRegistration/ram:ID[@schemeID='VA']"),
        new("BT-49", "Käufer: Elektronische Adresse", SemanticType.Identifier, "Käufer", null, UblBuyer + "/cbc:EndpointID", CiiBuyer + "/ram:URIUniversalCommunication/ram:URIID"),
        new("BT-49-scheme", "Käufer: Art der elektronischen Adresse", SemanticType.Code, "Käufer", null, UblBuyer + "/cbc:EndpointID/@schemeID", CiiBuyer + "/ram:URIUniversalCommunication/ram:URIID/@schemeID"),
        new("BT-50", "Käufer: Straße", SemanticType.Text, "Käufer", null, UblBuyer + "/cac:PostalAddress/cbc:StreetName", CiiBuyer + "/ram:PostalTradeAddress/ram:LineOne"),
        new("BT-51", "Käufer: Adresszusatz", SemanticType.Text, "Käufer", null, UblBuyer + "/cac:PostalAddress/cbc:AdditionalStreetName", CiiBuyer + "/ram:PostalTradeAddress/ram:LineTwo"),
        new("BT-163", "Käufer: Weiterer Adresszusatz", SemanticType.Text, "Käufer", null, UblBuyer + "/cac:PostalAddress/cac:AddressLine/cbc:Line", CiiBuyer + "/ram:PostalTradeAddress/ram:LineThree"),
        new("BT-52", "Käufer: Ort", SemanticType.Text, "Käufer", null, UblBuyer + "/cac:PostalAddress/cbc:CityName", CiiBuyer + "/ram:PostalTradeAddress/ram:CityName"),
        new("BT-53", "Käufer: Postleitzahl", SemanticType.Text, "Käufer", null, UblBuyer + "/cac:PostalAddress/cbc:PostalZone", CiiBuyer + "/ram:PostalTradeAddress/ram:PostcodeCode"),
        new("BT-54", "Käufer: Region", SemanticType.Text, "Käufer", null, UblBuyer + "/cac:PostalAddress/cbc:CountrySubentity", CiiBuyer + "/ram:PostalTradeAddress/ram:CountrySubDivisionName"),
        new("BT-55", "Käufer: Land (Code)", SemanticType.Code, "Käufer", null, UblBuyer + "/cac:PostalAddress/cac:Country/cbc:IdentificationCode", CiiBuyer + "/ram:PostalTradeAddress/ram:CountryID"),
        new("BT-56", "Käufer: Kontaktperson", SemanticType.Text, "Käufer", null, UblBuyer + "/cac:Contact/cbc:Name", CiiBuyer + "/ram:DefinedTradeContact/ram:PersonName|" + CiiBuyer + "/ram:DefinedTradeContact/ram:DepartmentName"),
        new("BT-57", "Käufer: Telefon", SemanticType.Text, "Käufer", null, UblBuyer + "/cac:Contact/cbc:Telephone", CiiBuyer + "/ram:DefinedTradeContact/ram:TelephoneUniversalCommunication/ram:CompleteNumber"),
        new("BT-58", "Käufer: E-Mail", SemanticType.Text, "Käufer", null, UblBuyer + "/cac:Contact/cbc:ElectronicMail", CiiBuyer + "/ram:DefinedTradeContact/ram:EmailURIUniversalCommunication/ram:URIID"),

        // ---------------------------------------------------------------------------------------------------- the seller's tax representative
        new("BT-62", "Steuervertreter: Name", SemanticType.Text, "Steuervertreter", null, UblAgent + "/cac:PartyName/cbc:Name", CiiAgent + "/ram:Name"),
        new("BT-63", "Steuervertreter: USt-IdNr.", SemanticType.Identifier, "Steuervertreter", null, UblAgent + "/cac:PartyTaxScheme/cbc:CompanyID", CiiAgent + "/ram:SpecifiedTaxRegistration/ram:ID[@schemeID='VA']"),
        new("BT-64", "Steuervertreter: Straße", SemanticType.Text, "Steuervertreter", null, UblAgent + "/cac:PostalAddress/cbc:StreetName", CiiAgent + "/ram:PostalTradeAddress/ram:LineOne"),
        new("BT-65", "Steuervertreter: Adresszusatz", SemanticType.Text, "Steuervertreter", null, UblAgent + "/cac:PostalAddress/cbc:AdditionalStreetName", CiiAgent + "/ram:PostalTradeAddress/ram:LineTwo"),
        new("BT-164", "Steuervertreter: Weiterer Adresszusatz", SemanticType.Text, "Steuervertreter", null, UblAgent + "/cac:PostalAddress/cac:AddressLine/cbc:Line", CiiAgent + "/ram:PostalTradeAddress/ram:LineThree"),
        new("BT-66", "Steuervertreter: Ort", SemanticType.Text, "Steuervertreter", null, UblAgent + "/cac:PostalAddress/cbc:CityName", CiiAgent + "/ram:PostalTradeAddress/ram:CityName"),
        new("BT-67", "Steuervertreter: Postleitzahl", SemanticType.Text, "Steuervertreter", null, UblAgent + "/cac:PostalAddress/cbc:PostalZone", CiiAgent + "/ram:PostalTradeAddress/ram:PostcodeCode"),
        new("BT-68", "Steuervertreter: Region", SemanticType.Text, "Steuervertreter", null, UblAgent + "/cac:PostalAddress/cbc:CountrySubentity", CiiAgent + "/ram:PostalTradeAddress/ram:CountrySubDivisionName"),
        new("BT-69", "Steuervertreter: Land (Code)", SemanticType.Code, "Steuervertreter", null, UblAgent + "/cac:PostalAddress/cac:Country/cbc:IdentificationCode", CiiAgent + "/ram:PostalTradeAddress/ram:CountryID"),

        // ---------------------------------------------------------------------------------------------------- delivery
        new("BT-70", "Lieferung an: Name", SemanticType.Text, "Lieferung", null, "cac:Delivery/cac:DeliveryParty/cac:PartyName/cbc:Name", CiiShipTo + "/ram:Name"),
        new("BT-71", "Lieferung an: Kennung des Ortes", SemanticType.Identifier, "Lieferung", null, UblPlace + "/cbc:ID", CiiShipTo + "/ram:ID|" + CiiShipTo + "/ram:GlobalID"),
        new("BT-71-scheme", "Lieferung an: Schema der Kennung", SemanticType.Code, "Lieferung", null, UblPlace + "/cbc:ID/@schemeID", CiiShipTo + "/ram:ID/@schemeID|" + CiiShipTo + "/ram:GlobalID/@schemeID"),
        new("BT-75", "Lieferung an: Straße", SemanticType.Text, "Lieferung", null, UblPlace + "/cac:Address/cbc:StreetName", CiiShipTo + "/ram:PostalTradeAddress/ram:LineOne"),
        new("BT-76", "Lieferung an: Adresszusatz", SemanticType.Text, "Lieferung", null, UblPlace + "/cac:Address/cbc:AdditionalStreetName", CiiShipTo + "/ram:PostalTradeAddress/ram:LineTwo"),
        new("BT-165", "Lieferung an: Weiterer Adresszusatz", SemanticType.Text, "Lieferung", null, UblPlace + "/cac:Address/cac:AddressLine/cbc:Line", CiiShipTo + "/ram:PostalTradeAddress/ram:LineThree"),
        new("BT-77", "Lieferung an: Ort", SemanticType.Text, "Lieferung", null, UblPlace + "/cac:Address/cbc:CityName", CiiShipTo + "/ram:PostalTradeAddress/ram:CityName"),
        new("BT-78", "Lieferung an: Postleitzahl", SemanticType.Text, "Lieferung", null, UblPlace + "/cac:Address/cbc:PostalZone", CiiShipTo + "/ram:PostalTradeAddress/ram:PostcodeCode"),
        new("BT-79", "Lieferung an: Region", SemanticType.Text, "Lieferung", null, UblPlace + "/cac:Address/cbc:CountrySubentity", CiiShipTo + "/ram:PostalTradeAddress/ram:CountrySubDivisionName"),
        new("BT-80", "Lieferung an: Land (Code)", SemanticType.Code, "Lieferung", null, UblPlace + "/cac:Address/cac:Country/cbc:IdentificationCode", CiiShipTo + "/ram:PostalTradeAddress/ram:CountryID"),
        new("BT-72", "Lieferdatum", SemanticType.Date, "Lieferung", null, "cac:Delivery/cbc:ActualDeliveryDate", CiiDelivery + "/ram:ActualDeliverySupplyChainEvent/ram:OccurrenceDateTime/udt:DateTimeString"),
        new("BT-73", "Leistungszeitraum von", SemanticType.Date, "Lieferung", null, "cac:InvoicePeriod/cbc:StartDate", CiiSettlement + "/ram:BillingSpecifiedPeriod/ram:StartDateTime/udt:DateTimeString"),
        new("BT-74", "Leistungszeitraum bis", SemanticType.Date, "Lieferung", null, "cac:InvoicePeriod/cbc:EndDate", CiiSettlement + "/ram:BillingSpecifiedPeriod/ram:EndDateTime/udt:DateTimeString"),

        // ---------------------------------------------------------------------------------------------------- payment
        new("BT-81", "Zahlungsart (Code)", SemanticType.Code, "Zahlung", null, UblMeans + "[1]/cbc:PaymentMeansCode", CiiMeans + "[1]/ram:TypeCode"),
        new("BT-82", "Zahlungsart (Text)", SemanticType.Text, "Zahlung", null, UblMeans + "[1]/cbc:PaymentMeansCode/@name", CiiMeans + "[1]/ram:Information"),
        new("BT-83", "Verwendungszweck", SemanticType.Text, "Zahlung", null, UblMeans + "/cbc:PaymentID", CiiSettlement + "/ram:PaymentReference"),
        new("BT-84", "IBAN / Kontokennung", SemanticType.Identifier, "Zahlung", null, UblMeans + "[1]/cac:PayeeFinancialAccount/cbc:ID", CiiMeans + "[1]/ram:PayeePartyCreditorFinancialAccount/ram:IBANID|" + CiiMeans + "[1]/ram:PayeePartyCreditorFinancialAccount/ram:ProprietaryID"),
        new("BT-85", "Kontoinhaber", SemanticType.Text, "Zahlung", null, UblMeans + "[1]/cac:PayeeFinancialAccount/cbc:Name", CiiMeans + "[1]/ram:PayeePartyCreditorFinancialAccount/ram:AccountName"),
        new("BT-86", "BIC", SemanticType.Identifier, "Zahlung", null, UblMeans + "[1]/cac:PayeeFinancialAccount/cac:FinancialInstitutionBranch/cbc:ID", CiiMeans + "[1]/ram:PayeeSpecifiedCreditorFinancialInstitution/ram:BICID"),
        new("BT-87", "Kartennummer", SemanticType.Identifier, "Zahlung", null, UblMeans + "[1]/cac:CardAccount/cbc:PrimaryAccountNumberID", CiiMeans + "[1]/ram:ApplicableTradeSettlementFinancialCard/ram:ID"),
        new("BT-88", "Karteninhaber", SemanticType.Text, "Zahlung", null, UblMeans + "[1]/cac:CardAccount/cbc:HolderName", CiiMeans + "[1]/ram:ApplicableTradeSettlementFinancialCard/ram:CardholderName"),
        new("BT-89", "Mandatsreferenz", SemanticType.Identifier, "Zahlung", null, UblMeans + "/cac:PaymentMandate/cbc:ID", CiiTerms + "/ram:DirectDebitMandateID"),
        new("BT-90", "Gläubiger-ID", SemanticType.Identifier, "Zahlung", null, UblSeller + "/cac:PartyIdentification/cbc:ID[@schemeID='SEPA']|" + UblPayee + "/cac:PartyIdentification/cbc:ID[@schemeID='SEPA']", CiiSettlement + "/ram:CreditorReferenceID"),
        new("BT-91", "Belastetes Konto (IBAN)", SemanticType.Identifier, "Zahlung", null, UblMeans + "/cac:PaymentMandate/cac:PayerFinancialAccount/cbc:ID", CiiMeans + "/ram:PayerPartyDebtorFinancialAccount/ram:IBANID"),

        // ---------------------------------------------------------------------------------------------------- the payee, when somebody else than the seller gets the money
        new("BT-59", "Zahlungsempfänger: Name", SemanticType.Text, "Zahlungsempfänger", null, UblPayee + "/cac:PartyName/cbc:Name", CiiPayee + "/ram:Name"),
        new("BT-60", "Zahlungsempfänger: Kennung", SemanticType.Identifier, "Zahlungsempfänger", null, UblPayee + "/cac:PartyIdentification/cbc:ID[@schemeID!='SEPA']", CiiPayee + "/ram:ID|" + CiiPayee + "/ram:GlobalID"),
        new("BT-60-scheme", "Zahlungsempfänger: Schema der Kennung", SemanticType.Code, "Zahlungsempfänger", null, UblPayee + "/cac:PartyIdentification/cbc:ID[@schemeID!='SEPA']/@schemeID", CiiPayee + "/ram:ID/@schemeID|" + CiiPayee + "/ram:GlobalID/@schemeID"),
        new("BT-61", "Zahlungsempfänger: Registernummer", SemanticType.Identifier, "Zahlungsempfänger", null, UblPayee + "/cac:PartyLegalEntity/cbc:CompanyID", CiiPayee + "/ram:SpecifiedLegalOrganization/ram:ID"),
        new("BT-61-scheme", "Zahlungsempfänger: Schema der Registernummer", SemanticType.Code, "Zahlungsempfänger", null, UblPayee + "/cac:PartyLegalEntity/cbc:CompanyID/@schemeID", CiiPayee + "/ram:SpecifiedLegalOrganization/ram:ID/@schemeID"),

        // ---------------------------------------------------------------------------------------------------- totals
        new("BT-106", "Summe der Positionen (netto)", SemanticType.Amount, "Beträge", null, UblTotals + "/cbc:LineExtensionAmount", CiiTotals + "/ram:LineTotalAmount"),
        new("BT-107", "Summe der Nachlässe", SemanticType.Amount, "Beträge", null, UblTotals + "/cbc:AllowanceTotalAmount", CiiTotals + "/ram:AllowanceTotalAmount"),
        new("BT-108", "Summe der Zuschläge", SemanticType.Amount, "Beträge", null, UblTotals + "/cbc:ChargeTotalAmount", CiiTotals + "/ram:ChargeTotalAmount"),
        new("BT-109", "Gesamtbetrag ohne USt", SemanticType.Amount, "Beträge", null, UblTotals + "/cbc:TaxExclusiveAmount", CiiTotals + "/ram:TaxBasisTotalAmount"),
        new("BT-110", "Summe Umsatzsteuer", SemanticType.Amount, "Beträge", null, "cac:TaxTotal/cbc:TaxAmount[@currencyID='$BT-5']|cac:TaxTotal/cbc:TaxAmount[@currencyID!='$BT-6']", CiiTotals + "/ram:TaxTotalAmount[@currencyID='$BT-5']|" + CiiTotals + "/ram:TaxTotalAmount[@currencyID!='$BT-6']"),
        new("BT-111", "Umsatzsteuer in der Steuerwährung", SemanticType.Amount, "Beträge", null, "cac:TaxTotal/cbc:TaxAmount[@currencyID!='$BT-5'][@currencyID='$BT-6']", CiiTotals + "/ram:TaxTotalAmount[@currencyID!='$BT-5'][@currencyID='$BT-6']"),
        new("BT-112", "Gesamtbetrag mit USt", SemanticType.Amount, "Beträge", null, UblTotals + "/cbc:TaxInclusiveAmount", CiiTotals + "/ram:GrandTotalAmount"),
        new("BT-113", "Bereits gezahlt", SemanticType.Amount, "Beträge", null, UblTotals + "/cbc:PrepaidAmount", CiiTotals + "/ram:TotalPrepaidAmount"),
        new("BT-114", "Rundungsbetrag", SemanticType.Amount, "Beträge", null, UblTotals + "/cbc:PayableRoundingAmount", CiiTotals + "/ram:RoundingAmount"),
        new("BT-115", "Zahlbetrag", SemanticType.Amount, "Beträge", null, UblTotals + "/cbc:PayableAmount", CiiTotals + "/ram:DuePayableAmount"),

        // ---------------------------------------------------------------------------------------------------- allowances and charges of the document
        new("BT-92", "Nachlass: Betrag", SemanticType.Amount, "Nachlässe", Allowances, "cbc:Amount", "ram:ActualAmount"),
        new("BT-93", "Nachlass: Basisbetrag", SemanticType.Amount, "Nachlässe", Allowances, "cbc:BaseAmount", "ram:BasisAmount"),
        new("BT-94", "Nachlass: Prozent", SemanticType.Percent, "Nachlässe", Allowances, "cbc:MultiplierFactorNumeric", "ram:CalculationPercent"),
        new("BT-95", "Nachlass: Steuerkategorie", SemanticType.Code, "Nachlässe", Allowances, "cac:TaxCategory/cbc:ID", "ram:CategoryTradeTax/ram:CategoryCode"),
        new("BT-96", "Nachlass: Steuersatz", SemanticType.Percent, "Nachlässe", Allowances, "cac:TaxCategory/cbc:Percent", "ram:CategoryTradeTax/ram:RateApplicablePercent"),
        new("BT-97", "Nachlass: Grund", SemanticType.Text, "Nachlässe", Allowances, "cbc:AllowanceChargeReason", "ram:Reason"),
        new("BT-98", "Nachlass: Grund (Code)", SemanticType.Code, "Nachlässe", Allowances, "cbc:AllowanceChargeReasonCode", "ram:ReasonCode"),
        new("BT-99", "Zuschlag: Betrag", SemanticType.Amount, "Zuschläge", Charges, "cbc:Amount", "ram:ActualAmount"),
        new("BT-100", "Zuschlag: Basisbetrag", SemanticType.Amount, "Zuschläge", Charges, "cbc:BaseAmount", "ram:BasisAmount"),
        new("BT-101", "Zuschlag: Prozent", SemanticType.Percent, "Zuschläge", Charges, "cbc:MultiplierFactorNumeric", "ram:CalculationPercent"),
        new("BT-102", "Zuschlag: Steuerkategorie", SemanticType.Code, "Zuschläge", Charges, "cac:TaxCategory/cbc:ID", "ram:CategoryTradeTax/ram:CategoryCode"),
        new("BT-103", "Zuschlag: Steuersatz", SemanticType.Percent, "Zuschläge", Charges, "cac:TaxCategory/cbc:Percent", "ram:CategoryTradeTax/ram:RateApplicablePercent"),
        new("BT-104", "Zuschlag: Grund", SemanticType.Text, "Zuschläge", Charges, "cbc:AllowanceChargeReason", "ram:Reason"),
        new("BT-105", "Zuschlag: Grund (Code)", SemanticType.Code, "Zuschläge", Charges, "cbc:AllowanceChargeReasonCode", "ram:ReasonCode"),

        // ---------------------------------------------------------------------------------------------------- the VAT breakdown
        new("BT-116", "Steuer: Bemessungsgrundlage", SemanticType.Amount, "Umsatzsteuer", VatBreakdown, "cbc:TaxableAmount", "ram:BasisAmount"),
        new("BT-117", "Steuer: Betrag", SemanticType.Amount, "Umsatzsteuer", VatBreakdown, "cbc:TaxAmount", "ram:CalculatedAmount"),
        new("BT-118", "Steuer: Kategorie", SemanticType.Code, "Umsatzsteuer", VatBreakdown, "cac:TaxCategory/cbc:ID", "ram:CategoryCode"),
        new("BT-119", "Steuer: Satz", SemanticType.Percent, "Umsatzsteuer", VatBreakdown, "cac:TaxCategory/cbc:Percent", "ram:RateApplicablePercent"),
        new("BT-120", "Steuer: Befreiungsgrund", SemanticType.Text, "Umsatzsteuer", VatBreakdown, "cac:TaxCategory/cbc:TaxExemptionReason", "ram:ExemptionReason"),
        new("BT-121", "Steuer: Befreiungsgrund (Code)", SemanticType.Code, "Umsatzsteuer", VatBreakdown, "cac:TaxCategory/cbc:TaxExemptionReasonCode", "ram:ExemptionReasonCode"),

        // ---------------------------------------------------------------------------------------------------- lines
        new("BT-126", "Position: Nummer", SemanticType.Identifier, "Positionen", Lines, "cbc:ID", "ram:AssociatedDocumentLineDocument/ram:LineID"),
        new("BT-127", "Position: Bemerkung", SemanticType.Text, "Positionen", Lines, "cbc:Note", "ram:AssociatedDocumentLineDocument/ram:IncludedNote/ram:Content"),
        new("BT-128", "Position: Abgerechnetes Objekt", SemanticType.Identifier, "Positionen", Lines, "cac:DocumentReference/cbc:ID", CiiLineSettlement + "/ram:AdditionalReferencedDocument/ram:IssuerAssignedID"),
        new("BT-128-scheme", "Position: Schema des abgerechneten Objekts", SemanticType.Code, "Positionen", Lines, "cac:DocumentReference/cbc:ID/@schemeID", CiiLineSettlement + "/ram:AdditionalReferencedDocument/ram:ReferenceTypeCode"),
        new("BT-129", "Position: Menge", SemanticType.Quantity, "Positionen", Lines, "cbc:InvoicedQuantity|cbc:CreditedQuantity", "ram:SpecifiedLineTradeDelivery/ram:BilledQuantity"),
        new("BT-130", "Position: Einheit (Code)", SemanticType.Code, "Positionen", Lines, "cbc:InvoicedQuantity/@unitCode|cbc:CreditedQuantity/@unitCode", "ram:SpecifiedLineTradeDelivery/ram:BilledQuantity/@unitCode"),
        new("BT-131", "Position: Nettobetrag", SemanticType.Amount, "Positionen", Lines, "cbc:LineExtensionAmount", "ram:SpecifiedLineTradeSettlement/ram:SpecifiedTradeSettlementLineMonetarySummation/ram:LineTotalAmount"),
        new("BT-132", "Position: Bestellposition", SemanticType.Identifier, "Positionen", Lines, "cac:OrderLineReference/cbc:LineID", "ram:SpecifiedLineTradeAgreement/ram:BuyerOrderReferencedDocument/ram:LineID"),
        new("BT-133", "Position: Buchungsreferenz", SemanticType.Identifier, "Positionen", Lines, "cbc:AccountingCost", "ram:SpecifiedLineTradeSettlement/ram:ReceivableSpecifiedTradeAccountingAccount/ram:ID"),
        new("BT-134", "Position: Zeitraum von", SemanticType.Date, "Positionen", Lines, "cac:InvoicePeriod/cbc:StartDate", "ram:SpecifiedLineTradeSettlement/ram:BillingSpecifiedPeriod/ram:StartDateTime/udt:DateTimeString"),
        new("BT-135", "Position: Zeitraum bis", SemanticType.Date, "Positionen", Lines, "cac:InvoicePeriod/cbc:EndDate", "ram:SpecifiedLineTradeSettlement/ram:BillingSpecifiedPeriod/ram:EndDateTime/udt:DateTimeString"),
        new("BT-146", "Position: Nettopreis", SemanticType.UnitPrice, "Positionen", Lines, "cac:Price/cbc:PriceAmount", "ram:SpecifiedLineTradeAgreement/ram:NetPriceProductTradePrice/ram:ChargeAmount"),
        new("BT-147", "Position: Preisnachlass", SemanticType.UnitPrice, "Positionen", Lines, "cac:Price/cac:AllowanceCharge/cbc:Amount", "ram:SpecifiedLineTradeAgreement/ram:GrossPriceProductTradePrice/ram:AppliedTradeAllowanceCharge/ram:ActualAmount"),
        new("BT-148", "Position: Bruttopreis", SemanticType.UnitPrice, "Positionen", Lines, "cac:Price/cac:AllowanceCharge/cbc:BaseAmount", "ram:SpecifiedLineTradeAgreement/ram:GrossPriceProductTradePrice/ram:ChargeAmount"),
        new("BT-149", "Position: Basismenge", SemanticType.Quantity, "Positionen", Lines, "cac:Price/cbc:BaseQuantity", "ram:SpecifiedLineTradeAgreement/ram:NetPriceProductTradePrice/ram:BasisQuantity"),
        new("BT-150", "Position: Einheit der Basismenge (Code)", SemanticType.Code, "Positionen", Lines, "cac:Price/cbc:BaseQuantity/@unitCode", "ram:SpecifiedLineTradeAgreement/ram:NetPriceProductTradePrice/ram:BasisQuantity/@unitCode"),
        new("BT-151", "Position: Steuerkategorie", SemanticType.Code, "Positionen", Lines, "cac:Item/cac:ClassifiedTaxCategory/cbc:ID", "ram:SpecifiedLineTradeSettlement/ram:ApplicableTradeTax/ram:CategoryCode"),
        new("BT-152", "Position: Steuersatz", SemanticType.Percent, "Positionen", Lines, "cac:Item/cac:ClassifiedTaxCategory/cbc:Percent", "ram:SpecifiedLineTradeSettlement/ram:ApplicableTradeTax/ram:RateApplicablePercent"),
        new("BT-153", "Position: Artikelname", SemanticType.Text, "Positionen", Lines, "cac:Item/cbc:Name", "ram:SpecifiedTradeProduct/ram:Name"),
        new("BT-154", "Position: Beschreibung", SemanticType.Text, "Positionen", Lines, "cac:Item/cbc:Description", "ram:SpecifiedTradeProduct/ram:Description"),
        new("BT-155", "Position: Artikelnummer (Verkäufer)", SemanticType.Identifier, "Positionen", Lines, "cac:Item/cac:SellersItemIdentification/cbc:ID", "ram:SpecifiedTradeProduct/ram:SellerAssignedID"),
        new("BT-156", "Position: Artikelnummer (Käufer)", SemanticType.Identifier, "Positionen", Lines, "cac:Item/cac:BuyersItemIdentification/cbc:ID", "ram:SpecifiedTradeProduct/ram:BuyerAssignedID"),
        new("BT-157", "Position: Artikelkennung (GTIN)", SemanticType.Identifier, "Positionen", Lines, "cac:Item/cac:StandardItemIdentification/cbc:ID", "ram:SpecifiedTradeProduct/ram:GlobalID"),
        new("BT-157-scheme", "Position: Schema der Artikelkennung", SemanticType.Code, "Positionen", Lines, "cac:Item/cac:StandardItemIdentification/cbc:ID/@schemeID", "ram:SpecifiedTradeProduct/ram:GlobalID/@schemeID"),
        new("BT-159", "Position: Ursprungsland", SemanticType.Code, "Positionen", Lines, "cac:Item/cac:OriginCountry/cbc:IdentificationCode", "ram:SpecifiedTradeProduct/ram:OriginTradeCountry/ram:ID"),

        // ---------------------------------------------------------------------------------------------------- inside a line: allowances, charges, attributes, classifications
        new("BT-136", "Nachlass: Betrag", SemanticType.Amount, "Positionen", LineAllowances, "cbc:Amount", "ram:ActualAmount"),
        new("BT-137", "Nachlass: Basisbetrag", SemanticType.Amount, "Positionen", LineAllowances, "cbc:BaseAmount", "ram:BasisAmount"),
        new("BT-138", "Nachlass: Prozent", SemanticType.Percent, "Positionen", LineAllowances, "cbc:MultiplierFactorNumeric", "ram:CalculationPercent"),
        new("BT-139", "Nachlass: Grund", SemanticType.Text, "Positionen", LineAllowances, "cbc:AllowanceChargeReason", "ram:Reason"),
        new("BT-140", "Nachlass: Grund (Code)", SemanticType.Code, "Positionen", LineAllowances, "cbc:AllowanceChargeReasonCode", "ram:ReasonCode"),
        new("BT-141", "Zuschlag: Betrag", SemanticType.Amount, "Positionen", LineCharges, "cbc:Amount", "ram:ActualAmount"),
        new("BT-142", "Zuschlag: Basisbetrag", SemanticType.Amount, "Positionen", LineCharges, "cbc:BaseAmount", "ram:BasisAmount"),
        new("BT-143", "Zuschlag: Prozent", SemanticType.Percent, "Positionen", LineCharges, "cbc:MultiplierFactorNumeric", "ram:CalculationPercent"),
        new("BT-144", "Zuschlag: Grund", SemanticType.Text, "Positionen", LineCharges, "cbc:AllowanceChargeReason", "ram:Reason"),
        new("BT-145", "Zuschlag: Grund (Code)", SemanticType.Code, "Positionen", LineCharges, "cbc:AllowanceChargeReasonCode", "ram:ReasonCode"),
        new("BT-160", "Eigenschaft: Name", SemanticType.Text, "Positionen", Attributes, "cbc:Name", "ram:Description"),
        new("BT-161", "Eigenschaft: Wert", SemanticType.Text, "Positionen", Attributes, "cbc:Value", "ram:Value"),
        new("BT-158", "Klassifizierung: Code", SemanticType.Identifier, "Positionen", Classifications, "cbc:ItemClassificationCode", "ram:ClassCode"),
        new("BT-158-scheme", "Klassifizierung: Schema", SemanticType.Code, "Positionen", Classifications, "cbc:ItemClassificationCode/@listID", "ram:ClassCode/@listID"),
        new("BT-158-version", "Klassifizierung: Version des Schemas", SemanticType.Identifier, "Positionen", Classifications, "cbc:ItemClassificationCode/@listVersionID", "ram:ClassCode/@listVersionID"),

        // ---------------------------------------------------------------------------------------------------- attachments; the content itself stays in the original
        new("BT-122", "Anhang: Kennung", SemanticType.Identifier, "Anhänge", Attachments, "cbc:ID", "ram:IssuerAssignedID"),
        new("BT-123", "Anhang: Beschreibung", SemanticType.Text, "Anhänge", Attachments, "cbc:DocumentDescription", "ram:Name"),
        new("BT-124", "Anhang: Internetadresse", SemanticType.Text, "Anhänge", Attachments, "cac:Attachment/cac:ExternalReference/cbc:URI", "ram:URIID"),
        new("BT-125", "Anhang: Dateiname", SemanticType.Text, "Anhänge", Attachments, "cac:Attachment/cbc:EmbeddedDocumentBinaryObject/@filename", "ram:AttachmentBinaryObject/@filename"),
        new("BT-125-mime", "Anhang: Dateityp", SemanticType.Code, "Anhänge", Attachments, "cac:Attachment/cbc:EmbeddedDocumentBinaryObject/@mimeCode", "ram:AttachmentBinaryObject/@mimeCode"),
        new(AttachmentSize, "Anhang: Größe in Byte", SemanticType.Text, "Anhänge", Attachments, "cac:Attachment/cbc:EmbeddedDocumentBinaryObject", "ram:AttachmentBinaryObject"),

        // ---------------------------------------------------------------------------------------------------- the second and further ones of what the document has one of
        new("BT-81", "Zahlungsart (Code)", SemanticType.Code, "Zahlung", FurtherAccounts, "cbc:PaymentMeansCode", "ram:TypeCode"),
        new("BT-84", "IBAN / Kontokennung", SemanticType.Identifier, "Zahlung", FurtherAccounts, "cac:PayeeFinancialAccount/cbc:ID", "ram:PayeePartyCreditorFinancialAccount/ram:IBANID|ram:PayeePartyCreditorFinancialAccount/ram:ProprietaryID"),
        new("BT-85", "Kontoinhaber", SemanticType.Text, "Zahlung", FurtherAccounts, "cac:PayeeFinancialAccount/cbc:Name", "ram:PayeePartyCreditorFinancialAccount/ram:AccountName"),
        new("BT-86", "BIC", SemanticType.Identifier, "Zahlung", FurtherAccounts, "cac:PayeeFinancialAccount/cac:FinancialInstitutionBranch/cbc:ID", "ram:PayeeSpecifiedCreditorFinancialInstitution/ram:BICID"),
        new("BT-87", "Kartennummer", SemanticType.Identifier, "Zahlung", FurtherAccounts, "cac:CardAccount/cbc:PrimaryAccountNumberID", "ram:ApplicableTradeSettlementFinancialCard/ram:ID"),
        new("BT-88", "Karteninhaber", SemanticType.Text, "Zahlung", FurtherAccounts, "cac:CardAccount/cbc:HolderName", "ram:ApplicableTradeSettlementFinancialCard/ram:CardholderName"),
        new("BT-25", "Vorausgegangene Rechnung", SemanticType.Identifier, "Referenzen", FurtherInvoices, "cac:InvoiceDocumentReference/cbc:ID", "ram:IssuerAssignedID"),
        new("BT-26", "Datum der vorausgegangenen Rechnung", SemanticType.Date, "Referenzen", FurtherInvoices, "cac:InvoiceDocumentReference/cbc:IssueDate", "ram:FormattedIssueDateTime/qdt:DateTimeString"),
        new("BT-29", "Verkäufer: Kennung", SemanticType.Identifier, "Verkäufer", FurtherSellerIds, ".", "."),
        new("BT-29-scheme", "Verkäufer: Schema der Kennung", SemanticType.Code, "Verkäufer", FurtherSellerIds, "@schemeID", "@schemeID"),
        new("BT-DEX-001", "Zahlung für Dritte: Art", SemanticType.Text, "Zahlung", ThirdPartyPayments, "cbc:ID", null),
        new("BT-DEX-002", "Zahlung für Dritte: Betrag", SemanticType.Amount, "Zahlung", ThirdPartyPayments, "cbc:PaidAmount", null),
        new("BT-DEX-003", "Zahlung für Dritte: Beschreibung", SemanticType.Text, "Zahlung", ThirdPartyPayments, "cbc:InstructionID", null),
    ];

    /// <summary>The size of an attached file, which is all the model knows of its content.</summary>
    public const string AttachmentSize = "BT-125-size";

    // A term that is in the document and in a group of further ones is the one of the document: they are the same term, with the same label and type.
    private static readonly Dictionary<string, SemanticField> ById = Fields.DistinctBy(f => f.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(f => f.Id, StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, SemanticGroup> GroupById = Groups.Concat(NestedGroups).ToDictionary(g => g.Id, StringComparer.OrdinalIgnoreCase);

    private static readonly ILookup<string, SemanticField> ByGroup = Fields.ToLookup(f => f.Group ?? "", StringComparer.OrdinalIgnoreCase);

    public static SemanticField? Field(string id) => ById.GetValueOrDefault(id);

    public static SemanticGroup? Group(string id) => GroupById.GetValueOrDefault(id);

    /// <summary>The terms of a group, or of the document (null). A sub line has the terms of a line.</summary>
    public static IEnumerable<SemanticField> FieldsOf(string? group) => ByGroup[string.Equals(group, SubLines, StringComparison.OrdinalIgnoreCase) ? Lines : group ?? ""];

    /// <summary>The groups inside the items of a group; those of a line are also in a sub line.</summary>
    public static IEnumerable<SemanticGroup> GroupsIn(string group)
        => NestedGroups.Where(g => string.Equals(g.Parent, string.Equals(group, SubLines, StringComparison.OrdinalIgnoreCase) ? Lines : group, StringComparison.OrdinalIgnoreCase));

    /// <summary>"BT-1 Rechnungsnummer", or the id itself for a term that is not in the table.</summary>
    public static string Describe(string id) => ById.TryGetValue(id, out var f) ? $"{f.Id} {f.Label}" : id;

    public static string LabelOf(string id) => ById.TryGetValue(id, out var f) ? f.Label : id;

    /// <summary>The label of a key of the document or of an item ("BG-25[2]/BT-129" → "Position 2: Menge", "BG-25[2]/BG-27[1]/BT-136" → "Position 2, Nachlass 1: Betrag").</summary>
    public static string LabelOfKey(string key)
    {
        var prefix = "";
        while (SemanticDocument.TryParseItemKey(key, out var group, out var index, out var field))
        {
            var known = Group(group);
            prefix += $"{(prefix.Length > 0 ? ", " : "")}{known?.ItemLabel ?? group} {index + (known?.IsFurther == true ? 2 : 1)}";
            key = field;
        }

        var label = LabelOf(key);
        if (prefix.Length == 0)
        {
            return label;
        }

        var colon = label.IndexOf(':', StringComparison.Ordinal);
        return $"{prefix}: {(colon > 0 ? label[(colon + 1)..].Trim() : label)}";
    }
}
