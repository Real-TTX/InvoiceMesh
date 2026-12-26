# Operation

## Ports and volumes

| | Release (`docker-compose.yml`) | Development (`docker-compose.dev.yml`) |
|---|---|---|
| Web | 2308 | 2308 |
| pgAdmin | – | 2318 (`admin@invoicemesh.example.com` / `invoicemesh`, add the server `db`) |
| PostgreSQL | not published | 12308 |
| Volumes | `invoicemesh-data` (`/data`), `invoicemesh-db` | the same, plus `invoicemesh-pgadmin` |

The services are `invoicemesh` and `db` (PostgreSQL 17). The database and its user are made on the first start; the migrations run at start-up.

## Configuration

The settings live in `/data/config/app.json` and are edited on the pages under *Einstellungen*. How the machine is deployed can be set by
environment variables, which win over the file and are never written back:

| Variable | Meaning |
|---|---|
| `INVOICEMESH_DB_PASSWORD` (compose only) | one password for both services of `docker-compose.yml` (in `.env`); without it the stack does not start. Postgres keeps it in its volume after the first start |
| `INVOICEMESH__Database__Host` / `__Port` / `__Database` / `__Username` / `__Password` | the PostgreSQL (default `db`, 5432, `invoicemesh`, `postgres`; the password has no default) |
| `INVOICEMESH_SETUP_CODE` | while there is no administrator, the setup page asks for this code |
| `MAT_PUBLIC_URL` (or `INVOICEMESH__Server__PublicUrl`) | the address people use: in the links that are handed on, and with `https://` every cookie is `Secure` and HSTS is sent |
| `INVOICEMESH__Server__TrustedProxies` | addresses or networks of the reverse proxies whose `X-Forwarded-*` headers count, separated by commas; default: the private networks |
| `INVOICEMESH__Server__ForceSecureCookie` | `true`: cookies are `Secure` whatever the request says (only for an installation that is never opened over http) |
| `INVOICEMESH__Server__TimeZone`, or `TZ` | the time zone for dates and plans, default `Europe/Berlin`; an unknown name is written to the log and stands on *Einstellungen › Zustand* |
| `INVOICEMESH__Security__SignInsPerMinute` / `__SharesPerMinute` / `__ApiRequestsPerMinute` | limits per address (10 / 60 / 120) |
| `MATIDENTITY_AUTHORITY`, `_CLIENT_ID`, `_CLIENT_SECRET`, `_INTERNAL_URL` | sign-in through MatIdentity; e-mail and password keep working |
| `MAT_API_KEY`, `MAT_FRAME_ANCESTORS` | the platform contract (`/api`, see below) and the origins that may show InvoiceMesh in a frame |
| `INVOICEMESH_DATA`, `INVOICEMESH_PORT` | the data folder (`/data`) and the port (2308) |

What a variable sets is shown on its page and cannot be changed there. `.env.example` has the ones of the compose file with a sentence each.

## Behind a reverse proxy

InvoiceMesh speaks plain HTTP. The proxy adds TLS and passes `X-Forwarded-For` and `X-Forwarded-Proto`. These headers decide whose address the limits and
the log see, so only the proxy may reach the port: publish it as `127.0.0.1:2308:2308`, or not at all when the proxy is in the same Docker network. When others in
your network can reach the port anyway, name the proxy in `INVOICEMESH__Server__TrustedProxies`. With `MAT_PUBLIC_URL` set, a foreign `X-Forwarded-Host` never
gets into a redirect.

## Memory

The image sets `MALLOC_ARENA_MAX=2`, `MALLOC_MMAP_THRESHOLD_=131072` and `MALLOC_TRIM_THRESHOLD_=131072`: memory outside .NET (pictures, PDFs) goes back to the
system after a document. The compose file limits the web container to 1 GB and PostgreSQL to 512 MB (`mem_limit`).

## Health

`GET /api/health` tries the database, the storage (writes a small file), the text recognition, the last backup, the intakes, the planned exports, and whether an administrator is active. `down` (503) means
the database does not answer; `degraded` (200) names what does not work. The image checks itself with it. `GET /health` is the short form: 200 or 503 for the database.
The texts are fixed sentences without folders, servers or accounts. *Einstellungen › Zustand* shows the same to a person, with the details.

When the database is away for a while, documents that are being processed wait for it and go on afterwards; nothing has to be started again.

## Sign-in, sessions, second factor

- Accounts are local (the e-mail address is the sign-in name); with MatIdentity connected, *Mit MatIdentity anmelden* stands beside it.
- The first administrator of a new installation: without MatIdentity whoever opens it first (with `INVOICEMESH_SETUP_CODE` only who has the code). With MatIdentity
  every page leads to its sign-in; whoever has the role `admin` for InvoiceMesh there is the administrator (without a code also the first person who signs in).
  Until there is one, everybody else sees the setup page.
- The first visitor becomes the administrator. Set `INVOICEMESH_SETUP_CODE` when the address can be reached by others before that: then the page asks for the code.
- A session is a row in the database; the cookie only names it. The keys that protect the cookie are in `/data/keys`, so a restart of the container keeps everybody signed in.
  **Lose `/data/keys` and everybody has to sign in again; saved passwords (NAS, mailboxes, webhooks) and second factors have to be set up again.**
- TOTP (RFC 6238): *Mein Konto › Zweiter Faktor*, QR code, ten recovery codes. A code works once. An administrator can remove it. *Einstellungen › Sicherheit* can require it for
  administrators: who has none is led to it and gets nowhere else. It can only become a duty when your own account has one.
- The app keeps the last pages for reading without a connection. Those of the settings and of the account are never kept.
- Five wrong passwords from one address lock the account for that address for 15 minutes; the owner can still sign in from elsewhere. Whether the address exists, the password is
  wrong or the account is locked: the answer is the same text.
- A forgotten password: an administrator makes a link on the page of the user (*Einstellungen › Benutzer*); it works once and for an hour. When nobody can sign in:

  ```bash
  docker exec invoicemesh dotnet InvoiceMesh.dll --reset-password name@example.com
  # with a lost authenticator app as well:
  docker exec invoicemesh dotnet InvoiceMesh.dll --reset-password name@example.com --remove-second-factor
  ```

  It prints the link. Whoever can run it owns the server; nothing about it is reachable over the network.

## Backup

*Einstellungen › Sicherung*: a **target** (a folder, or a share of a NAS over SMB on port 445), a **plan** (what, where, when) and the retention.

- *What*: *Alles* (the default: the database, the settings, every original and every generated file, wherever they are stored) or *Ohne Belegdateien*. The file is a ZIP; with a
  password it is encrypted (AES-GCM, PBKDF2), and **only then it holds the keys** of `/data/keys`. Without a password saved passwords and second factors of a backup cannot be used
  on another installation: sign in with a recovery code there and enter the passwords again. The pages say so before. The drawn pages in `/data/cache` are never part of it: they are made again.
- A file that is missing in the storage, or is not the one that was stored, does not stop the backup: the run ends *Mit Fehlern*, names the file, and removes no older backups.
- *When*: hourly (every N hours), daily, weekly (weekday), monthly (day of the month), at a time of day in the time zone of the installation.
  A plan that was missed (the container was off) runs at the next start. A failed run is shown on the overview and tried again (three times, at growing intervals).
- *Retention*: keep the last N, plus one per day, week and month for a number of them. What is neither is deleted from the target after a successful run. A plan only ever deletes files it wrote itself, and the names of plans are
  unique for a target. A target is checked when it is saved (*Trotzdem speichern* when it is not there at the moment).
- *Restore* (*Wiederherstellen*): pick a backup or upload a file. First everything is checked: the version, every table, the checksum of every file. A newer version or damaged data is
  refused and nothing is touched; when single files are damaged, the page names them and they can be left out. A backup of an **older version** is brought up to
  date like an installation in an update: its tables are built beside the present ones, the data goes in, and the later migrations run over it. The files are stored beside the ones that are
  there; then writing is blocked, a safety copy of the present state is made, and everything is swapped in one transaction. A restore that fails changes nothing. The safety copies
  (the last three) are in the same list, so there is a way back. The keys of the backup come with the data and work without a restart.
  The database user must be allowed to create a schema (the owner of the database is), and the data needs room twice for a moment.
- The database password is **not** part of a backup. Files a cut-off backup left in `/data/tmp` are removed at the next start.
- The NAS: the account needs write access to the share; SMB 2.0.2 to 3.0.2 over TCP 445 (SMBLibrary, there is no port setting).
  *Einstellungen › Speicher* can also keep the files (originals, generated files) on a NAS and move them over and back. Another NAS, share or folder is refused while files
  of the documents are missing there: copy them first.

## Intake: folders, NAS shares, mailboxes

*Einstellungen › Eingänge*: places documents come from by themselves. Each one is looked at every N minutes (1 to 1440); *Jetzt abholen* runs it at once,
*Prüfen* tries the settings. What is found is taken in exactly like an upload; a ZIP is unpacked (up to 500 files, each within the upload limit, macOS and
Windows leftovers skipped), and every document keeps where it came from (`Source`, `SourceDetail`: shown on the page of the original and in the API).

- **Folder**: a path relative to `/data` (default `eingang`) or a folder mounted into the container. The container runs as UID 1654: the folder must be
  writable for it, because taken files are moved away.
- **NAS (SMB)**: a folder on a share, over SMB on port 445, like a backup target. No mount, no extra rights.
- A folder outside `/data` that is missing is an error (a mount that is not there); the ones inside are made.
- Files are taken once they have not changed for 5 seconds (a scanner may still be writing). Afterwards they are moved to a folder below
  (`verarbeitet`, with the time in front of the name), stay where they are, or are deleted (the original stays in InvoiceMesh). A file nothing could be taken
  from (empty, too large, a damaged ZIP) goes to `fehler`. At most 200 files per run.
- **Mailbox (IMAP)**: TLS (993), STARTTLS (143) or none. The *unread* mails of a folder (`INBOX`) are read: PDF, XML and ZIP attachments always, pictures only as
  real attachments (a logo in a signature is not). Each mail is marked as read and, when a done folder is set (e.g. `Rechnungen/Verarbeitet`), moved there
  (made when missing). A mail without a usable attachment is reported in the result of the run and handled the same way. At most 100 mails per run.
  Many providers want an app password for IMAP. The server is filled in from the address: the usual providers are known (`MailProviders`), for an own domain
  `imap.`, `mail.` and the domain itself are asked on port 993. Microsoft 365 and Outlook.com take no password over IMAP: the page says so.
- **Finished XRechnungen back into the mailbox** (*Ins Postfach legen*, off at first): the XRechnung of every document that came from this mailbox is put there as a new mail, unread, in one
  folder (e.g. `Processed`, made and subscribed to when missing). Whoever books the invoices needs no account in InvoiceMesh and looks at nothing else.
  - The mail has the XRechnung (byte for byte as under *Ausgaben*) and the original PDF or picture, or the PDF view when the original was an XML file. Its text names the invoice and what to look at:
    confirmed by nobody yet, read from a PDF, number or total of PDF and XML differ, an invoice with the same number came before.
  - Finished means: nothing to do any more, no open double, and an XRechnung that lacks nothing. A PDF usually does not say everything an XRechnung needs: the start page and the page of the mailbox
    name the documents that wait, and *XRechnung vorbereiten* asks for the rest, once per supplier (see *What a supplier leaves out*). Three minutes after the last change of a person the mail goes out by itself.
  - The XML and the PDF of one mail are one invoice when number and total say so: one mail comes back, and the page of the other document names the one that goes there. When a
    person enters another invoice number at one of them, it is an invoice of its own; when the one that lies there is deleted and the other one was corrected, that one follows as a changed one. The
    same file from another mail is not put there twice, also after a backup was restored. When document and mail were both deleted (a trial), it comes again.
  - A correction afterwards puts another mail there (`Geändert: …`). InvoiceMesh never changes, moves or removes a mail in that folder, and never takes its own mails in. One that somebody redirects
    from there into another mailbox is an invoice like any other.
  - It counts for all mails that are fetched from then on, also older unread ones. The folder must be another one than the two the intake works with. Switching off the fetching does not end it;
    switching off the filing ends it for what still waits, and that does not come later when it is switched on again.
  - What lies there is written down per document (table `MailFiling`); the Message-Id names the file, so a run that was cut off puts nothing there twice. A mail the server refuses is tried again after
    5 minutes, 30 minutes, 2 hours, then every 6 hours; a mailbox that takes nothing (full, away, password changed) after 5 and 15 minutes, then every hour. The page of the mailbox, the start page of
    administrators and the health check (`filing`) say so. A mail over 5 MB that did not get through is tried without the original. A document whose own files cannot be read or made counts tries of its
    own and holds up no other one.
- **Every file and every mail stands alone** (table `IntakeItem`, shown as *Eingegangen*, the last 300 per source): one that fails is tried in three runs
  and then set aside (files to `fehler`, mails read and flagged in the mailbox); the ones after it are taken in all the same. The list shows how many were set aside, until somebody
  presses *Erledigt* on the page of the intake.
- **When the storage is full or away, or the database**, a run ends at once with that reason: it counts no try, moves no file and marks no mail. The next run goes on, and what was already
  taken from a ZIP or a mail does not come twice.
- A stored password that cannot be read any more (the keys in `/data/keys` are gone) stops the run and is named on its page: enter it again.
- Each run writes its result to the list (*Ergebnis*); runs that took something in or failed go to the activity log.

## What a supplier leaves out

A PDF rarely says everything an XRechnung needs. What a person enters at one invoice (*XRechnung vorbereiten*, or a value of the document) is remembered for the supplier (tables `Supplier` and
`SupplierValue`, page *Lieferanten*) and filled in at the next one, and at those that were already waiting.

- **Which supplier** it is says the VAT id or the tax number, together with the name or the postcode; without a number both have to be the same. What concerns the buyer (reference, electronic address) counts for exactly the
  buyer the invoice names: another company, another department or another spelling is another one. An invoice with the same number and quite another name (two companies of one group) gets proposals only; what a person enters
  there is remembered for that company, in an entry of its own. A name that is only in the picture of the logo is asked for once, and filled in from then on; when two companies share the number and the invoice has no readable name, the form proposes something, but nothing is filled in and nothing remembered until the name is entered. When the supplier or the buyer of an invoice is put right, what was entered at it moves to the right one.
- **What is remembered**: only what the invoice did not say, and only name, address, contact, identifiers, electronic address, the reference of the buyer, the unit, the kind of payment and the tax category. Never amounts, dates,
  numbers of invoices or accounts. What follows from the invoice itself is worked out and not remembered: the sum of its lines, the category of its printed tax rate, a transfer for the printed account. It is filled in and marked like the rest. A reference of the buyer that is a number of this invoice (its order, for example) is not remembered, a unit only when all lines have the same one. Leitweg-IDs, payment terms, units other than pieces and everything about the tax are proposals in the form, not filled in.
- **When it is filled in**: when the XRechnung is complete with it, otherwise nothing is. A document with values that were read with doubt waits until a person confirms it. So does one that would need another answer than a person gave last
  time (a transfer follows from the account on the invoice, but the last one was paid by card).
- **A new account**: an invoice with an account anywhere on its pages that no invoice of the supplier had before is not completed: a forged invoice looks exactly like this. The form names the account, and saves nothing before it did.
  Saving makes it known. The page of the supplier lists the known ones; one that is switched off there is new again.
- **What a person decides counts**: *Zurücknehmen* at a document empties what was filled in, and it stays empty there. So does a field of the form whose proposal somebody emptied. Another value at another invoice is a proposal from then on, until it was entered twice. A slip that is put right
  at the invoice where it was entered is put right in those that took it over. A change on the page of the supplier counts for the next ones; finished invoices keep what they say.
- *Fehlende Angaben von selbst eintragen* switches it off for one supplier: the values are proposals in the form then.

## Automatic exports

*Exporte › Automatisch* (for administrators): an export profile (*Exporte › Profile*: format, schema, fields) that runs on a schedule (as backups: hourly, daily, weekly,
monthly) and delivers its file.

- *Which documents*: **new and changed since the last run** (the default), **new ones only**, or **the last N days** every time. What was delivered is written down
  per document (`ExportDelivery`: revision and a hash of the exported data). A document corrected after its delivery comes again, marked: CSV and XML have a
  column/attribute `change` (`new`, `changed`; with German headings *Änderung*: `neu`, `geändert`), JSON a property `change`. Making a document again
  without another result delivers nothing. A file that came in twice is left out until a person confirmed it. With *nur gültige* an invalid document waits and comes when it is corrected.
- *Where*: a **folder** (relative to `/data`, default `exporte`, or mounted), a **NAS share** (SMB), or a **webhook**. The name of a file has the date and time to the second; a file that
  is there is never replaced, the new one gets `-2`. The webhook: an HTTP POST of the file to an address,
  with its name in `Content-Disposition` and one optional header of your own (for example `Authorization: Bearer …`, stored encrypted). Any 2xx counts as
  delivered; redirects are not followed; 60 seconds timeout. Headers: `X-InvoiceMesh-Export` (name of the plan, percent-encoded UTF-8),
  `X-InvoiceMesh-Count`, `X-InvoiceMesh-Changed`, `X-InvoiceMesh-Delivery` (the same for the same documents in the same state: a receiver knows a repetition by it). *Prüfen* sends `{"test":true}` with the same headers and `X-InvoiceMesh-Test: true`.
- *Prüfen* tries the target before saving; saving checks as well and asks when the target does not answer (*Trotzdem speichern*).
- A failed run is tried again after 15, 30 and 45 minutes, then at the next planned time; what it missed stays new until a run delivers it. It does not stop the
  plans after it. The last 100 runs stand on the page of the plan (*Läufe*).

## API

*Einstellungen › API*: keys for other systems. A key (`im_` and 43 characters) is shown **once** when it is made; the database keeps its SHA-256 only.
A key may **import**, **read** or both, can expire and be switched off; *Neu erzeugen* replaces it at once.

Every call sends the key as `Authorization: Bearer im_…` or `X-Api-Key: im_…`. Answers are JSON (camelCase, enums as strings, times in UTC).

| Call | Right | What it does |
|---|---|---|
| `POST /api/v1/invoices` | import | Takes documents in: `multipart/form-data` with one or more files (any field name, up to 100), or the bytes of one file as the body with its name in `X-File-Name` or `?fileName=`. ZIPs are unpacked. **202** with `documents` (`id`, `fileName`, `duplicateOf`, `url`) and `problems`; `duplicateOf` is the id of the document with the same file, and such a double waits for a person; **422** when nothing could be taken; **400** without a file or a name. |
| `GET /api/v1/invoices?since=&status=&limit=` | read | The documents, newest first. `since`: time of receipt (ISO 8601); `status`: `queued`, `processing`, `processed`, `failed`; `limit` 1–500 (100). |
| `GET /api/v1/invoices/{id}` | read | State, format, schema and mapping used, validation counts, invoice number, parties, total, generated files with their addresses. |
| `GET /api/v1/invoices/{id}/normalized` | read | The data in the target schema (409 before the normalization). |
| `GET /api/v1/invoices/{id}/extracted` | read | Format, business terms as read and as corrected, corrections, messages, raw fields. |
| `GET /api/v1/invoices/{id}/report` | read | The validation report: status, findings, checks that ran, whether an XRechnung can be made and what is missing. |
| `GET /api/v1/invoices/{id}/xrechnung` | read | The newest XRechnung of the current data (409 when none was made or none can be). |
| `GET /api/v1/invoices/{id}/original` | read | The original file, unchanged. |
| `GET /api/v1/invoices/{id}/embedded` | read | The XML that was inside a hybrid PDF, unchanged (409 when the document has none). |
| `GET /api/v1/invoices/{id}/files/{fileId}` | read | A generated file (PDF view, XRechnung). |

**Every** failure is JSON: `{"code": "not_found", "message": "…", "error": "…"}`. Decide by `code` (it never changes); `message` is German and for people;
`error` repeats it for clients written before 2026-12.

| Status | `code` | |
|---|---|---|
| 400 | `bad_request`, `bad_parameter`, `no_file`, `no_file_name`, `too_many_files` | the request is wrong; the message names the parameter |
| 401 / 403 | `unauthorized` / `forbidden` | no valid key / the key lacks the right |
| 404 | `not_found` | no such document, file or address (also of a deleted document) |
| 409 | `not_ready` / `not_possible` | not made yet, ask again / cannot be made from this document |
| 413 | `too_large` | larger than the limit of a request |
| 422 | `nothing_taken` | none of the files could be taken, `problems` says why |
| 500 | `internal_error` | the application failed; send it again later |
| 503 | `storage_unavailable` | the file store or the database does not answer, or is full; ask again later. For an upload `documents` has what was taken all the same and `notTaken` the names of the others: send only those again |

The description for programs is at `/api/v1/openapi.json` (OpenAPI 3, no key needed), the short one for people at *Einstellungen › API › Anleitung*. A typical client posts the file, keeps the `id`, polls `GET /invoices/{id}` until `processingStatus` is `processed` or `failed`,
then fetches what it needs.

```bash
curl -H "Authorization: Bearer im_…" -F "file=@rechnung.pdf" https://invoices.example.com/api/v1/invoices
curl -H "Authorization: Bearer im_…" https://invoices.example.com/api/v1/invoices/42/normalized
```

## The Mat platform

InvoiceMesh is an app of the platform contract 2 (package MatPlatform, `src/InvoiceMesh/Platform/InvoiceMeshPlatform.cs`): `GET /api` describes it, `/api/state` has its
figures, `/api/configure` the settings of processing and security, `/api/actions/{runIntake|runBackup|maintain}` its buttons, `/api/widgets/review` the documents to review. The
key is `MAT_API_KEY` (`X-Api-Key` or a token of MatIdentity). The keys of *Einstellungen › API* (`im_…`) are only for `/api/v1`, and the other way round.
*Einstellungen › Verbindungen* shows what is connected.

## Updating

`docker compose pull && docker compose up -d`. The migrations run at start-up; a backup from a newer version than the running one is refused.
Versions: releases `<major>.<minor>.<build>-<date>` (from `main`), `nightly-<build>-<date>` (from `dev`), `local-<date>` for a local build.

## Processing

- An upload stores the original unchanged (SHA-256 in the database) and queues the document. More than 50 files at once, or more than 200 MB, go up in several requests by themselves.
  The same file a second time is marked as a double: it waits until a person confirms or deletes it. Two lanes work side by side, one document at a time each: XML and PDFs with text in one,
  what needs the text recognition and XML files over 1 MB in the other, so that an ordinary invoice never waits for a scan. After a restart, and every five minutes, it takes up what was waiting or half done. A
  document whose processing was cut off twice (the application ended over it) is not tried a third time: it is marked as failed, and *Neu auslesen* starts again.
- PDFs and pictures are taken apart by a process of their own (`dotnet InvoiceMesh.dll --reader`), which gets no settings and no secrets, may use 384 MB for its objects, is the first to
  go when memory runs short, and ends after 30 seconds without work. A file that ends it, whatever is in it, costs that process and gives the document a reason; nothing else.
- What the limits are:

  | | Limit | Beyond it |
  |---|---|---|
  | One document | *Einstellungen › Verarbeitung* (25 MB) | refused at the upload |
  | One request | 210 MB for the upload and the API, 8 MB for every other form | refused |
  | ZIP | 500 files, 500 MB unpacked | the rest is named and left out |
  | XML | 100 levels, 600 000 elements | failed, with the reason |
  | Entries of a list (invoice lines) | 3000 | the first 3000 are taken over, and that is an error |
  | Official rules | 60 seconds; invoice lines × tax rates 2 000 000 | an error: the invoice does not count as valid |
  | Text of a PDF | the first 200 and the last 50 pages, 12 000 rows; 15 seconds in the quick lane, longer ones go to the other | a warning names what was left out |
  | Text recognition | the first 30 and the last 10 scanned pages, 2 minutes for a page, 10 for a document | a warning names the others |
  | Pictures | 250 megapixels (JPEG), 70 (TIFF, some PNG) | failed, with the reason |

- Memory: a scan of ten A4 pages at 300 dpi or a photo of 35 megapixels needs about 300 MB for everything together (application, reader, Tesseract), an invoice with 3000 lines up to 600 MB for a few seconds. 1 GB is enough for one container; when it runs short, the reader or Tesseract goes and the document says so.
- The pages that are shown beside the values are drawn when somebody opens a document (of a long one the first 20 and the last 10) and kept in `/data/cache/preview`: 500 MB at most, each
  for 30 days after it was last looked at. The folder is in no backup and may be deleted at any time.
- Text recognition: Tesseract 5 with `deu eng fra spa ita nld` and Poppler (`pdftoppm`, 300 dpi) are part of the image. A page that lies on its side, upside down or askew (up to 12
  degrees) is straightened before it is read, and shown the same way; the original stays as it is. *Einstellungen › Verarbeitung* chooses the
  languages, whether an XRechnung (and in which syntax) and a readable PDF are made by themselves, the tolerance of the sum checks, the largest file, and whether a file that
  is already there is taken once more or refused.
- After an update with newer rules the documents that are there are validated again in the background; the history of a document names a result that changed. What a person confirmed stays
  confirmed.
- Text of a PDF or scan is read by labels, columns and arithmetic. On a layout nobody has tried before expect about nine of ten values to be right: look at the marked ones and at the totals.
- New standards, CIUS and versions: *Formate* (stored in `app.json`, no change of the program). They are recognised by the specification identifier (BT-24).

- A deleted document is in no list, export or link any more; *Belege › Gelöscht* brings it back.

## Checking an XRechnung with the KoSIT validator

InvoiceMesh applies the official XML schemas and Schematron rules of EN 16931 and XRechnung itself, to every electronic invoice it reads and to every XRechnung it writes, before it keeps it.
For Peppol BIS it checks the general rules, not those of single countries and not the check digits of party identifiers. The binding check is the validator of the KoSIT; the GitHub action runs it
on the XRechnungen of the tests. By hand (Java 17+ or Docker):

```bash
curl -LO https://github.com/itplr-kosit/validator/releases/download/v1.6.3/validator-1.6.3-standalone.jar
curl -LO https://github.com/itplr-kosit/validator-configuration-xrechnung/releases/download/v2026-08-31/xrechnung-3.0.2-validator-configuration-2026-08-31.zip
unzip xrechnung-3.0.2-validator-configuration-2026-08-31.zip -d config
docker run --rm -v "$PWD:/k" -w /k eclipse-temurin:21-jre java -jar validator-1.6.3-standalone.jar -s config/scenarios.xml -r config -h RE-2026-0815.xrechnung-ubl.xml
```

## Tests

- `dotnet test InvoiceMesh.slnx` with `INVOICEMESH_TEST_DB=Host=localhost;Port=12308;Username=postgres;Password=invoicemesh` (the Postgres of the dev stack).
- The NAS tests need Samba on port 445 (`INVOICEMESH_TEST_SMB=host;share=backups;user=backup;password=backup-secret`). On Windows 445 is taken: run Samba and the
  tests as containers in the network of the dev stack (see CLAUDE.md).
- The mailbox tests need a mail server that takes any sign-in (`INVOICEMESH_TEST_IMAP=localhost;imap=3143;smtp=3025`), for example
  `docker run -d -p 3025:3025 -p 3143:3143 -e GREENMAIL_OPTS="-Dgreenmail.setup.test.all -Dgreenmail.hostname=0.0.0.0 -Dgreenmail.auth.disabled" greenmail/standalone:2.1.3`.
- Some of them need a server whose folders lie below the inbox and whose mailboxes are small (`INVOICEMESH_TEST_DOVECOT=localhost;imap=14143`):
  `docker run -d -p 14143:143 -v "$PWD/tests/mail/dovecot.conf:/etc/dovecot/dovecot.conf:ro" --tmpfs /srv/mail:uid=1000,gid=1000 dovecot/dovecot:2.3-latest`.
- `cd tests/e2e && npm install && node flow.js http://localhost:2308`: the way through the app in Playwright's headless shell (`SHOTS=<folder>`, `MOBILE=1`, `TABLET=1`).
