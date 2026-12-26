<div align="center">

<img src="src/InvoiceMesh/wwwroot/img/icon-192.png" width="96" alt="InvoiceMesh" />

# InvoiceMesh

**International invoices in, one clean data model out – checked, traceable, and as XRechnung.**

XRechnung, ZUGFeRD/Factur-X, Peppol, UBL, CII, plain PDFs and scans. Recognised by their content, read, mapped
into a schema you define, validated against EN 16931. One container plus PostgreSQL, on your own server.

</div>

![The dashboard: incoming invoices, formats, what needs a look, recent activity](docs/images/dashboard.png)

---

## What this is about

Invoices arrive in every shape. A public authority wants an XRechnung, a supplier sends a ZUGFeRD PDF, a Dutch
partner sends a Peppol credit note, someone exports a PDF from a word processor, and the field team photographs a
receipt. InvoiceMesh turns all of them into **one** view, in a schema **you** decide on. For every value it tells you
where it came from, how sure it is, and whether the invoice adds up.

It never invents data. Anything that is not on the document is reported as missing, and a person can fill it in.
That correction is stored next to the original, which is never touched.

## At a glance

**Reading**
- **Detection by content, never by file extension.** File type, **syntax** (UBL 2.x, CII D16B), **standard**,
  **profile** and **version** are told apart, and each one comes with the reason it was chosen.
- **Supported formats:**
  - **XRechnung**: UBL and CII, 1.2 to 3.0, including the extension.
  - **Peppol BIS Billing 3.0**.
  - **ZUGFeRD / Factur-X**: Minimum to Extended. ZUGFeRD 1.0 is kept as raw data.
  - **EN 16931**, NLCIUS.
- **Hybrid PDFs:** the embedded XML wins. The PDF and the XML are both kept exactly as they arrived.
- **PDFs without data** are read from their text layer.
- **Scans, PNG, JPEG, TIFF** go through **OCR** (Tesseract: German, English, French, Spanish, Italian, Dutch).
- **Multilingual text heuristics** find the number, dates, parties, VAT IDs, the IBAN (check digits verified),
  totals, taxes and line items. Every value carries its **source and confidence**.
- **New formats without new code:** register your own specification identifiers under *Formate*.

**Getting invoices in and out**
- **Upload** in the browser: many files at once, drag and drop, **ZIP files** unpacked.
- **Intake by itself**, every few minutes:
  - a **folder** the scanner writes to, mounted into the container;
  - a folder on a **NAS share** (SMB, nothing to mount);
  - an **e-mail mailbox** (IMAP): the attachments of unread mails, then the mail is moved away.
    The **finished XRechnung goes back into the mailbox**, into a folder of your choice: whoever books the invoices looks at nothing else.
- A **REST API** with keys for other systems: deliver invoices, then fetch state, data, report, XRechnung and files.
- **Automatic exports**: an export on a schedule, delivered into a folder, onto the NAS or to a **webhook**.
- Every document keeps **where it came from**: uploaded by whom, which mail, which folder, which API key, which ZIP.

**Normalising**
- **Your own fields:**
  - Tick what you need from a list of everything an invoice can hold, with the value of a real invoice beside it.
  - Groups and fields with types, required flags, defaults and allowed values.
  - **Lists and lists inside lists**: line items, taxes, the allowances of a line.
- **Sources without code:**
  - A field says where its value comes from; the result for a real invoice stands beside it while you choose.
  - Several sources per field, in an order ("if empty, then …"). Values can be **merged** and **split**.
  - **Changes** (date, number, replace, translate …), **exceptions** and **fixed values**.
  - Sources of their own for one format, standard, profile or version, when a sender needs it.
- **Sources you can map from:**
  - EN 16931 business terms (`bt:BT-1`).
  - **XML paths** (`xml:/Invoice/cbc:ID`).
  - **Text lines** from PDF or OCR (`text:Invoice number`).
  - Metadata.
- **Conflicts, missing values and unmapped source fields** are shown, never hidden.
- **Draft → preview → test run → active:**
  - Changes start as a draft and can be tried on real invoices.
  - Before activating you see what changes and which invoices get other values.
  - The invoices you already have follow by themselves; earlier data and earlier versions stay and can be brought back.
  - Every result records which schema and mapping version produced it.

**Checking and output**
- **Validation:**
  - **Structure** of UBL and CII against the official **XML schemas** (UBL 2.1, CII D16B): element names, order,
    cardinalities, data types.
  - **EN 16931** and **XRechnung**: the **official Schematron rules**, applied unchanged. The verdict is the one of the
    KoSIT validator.
  - **Peppol BIS**: the general rules. Country rules and the check digits of party identifiers are not checked.
  - Plausibility checks and your own schema's rules.
- **Processing and validation are kept apart.** An invoice can be processed without a hitch and still be invalid.
- **XRechnung 3.0 (UBL or CII):**
  - Written from complete data and independent of your schema.
  - Checked with the XML schema and the official rules before it is kept. One that is not valid is not written.
  - What it cannot carry is **named before it is made**. A valid XRechnung is handed on byte for byte.
  - Checked in CI with the **official KoSIT validator**.
- **What an invoice on paper leaves out is entered once per supplier.** A PDF rarely says everything an XRechnung needs: a contact, an electronic
  address, the reference of the buyer.
  - InvoiceMesh asks for what is missing, with proposals, and **remembers it for the supplier**: the next invoice is complete by itself, and so are
    those that were already waiting.
  - Every value that was filled in is marked, and can be taken back as a whole. *Lieferanten* shows what is remembered, to change or to forget it.
  - Amounts, dates, accounts and the tax are never taken from another invoice; what follows from the invoice itself, like the sum of its lines, is marked as well.
    An invoice with an **account that is new for its supplier** waits for you.
- **Other output:**
  - A **readable PDF** when there is no original PDF, with everything the invoice says, also in Chinese, Japanese,
    Korean, Arabic and Hebrew.
  - The **files attached** to an electronic invoice, each as a download.
  - The **validation report** as PDF and JSON.
  - Every output can be **previewed** next to the list of files: PDFs in the page, XML and JSON as text.
- **Exports** as **JSON, CSV or XML**, configurable: groups, fields, one row per invoice or per line, separators,
  element names.
- **Manual corrections:**
  - Either the extracted data or single target fields can be corrected.
  - Each correction records who, when and why, and can be undone; what was done in one step goes back in one step.
  - When somebody else changed the invoice meanwhile, both states are shown and nothing is overwritten.
- **A file that came in twice** is recognised, waits for your decision, and stays out of exports until then.
- **Deleted invoices** can be restored.

**Running it**
- **Sign-in and roles:**
  - Local sign-in with **TOTP**.
  - Roles **Administrator** and **User**.
  - **Anonymous** access through share links, with an expiry date and an optional password.
- Sessions survive a container restart.
- **Backups:**
  - On a **schedule**, straight to a **NAS** (SMB) or into a folder.
  - With **retention** (last N, daily, weekly, monthly), optionally encrypted.
  - Restoring makes a safety copy first. A backup of an older version is brought up to date like in an update.
- Made for phones too, light and dark, installable as a PWA.

The interface is in German.

## Screenshots

### Invoices

| All invoices | One invoice: the original beside its values |
|---|---|
| ![The list with format, amount and state](docs/images/belege.png) | ![A scan and what was read from it](docs/images/beleg.png) |

A click on a value shows where it stands on the page. What is wrong or was read with doubt stands on top, in one
sentence each.

| ZUGFeRD/Factur-X: a PDF with its XML inside | A PDF without any data, read from its text |
|---|---|
| ![A French invoice as a hybrid PDF](docs/images/original-hybrid.png) | ![A German invoice read from its text layer](docs/images/scan-ocr.png) |

### Your data and the check

| The invoice in your fields | The check |
|---|---|
| ![The values of an invoice in the fields the user chose](docs/images/vergleich.png) | ![What is wrong, whether an XRechnung is possible, and what was checked](docs/images/validierung.png) |

### Corrections and history

| Correcting a value | What happened |
|---|---|
| ![A wrong total, corrected beside the page](docs/images/correct.png) | ![The history of an invoice](docs/images/history.png) |

A correction only stores what you changed, with who, when and why, and can be taken back. The original stays as it is, and
earlier states of the data stay readable.

### Fields and sources

| My fields | A field and its source | Trying them on real invoices |
|---|---|---|
| ![Groups and fields, each with the value of a real invoice](docs/images/schema.png) | ![Where the value of a field comes from, and the result](docs/images/mapping-regel.png) | ![A real invoice in the fields, and what is not in any field yet](docs/images/mapping-vorschau.png) |

### What a supplier leaves out

| Entered once, beside the original | Remembered for the next invoice |
|---|---|
| ![What a scan does not say and an XRechnung needs](docs/images/xrechnung.png) | ![What is remembered of a supplier, to change or to forget](docs/images/supplier.png) |

### Generated files, exports and share links

| The outputs of an invoice | An export | A share link, opened without an account |
|---|---|---|
| ![XRechnung, PDF view, data, report and original, with a preview](docs/images/files.png) | ![An export with its first rows](docs/images/export.png) | ![The share page](docs/images/share.png) |

### Invoices that come by themselves, exports that go by themselves

| Intake: folders and mailboxes | A mailbox | An automatic export | API keys |
|---|---|---|---|
| ![The intake sources with their last result](docs/images/intake.png) | ![A mailbox invoices are fetched from, and the folder the finished XRechnungen go back into](docs/images/intake-mail.png) | ![A daily CSV export into a folder](docs/images/exportplan.png) | ![API keys and how to call the API](docs/images/apikeys.png) |

A scanner drops PDFs into a folder, suppliers mail to rechnungen@…, an ERP posts files to the API: all of them end up as
documents like an upload, and each one shows where it came from. Automatic exports hand the result on without anybody
clicking.

### Backups to the NAS

| Overview | Plans |
|---|---|
| ![Backup overview with the last runs](docs/images/backup.png) | ![A nightly plan to the NAS](docs/images/backup-plan.png) |

### Dark theme and phones

| Dark | Phone: invoices | Phone: one invoice | Phone: my fields |
|---|---|---|---|
| ![An invoice in the dark theme](docs/images/dark-data.png) | ![The invoice list on a phone](docs/images/mobile-invoices.png) | ![An invoice on a phone](docs/images/mobil-beleg.png) | ![The list of fields on a phone](docs/images/mobile-rule.png) |

## Quick start

Ready-made images are published to the GitHub Container Registry:

| Tag | Built from | Use it for |
|---|---|---|
| `ghcr.io/real-ttx/invoicemesh:latest` | `main` | releases |
| `ghcr.io/real-ttx/invoicemesh:nightly` | `dev` | the newest features |

### 1. Just run it

InvoiceMesh needs a PostgreSQL. The [`docker-compose.yml`](docker-compose.yml) in this repository brings both:

```yaml
name: invoicemesh

services:
  invoicemesh:
    image: ghcr.io/real-ttx/invoicemesh:latest
    container_name: invoicemesh
    restart: unless-stopped
    mem_limit: 1g
    depends_on:
      db:
        condition: service_healthy
    ports:
      - "2308:2308"
    environment:
      TZ: Europe/Berlin
      INVOICEMESH__Database__Password: ${INVOICEMESH_DB_PASSWORD:?Set INVOICEMESH_DB_PASSWORD in .env}
      INVOICEMESH_SETUP_CODE: ${INVOICEMESH_SETUP_CODE:-}
      MAT_PUBLIC_URL: ${MAT_PUBLIC_URL:-}
      # the file in the repository also passes on the optional variables for proxies and MatIdentity
    volumes:
      - invoicemesh-data:/data

  db:
    image: postgres:17
    container_name: invoicemesh-db
    restart: unless-stopped
    mem_limit: 512m
    environment:
      POSTGRES_PASSWORD: ${INVOICEMESH_DB_PASSWORD:?Set INVOICEMESH_DB_PASSWORD in .env}
      POSTGRES_DB: invoicemesh
    healthcheck:
      test: ["CMD-SHELL", "pg_isready -U postgres -d invoicemesh"]
      interval: 5s
      timeout: 5s
      retries: 20
    volumes:
      - invoicemesh-db:/var/lib/postgresql/data

volumes:
  invoicemesh-data:
  invoicemesh-db:
```

```bash
echo "INVOICEMESH_DB_PASSWORD=$(openssl rand -hex 24)" > .env   # your own database password, before the first start
docker compose up -d
```

1. Open **http://localhost:2308**. The first visitor becomes the **administrator**; there is no default password. If others can
   reach the address before you, set `INVOICEMESH_SETUP_CODE` in `.env`: then the page asks for that code.
2. To try it out, click *Beispielbelege anlegen* on the start page of an empty installation. This creates seven invoices and
   processes them like an upload:
   - an XRechnung, a Factur-X PDF and a Peppol credit note;
   - a text PDF and a scan;
   - a broken XRechnung and a file that is no invoice at all.

**Health check:** `/api/health` (database, storage, text recognition, last backup), also called by the image's `HEALTHCHECK`.
`/health` is the short form.

**Forgot the password?** `docker exec invoicemesh dotnet InvoiceMesh.dll --reset-password you@example.com` prints a link that
works once.

**Updating:** run `docker compose pull && docker compose up -d`. The database migrates itself on start.

> The password in `.env` is used by both containers. PostgreSQL stores it in its volume on the first start, so
> changing it later means changing it in the database too (`ALTER USER postgres PASSWORD '…'`).

### 2. With backups on your NAS

Backups are set up in the app, under *Einstellungen › Sicherung*:

- **Target (Ziel):** where backups go.
- **Plan:**
  - hourly to monthly;
  - *everything* (the default) or *without the document files*;
  - optionally encrypted with a passphrase.
- **Retention:** keep the last N, plus one per day, week and month for as long as you choose.

You can reach the NAS in either of two ways.

**a) Over SMB, nothing to mount.** Create a target of the kind *NAS* with the host, share, folder and an account
of the NAS. *Prüfen* tests the connection before you save, and the password is stored encrypted. This works the same
on every NAS that speaks SMB.

**b) A mounted folder.** Hand a folder of the NAS to the container and create a target of the kind *Ordner auf dem Server* with the
path **inside the container**, so `/backups`:

```yaml
services:
  invoicemesh:
    # ... as above
    volumes:
      - invoicemesh-data:/data
      - /volume1/backups/invoicemesh:/backups     # left of the colon: the NAS, right of it: what InvoiceMesh sees
```

The left side depends on the system:

| System | Shares are usually under | Example line |
|---|---|---|
| Synology | `/volume1` | `- /volume1/backups/invoicemesh:/backups` |
| TrueNAS SCALE | `/mnt/<pool>` | `- /mnt/tank/backups/invoicemesh:/backups` |
| Unraid | `/mnt/user` | `- /mnt/user/backups/invoicemesh:/backups` |
| QNAP | `/share` | `- /share/Backups/invoicemesh:/backups` |
| plain Linux | anywhere | `- /srv/backups/invoicemesh:/backups` |

Worth knowing:

- **The container runs as UID 1654, not as root.** The mounted folder must be writable for it, for example
  `chown 1654 /volume1/backups/invoicemesh`. Otherwise *Prüfen* on the target will say so.
- **Originals can live on the NAS as well.** *Einstellungen › Speicher* moves originals and generated files to
  an SMB share instead of the `/data` volume.
- **A backup holds everything needed to start over:**
  - the database;
  - the settings, without the database password;
  - the keys, so stored passwords and sessions keep working (only in a backup with a passphrase);
  - the documents, unless the plan leaves them out.
- **A backup in which a document is missing says so** (*Mit Fehlern*), and does not push out older, whole ones.
- **Restoring** happens under *Einstellungen › Sicherung › Wiederherstellen*. The backup is checked completely before anything
  is replaced, and a safety copy of the current state is made first.

### 3. Invoices from a scanner, a mailbox or another system

Under *Einstellungen › Eingänge* you add the places invoices come from. Each one is checked every few minutes, and
*Jetzt abholen* checks it at once:

- **A folder the scanner writes to.** Mount it and add an intake of the kind *Ordner* with the path inside the container,
  e.g. `/eingang`. Taken files move to `verarbeitet/` below it, and files that are no invoice move to `fehler/`. The same
  UID 1654 rule as for backups applies.

  ```yaml
      volumes:
        - invoicemesh-data:/data
        - /volume1/scans/rechnungen:/eingang
  ```

- **A folder on the NAS without mounting it:** kind *NAS (SMB-Freigabe)*, with server, share, folder and account.
- **A mailbox** such as `rechnungen@your-company`: kind *E-Mail-Postfach (IMAP)*, with server, port, account and the
  folder to read.
  - It takes the PDF, XML and ZIP attachments of unread mails.
  - The mail is then marked as read and moved, e.g. to `Rechnungen/Verarbeitet`.
  - Many providers want an app password for this.
  - Switch on *Ins Postfach legen*, and every finished XRechnung comes back as a new mail in a folder such as `Processed`:
    the XRechnung to book, the PDF to look at, and what to check. A document that needs a person first waits, and the start page says so.
    What a supplier leaves out you enter once; its next invoices go there by themselves.
- **Another system** delivers over the API. Make a key under *Einstellungen › API*; it is shown once:

  ```bash
  curl -H "Authorization: Bearer im_…" -F "file=@rechnung.pdf" https://invoices.example.com/api/v1/invoices
  curl -H "Authorization: Bearer im_…" https://invoices.example.com/api/v1/invoices/42/normalized
  ```

**Getting data out:** *Exporte › Automatisch* runs an export (JSON, CSV or XML) on a schedule.

- It takes the invoices that are new or were changed since the last run, or those of the last N days.
- A file that is there is never replaced.
- The file goes into a folder, onto the NAS, or to a webhook as an HTTP POST, with an optional header such as
  `Authorization`.

The full API reference is in [docs/OPERATIONS.md](docs/OPERATIONS.md#api).

### 4. Behind a reverse proxy

InvoiceMesh speaks plain HTTP on port 2308. Anything beyond your own network needs TLS in front. Tell InvoiceMesh
its public address in `.env`. Share links carry it, and with `https://` the cookies are only sent over HTTPS:

```bash
MAT_PUBLIC_URL=https://invoices.example.com
```

With Caddy, that is the whole configuration:

```
invoices.example.com {
    reverse_proxy invoicemesh:2308
}
```

Only the proxy should reach the port. If it runs in the same Docker network, drop the `ports:` section; if it runs on the
same host, write `127.0.0.1:2308:2308`.

### 5. From source

```bash
docker compose up -d --build                              # release build of this checkout
docker compose -f docker-compose.dev.yml up -d --build    # development stack: web 2308, pgAdmin 2318, PostgreSQL 12308
```

### Settings that matter

Most settings live in the interface. These are set from outside:

| Variable | Default | Meaning |
|---|---|---|
| `INVOICEMESH__Database__Password` | – | Password of the database user (`INVOICEMESH_DB_PASSWORD` in `.env`) |
| `INVOICEMESH__Database__Host` / `__Port` / `__Database` / `__Username` | `db` / `5432` / `invoicemesh` / `postgres` | For a PostgreSQL somewhere else |
| `INVOICEMESH_SETUP_CODE` | – | The setup page asks for this code |
| `MAT_PUBLIC_URL` | – | The public address, used in share links; with `https://` cookies are only sent over HTTPS |
| `INVOICEMESH__Server__TrustedProxies` | private networks | The reverse proxies whose forwarded headers count |
| `MATIDENTITY_AUTHORITY` / `_CLIENT_ID` / `_CLIENT_SECRET` | – | Sign-in through MatIdentity |
| `INVOICEMESH__Server__TimeZone` or `TZ` | `Europe/Berlin` | Time zone for dates and schedules |
| `INVOICEMESH_PORT` | `2308` | Port inside the container |
| `INVOICEMESH_DATA` | `/data` | Data directory |

The environment wins over the configuration file for these. Everything else is edited in the app and ends up in
`/data/config/app.json`.

### After the first sign-in

The **settings menu** (*Einstellungen*, bottom left) holds the administration:

| Section | What it covers |
|---|---|
| **Benutzer** | Users and roles |
| **Freigaben** | All share links, with the option to revoke them |
| **Verarbeitung** | OCR languages, automatic XRechnung and PDF, which XRechnung syntax, the tolerance for totals, the maximum upload size, whether a file is taken twice |
| **Eingänge** | Folders, NAS shares and mailboxes invoices come from by themselves |
| **API** | Keys for other systems, and how to call the API |
| **Speicher** | Where originals and generated files live |
| **Sicherung** | Targets, plans, restoring |
| **Sicherheit** | Session length, whether TOTP is mandatory for administrators, how long share links stay valid and which address they carry |
| **Verbindungen** | MatIdentity and other Mat apps |
| **Aktivität** and **Zustand** | The activity log; what works and what does not, the version, sample data |

Every user can turn on **TOTP** under their account (*Zweiter Faktor*). For production, enforce it for administrators.

**Meine Felder** comes with the usual values of an invoice, so invoices are normalised from the first upload. Change them
as a draft and activate it when the preview looks right; you decide then whether new invoices get these fields. Invoices
already processed get the new version by themselves; their earlier data stay readable.

### The `/data` volume

```
/data
├─ config/    app.json – settings (processing, own formats, storage, security, backup)
├─ keys/      keys for cookies and stored passwords (sessions survive restarts)
├─ files/     originals, unchanged, and generated files (empty when they live on the NAS)
├─ backups/   local backup targets and the safety copies made before a restore
├─ eingang/   the default folder of a folder intake (taken files move to verarbeitet/, failed ones to fehler/)
├─ exporte/   the default folder of planned exports
├─ cache/     drawn pages for the preview, made again when they are missing (not part of a backup)
└─ tmp/       scratch space for backups
```

The data itself lives in PostgreSQL:

- invoices, extractions, corrections and revisions;
- versioned schemas and mappings;
- the activity log.

More on operations (processing, a manual KoSIT check) is in [docs/OPERATIONS.md](docs/OPERATIONS.md).

## How it works

```
File ──► Detect ──────► Read ─────────────────► Corrections ───► Sources ──────► Your fields (JSON/CSV/XML)
         type, syntax,  XML: raw fields + EN 16931  (laid over,       version n      version m
         standard,      PDF: text layer             never overwritten)
         profile,       scan/image: OCR                    │
         version                                           ├──► Validation (EN 16931, XRechnung, Peppol, your rules)
                                                           └──► XRechnung (UBL/CII), PDF view, report
```

At the centre is the **semantic model of EN 16931**, the business terms BT-1 … BT-165 and those of the XRechnung
extension:

- every reader writes it;
- the rules check it;
- the XRechnung is written from it.

Your own fields are separate from it and are filled from it. So nothing you change there can break an XRechnung, and an
XRechnung never depends on your fields.

## Development

Everything is tested through the container. After a change, rebuild the image and redeploy the stack:

```powershell
./scripts/redeploy.ps1            # rebuild the image, redeploy the development stack
./scripts/redeploy.ps1 -Fresh     # the same with empty volumes
```

Tests:

```powershell
dotnet build InvoiceMesh.slnx
$env:INVOICEMESH_TEST_DB="Host=localhost;Port=12308;Username=postgres;Password=invoicemesh"; dotnet test InvoiceMesh.slnx
cd tests/e2e; npm install; node flow.js http://localhost:2308    # the way through the app in a browser; SHOTS=<folder>, MOBILE=1, TABLET=1
```

- **Unit tests** need nothing. They cover the readers, text extraction, mapping, transforms, the rules, the
  XRechnung round trip and the exports.
- **Integration tests** need the PostgreSQL of the development stack.
- **NAS tests** need a Samba server (`INVOICEMESH_TEST_SMB`), the **mailbox tests** mail servers (`INVOICEMESH_TEST_IMAP`,
  GreenMail; `INVOICEMESH_TEST_DOVECOT`, Dovecot). The CI starts them, and sends a browser through the finished image in three widths.
- The pictures in this file: `node tools/screenshots.js http://localhost:2308` against an empty test stack.

## How it is built

- **ASP.NET Core 10 Razor Pages**, **EF Core 10** on **PostgreSQL 17** (definitions and results as `jsonb`)
- **Interface:**
  - built from **MatUi** (MatDesign);
  - plain JavaScript with no framework and no build step;
  - a strict CSP without inline scripts.
- **Libraries:**
  - its own readers and writers for UBL and CII, checked against the official XML schemas (embedded, from the KoSIT
    configuration);
  - the official rules of **EN 16931** (CEN, EUPL 1.2) and **XRechnung** (KoSIT, Apache 2.0), embedded unchanged, and a
    small engine of its own for them (sources and versions: `src/InvoiceMesh.Core/Validation/Official/README.md`);
  - **PdfPig** for reading PDFs;
  - **Tesseract** and **Poppler** for scans, **SkiaSharp** and **LibTiff.NET** for pictures;
  - **QuestPDF** for writing PDFs (community licence: free below USD 1 M annual revenue);
  - **SMBLibrary** for the NAS, **MailKit** for mailboxes.
- Checked with the **KoSIT validator** (XRechnung 3.0.2) in CI.

Source comments are in English, the interface and parts of the documentation are in German.

## Branches & versioning

| Branch | Purpose | Version |
|---|---|---|
| `main` | Release | `<major>.<minor>.<build>-<yyyyMMdd>` |
| `dev` | Development | `nightly-<build>-<yyyyMMdd>` |
| local | – | `local-<yyyyMMdd>` |

`Major`/`Minor` live in [`Directory.Build.props`](Directory.Build.props). The build number comes from the GitHub
Action (`github.run_number`). The Action builds, tests with PostgreSQL, Samba and the KoSIT validator, and publishes
the image to `ghcr.io/real-ttx/invoicemesh`.
