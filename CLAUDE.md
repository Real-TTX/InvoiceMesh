# InvoiceMesh: notes for working in this repository

Reads international invoices (UBL, CII, XRechnung, ZUGFeRD/Factur-X, Peppol, PDFs, scans), turns them into fields the user defines (versioned field lists with their
sources), validates them with the official rules (EN 16931, XRechnung, Peppol) and writes XRechnung, PDF views and JSON/CSV/XML exports. ASP.NET Core 10 Razor Pages,
EF Core 10 on PostgreSQL 17, one container (port **2308**) plus a database. What a person reads on the pages is **German** (with "du"); code, comments, commit messages and
docs are English. The interface is **MatUi 0.20.0**, a copy of the release in `lib/MatUi` that is never changed here; the platform contract is `src/InvoiceMesh/MatPlatform` (copied
from MatPlatform, never changed either). Before changing UI read MatDesign's `CLAUDE.md` and `docs/ADOPTING.md`.

## Commands

```powershell
dotnet build InvoiceMesh.slnx     # 0 warnings; before a redeploy, a compile error otherwise shows up as "docker compose failed"
./scripts/redeploy.ps1            # rebuild the image and redeploy the dev stack (web 2308, pgAdmin 2318, Postgres 12308)
./scripts/redeploy.ps1 -Fresh     # the same with empty volumes: the setup page again; the start page offers the sample documents
$env:INVOICEMESH_TEST_DB="Host=localhost;Port=12308;Username=postgres;Password=invoicemesh"; dotnet test InvoiceMesh.slnx
cd tests/e2e; npm install; node flow.js http://localhost:2308    # the way through the app in a browser; SHOTS=<dir>, MOBILE=1 (390 px), TABLET=1 (820 px)
NODE_PATH=tests/e2e/node_modules node tools/screenshots.js http://localhost:2308    # the pictures of the README, against an EMPTY test stack
NODE_PATH=tests/e2e/node_modules node tools/icons.js              # PNG icons of the manifest from the SVGs
dotnet ef migrations add <Name> -p src/InvoiceMesh -s src/InvoiceMesh -o Data/Migrations
./scripts/update-matui.sh ../MatDesign matui-v0.20.0              # another release of MatUi into lib/MatUi
```

Browser scripts use Playwright's headless shell, never Edge or Chrome on Windows (`__launchTarget()` in the scripts). The app shell scrolls inside `.mat-main`: a full-page screenshot
needs a viewport as tall as the content.

Tests that need more than PostgreSQL are skipped without it: `INVOICEMESH_TEST_IMAP` (GreenMail), `INVOICEMESH_TEST_DOVECOT` (Dovecot with `tests/mail/dovecot.conf`), `INVOICEMESH_TEST_SMB` (Samba on 445, see docs/OPERATIONS.md), Tesseract and Poppler on the
path. The CI has all of them, runs the **KoSIT validator** over the XRechnungen the tests write (`INVOICEMESH_XRECHNUNG_OUT`), builds the image, sends the browser flow through it in
three widths, and publishes only then.

## Layout

`src/InvoiceMesh.Core` (no web types, everything unit tested):

- `Semantics/`: the model of EN 16931. `SemanticDocument` has the business terms (`BT-n`) and lists of `SemanticItem`, which have lists of their own (`BG-25[2]/BG-27[1]/BT-136`); every value has a
  confidence and a source. **`SemanticCatalog` is the one table** of terms, groups, German names and the paths in UBL and CII. `CodeNames`: codes in words.
- `Formats/`: `DetectedFormat` (kind, syntax, standard, profile, version, evidence), `Specifications` (identifiers of BT-24; own ones come from the settings).
- `Extraction/`: `InvoiceReader` (XML, XML inside a PDF, PDF text, OCR through `IOcrEngine`), `XmlInvoiceReader` (raw fields + model), `HybridCheck` (number and total of the XML against the pages),
  `PdfContent`, `Archives` (ZIP), `TextLines` (what stands below each other begins at the same character) and `TextInvoiceExtractor`: `TextPage` rows and cells → `TextItems` lines →
  `TextSums` totals → `TextParties` addresses (`TextStreets`: which line is the street) → `TextHead` number, dates, bank, currency.
- `Xml/`: `XPathLite` (the paths of the catalog), `XmlSchemas` (the official XSDs in `Xsd/`), `XPath/` an XPath 2.0 subset and `Schematron` that run the official rules.
- `Validation/`: `StructuredValidator` (XML: XSD, then `Official/OfficialRules` = the unchanged Schematron files of CEN and KoSIT; they alone decide), `SemanticValidator` (paper: what can be asked of
  it; XML: the same rules in better words, plausibility), `RuleTexts` (every rule in a German sentence), `CodeLists`, `Findings`.
- `Output/`: `ElectronicInvoice` (the XML with the corrections laid over it), `XRechnungMaker` (what goes in, what would be lost), `XRechnungGaps` (what is still to be entered, with proposals), `XRechnungWriter` (UBL, CII), `Exporter`, `ExportColumns`.
- `Schemas/`, `Mapping/`: the field list (`SchemaDefinition`, `FieldValues`), its sources (`MappingDefinition`, `Transforms`, `MappingEngine`), `SourceCatalog` / `SourceName` (what can be chosen, in
  words), `KnownFields` (added with a tick), `MappingCheck`, `RuleText` / `DefinitionDiff` / `DataComparison`, `Defaults`.

`src/InvoiceMesh`:

- `Services/`: `InvoiceService` (add → process → normalize → validate → outputs; `.Corrections`: values and rows; `.Review`: confirmed, deleted, restored, doubles), `InvoiceContext` (everything of one document), `DefinitionService` (reads field lists and sources),
  `DefinitionEditor` (**the only one that writes them**: one draft, one activation, one history), `DefinitionPreview`, `DefinitionUpdates` (documents follow an activation), `ExportService`,
  `InvoicePdf`, `ShareService`, `OverviewService`, `SystemStatusService` (health), `DemoData` (`Demo/*`).
- `Services/Documents/`: `DocumentReview` (the page of a document: sections, tasks, doubts), `DocumentTurns` (one change of a document at a time), `DocumentEdit` (what a form changed since it was
  opened), `DocumentFindings` (which findings are to be done, and the page for each), `ValuePlaces` (where a value stands on the pages), `FindingText`, `InvoiceWords`, `PreviewService`
  (pages as pictures), `DocumentListService`, `DocumentHistoryService`.
- `Services/Processing/`: queue, worker (two lanes) and `ReaderHost`: PDFs and pictures are taken apart by a **process of its own** (`dotnet InvoiceMesh.dll --reader`) without settings and secrets.
- `Services/Automation/`: `IntakeService` (every way in ends in `AddAsync`; folder, NAS, mailbox; `IntakeItem` per file or mail, three tries), `Mailbox` (connection and folders), `MailFilingService` (finished XRechnungen back into the mailbox: `MailFiling` per document,
  `MailFilings` = the one definition of what waits, `FilingMail` = the mail), `MailProviders`, `ExportPlanService` (folder, NAS, webhook;
  `ExportDelivery` per document, `ExportPlanRun`), `ApiKeyService`, `AutomationScheduler` (every 30 s), `UploadLimits`, `Failure` (an exception in words).
- `Services/Suppliers/`: what a supplier leaves out on its invoices. `SupplierTerms` (what may be remembered, what may be filled in without a person), `InvoiceParties` (which supplier and buyer an invoice has), `SupplierService`
  (**the only one that writes it**), `SupplierMemory` (what of it applies to one invoice), `Completions` (worker: the documents that were waiting). `InvoiceService.Completion` fills in.
- `Services/Auth/`, `Services/Backup/`, `Storage/` (local folder or SMB), `Platform/InvoiceMeshPlatform.cs` (what InvoiceMesh tells the Mat platform), `Api/InvoiceApi.cs` (`/api/v1`; a new address belongs
  into `ApiDescription`, a new failure into `ApiError`).
- `Pages/`: a document has the tabs Beleg, Prüfung, Daten, Ausgaben, Verlauf (`InvoicePage`); "Meine Felder" is `Pages/Schemas` (`SchemaPage`), sources of a single format `Pages/Mappings`;
  the settings are `Pages/Admin`; `Pages/Share` is what a recipient sees. `UiKit/` shell, lists, labels; `Controls/` tag helpers `im-*`.
- `wwwroot`: `css/app.css` (shell, shared) + `invoice.css`, `mapping.css`, `exchange.css`, `admin.css`; `js/app.js` + one file per area (`document.js`: the page of a document, `documents.js`: the list); own icons in `img/im-icons.svg`.
- Commands of the program: `--healthcheck`, `--reader`, `--reset-password <mail> [--remove-second-factor]`.

`tests/InvoiceMesh.Tests`: `Core/` (with `Samples/`), `Web/`, `Integration/` (the real app + PostgreSQL); `tests/e2e/flow.js`.

## Rules of the domain

- **The original never changes.** It is stored as uploaded (SHA-256); the XML of a hybrid PDF is stored beside it. Deleting a document is a soft delete.
- **Nothing is made up.** Readers write only what the document says (the counted line number BT-126, the discount amount of a line and the totals BT-109 and BT-112 when the others give them, all marked as derived, are the exceptions). A term the
  item of a list could have but does not have stays empty: it is never borrowed from the document or another line. An XRechnung that leaves something out says so before it is made.
- **Text is read by evidence, not by special cases**: a label right before the value, the column, and the arithmetic (quantity × price = amount, lines = net, net + VAT = gross).
  `High` is only for structured data, `Medium` has a label or adds up, `Low` is guessed or contradicted; only `Low` values are doubts (`SemanticDocument.Unsure()`, `NeedsReview`). A wrong
  value is worse than a missing one. Totals of paper that do not add up are a warning that names the row nobody could assign (`SemanticDocument.Unassigned`); a credit note with minus amounts
  (`PLAUS-CREDIT`) makes no XRechnung until a person changed it. A message about one value carries its `Key`, so it goes when that value is corrected. Every pass over a text is bounded,
  and `TEXT-LIMIT` says what was left out. Change the reader only with the corpus (`Samples/Corpus/*.txt`, `TextCorpusTests`): add the invoice that was read wrongly with everything a person reads
  from it, and no other one may get worse. The name of a company is often only in the picture of its logo: then its address is read and the name stays empty, never the street, and never the other company.
- **The official rules decide** whether an electronic invoice is valid. The Schematron files are never edited; a new release of CEN or KoSIT replaces them (see the README beside them). They have a time limit
  (`OfficialRules.Limit`, `RULES-TOO-LARGE`). `InvoiceService.Rules` names their state: raise its last number when our own checks change, and `RulesUpdateWorker` validates what is there again.
- **Processing ≠ validation**: `ProcessingStatus` and `ValidationStatus` are separate columns and separate pills.
- **Corrections are laid over the extraction** (`InvoiceCorrection`, the newest per key counts, `Reverted` takes back, `Ended` when its field was removed). A value set by hand in the field list belongs to its source item (`Place`), never to a position. A confirmation ends when a change adds errors. Keys of the model (`BT-n`, `BG-25[2]/BT-129`) feed everything; keys of the
  field list (`group.field`, `group[2].field`) only that list's data. Every change of a document runs inside `DocumentTurns`. One action has one `ActionId`: one row in the history, undone as a whole. A field with exactly
  one unchanged source stores the correction of the document (`FieldSources`); only computed ones have their own. Forms carry the state they were opened with; a conflict is shown, never
  overwritten.
- **Filled-in values** (`InvoiceCorrection.FilledFor`) are the only ones a document gets without a person, and never look like something that was read. They come from what a person entered at another invoice of the same supplier
  (`SupplierMemory.Reason`, `FilledFromId`) or follow from the invoice itself (`XRechnungGaps.FollowsFrom`), all of them or none, and are worked out again with every change of the document. Whatever decides about money (accounts, amounts,
  dates, terms, tax) is never taken from another invoice, only proposed; what follows from the invoice itself is filled in. When supplier or buyer is not certain, an account is new or a person said something else last time, nothing is filled in: the wrong contact on an invoice is worse than a missing one. What a person took
  back stays away. A value that is put right where it was entered is put right in the documents that took it over (`SupplierMemory.Follow`); a finished document otherwise keeps what it says.
- **Doubles** (`DuplicateOfId`) are open until a person confirms them (`DocumentViews.OpenDouble`) and stay out of exports until then.
- **Generated files** depend on the reading and the corrections, never on the field list: `GeneratedFiles.Current` is the one rule for pages, API, links and filters.
- **Versions**: only a draft changes; activating retires the old version. A revision stores field list version + sources version + extraction. Documents follow an activation by themselves
  (`DefinitionUpdateWorker`, also at the start); earlier revisions stay readable. An earlier state comes back as a new draft.
- **Technical names** change through `SchemaEdit.RenameField` / `RenameGroup` / `MoveField` only: sources follow at once, corrections and exports with the activation.
- **A field list and its sources are one thing on the pages** ("Meine Felder"). Sources for single formats are the exception; the ones for every format always exist. A source reference never
  stands on a page as it is: `SourceName` says it in words. The words *Schema*, *Mapping*, *Revision* and rule ids are for the code and "Technische Angaben".
- Intake and exports never throw at the scheduler: a run writes its result to its source or plan. A fault of the **installation** (storage or database away or full, `Failure.OfInstallation`,
  `StorageFaultException`) ends the run and changes nothing; a fault of the **file** counts a try. Nothing that was delivered is replaced (`FreeName`). What is sent uses
  `SecretProtector.Require`, never `Unprotect`. Uploads and the API take several files with `IntakeService.AddAllAsync`; `AutomationStatus` says what failed for start page and health. A document is claimed for processing by one `UPDATE … WHERE Status = Queued`; one whose
  processing was cut off twice is not tried a third time.
- **Filing into a mailbox**: an invoice that does not get there must stand somewhere a person looks, and none may lie there twice. The mail is only written down after the server took it; its Message-Id
  (`FilingMail.IdOf`) is how the next run finds it. Two documents of a mail are the same invoice only when it is certain (`HybridCheck.IsTextOf`), and stay the same when one of them is corrected, unless a person gives one another number.
  One document never holds up the others: what goes wrong with its own files counts at its row (`MailFiling.Attempts`) and never moves the next run of the mailbox; only the mailbox itself ends a run. Mails that lie there are never touched, and
  `MailboxReader` never takes one of ours in.
- Files that people send in are hostile until proven otherwise: limits in `UploadLimits` and `InvoiceReader`, no DTD, the reader process, `FileResults.SendAsync` for everything that is sent back.

## Database

Tables PascalCase (the document entity is `InvoiceDocument`, table `Invoice`), `Id` bigint, audit columns filled by `ImDbContext`, `UpdateState` soft delete, enums as text, properties ending in
`Json` are `jsonb`, `Token` uuid for secrets. Settings (processing, own formats, storage, security, backup) are JSON in `/data/config/app.json`; the environment wins over it. Pages hold no
SQL and no `DbContext` in new code: that is the services' work. Migrations run inside a transaction and never name the schema `public`: a restore runs them in a schema of its own
(`DatabaseRestore`; the backup `Samples/backup-nightly-23.imbackup` guards it). `DatabaseFault.IsAway` tells a database that is away from a wrong statement. A backup holds the keys only with a password.

## UI conventions

- MatUi components only (`<mat-field>`, `<mat-buttons>`, `mat-itemlist`, `mat-alert`, …), app classes `im-*`; no inline styles or scripts (CSP `default-src 'self'`): data becomes a custom property in
  `app.js`. `data-look="airy"`, accent `#1a73c8`. Icons: `Ui.Icon`. With MatUi 0.20.0 an **empty** attribute counts as given (`delete-confirm=""` deletes without asking): leave it out.
- **Short texts**: one sentence that says what to do, plus the button. What the program can find out or do itself needs no button.
- Lists: toolbar (search, filter, sort) above, table, pager directly below, actions below on the left. A list never edits inside the table; every entry has its own page.
- Buttons in one row: Speichern, Zurück, gap, Löschen (with a question that names the thing). One primary button per page. Dependent fields with `show-if`.
- Every page works at 390, 820 and 1440 px, light and dark, without sideways scroll and without console errors. Look at the screenshots.
- Forms: `data-in-place` is sent without leaving the page (check and save; the answer has `X-In-Place` / `X-Go-To`), so nothing typed is lost and no password goes back. `data-live-rule` and
  `data-live-preview` show a result while typing and never store anything.
- The words of a status come from `Labels` (`Pill(EntryState)`, `Last`, `LastRun`), codes from `SourceName.ValueOf`. Lists open with the whole row (`Primary: true`), without a pencil.
  What is to do is `DocumentViews.ToDo` / `Review`, the same for list, start page and API. Health texts are fixed sentences without paths.
- Edit forms that post back to themselves (a "Prüfen" handler) need `asp-page-handler=""` on the form, or "Speichern" posts to the check again.
- A page that takes large files needs `[RequestSizeLimit(UploadLimits.Upload)]` and `[RequestFormLimits(MultipartBodyLengthLimit = UploadLimits.Upload)]`; every other form may have 8 MB.
- Text a person reads goes through `Fmt` (de-DE), the request culture is invariant. Razor encodes umlauts as entities: tests compare decoded text.

## Gotchas

- Shell strings with backticks, `$` and apostrophes get mangled by the Bash tool: write files with the editor tools.
- In Razor, `@foreach`/`@{` directly inside a code block is an error; a variable named `section` clashes with the directive. `RedirectToPage` to a page that does not exist is a 500.
- `XmlText` is ours (`Core/Xml`) and also a type of `System.Xml`.
- `flow.js` needs an instance whose sample documents are on the first page of the list, and one run at a time on it: it adds and counts entries.
- `DefinitionUpdateWorker` runs in the integration tests as well: wait until the documents are up to date before comparing revisions.
- The dev compose has an explicit subnet (`10.253.38.0/24`).

## Git

Branches: `main` (release, image `:latest`), `dev` (development, `:nightly`). Commit and push **under the user's name** only: no `Co-Authored-By` trailer, no "Generated with" line.
Versions: release `<major>.<minor>.<build>-<date>`, dev `nightly-<build>-<date>`, local `local-<date>` (`Directory.Build.props`, set by the GitHub action).
