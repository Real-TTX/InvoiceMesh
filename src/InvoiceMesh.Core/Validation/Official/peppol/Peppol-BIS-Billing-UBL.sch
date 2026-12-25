<?xml version="1.0" encoding="UTF-8"?>
<!--
  The rules Peppol BIS Billing 3.0 has on top of EN 16931, for UBL. Written for InvoiceMesh from the published specification; the ids are those of the BIS, so that a finding can be looked up there.
  It is not a copy of the official file, which has no licence that allows to pass it on. What it leaves out is listed in README.md next to it.
-->
<schema xmlns="http://purl.oclc.org/dsdl/schematron" xmlns:xs="http://www.w3.org/2001/XMLSchema" xmlns:u="utils" queryBinding="xslt2">
  <title>Peppol BIS Billing 3.0, UBL</title>
  <ns prefix="cbc" uri="urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2"/>
  <ns prefix="cac" uri="urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2"/>
  <ns prefix="ubl-creditnote" uri="urn:oasis:names:specification:ubl:schema:xsd:CreditNote-2"/>
  <ns prefix="ubl-invoice" uri="urn:oasis:names:specification:ubl:schema:xsd:Invoice-2"/>
  <ns prefix="xs" uri="http://www.w3.org/2001/XMLSchema"/>
  <ns prefix="u" uri="utils"/>
  <let name="currency" value="normalize-space(/*/cbc:DocumentCurrencyCode)"/>
  <let name="process" value="normalize-space(/*/cbc:ProfileID)"/>
  <let name="isBilling" value="$process = ('urn:fdc:peppol.eu:2017:poacc:billing:01:1.0', 'urn:peppol:bis:billing_with_response', 'urn:peppol:france:billing:regulated', 'urn:peppol:france:billing:non-regulated')"/>
  <let name="sellerCountry" value="upper-case(normalize-space(/*/cac:AccountingSupplierParty/cac:Party/cac:PostalAddress/cac:Country/cbc:IdentificationCode))"/>
  <let name="buyerCountry" value="upper-case(normalize-space(/*/cac:AccountingCustomerParty/cac:Party/cac:PostalAddress/cac:Country/cbc:IdentificationCode))"/>
  <let name="isGerman" value="$sellerCountry = 'DE' and $buyerCountry = 'DE'"/>
  <function xmlns="http://www.w3.org/1999/XSL/Transform" name="u:near" as="xs:boolean">
    <param name="stated" as="xs:decimal"/>
    <param name="expected" as="xs:decimal"/>
    <sequence select="abs($stated - $expected) &lt;= 0.02"/>
  </function>
  <function xmlns="http://www.w3.org/1999/XSL/Transform" name="u:gln" as="xs:boolean">
    <param name="value"/>
    <variable name="digits" select="for $i in 1 to string-length($value) - 1 return number(substring($value, $i, 1)) * (if ((string-length($value) - $i) mod 2 = 1) then 3 else 1)"/>
    <sequence select="(10 - sum($digits) mod 10) mod 10 = number(substring($value, string-length($value), 1))"/>
  </function>
  <function xmlns="http://www.w3.org/1999/XSL/Transform" name="u:belgian" as="xs:boolean">
    <param name="value"/>
    <sequence select="97 - number(substring($value, 1, 8)) mod 97 = number(substring($value, 9, 2))"/>
  </function>
  <function xmlns="http://www.w3.org/1999/XSL/Transform" name="u:norwegian" as="xs:boolean">
    <param name="value"/>
    <variable name="weights" select="(3, 2, 7, 6, 5, 4, 3, 2)"/>
    <variable name="rest" select="sum(for $i in 1 to 8 return number(substring($value, $i, 1)) * $weights[$i]) mod 11"/>
    <sequence select="(11 - $rest) mod 11 = number(substring($value, 9, 1)) and number($value) &gt; 0"/>
  </function>
  <function xmlns="http://www.w3.org/1999/XSL/Transform" name="u:swedish" as="xs:boolean">
    <param name="value"/>
    <variable name="digits" select="for $i in 1 to 9 return (if ($i mod 2 = 1) then (number(substring($value, $i, 1)) * 2) mod 10 + (number(substring($value, $i, 1)) * 2) idiv 10 else number(substring($value, $i, 1)))"/>
    <sequence select="(10 - sum($digits) mod 10) mod 10 = number(substring($value, 10, 1))"/>
  </function>
  <function xmlns="http://www.w3.org/1999/XSL/Transform" name="u:australian" as="xs:boolean">
    <param name="value"/>
    <variable name="weights" select="(10, 1, 3, 5, 7, 9, 11, 13, 15, 17, 19)"/>
    <sequence select="(sum(for $i in 1 to 11 return number(substring($value, $i, 1)) * $weights[$i]) - 10) mod 89 = 0"/>
  </function>
  <pattern>
    <rule context="//*[not(*) and not(normalize-space())]">
      <assert id="PEPPOL-EN16931-R008" flag="fatal" test="false()">Ein Feld ist leer.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-invoice:Invoice | /ubl-creditnote:CreditNote">
      <assert id="PEPPOL-EN16931-R001" flag="fatal" test="cbc:ProfileID">Der Geschäftsprozess (BT-23) fehlt.</assert>
      <assert id="PEPPOL-EN16931-R007" flag="fatal" test="$isBilling">Der Geschäftsprozess (BT-23) ist keiner von Peppol.</assert>
      <assert id="PEPPOL-EN16931-R002" flag="fatal" test="count(cbc:Note) &lt;= 1 or $isGerman">Die Rechnung darf nur eine Bemerkung (BT-22) haben.</assert>
      <assert id="PEPPOL-EN16931-R003" flag="fatal" test="cbc:BuyerReference or cac:OrderReference/cbc:ID">Es fehlt eine Käuferreferenz (BT-10) oder eine Bestellnummer (BT-13).</assert>
      <assert id="PEPPOL-EN16931-R004" flag="fatal" test="starts-with(normalize-space(cbc:CustomizationID), 'urn:cen.eu:en16931:2017#compliant#urn:fdc:peppol.eu:2017:poacc:billing:3.0') and not(contains(cbc:CustomizationID, '::'))">Die Spezifikationskennung (BT-24) ist nicht die von Peppol BIS Billing 3.0.</assert>
      <assert id="PEPPOL-EN16931-R053" flag="fatal" test="count(cac:TaxTotal[cac:TaxSubtotal]) = 1">Die Umsatzsteuer (BT-110) fehlt oder steht mehrfach in der Rechnung.</assert>
      <assert id="PEPPOL-EN16931-R054" flag="fatal" test="count(cac:TaxTotal[not(cac:TaxSubtotal)]) = (if (cbc:TaxCurrencyCode) then 1 else 0)">Die Umsatzsteuer in der Abrechnungswährung (BT-111) passt nicht zur Abrechnungswährung (BT-6).</assert>
      <assert id="PEPPOL-EN16931-R055" flag="fatal" test="not(cbc:TaxCurrencyCode) or (every $a in cac:TaxTotal/cbc:TaxAmount satisfies $a &gt;= 0) or (every $a in cac:TaxTotal/cbc:TaxAmount satisfies $a &lt;= 0)">Die beiden Beträge der Umsatzsteuer (BT-110 und BT-111) haben verschiedene Vorzeichen.</assert>
      <assert id="PEPPOL-EN16931-R005" flag="fatal" test="not(cbc:TaxCurrencyCode) or normalize-space(cbc:TaxCurrencyCode) != $currency">Die Abrechnungswährung der Umsatzsteuer (BT-6) darf nicht die Währung der Rechnung sein.</assert>
      <assert id="PEPPOL-EN16931-R010" flag="fatal" test="cac:AccountingCustomerParty/cac:Party/cbc:EndpointID">Die elektronische Adresse des Käufers (BT-49) fehlt.</assert>
      <assert id="PEPPOL-EN16931-R020" flag="fatal" test="cac:AccountingSupplierParty/cac:Party/cbc:EndpointID">Die elektronische Adresse des Verkäufers (BT-34) fehlt.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-creditnote:CreditNote">
      <assert id="PEPPOL-EN16931-R080" flag="fatal" test="count(cac:AdditionalDocumentReference[cbc:DocumentTypeCode = '50']) &lt;= 1">Die Projektnummer (BT-11) darf nur einmal vorkommen.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="cac:InvoiceLine/cac:AllowanceCharge | cac:CreditNoteLine/cac:AllowanceCharge | /ubl-invoice:Invoice/cac:AllowanceCharge | /ubl-creditnote:CreditNote/cac:AllowanceCharge">
      <assert id="PEPPOL-EN16931-R041" flag="fatal" test="cbc:BaseAmount or not(cbc:MultiplierFactorNumeric)">Zum Prozentsatz fehlt der Grundbetrag.</assert>
      <assert id="PEPPOL-EN16931-R042" flag="fatal" test="cbc:MultiplierFactorNumeric or not(cbc:BaseAmount)">Zum Grundbetrag fehlt der Prozentsatz.</assert>
      <assert id="PEPPOL-EN16931-R040" flag="fatal" test="not(cbc:MultiplierFactorNumeric and cbc:BaseAmount) or u:near(if (cbc:Amount) then xs:decimal(cbc:Amount) else 0, xs:decimal(cbc:BaseAmount) * xs:decimal(cbc:MultiplierFactorNumeric) div 100)">Der Betrag ist nicht Grundbetrag mal Prozentsatz.</assert>
      <assert id="PEPPOL-EN16931-R043" flag="fatal" test="normalize-space(cbc:ChargeIndicator) = ('true', 'false')">Es ist nicht erkennbar, ob das ein Nachlass oder ein Zuschlag ist.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="cac:PaymentMeans[normalize-space(cbc:PaymentMeansCode) = ('49', '59')]">
      <assert id="PEPPOL-EN16931-R061" flag="fatal" test="cac:PaymentMandate/cbc:ID">Zur Lastschrift fehlt die Mandatsreferenz (BT-89).</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="cbc:Amount | cbc:BaseAmount | cbc:PriceAmount | cac:TaxTotal[cac:TaxSubtotal]/cbc:TaxAmount | cac:TaxSubtotal/cbc:TaxAmount | cbc:TaxableAmount | cbc:LineExtensionAmount | cbc:TaxExclusiveAmount | cbc:TaxInclusiveAmount | cbc:AllowanceTotalAmount | cbc:ChargeTotalAmount | cbc:PrepaidAmount | cbc:PayableRoundingAmount | cbc:PayableAmount">
      <assert id="PEPPOL-EN16931-R051" flag="fatal" test="@currencyID = $currency">Ein Betrag steht nicht in der Währung der Rechnung (BT-5).</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="cac:InvoiceLine | cac:CreditNoteLine">
      <let name="quantity" value="if (cbc:InvoicedQuantity | cbc:CreditedQuantity) then xs:decimal((cbc:InvoicedQuantity | cbc:CreditedQuantity)[1]) else 1"/>
      <let name="price" value="if (cac:Price/cbc:PriceAmount) then xs:decimal(cac:Price/cbc:PriceAmount) else 0"/>
      <let name="basis" value="if (cac:Price/cbc:BaseQuantity and xs:decimal(cac:Price/cbc:BaseQuantity) != 0) then xs:decimal(cac:Price/cbc:BaseQuantity) else 1"/>
      <let name="charges" value="round(sum(for $a in cac:AllowanceCharge[normalize-space(cbc:ChargeIndicator) = 'true']/cbc:Amount return xs:decimal($a)) * 100) div 100"/>
      <let name="allowances" value="round(sum(for $a in cac:AllowanceCharge[normalize-space(cbc:ChargeIndicator) = 'false']/cbc:Amount return xs:decimal($a)) * 100) div 100"/>
      <assert id="PEPPOL-EN16931-R120" flag="fatal" test="u:near(if (cbc:LineExtensionAmount) then xs:decimal(cbc:LineExtensionAmount) else 0, $quantity * ($price div $basis) + $charges - $allowances)">Der Nettobetrag (BT-131) ist nicht Menge mal Preis.</assert>
      <assert id="PEPPOL-EN16931-R121" flag="fatal" test="not(cac:Price/cbc:BaseQuantity) or xs:decimal(cac:Price/cbc:BaseQuantity) &gt; 0">Die Basismenge (BT-149) muss größer als 0 sein.</assert>
      <assert id="PEPPOL-EN16931-R100" flag="fatal" test="count(cac:DocumentReference) &lt;= 1">Das abgerechnete Objekt (BT-128) darf nur einmal vorkommen.</assert>
      <assert id="PEPPOL-EN16931-R101" flag="fatal" test="not(cac:DocumentReference) or cac:DocumentReference/cbc:DocumentTypeCode = '130'">Ein Verweis ist nur auf ein abgerechnetes Objekt (BT-128) erlaubt.</assert>
      <assert id="PEPPOL-EN16931-R110" flag="fatal" test="not(cac:InvoicePeriod/cbc:StartDate and /*/cac:InvoicePeriod/cbc:StartDate) or xs:date(cac:InvoicePeriod/cbc:StartDate) &gt;= xs:date(/*/cac:InvoicePeriod/cbc:StartDate)">Der Zeitraum der Position (BT-134) beginnt vor dem der Rechnung.</assert>
      <assert id="PEPPOL-EN16931-R111" flag="fatal" test="not(cac:InvoicePeriod/cbc:EndDate and /*/cac:InvoicePeriod/cbc:EndDate) or xs:date(cac:InvoicePeriod/cbc:EndDate) &lt;= xs:date(/*/cac:InvoicePeriod/cbc:EndDate)">Der Zeitraum der Position (BT-135) endet nach dem der Rechnung.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="cac:Price/cac:AllowanceCharge">
      <assert id="PEPPOL-EN16931-R044" flag="fatal" test="normalize-space(cbc:ChargeIndicator) = 'false'">Ein Zuschlag auf den Preis ist nicht erlaubt.</assert>
      <assert id="PEPPOL-EN16931-R046" flag="fatal" test="not(cbc:BaseAmount) or xs:decimal(../cbc:PriceAmount) = xs:decimal(cbc:BaseAmount) - xs:decimal(cbc:Amount)">Der Nettopreis (BT-146) ist nicht Bruttopreis minus Nachlass.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="cac:Price/cbc:BaseQuantity[@unitCode]">
      <assert id="PEPPOL-EN16931-R130" flag="fatal" test="not(../../cbc:InvoicedQuantity | ../../cbc:CreditedQuantity) or @unitCode = (../../cbc:InvoicedQuantity | ../../cbc:CreditedQuantity)/@unitCode">Die Einheit der Basismenge (BT-150) ist nicht die der Menge.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="cbc:InvoiceTypeCode">
      <assert id="PEPPOL-EN16931-P0100" flag="fatal" test="not($isBilling) or normalize-space(.) = tokenize('71 80 82 84 102 218 219 326 331 380 382 383 384 386 388 389 393 395 553 575 623 780 817 870 875 876 877', ' ')">Diese Rechnungsart (BT-3) ist bei Peppol nicht erlaubt.</assert>
      <assert id="PEPPOL-EN16931-P0112" flag="fatal" test="not(normalize-space(.) = ('326', '384', '389')) or $isGerman or (normalize-space(.) = '384' and $sellerCountry = 'SK' and $buyerCountry = 'SK')">Diese Rechnungsart (BT-3) ist bei Peppol nur zwischen deutschen Firmen erlaubt.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="cbc:CreditNoteTypeCode">
      <assert id="PEPPOL-EN16931-P0101" flag="fatal" test="not($isBilling) or normalize-space(.) = tokenize('381 396 81 83 532', ' ')">Diese Rechnungsart (BT-3) ist bei Peppol nicht erlaubt.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="cbc:IssueDate | cbc:DueDate | cbc:TaxPointDate | cbc:StartDate | cbc:EndDate | cbc:ActualDeliveryDate">
      <assert id="PEPPOL-EN16931-F001" flag="fatal" test="matches(string(.), '^[0-9]{4}-[0-9]{2}-[0-9]{2}$')">Ein Datum hat nicht die Form JJJJ-MM-TT.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="cac:TaxCategory[upper-case(cbc:TaxExemptionReasonCode) = 'VATEX-EU-G']">
      <assert id="PEPPOL-EN16931-P0104" flag="fatal" test="normalize-space(cbc:ID) = 'G'">Zu diesem Befreiungsgrund (BT-121) gehört die Steuerkategorie G.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="cac:TaxCategory[upper-case(cbc:TaxExemptionReasonCode) = 'VATEX-EU-O']">
      <assert id="PEPPOL-EN16931-P0105" flag="fatal" test="normalize-space(cbc:ID) = 'O'">Zu diesem Befreiungsgrund (BT-121) gehört die Steuerkategorie O.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="cac:TaxCategory[upper-case(cbc:TaxExemptionReasonCode) = 'VATEX-EU-IC']">
      <assert id="PEPPOL-EN16931-P0106" flag="fatal" test="normalize-space(cbc:ID) = 'K'">Zu diesem Befreiungsgrund (BT-121) gehört die Steuerkategorie K.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="cac:TaxCategory[upper-case(cbc:TaxExemptionReasonCode) = 'VATEX-EU-AE']">
      <assert id="PEPPOL-EN16931-P0107" flag="fatal" test="normalize-space(cbc:ID) = 'AE'">Zu diesem Befreiungsgrund (BT-121) gehört die Steuerkategorie AE.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="cac:TaxCategory[upper-case(cbc:TaxExemptionReasonCode) = 'VATEX-EU-D']">
      <assert id="PEPPOL-EN16931-P0108" flag="fatal" test="normalize-space(cbc:ID) = 'E'">Zu diesem Befreiungsgrund (BT-121) gehört die Steuerkategorie E.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="cac:TaxCategory[upper-case(cbc:TaxExemptionReasonCode) = 'VATEX-EU-F']">
      <assert id="PEPPOL-EN16931-P0109" flag="fatal" test="normalize-space(cbc:ID) = 'E'">Zu diesem Befreiungsgrund (BT-121) gehört die Steuerkategorie E.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="cac:TaxCategory[upper-case(cbc:TaxExemptionReasonCode) = 'VATEX-EU-I']">
      <assert id="PEPPOL-EN16931-P0110" flag="fatal" test="normalize-space(cbc:ID) = 'E'">Zu diesem Befreiungsgrund (BT-121) gehört die Steuerkategorie E.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="cac:TaxCategory[upper-case(cbc:TaxExemptionReasonCode) = 'VATEX-EU-J']">
      <assert id="PEPPOL-EN16931-P0111" flag="fatal" test="normalize-space(cbc:ID) = 'E'">Zu diesem Befreiungsgrund (BT-121) gehört die Steuerkategorie E.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="cbc:EndpointID[@schemeID = '0088'] | cac:PartyIdentification/cbc:ID[@schemeID = '0088'] | cbc:CompanyID[@schemeID = '0088']">
      <assert id="PEPPOL-COMMON-R040" flag="fatal" test="matches(normalize-space(.), '^[0-9]{13}$') and u:gln(normalize-space(.))">Die GLN ist nicht gültig.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="cbc:EndpointID[@schemeID = '0192'] | cac:PartyIdentification/cbc:ID[@schemeID = '0192'] | cbc:CompanyID[@schemeID = '0192']">
      <assert id="PEPPOL-COMMON-R041" flag="fatal" test="matches(normalize-space(.), '^[0-9]{9}$') and u:norwegian(normalize-space(.))">Die norwegische Organisationsnummer ist nicht gültig.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="cbc:EndpointID[@schemeID = '0184'] | cac:PartyIdentification/cbc:ID[@schemeID = '0184'] | cbc:CompanyID[@schemeID = '0184']">
      <assert id="PEPPOL-COMMON-R042" flag="fatal" test="matches(string(.), '^(DK)?[0-9]{8}$')">Die dänische CVR-Nummer ist nicht gültig.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="cbc:EndpointID[@schemeID = '0096'] | cac:PartyIdentification/cbc:ID[@schemeID = '0096'] | cbc:CompanyID[@schemeID = '0096']">
      <assert id="PEPPOL-COMMON-R052" flag="fatal" test="matches(string(.), '^[0-9]{10}$')">Die dänische P-Nummer ist nicht gültig.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="cbc:EndpointID[@schemeID = '0198'] | cac:PartyIdentification/cbc:ID[@schemeID = '0198'] | cbc:CompanyID[@schemeID = '0198']">
      <assert id="PEPPOL-COMMON-R053" flag="fatal" test="matches(string(.), '^DK[0-9]{8}$')">Die dänische SE-Nummer ist nicht gültig.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="cbc:EndpointID[@schemeID = '0208'] | cac:PartyIdentification/cbc:ID[@schemeID = '0208'] | cbc:CompanyID[@schemeID = '0208']">
      <assert id="PEPPOL-COMMON-R043" flag="fatal" test="matches(normalize-space(.), '^[01][0-9]{9}$') and u:belgian(normalize-space(.))">Die belgische Unternehmensnummer ist nicht gültig.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="cbc:EndpointID[@schemeID = '0007'] | cac:PartyIdentification/cbc:ID[@schemeID = '0007'] | cbc:CompanyID[@schemeID = '0007']">
      <assert id="PEPPOL-COMMON-R049" flag="fatal" test="matches(normalize-space(.), '^[0-9]{10}$') and u:swedish(normalize-space(.))">Die schwedische Organisationsnummer ist nicht gültig.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="cbc:EndpointID[@schemeID = '0151'] | cac:PartyIdentification/cbc:ID[@schemeID = '0151'] | cbc:CompanyID[@schemeID = '0151']">
      <assert id="PEPPOL-COMMON-R050" flag="fatal" test="matches(normalize-space(.), '^[0-9]{11}$') and u:australian(normalize-space(.))">Die australische ABN ist nicht gültig.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="cbc:EndpointID[@schemeID = '0106'] | cac:PartyIdentification/cbc:ID[@schemeID = '0106'] | cbc:CompanyID[@schemeID = '0106']">
      <assert id="PEPPOL-COMMON-R054" flag="fatal" test="matches(normalize-space(.), '^[0-9]{8}$')">Die niederländische KVK-Nummer ist nicht gültig.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="cbc:EndpointID[@schemeID = '0190'] | cac:PartyIdentification/cbc:ID[@schemeID = '0190'] | cbc:CompanyID[@schemeID = '0190']">
      <assert id="PEPPOL-COMMON-R055" flag="fatal" test="matches(normalize-space(.), '^[0-9]{20}$')">Die niederländische OIN ist nicht gültig.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="cbc:EndpointID[@schemeID = '9944'] | cac:PartyIdentification/cbc:ID[@schemeID = '9944'] | cbc:CompanyID[@schemeID = '9944']">
      <assert id="PEPPOL-COMMON-R056-1" flag="fatal" test="matches(normalize-space(.), '^NL[0-9]{9}B[0-9]{2}$')">Die niederländische USt-IdNr. ist nicht gültig.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="cbc:EndpointID[@schemeID = '0217'] | cac:PartyIdentification/cbc:ID[@schemeID = '0217'] | cbc:CompanyID[@schemeID = '0217']">
      <assert id="PEPPOL-COMMON-R057" flag="fatal" test="matches(normalize-space(.), '^[0-9]{12}$')">Die niederländische Niederlassungsnummer ist nicht gültig.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="cac:PartyTaxScheme[normalize-space(cac:TaxScheme/cbc:ID) = 'VAT']/cbc:CompanyID[starts-with(normalize-space(.), 'NL')]">
      <assert id="PEPPOL-COMMON-R056-2" flag="fatal" test="matches(normalize-space(.), '^NL[0-9]{9}B[0-9]{2}$')">Die niederländische USt-IdNr. ist nicht gültig.</assert>
    </rule>
    <rule context="cac:PartyTaxScheme[normalize-space(cac:TaxScheme/cbc:ID) = 'VAT']/cbc:CompanyID[starts-with(upper-case(normalize-space(.)), 'BE')]">
      <assert id="PEPPOL-COMMON-R062" flag="warning" test="matches(upper-case(normalize-space(.)), '^BE[01][0-9]{9}$') and u:belgian(substring(normalize-space(.), 3))">Die belgische USt-IdNr. ist nicht gültig.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-creditnote:CreditNote">
      <assert id="PEPPOL-EN16931-R205" flag="fatal" test="count(cbc:CreditNoteTypeCode) = 1">Die Rechnungsart (BT-3) fehlt oder steht mehrfach.</assert>
      <assert id="PEPPOL-EN16931-R206" flag="fatal" test="count(cbc:CustomizationID) = 1">Die Spezifikationskennung (BT-24) fehlt oder steht mehrfach.</assert>
      <assert id="PEPPOL-EN16931-R207" flag="fatal" test="count(cbc:DocumentCurrencyCode) = 1">Die Währung (BT-5) fehlt oder steht mehrfach.</assert>
      <assert id="PEPPOL-EN16931-R208" flag="fatal" test="count(cbc:ProfileID) = 1">Der Geschäftsprozess (BT-23) fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-creditnote:CreditNote/cac:AccountingCustomerParty">
      <assert id="PEPPOL-EN16931-R141" flag="fatal" test="count(cac:Party) = 1">Die Partei fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-creditnote:CreditNote/cac:AccountingCustomerParty/cac:Party">
      <assert id="PEPPOL-EN16931-R142" flag="fatal" test="count(cac:PartyLegalEntity) = 1">Der eingetragene Name fehlt oder steht mehrfach.</assert>
      <assert id="PEPPOL-EN16931-R146" flag="fatal" test="count(cac:PostalAddress) = 1">Die Anschrift fehlt oder steht mehrfach.</assert>
      <assert id="PEPPOL-EN16931-R150" flag="fatal" test="count(cbc:EndpointID) = 1">Die elektronische Adresse fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-creditnote:CreditNote/cac:AccountingCustomerParty/cac:Party/cac:PartyLegalEntity">
      <assert id="PEPPOL-EN16931-R143" flag="fatal" test="count(cbc:RegistrationName) = 1">Der eingetragene Name fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-creditnote:CreditNote/cac:AccountingCustomerParty/cac:Party/cac:PartyTaxScheme">
      <assert id="PEPPOL-EN16931-R145" flag="fatal" test="count(cbc:CompanyID) = 1">Die Nummer fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-creditnote:CreditNote/cac:AccountingCustomerParty/cac:Party/cac:PartyTaxScheme/cac:TaxScheme">
      <assert id="PEPPOL-EN16931-R144" flag="fatal" test="count(cbc:ID) = 1">Die Steuerart fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-creditnote:CreditNote/cac:AccountingCustomerParty/cac:Party/cac:PostalAddress">
      <assert id="PEPPOL-EN16931-R148" flag="fatal" test="count(cac:Country) = 1">Das Land fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-creditnote:CreditNote/cac:AccountingCustomerParty/cac:Party/cac:PostalAddress/cac:Country">
      <assert id="PEPPOL-EN16931-R149" flag="fatal" test="count(cbc:IdentificationCode) = 1">Das Land fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-creditnote:CreditNote/cac:AccountingSupplierParty">
      <assert id="PEPPOL-EN16931-R151" flag="fatal" test="count(cac:Party) = 1">Die Partei fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-creditnote:CreditNote/cac:AccountingSupplierParty/cac:Party">
      <assert id="PEPPOL-EN16931-R152" flag="fatal" test="count(cac:PartyLegalEntity) = 1">Der eingetragene Name fehlt oder steht mehrfach.</assert>
      <assert id="PEPPOL-EN16931-R156" flag="fatal" test="count(cac:PostalAddress) = 1">Die Anschrift fehlt oder steht mehrfach.</assert>
      <assert id="PEPPOL-EN16931-R160" flag="fatal" test="count(cbc:EndpointID) = 1">Die elektronische Adresse fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-creditnote:CreditNote/cac:AccountingSupplierParty/cac:Party/cac:PartyLegalEntity">
      <assert id="PEPPOL-EN16931-R153" flag="fatal" test="count(cbc:RegistrationName) = 1">Der eingetragene Name fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-creditnote:CreditNote/cac:AccountingSupplierParty/cac:Party/cac:PartyTaxScheme">
      <assert id="PEPPOL-EN16931-R155" flag="fatal" test="count(cbc:CompanyID) = 1">Die Nummer fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-creditnote:CreditNote/cac:AccountingSupplierParty/cac:Party/cac:PartyTaxScheme/cac:TaxScheme">
      <assert id="PEPPOL-EN16931-R154" flag="fatal" test="count(cbc:ID) = 1">Die Steuerart fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-creditnote:CreditNote/cac:AccountingSupplierParty/cac:Party/cac:PostalAddress">
      <assert id="PEPPOL-EN16931-R158" flag="fatal" test="count(cac:Country) = 1">Das Land fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-creditnote:CreditNote/cac:AccountingSupplierParty/cac:Party/cac:PostalAddress/cac:Country">
      <assert id="PEPPOL-EN16931-R159" flag="fatal" test="count(cbc:IdentificationCode) = 1">Das Land fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-creditnote:CreditNote/cac:AdditionalDocumentReference/cac:Attachment/cac:ExternalReference">
      <assert id="PEPPOL-EN16931-R161" flag="fatal" test="count(cbc:URI) = 1">Der Link zur Anlage (BT-124) fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-creditnote:CreditNote/cac:AllowanceCharge">
      <assert id="PEPPOL-EN16931-R162" flag="fatal" test="count(cac:TaxCategory) = 1">Die Steuerkategorie fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-creditnote:CreditNote/cac:AllowanceCharge/cac:TaxCategory">
      <assert id="PEPPOL-EN16931-R165" flag="fatal" test="count(cbc:ID) = 1">Die Steuerkategorie fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-creditnote:CreditNote/cac:AllowanceCharge/cac:TaxCategory/cac:TaxScheme">
      <assert id="PEPPOL-EN16931-R164" flag="fatal" test="count(cbc:ID) = 1">Die Steuerart fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-creditnote:CreditNote/cac:BillingReference">
      <assert id="PEPPOL-EN16931-R166" flag="fatal" test="count(cac:InvoiceDocumentReference) = 1">Die vorausgegangene Rechnung (BT-25) fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-creditnote:CreditNote/cac:CreditNoteLine">
      <assert id="PEPPOL-EN16931-R168" flag="fatal" test="count(cac:Item) = 1">Der Artikel fehlt oder steht mehrfach.</assert>
      <assert id="PEPPOL-EN16931-R177" flag="fatal" test="count(cac:Price) = 1">Der Preis (BT-146) fehlt oder steht mehrfach.</assert>
      <assert id="PEPPOL-EN16931-R178" flag="fatal" test="count(cbc:CreditedQuantity) = 1">Die Menge (BT-129) fehlt oder steht mehrfach.</assert>
      <assert id="PEPPOL-EN16931-R179" flag="fatal" test="count(cbc:LineExtensionAmount) = 1">Der Nettobetrag fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-creditnote:CreditNote/cac:CreditNoteLine/cac:DocumentReference">
      <assert id="PEPPOL-EN16931-R167" flag="fatal" test="count(cbc:DocumentTypeCode) = 1">Die Art des Verweises fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-creditnote:CreditNote/cac:CreditNoteLine/cac:Item">
      <assert id="PEPPOL-EN16931-R170" flag="fatal" test="count(cac:ClassifiedTaxCategory) = 1">Die Steuerkategorie (BT-151) fehlt oder steht mehrfach.</assert>
      <assert id="PEPPOL-EN16931-R176" flag="fatal" test="count(cbc:Name) = 1">Der Name fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-creditnote:CreditNote/cac:CreditNoteLine/cac:Item/cac:AdditionalItemProperty">
      <assert id="PEPPOL-EN16931-R169" flag="fatal" test="count(cbc:Value) = 1">Der Wert der Eigenschaft (BT-161) fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-creditnote:CreditNote/cac:CreditNoteLine/cac:Item/cac:ClassifiedTaxCategory">
      <assert id="PEPPOL-EN16931-R173" flag="fatal" test="count(cbc:ID) = 1">Die Steuerkategorie fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-creditnote:CreditNote/cac:CreditNoteLine/cac:Item/cac:ClassifiedTaxCategory/cac:TaxScheme">
      <assert id="PEPPOL-EN16931-R172" flag="fatal" test="count(cbc:ID) = 1">Die Steuerart fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-creditnote:CreditNote/cac:CreditNoteLine/cac:Item/cac:CommodityClassification">
      <assert id="PEPPOL-EN16931-R174" flag="fatal" test="count(cbc:ItemClassificationCode) = 1">Die Klassifizierung (BT-158) fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-creditnote:CreditNote/cac:CreditNoteLine/cac:Item/cac:OriginCountry">
      <assert id="PEPPOL-EN16931-R175" flag="fatal" test="count(cbc:IdentificationCode) = 1">Das Land fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-creditnote:CreditNote/cac:Delivery/cac:DeliveryLocation/cac:Address">
      <assert id="PEPPOL-EN16931-R181" flag="fatal" test="count(cac:Country) = 1">Das Land fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-creditnote:CreditNote/cac:Delivery/cac:DeliveryLocation/cac:Address/cac:Country">
      <assert id="PEPPOL-EN16931-R182" flag="fatal" test="count(cbc:IdentificationCode) = 1">Das Land fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-creditnote:CreditNote/cac:Delivery/cac:DeliveryParty">
      <assert id="PEPPOL-EN16931-R183" flag="fatal" test="count(cac:PartyName) = 1">Der Name fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-creditnote:CreditNote/cac:LegalMonetaryTotal">
      <assert id="PEPPOL-EN16931-R184" flag="fatal" test="count(cbc:LineExtensionAmount) = 1">Der Nettobetrag fehlt oder steht mehrfach.</assert>
      <assert id="PEPPOL-EN16931-R185" flag="fatal" test="count(cbc:TaxExclusiveAmount) = 1">Der Gesamtbetrag ohne USt (BT-109) fehlt oder steht mehrfach.</assert>
      <assert id="PEPPOL-EN16931-R186" flag="fatal" test="count(cbc:TaxInclusiveAmount) = 1">Der Gesamtbetrag mit USt (BT-112) fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-creditnote:CreditNote/cac:PayeeParty">
      <assert id="PEPPOL-EN16931-R188" flag="fatal" test="count(cac:PartyName) = 1">Der Name fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-creditnote:CreditNote/cac:PayeeParty/cac:PartyLegalEntity">
      <assert id="PEPPOL-EN16931-R187" flag="fatal" test="count(cbc:CompanyID) = 1">Die Nummer fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-creditnote:CreditNote/cac:PaymentMeans/cac:PayeeFinancialAccount">
      <assert id="PEPPOL-EN16931-R190" flag="fatal" test="count(cbc:ID) = 1">Das Konto fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-creditnote:CreditNote/cac:PaymentMeans/cac:PayeeFinancialAccount/cac:FinancialInstitutionBranch">
      <assert id="PEPPOL-EN16931-R189" flag="fatal" test="count(cbc:ID) = 1">Die Kennung fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-creditnote:CreditNote/cac:PaymentMeans/cac:PaymentMandate/cac:PayerFinancialAccount">
      <assert id="PEPPOL-EN16931-R191" flag="fatal" test="count(cbc:ID) = 1">Das Konto fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-creditnote:CreditNote/cac:PaymentTerms">
      <assert id="PEPPOL-EN16931-R192" flag="fatal" test="count(cbc:Note) = 1">Die Zahlungsbedingung (BT-20) fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-creditnote:CreditNote/cac:TaxRepresentativeParty">
      <assert id="PEPPOL-EN16931-R193" flag="fatal" test="count(cac:PartyName) = 1">Der Name fehlt oder steht mehrfach.</assert>
      <assert id="PEPPOL-EN16931-R194" flag="fatal" test="count(cac:PartyTaxScheme) = 1">Die USt-IdNr. fehlt oder steht mehrfach.</assert>
      <assert id="PEPPOL-EN16931-R197" flag="fatal" test="count(cac:PostalAddress) = 1">Die Anschrift fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-creditnote:CreditNote/cac:TaxRepresentativeParty/cac:PartyTaxScheme">
      <assert id="PEPPOL-EN16931-R196" flag="fatal" test="count(cbc:CompanyID) = 1">Die Nummer fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-creditnote:CreditNote/cac:TaxRepresentativeParty/cac:PartyTaxScheme/cac:TaxScheme">
      <assert id="PEPPOL-EN16931-R195" flag="fatal" test="count(cbc:ID) = 1">Die Steuerart fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-creditnote:CreditNote/cac:TaxRepresentativeParty/cac:PostalAddress">
      <assert id="PEPPOL-EN16931-R199" flag="fatal" test="count(cac:Country) = 1">Das Land fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-creditnote:CreditNote/cac:TaxRepresentativeParty/cac:PostalAddress/cac:Country">
      <assert id="PEPPOL-EN16931-R200" flag="fatal" test="count(cbc:IdentificationCode) = 1">Das Land fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-creditnote:CreditNote/cac:TaxTotal/cac:TaxSubtotal">
      <assert id="PEPPOL-EN16931-R204" flag="fatal" test="count(cbc:TaxableAmount) = 1">Die Bemessungsgrundlage (BT-116) fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-creditnote:CreditNote/cac:TaxTotal/cac:TaxSubtotal/cac:TaxCategory">
      <assert id="PEPPOL-EN16931-R203" flag="fatal" test="count(cbc:ID) = 1">Die Steuerkategorie fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-creditnote:CreditNote/cac:TaxTotal/cac:TaxSubtotal/cac:TaxCategory/cac:TaxScheme">
      <assert id="PEPPOL-EN16931-R202" flag="fatal" test="count(cbc:ID) = 1">Die Steuerart fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-invoice:Invoice">
      <assert id="PEPPOL-EN16931-R273" flag="fatal" test="count(cbc:CustomizationID) = 1">Die Spezifikationskennung (BT-24) fehlt oder steht mehrfach.</assert>
      <assert id="PEPPOL-EN16931-R274" flag="fatal" test="count(cbc:DocumentCurrencyCode) = 1">Die Währung (BT-5) fehlt oder steht mehrfach.</assert>
      <assert id="PEPPOL-EN16931-R275" flag="fatal" test="count(cbc:InvoiceTypeCode) = 1">Die Rechnungsart (BT-3) fehlt oder steht mehrfach.</assert>
      <assert id="PEPPOL-EN16931-R276" flag="fatal" test="count(cbc:ProfileID) = 1">Der Geschäftsprozess (BT-23) fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-invoice:Invoice/cac:AccountingCustomerParty">
      <assert id="PEPPOL-EN16931-R210" flag="fatal" test="count(cac:Party) = 1">Die Partei fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-invoice:Invoice/cac:AccountingCustomerParty/cac:Party">
      <assert id="PEPPOL-EN16931-R211" flag="fatal" test="count(cac:PartyLegalEntity) = 1">Der eingetragene Name fehlt oder steht mehrfach.</assert>
      <assert id="PEPPOL-EN16931-R215" flag="fatal" test="count(cac:PostalAddress) = 1">Die Anschrift fehlt oder steht mehrfach.</assert>
      <assert id="PEPPOL-EN16931-R219" flag="fatal" test="count(cbc:EndpointID) = 1">Die elektronische Adresse fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-invoice:Invoice/cac:AccountingCustomerParty/cac:Party/cac:PartyLegalEntity">
      <assert id="PEPPOL-EN16931-R212" flag="fatal" test="count(cbc:RegistrationName) = 1">Der eingetragene Name fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-invoice:Invoice/cac:AccountingCustomerParty/cac:Party/cac:PartyTaxScheme">
      <assert id="PEPPOL-EN16931-R214" flag="fatal" test="count(cbc:CompanyID) = 1">Die Nummer fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-invoice:Invoice/cac:AccountingCustomerParty/cac:Party/cac:PartyTaxScheme/cac:TaxScheme">
      <assert id="PEPPOL-EN16931-R213" flag="fatal" test="count(cbc:ID) = 1">Die Steuerart fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-invoice:Invoice/cac:AccountingCustomerParty/cac:Party/cac:PostalAddress">
      <assert id="PEPPOL-EN16931-R217" flag="fatal" test="count(cac:Country) = 1">Das Land fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-invoice:Invoice/cac:AccountingCustomerParty/cac:Party/cac:PostalAddress/cac:Country">
      <assert id="PEPPOL-EN16931-R218" flag="fatal" test="count(cbc:IdentificationCode) = 1">Das Land fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-invoice:Invoice/cac:AccountingSupplierParty">
      <assert id="PEPPOL-EN16931-R220" flag="fatal" test="count(cac:Party) = 1">Die Partei fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-invoice:Invoice/cac:AccountingSupplierParty/cac:Party">
      <assert id="PEPPOL-EN16931-R221" flag="fatal" test="count(cac:PartyLegalEntity) = 1">Der eingetragene Name fehlt oder steht mehrfach.</assert>
      <assert id="PEPPOL-EN16931-R225" flag="fatal" test="count(cac:PostalAddress) = 1">Die Anschrift fehlt oder steht mehrfach.</assert>
      <assert id="PEPPOL-EN16931-R229" flag="fatal" test="count(cbc:EndpointID) = 1">Die elektronische Adresse fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-invoice:Invoice/cac:AccountingSupplierParty/cac:Party/cac:PartyLegalEntity">
      <assert id="PEPPOL-EN16931-R222" flag="fatal" test="count(cbc:RegistrationName) = 1">Der eingetragene Name fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-invoice:Invoice/cac:AccountingSupplierParty/cac:Party/cac:PartyTaxScheme">
      <assert id="PEPPOL-EN16931-R224" flag="fatal" test="count(cbc:CompanyID) = 1">Die Nummer fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-invoice:Invoice/cac:AccountingSupplierParty/cac:Party/cac:PartyTaxScheme/cac:TaxScheme">
      <assert id="PEPPOL-EN16931-R223" flag="fatal" test="count(cbc:ID) = 1">Die Steuerart fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-invoice:Invoice/cac:AccountingSupplierParty/cac:Party/cac:PostalAddress">
      <assert id="PEPPOL-EN16931-R227" flag="fatal" test="count(cac:Country) = 1">Das Land fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-invoice:Invoice/cac:AccountingSupplierParty/cac:Party/cac:PostalAddress/cac:Country">
      <assert id="PEPPOL-EN16931-R228" flag="fatal" test="count(cbc:IdentificationCode) = 1">Das Land fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-invoice:Invoice/cac:AdditionalDocumentReference/cac:Attachment/cac:ExternalReference">
      <assert id="PEPPOL-EN16931-R230" flag="fatal" test="count(cbc:URI) = 1">Der Link zur Anlage (BT-124) fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-invoice:Invoice/cac:AllowanceCharge">
      <assert id="PEPPOL-EN16931-R231" flag="fatal" test="count(cac:TaxCategory) = 1">Die Steuerkategorie fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-invoice:Invoice/cac:AllowanceCharge/cac:TaxCategory">
      <assert id="PEPPOL-EN16931-R234" flag="fatal" test="count(cbc:ID) = 1">Die Steuerkategorie fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-invoice:Invoice/cac:AllowanceCharge/cac:TaxCategory/cac:TaxScheme">
      <assert id="PEPPOL-EN16931-R233" flag="fatal" test="count(cbc:ID) = 1">Die Steuerart fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-invoice:Invoice/cac:BillingReference">
      <assert id="PEPPOL-EN16931-R235" flag="fatal" test="count(cac:InvoiceDocumentReference) = 1">Die vorausgegangene Rechnung (BT-25) fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-invoice:Invoice/cac:Delivery/cac:DeliveryLocation/cac:Address">
      <assert id="PEPPOL-EN16931-R237" flag="fatal" test="count(cac:Country) = 1">Das Land fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-invoice:Invoice/cac:Delivery/cac:DeliveryLocation/cac:Address/cac:Country">
      <assert id="PEPPOL-EN16931-R238" flag="fatal" test="count(cbc:IdentificationCode) = 1">Das Land fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-invoice:Invoice/cac:Delivery/cac:DeliveryParty">
      <assert id="PEPPOL-EN16931-R239" flag="fatal" test="count(cac:PartyName) = 1">Der Name fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-invoice:Invoice/cac:InvoiceLine">
      <assert id="PEPPOL-EN16931-R249" flag="fatal" test="count(cac:Price) = 1">Der Preis (BT-146) fehlt oder steht mehrfach.</assert>
      <assert id="PEPPOL-EN16931-R250" flag="fatal" test="count(cbc:InvoicedQuantity) = 1">Die Menge (BT-129) fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-invoice:Invoice/cac:InvoiceLine/cac:DocumentReference">
      <assert id="PEPPOL-EN16931-R240" flag="fatal" test="count(cbc:DocumentTypeCode) = 1">Die Art des Verweises fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-invoice:Invoice/cac:InvoiceLine/cac:Item">
      <assert id="PEPPOL-EN16931-R242" flag="fatal" test="count(cac:ClassifiedTaxCategory) = 1">Die Steuerkategorie (BT-151) fehlt oder steht mehrfach.</assert>
      <assert id="PEPPOL-EN16931-R248" flag="fatal" test="count(cbc:Name) = 1">Der Name fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-invoice:Invoice/cac:InvoiceLine/cac:Item/cac:AdditionalItemProperty">
      <assert id="PEPPOL-EN16931-R241" flag="fatal" test="count(cbc:Value) = 1">Der Wert der Eigenschaft (BT-161) fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-invoice:Invoice/cac:InvoiceLine/cac:Item/cac:ClassifiedTaxCategory">
      <assert id="PEPPOL-EN16931-R245" flag="fatal" test="count(cbc:ID) = 1">Die Steuerkategorie fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-invoice:Invoice/cac:InvoiceLine/cac:Item/cac:ClassifiedTaxCategory/cac:TaxScheme">
      <assert id="PEPPOL-EN16931-R244" flag="fatal" test="count(cbc:ID) = 1">Die Steuerart fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-invoice:Invoice/cac:InvoiceLine/cac:Item/cac:CommodityClassification">
      <assert id="PEPPOL-EN16931-R246" flag="fatal" test="count(cbc:ItemClassificationCode) = 1">Die Klassifizierung (BT-158) fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-invoice:Invoice/cac:InvoiceLine/cac:Item/cac:OriginCountry">
      <assert id="PEPPOL-EN16931-R247" flag="fatal" test="count(cbc:IdentificationCode) = 1">Das Land fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-invoice:Invoice/cac:LegalMonetaryTotal">
      <assert id="PEPPOL-EN16931-R252" flag="fatal" test="count(cbc:LineExtensionAmount) = 1">Der Nettobetrag fehlt oder steht mehrfach.</assert>
      <assert id="PEPPOL-EN16931-R253" flag="fatal" test="count(cbc:TaxExclusiveAmount) = 1">Der Gesamtbetrag ohne USt (BT-109) fehlt oder steht mehrfach.</assert>
      <assert id="PEPPOL-EN16931-R254" flag="fatal" test="count(cbc:TaxInclusiveAmount) = 1">Der Gesamtbetrag mit USt (BT-112) fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-invoice:Invoice/cac:PayeeParty">
      <assert id="PEPPOL-EN16931-R256" flag="fatal" test="count(cac:PartyName) = 1">Der Name fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-invoice:Invoice/cac:PayeeParty/cac:PartyLegalEntity">
      <assert id="PEPPOL-EN16931-R255" flag="fatal" test="count(cbc:CompanyID) = 1">Die Nummer fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-invoice:Invoice/cac:PaymentMeans/cac:PayeeFinancialAccount">
      <assert id="PEPPOL-EN16931-R258" flag="fatal" test="count(cbc:ID) = 1">Das Konto fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-invoice:Invoice/cac:PaymentMeans/cac:PayeeFinancialAccount/cac:FinancialInstitutionBranch">
      <assert id="PEPPOL-EN16931-R257" flag="fatal" test="count(cbc:ID) = 1">Die Kennung fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-invoice:Invoice/cac:PaymentMeans/cac:PaymentMandate/cac:PayerFinancialAccount">
      <assert id="PEPPOL-EN16931-R259" flag="fatal" test="count(cbc:ID) = 1">Das Konto fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-invoice:Invoice/cac:PaymentTerms">
      <assert id="PEPPOL-EN16931-R260" flag="fatal" test="count(cbc:Note) = 1">Die Zahlungsbedingung (BT-20) fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-invoice:Invoice/cac:TaxRepresentativeParty">
      <assert id="PEPPOL-EN16931-R261" flag="fatal" test="count(cac:PartyName) = 1">Der Name fehlt oder steht mehrfach.</assert>
      <assert id="PEPPOL-EN16931-R262" flag="fatal" test="count(cac:PartyTaxScheme) = 1">Die USt-IdNr. fehlt oder steht mehrfach.</assert>
      <assert id="PEPPOL-EN16931-R265" flag="fatal" test="count(cac:PostalAddress) = 1">Die Anschrift fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-invoice:Invoice/cac:TaxRepresentativeParty/cac:PartyTaxScheme">
      <assert id="PEPPOL-EN16931-R264" flag="fatal" test="count(cbc:CompanyID) = 1">Die Nummer fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-invoice:Invoice/cac:TaxRepresentativeParty/cac:PartyTaxScheme/cac:TaxScheme">
      <assert id="PEPPOL-EN16931-R263" flag="fatal" test="count(cbc:ID) = 1">Die Steuerart fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-invoice:Invoice/cac:TaxRepresentativeParty/cac:PostalAddress">
      <assert id="PEPPOL-EN16931-R267" flag="fatal" test="count(cac:Country) = 1">Das Land fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-invoice:Invoice/cac:TaxRepresentativeParty/cac:PostalAddress/cac:Country">
      <assert id="PEPPOL-EN16931-R268" flag="fatal" test="count(cbc:IdentificationCode) = 1">Das Land fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-invoice:Invoice/cac:TaxTotal/cac:TaxSubtotal">
      <assert id="PEPPOL-EN16931-R272" flag="fatal" test="count(cbc:TaxableAmount) = 1">Die Bemessungsgrundlage (BT-116) fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-invoice:Invoice/cac:TaxTotal/cac:TaxSubtotal/cac:TaxCategory">
      <assert id="PEPPOL-EN16931-R271" flag="fatal" test="count(cbc:ID) = 1">Die Steuerkategorie fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
  <pattern>
    <rule context="/ubl-invoice:Invoice/cac:TaxTotal/cac:TaxSubtotal/cac:TaxCategory/cac:TaxScheme">
      <assert id="PEPPOL-EN16931-R270" flag="fatal" test="count(cbc:ID) = 1">Die Steuerart fehlt oder steht mehrfach.</assert>
    </rule>
  </pattern>
</schema>
