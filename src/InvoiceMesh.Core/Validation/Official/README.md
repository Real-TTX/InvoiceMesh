# The official rules

What decides whether an invoice is valid: the Schematron files of the standards, applied by the small XPath engine in `Xml/XPath` and embedded into the assembly.
`OfficialRules.cs` picks the files for an invoice and sets the levels the validator configuration of the KoSIT sets differently.

| Folder | Rules | Version | Licence |
|---|---|---|---|
| `en16931/` | EN 16931 for UBL and CII, by CEN/TC 434 ([eInvoicing-EN16931](https://github.com/ConnectingEurope/eInvoicing-EN16931), files `*-validation-preprocessed.sch`) | 1.3.16 | EUPL-1.2 |
| `xrechnung/` | XRechnung 3.0.2 for UBL and CII, by the KoSIT ([xrechnung-schematron](https://projekte.kosit.org/xrechnung/xrechnung-schematron)) | 2.6.0 | Apache-2.0 |
| `peppol/` | What Peppol BIS Billing 3.0 adds, for UBL. Written for InvoiceMesh from the published specification | – | ours |

The files in `en16931/` and `xrechnung/` are the unchanged originals. **Never edit them.** For a new version replace the files, set the version in `OfficialRules.cs` and compare the levels
with `scenarios.xml` of the new validator configuration; the tests in `OfficialRulesTests` hold the result against the verdicts of the KoSIT validator.

The official Peppol file has no licence that allows to pass it on, so it is not here. Our file does not check:

- the rules of single countries (`DE-R-…`, `NO-R-…`, `SE-R-…` and the others),
- the check digits of Italian and Luxembourg numbers (`PEPPOL-COMMON-R044` to `R048`, `R058`, `R059`), which are warnings,
- the code lists `PEPPOL-EN16931-CL001` to `CL008`, because the `BR-CL-…` rules of EN 16931 already check these values.

An expression the engine does not know is refused when the file is loaded, never skipped.
