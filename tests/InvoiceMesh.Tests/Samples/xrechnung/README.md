# Official samples of the XRechnung

From the test suite of the KoSIT for XRechnung 3.0.2, release 2026-08-31 (https://github.com/itplr-kosit/xrechnung-testsuite), Apache License 2.0
(https://www.apache.org/licenses/LICENSE-2.0). Changed here: the files got shorter names, line ends are `\n`, and the attached PDFs are a line of text, because only their place matters.

| File | In the suite |
|---|---|
| `simple-ubl`, `simple-cii` | `01.01a-INVOICE` |
| `comprehensive-ubl`, `comprehensive-cii` | `01.01_comprehensive_test` |
| `reverse-charge-ubl` | `01.21a-INVOICE` |
| `clean-vehicles-ubl` | `02.01a-cvd_INVOICE` |
| `sub-lines-ubl` | `04.02a-INVOICE` (Extension) |
| `extension-cii` | `04.05a-INVOICE` (Extension) |
| `third-party-payments-ubl` | `05.01a-INVOICE` (Extension) |

`cases.json` holds these files and copies of them with one change each (`find` is a regular expression, its first match becomes `replace`), with the verdict of the official validator: KoSIT
validator 1.6.3 with the XRechnung configuration 2026-08-31. `errors` are the rules that count as an error in the scenario the validator chose. The verdicts were not written by hand; after an
update of the rules the validator has to be asked again.
