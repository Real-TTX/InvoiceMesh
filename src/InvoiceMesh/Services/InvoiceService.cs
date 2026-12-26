using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using InvoiceMesh.Configuration;
using InvoiceMesh.Core;
using InvoiceMesh.Core.Extraction;
using InvoiceMesh.Core.Formats;
using InvoiceMesh.Core.Mapping;
using InvoiceMesh.Core.Output;
using InvoiceMesh.Core.Semantics;
using InvoiceMesh.Core.Validation;
using InvoiceMesh.Core.Validation.Official;
using InvoiceMesh.Core.Xml;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services.Documents;
using InvoiceMesh.Services.Processing;
using InvoiceMesh.Services.Suppliers;
using InvoiceMesh.Storage;
using Microsoft.EntityFrameworkCore;

namespace InvoiceMesh.Services;

public sealed class InvoiceException(string message) : Exception(message);

/// <summary>
/// The life of a document: it comes in (the original is stored and never touched again), it is read (format, raw fields, semantic model), corrections are
/// laid over it, it is normalized into a schema by a mapping, validated, and files are made of it. Every step leaves a record (extraction, revision,
/// validation, generated file, event), so that what InvoiceMesh shows can always be traced back to the original and to the versions of the definitions.
/// The processing result and the validation result are kept apart: a document can be processed perfectly and still be invalid.
/// </summary>
public sealed partial class InvoiceService(
    ImDbContext db,
    FileStoreService files,
    DefinitionService definitions,
    SpecificationProvider specs,
    DocumentReader reader,
    ProcessingQueue queue,
    PreviewCache previews,
    ConfigStore config,
    InvoicePdf pdf,
    SupplierService suppliers,
    Completions completions,
    ICurrentUser user,
    TimeProvider clock,
    ILogger<InvoiceService> logger)
{
    private DateOnly Today => Fmt.Today(clock);

    // ------------------------------------------------------------------------------------------------------------ coming in

    public sealed record AddResult(InvoiceDocument Document, InvoiceDocument? DuplicateOf);

    /// <summary>Where a document came from, as it fits its column.</summary>
    public static string? DetailOf(string? sourceDetail) => sourceDetail is { Length: > 500 } ? sourceDetail[..500] : sourceDetail;

    /// <summary>Stores the original as it came and queues the document for processing.</summary>
    /// <param name="filing">Set when its XRechnung belongs back into the mailbox: the row is written together with the document, so that none of the two is ever there alone.</param>
    public async Task<AddResult> AddAsync(byte[] bytes, string fileName, InvoiceSource source = InvoiceSource.Upload, string? sourceDetail = null, CancellationToken ct = default, MailFiling? filing = null)
    {
        var max = config.Current.Processing.MaxUploadMb * 1024L * 1024L;
        if (bytes.LongLength == 0)
        {
            throw new InvoiceException($"„{fileName}“ ist leer.");
        }

        if (bytes.LongLength > max)
        {
            throw new InvoiceException($"„{fileName}“ ist größer als {config.Current.Processing.MaxUploadMb} MB.");
        }

        var kind = InvoiceReader.Sniff(bytes, out var mediaType, out _);
        var sha = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var duplicate = await db.Invoice.AsNoTracking().Where(i => i.Sha256 == sha).OrderBy(i => i.Id).FirstOrDefaultAsync(ct);
        if (duplicate is not null && !config.Current.Processing.WarnDuplicates)
        {
            throw new InvoiceException($"„{fileName}“ gibt es schon als Beleg #{duplicate.Id}.");
        }

        var safeName = FileStoreService.SafeFileName(fileName);
        var original = await files.SaveAsync(bytes, safeName, mediaType, ct);
        var doc = new InvoiceDocument
        {
            FileName = safeName,
            ContentType = mediaType,
            SizeBytes = bytes.LongLength,
            Sha256 = sha,
            OriginalFile = original,
            Source = source,
            SourceDetail = DetailOf(sourceDetail),
            ReceivedDate = clock.GetUtcNow().UtcDateTime,
            FileKind = kind.ToString(),
            FormatCode = kind switch { FileKind.Pdf => "PDF", FileKind.Image => "Bild", FileKind.Xml => "XML", _ => "?" },
            DuplicateOfId = duplicate?.Id,
        };
        db.Invoice.Add(doc);
        if (filing is not null)
        {
            filing.Invoice = doc;
            db.MailFiling.Add(filing);
        }

        // The document and the first entry of its history are written together: a document that is there was also received.
        db.InvoiceEvent.Add(new InvoiceEvent
        {
            Invoice = doc, OccurredDate = doc.ReceivedDate, Kind = "Eingang", UserName = user.Name ?? "System",
            Message = duplicate is null
                ? $"„{safeName}“, {Fmt.FileSize(bytes.LongLength)}."
                : $"„{safeName}“. Dieselbe Datei gibt es schon (Beleg {duplicate.InvoiceNumber ?? duplicate.FileName}).",
        });
        await db.SaveChangesAsync(ct);
        queue.Enqueue(doc.Id, ProcessingQueue.LaneOf(doc.FileKind, doc.SizeBytes));
        return new AddResult(doc, duplicate);
    }

    /// <summary>Reads the original again from the start (a new extraction); corrections stay and are laid over the new one.</summary>
    public async Task ReprocessAsync(InvoiceDocument doc, CancellationToken ct = default)
    {
        doc.ProcessingStatus = ProcessingStatus.Queued;
        doc.ProcessingError = null;
        doc.ProcessingAttempts = 0;
        await db.SaveChangesAsync(ct);
        await EventAsync(doc, "Neu ausgelesen", "Das Original wird noch einmal gelesen.", ct);
        queue.Enqueue(doc.Id, ProcessingQueue.LaneOf(doc.FileKind, doc.SizeBytes));
    }

    // ------------------------------------------------------------------------------------------------------------ processing

    /// <summary>How often a document is tried when its processing is cut off: when even the whole application ended over it, a third time would end it again.</summary>
    public const int MaxAttempts = 2;

    /// <summary>
    /// The whole processing of one document. A failure is written to the document, never thrown at the worker. False when nothing was done because the document needs the text recognition
    /// and <paramref name="recognize"/> says that it has to wait for that: it is back in the queue.
    /// </summary>
    public async Task<bool> ProcessAsync(long id, CancellationToken ct = default, bool recognize = true)
    {
        // The document is claimed in one statement: of two workers (or a worker and a test) only one processes it. The attempt is counted before anything is read.
        var claimed = await db.Invoice.Where(i => i.Id == id && i.ProcessingStatus == ProcessingStatus.Queued)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.ProcessingStatus, ProcessingStatus.Processing).SetProperty(i => i.ProcessingAttempts, i => i.ProcessingAttempts + 1), ct);
        if (claimed == 0)
        {
            return true;
        }

        try
        {
            if (await ReadAndProcessAsync(id, recognize, ct))
            {
                return true;
            }

            await ReleaseAsync(id);
            return false;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The application is stopping: that is no failure of the document, it is taken up again at the next start.
            await ReleaseAsync(id);
            throw;
        }
    }

    /// <summary>Puts a claimed document back as if it had not been touched.</summary>
    public Task ReleaseAsync(long id) => db.Invoice.Where(i => i.Id == id && i.ProcessingStatus == ProcessingStatus.Processing)
        .ExecuteUpdateAsync(s => s.SetProperty(i => i.ProcessingStatus, ProcessingStatus.Queued).SetProperty(i => i.ProcessingAttempts, i => i.ProcessingAttempts - 1), CancellationToken.None);

    /// <summary>
    /// A document that is marked as being processed, but nobody does: the application was ended in the middle of it. It goes back into the queue (true), or, when that has happened before,
    /// is given up with the reason in words.
    /// </summary>
    public async Task<bool> RecoverAsync(long id, CancellationToken ct = default)
    {
        const string reason = "Das Lesen dieser Datei wurde zweimal abgebrochen. Speichere sie neu und lade sie noch einmal hoch, oder versuche „Neu auslesen“.";
        var again = await db.Invoice.Where(i => i.Id == id && i.ProcessingStatus == ProcessingStatus.Processing && i.ProcessingAttempts < MaxAttempts)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.ProcessingStatus, ProcessingStatus.Queued), ct);
        if (again > 0)
        {
            return true;
        }

        var given = await db.Invoice.Where(i => i.Id == id && i.ProcessingStatus == ProcessingStatus.Processing)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.ProcessingStatus, ProcessingStatus.Failed).SetProperty(i => i.ProcessingError, reason).SetProperty(i => i.ProcessingAttempts, 0), ct);
        if (given > 0 && await db.Invoice.FirstOrDefaultAsync(i => i.Id == id, ct) is { } doc)
        {
            await EventAsync(doc, "Verarbeitung fehlgeschlagen", reason, ct);
        }

        return false;
    }

    private async Task<bool> ReadAndProcessAsync(long id, bool recognize, CancellationToken ct)
    {
        var doc = await db.Invoice.Include(i => i.OriginalFile).FirstOrDefaultAsync(i => i.Id == id, ct);
        if (doc is null)
        {
            return true;
        }

        var watch = Stopwatch.StartNew();
        try
        {
            var bytes = await files.ReadAllAsync(doc.OriginalFile!, ct);
            var result = await reader.ReadAsync(bytes, doc.FileName, recognize, ct);
            if (result.NeedsRecognition)
            {
                return false;
            }

            // The reading may take a while and disturbs nobody; only the making of the data has to wait for its turn.
            using var turn = await TurnAsync(doc, ct);
            var extraction = await SaveExtractionAsync(doc, result, (int)watch.ElapsedMilliseconds, ct);

            if (result.Method == ExtractionMethod.None)
            {
                // Nothing could be read: the document stays, with the reason in words, and is validated only as far as its format goes.
                doc.ProcessingStatus = ProcessingStatus.Failed;
                var problem = result.Messages.FirstOrDefault(m => m.Severity == MessageSeverity.Error);
                doc.ProcessingError = problem?.Text ?? "Die Datei konnte nicht ausgelesen werden.";
                doc.ProcessingAttempts = 0;
                await ValidateAsync(doc, extraction, null, ct);
                await db.SaveChangesAsync(ct);
                await EventAsync(doc, "Verarbeitung fehlgeschlagen", doc.ProcessingError, ct);
                logger.LogWarning("Document {Id} could not be read: {Code} {Detail}", id, problem?.Code, problem?.Detail);
                return true;
            }

            var filled = await FillInAsync(doc, extraction, isConfirmed: false, ct);
            var revision = await NormalizeAsync(doc, extraction, "Verarbeitung", null, ct);
            await ValidateAsync(doc, extraction, revision, ct);
            await MakeOutputsAsync(doc, ct);

            doc.ProcessingStatus = ProcessingStatus.Processed;
            doc.ProcessingError = null;
            doc.ProcessingAttempts = 0;
            doc.ProcessedDate = clock.GetUtcNow().UtcDateTime;
            doc.ReviewedDate = null;
            doc.ReviewedUserId = null;
            await db.SaveChangesAsync(ct);
            await EventAsync(doc, "Verarbeitet", $"{result.Format.Summary}, gelesen über {MethodLabel(result.Method)}. Ergebnis der Prüfung: {ValidationLabel(doc.ValidationStatus)}.", ct);
            if (filled is { } said)
            {
                await EventAsync(doc, said.Kind, said.Message, ct, ByItself);
            }

            foreach (var remark in result.Messages.Where(m => m.Detail is not null).Take(3))
            {
                logger.LogInformation("Document {Id} was read with a remark: {Code} {Detail}", id, remark.Code, remark.Detail);
            }
        }
        catch (Exception ex) when (!DatabaseFault.IsAway(ex) && (ex is not OperationCanceledException || !ct.IsCancellationRequested))
        {
            logger.LogError(ex, "Document {Id} could not be processed.", id);
            db.ChangeTracker.Clear();
            var fresh = await db.Invoice.FirstAsync(i => i.Id == id, ct);
            fresh.ProcessingStatus = ProcessingStatus.Failed;
            var known = ex is InvoiceException or DefinitionException or StorageException;
            fresh.ProcessingError = known ? ex.Message
                : ex is OutOfMemoryException ? "Für diese Datei reicht der Speicher nicht. Teile sie in kleinere Dateien, oder versuche es später mit „Neu auslesen“ noch einmal."
                : "Beim Verarbeiten ist etwas schiefgegangen. Versuche es mit „Neu auslesen“ noch einmal.";
            fresh.ProcessingAttempts = 0;
            if (ex is OutOfMemoryException && fresh.CurrentRevisionId is null)
            {
                // The page of the document would try to show what was read, and run out of memory as well.
                fresh.CurrentExtractionId = null;
            }

            await db.SaveChangesAsync(ct);
            await EventAsync(fresh, "Verarbeitung fehlgeschlagen", fresh.ProcessingError, ct);
        }

        return true;
    }

    private async Task<InvoiceExtraction> SaveExtractionAsync(InvoiceDocument doc, ExtractionResult result, int duration, CancellationToken ct)
    {
        var number = await db.InvoiceExtraction.Where(e => e.InvoiceId == doc.Id).MaxAsync(e => (int?)e.Number, ct) ?? 0;
        var extraction = new InvoiceExtraction
        {
            InvoiceId = doc.Id,
            Number = number + 1,
            Method = result.Method.ToString(),
            FormatJson = CoreJson.Serialize(result.Format),
            SourceFieldsJson = CoreJson.Serialize(result.SourceFields),
            SemanticJson = CoreJson.Serialize(result.Semantic),
            MessagesJson = CoreJson.Serialize(result.Messages),
            Text = result.Text,
            LayoutJson = CoreJson.Serialize(result.Layout),
            OcrConfidence = result.OcrConfidence,
            OcrEngine = result.OcrEngine,
            DurationMs = duration,
        };
        db.InvoiceExtraction.Add(extraction);

        // The XML inside a hybrid PDF is kept as a file of its own, next to the original PDF (both unchanged).
        if (result.EmbeddedXml is { } xml && doc.EmbeddedXmlFileId is null)
        {
            doc.EmbeddedXmlFile = await files.SaveAsync(xml, Path.GetFileNameWithoutExtension(doc.FileName) + "-" + (result.Format.EmbeddedFileName ?? "eingebettet.xml"), "application/xml", ct);
        }

        var f = result.Format;
        doc.FileKind = f.Kind.ToString();
        doc.Syntax = f.Syntax == InvoiceSyntax.None ? null : f.Syntax.ToString();
        doc.Standard = f.Standard;
        doc.Profile = f.Profile;
        doc.FormatVersion = f.Version;
        doc.FormatCode = f.ShortCode;
        doc.FormatSummary = f.Summary;
        doc.Method = result.Method.ToString();
        await db.SaveChangesAsync(ct);
        doc.CurrentExtractionId = extraction.Id;
        await db.SaveChangesAsync(ct);
        return extraction;
    }

    /// <summary>The input of a mapping for a document: the semantic model, the raw fields and what is known about the file.</summary>
    /// <param name="corrected">The model with the corrections, deleted lines still in their places: a mapping gets it without them, and is told which place each item has.</param>
    public static MappingInput BuildInput(InvoiceDocument doc, ExtractionResultParts parts, SemanticDocument corrected) => new()
    {
        Semantic = corrected.WithoutEmptyItems(out var places),
        Places = places,
        Raw = parts.Raw,
        Meta = new Dictionary<string, string?>
        {
            ["fileName"] = doc.FileName,
            ["kind"] = parts.Format.Kind.ToString(),
            ["format"] = parts.Format.Summary,
            ["syntax"] = parts.Format.IsStructured ? parts.Format.Syntax.ToString() : "None",
            ["standard"] = parts.Format.Standard,
            ["profile"] = parts.Format.Profile,
            ["version"] = parts.Format.Version,
            ["method"] = doc.Method,
            ["receivedDate"] = doc.ReceivedDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["sha256"] = doc.Sha256,
            ["documentId"] = doc.Id.ToString(CultureInfo.InvariantCulture),
        }.Where(p => p.Value is not null).ToDictionary(p => p.Key, p => p.Value!),
    };

    /// <summary>
    /// A new revision of the normalized data: the schema of the document (or the given one, or the default) in its active version, the mapping that fits the
    /// format best, the extraction with the corrections. The columns of the list are taken from the corrected semantic model.
    /// </summary>
    public async Task<InvoiceRevision> NormalizeAsync(InvoiceDocument doc, InvoiceExtraction extraction, string reason, long? schemaId, CancellationToken ct = default)
    {
        var parts = InvoiceContext.Parse(extraction);
        var corrections = await db.InvoiceCorrection.AsNoTracking().Where(c => c.InvoiceId == doc.Id).ToListAsync(ct);
        var context = new InvoiceContext { Doc = doc, Corrections = corrections };
        var corrected = InvoiceContext.Apply(parts.Semantic, context.ActiveCorrections(CorrectionScope.Source));

        if (schemaId is null && doc.SchemaVersionId is { } current)
        {
            schemaId = await db.TargetSchemaVersion.Where(v => v.Id == current).Select(v => (long?)v.TargetSchemaId).FirstOrDefaultAsync(ct);
        }

        var schema = schemaId is { } sid ? await db.TargetSchema.FirstOrDefaultAsync(s => s.Id == sid, ct) ?? await definitions.DefaultSchemaAsync(ct) : await definitions.DefaultSchemaAsync(ct);
        var schemaVersion = await definitions.ActiveSchemaVersionAsync(schema.Id, ct) ?? throw new DefinitionException($"Die Felder „{schema.Name}“ sind noch nicht aktiv. Öffne sie und aktiviere sie.");
        var selected = await definitions.SelectMappingAsync(schema.Id, parts.Format, ct)
                       ?? throw new DefinitionException($"Für „{schema.Name}“ ist nicht festgelegt, woher die Werte kommen ({parts.Format.Summary}). Öffne die Felder und aktiviere sie.");
        var manual = context.ManualValues(schema.Id);

        var result = MappingEngine.Run(DefinitionService.Definition(schemaVersion), DefinitionService.Definition(selected.Version), BuildInput(doc, parts, corrected), manual);
        // What a person set by hand counts as a correction only where it still changes something.
        var applied = context.ActiveCorrections(CorrectionScope.Source).Count() + manual.Count - result.Report.UnusedOverrides.Count;
        var unused = await definitions.NamesAsync(schema.Id, result.Report.UnusedOverrides, ct);
        var number = await db.InvoiceRevision.Where(r => r.InvoiceId == doc.Id).MaxAsync(r => (int?)r.Number, ct) ?? 0;
        var revision = new InvoiceRevision
        {
            InvoiceId = doc.Id,
            Number = number + 1,
            ExtractionId = extraction.Id,
            SchemaVersionId = schemaVersion.Id,
            MappingVersionId = selected.Version.Id,
            Reason = reason,
            DataJson = result.Data.ToJsonString(CoreJson.Options),
            ReportJson = CoreJson.Serialize(RevisionReport.Of(result.Report, schema, schemaVersion, selected.Set, selected.Version, unused)),
            CorrectionCount = applied,
        };
        db.InvoiceRevision.Add(revision);
        await db.SaveChangesAsync(ct);

        doc.CurrentRevisionId = revision.Id;
        doc.SchemaVersionId = schemaVersion.Id;
        doc.MappingVersionId = selected.Version.Id;
        doc.InvoiceNumber = Cut(corrected.Get("BT-1"), 200);
        doc.InvoiceDate = corrected.Date("BT-2");
        doc.DueDate = corrected.Date("BT-9");
        doc.SellerName = Cut(corrected.Get("BT-27") ?? corrected.Get("BT-28"), 300);
        doc.BuyerName = Cut(corrected.Get("BT-44") ?? corrected.Get("BT-45"), 300);
        doc.Currency = Cut(corrected.Get("BT-5"), 10);
        doc.GrossTotal = corrected.Decimal("BT-112") ?? corrected.Decimal("BT-115");
        doc.TypeCode = Cut(corrected.Get("BT-3"), 10);
        await db.SaveChangesAsync(ct);
        return revision;
    }

    private static string? Cut(string? s, int max) => s is null ? null : s.Length > max ? s[..max] : s;

    /// <summary>
    /// The XML of an electronic invoice (the file itself or the one inside of the PDF) with the active corrections; null for a document that has none, or one in a syntax without a semantic model
    /// (ZUGFeRD 1.0).
    /// </summary>
    private async Task<ElectronicInvoice?> ElectronicAsync(InvoiceDocument doc, DetectedFormat format, IEnumerable<InvoiceCorrection> corrections, CancellationToken ct)
    {
        if (format.Syntax is not (InvoiceSyntax.Ubl or InvoiceSyntax.Cii) || doc.Method is not (nameof(ExtractionMethod.Xml) or nameof(ExtractionMethod.EmbeddedXml)))
        {
            return null;
        }

        var isEmbedded = doc.Method == nameof(ExtractionMethod.EmbeddedXml);
        if ((isEmbedded ? doc.EmbeddedXmlFile : doc.OriginalFile) is null)
        {
            await (isEmbedded ? db.Entry(doc).Reference(d => d.EmbeddedXmlFile) : db.Entry(doc).Reference(d => d.OriginalFile)).LoadAsync(ct);
        }

        return (isEmbedded ? doc.EmbeddedXmlFile : doc.OriginalFile) is { } file ? new ElectronicInvoice(await ReadOwnAsync(file, ct), read => InvoiceContext.Apply(read, corrections)) : null;
    }

    /// <summary>The syntax an XRechnung is made in when nobody says one: the one of the settings, else the one of the invoice.</summary>
    public InvoiceSyntax DefaultSyntax(DetectedFormat? format) => config.Current.Processing.XRechnungSyntax switch
    {
        XRechnungSyntaxChoice.Ubl => InvoiceSyntax.Ubl,
        XRechnungSyntaxChoice.Cii => InvoiceSyntax.Cii,
        _ => format?.Syntax == InvoiceSyntax.Cii ? InvoiceSyntax.Cii : InvoiceSyntax.Ubl,
    };

    /// <summary>
    /// Validates a document: the format and the reading, the rules of its standard (the official ones on the XML of an electronic invoice, the rules about the content on what was read from paper),
    /// the target schema (types, required fields) and the mapping (conflicts); and whether an XRechnung can be made, and what it could not carry.
    /// </summary>
    public async Task<InvoiceValidation> ValidateAsync(InvoiceDocument doc, InvoiceExtraction extraction, InvoiceRevision? revision, CancellationToken ct = default)
    {
        var parts = InvoiceContext.Parse(extraction);
        var corrections = await db.InvoiceCorrection.AsNoTracking().Where(c => c.InvoiceId == doc.Id).ToListAsync(ct);
        var active = new InvoiceContext { Doc = doc, Corrections = corrections }.ActiveCorrections(CorrectionScope.Source).ToList();
        var corrected = InvoiceContext.Apply(parts.Semantic, active).WithoutEmptyItems(out var places);
        var electronic = await ElectronicAsync(doc, parts.Format, active, ct);
        var report = new ValidationReport();

        report.Checks.Add(new CheckRun(CheckScope.Format, "Dateityp, Syntax, Standard, Profil und Version erkennen", 1, true));

        // The reading checked the original against the XML schema as well; here the invoice is checked as it is now, with the corrections. What the reader said about a value that a person corrected
        // or confirmed since, or whose line was deleted, is settled.
        var settled = active.Select(c => c.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var m in parts.Messages.Where(m => m.Code != InvoiceReader.XsdValid && (electronic is null || m.Code != InvoiceReader.Xsd) && (m.Key is null || !settled.Contains(m.Key))))
        {
            var scope = m.Code == InvoiceReader.Xsd ? CheckScope.Structure
                : m.Code.StartsWith("FORMAT", StringComparison.Ordinal) || m.Code.StartsWith("XML", StringComparison.Ordinal) || m.Code.StartsWith("PDF", StringComparison.Ordinal) ? CheckScope.Format
                : CheckScope.Extraction;
            report.Findings.Add(new Finding(m.Code, StructuredValidator.SeverityOf(m.Severity), scope, m.Text, m.Key));
        }

        // An XML that is something else has nothing an invoice has to say: that is the one thing to tell. Its values can still be fields of the user, and a person may write in what is missing.
        var isOther = electronic is null && doc.Method == nameof(ExtractionMethod.Xml) && parts.Messages.Any(m => m.Code == InvoiceReader.XmlIsNoInvoice) && !corrected.All().Any();
        var readable = !isOther && doc.Method is not (null or nameof(ExtractionMethod.None));
        if (readable)
        {
            report.Checks.Add(new CheckRun(CheckScope.Extraction, electronic is not null ? "Strukturierte Daten auslesen" : $"Text auslesen ({MethodLabel(Enum.Parse<ExtractionMethod>(doc.Method!))})", 1, true));
        }

        if (electronic is not null)
        {
            var (findings, checks) = electronic.Validate(parts.Format, specs.Registry, Today);
            report.Findings.AddRange(findings);
            report.Checks.AddRange(checks);
        }
        else
        {
            report.Checks.Add(new CheckRun(CheckScope.Structure, "Gegen das offizielle XML-Schema", 0, false, parts.Format.Kind is FileKind.Xml || parts.Format.IsHybrid ? "Für dieses XML gibt es kein Schema in InvoiceMesh." : "Der Beleg enthält kein XML."));
            if (readable)
            {
                var (findings, checks) = SemanticValidator.Validate(corrected, new ValidationOptions(false, Today, config.Current.Processing.Tolerance));
                report.Findings.AddRange(SemanticValidator.InPlace(findings, places));
                report.Checks.AddRange(checks);
            }
        }

        if (revision is not null)
        {
            var mapping = CoreJson.Deserialize<RevisionReport>(revision.ReportJson);
            // What the file itself is called and is does not count as a value of it.
            var isEmpty = isOther && !mapping.Fields.Any(f => f.Status is (FieldStatus.Mapped or FieldStatus.Conflict or FieldStatus.Invalid or FieldStatus.Manual) && f.Source?.StartsWith("meta:", StringComparison.Ordinal) != true);
            foreach (var f in isEmpty ? [] : mapping.Fields)
            {
                if (f.Status == FieldStatus.Invalid)
                {
                    report.Findings.Add(new Finding("SCHEMA-TYPE", Severity.Error, CheckScope.Schema, $"{f.GroupLabel} · {f.FieldLabel}{ItemText(f)}: {f.Message}", f.Address, f.Value));
                }
                else if (f.Required && f.Value is null)
                {
                    report.Findings.Add(new Finding("SCHEMA-REQUIRED", Severity.Error, CheckScope.Schema, $"{f.GroupLabel} · {f.FieldLabel}{ItemText(f)} ist ein Pflichtfeld{(f.Status == FieldStatus.NotMapped ? ", aber es ist nicht festgelegt, woher der Wert kommt" : " und leer")}.", f.Address));
                }
                else if (f.Status == FieldStatus.Conflict)
                {
                    report.Findings.Add(new Finding("MAP-CONFLICT", Severity.Warning, CheckScope.Mapping, $"{f.GroupLabel} · {f.FieldLabel}{ItemText(f)}: {f.Message}", f.Address, f.Value));
                }
            }

            foreach (var p in mapping.DefinitionProblems)
            {
                report.Findings.Add(new Finding("MAP-DEFINITION", Severity.Warning, CheckScope.Mapping, p));
            }

            foreach (var name in mapping.UnusedCorrections)
            {
                report.Findings.Add(new Finding("MAP-CORRECTION", Severity.Info, CheckScope.Mapping, $"Der von Hand gesetzte Wert für „{name}“ wird nicht verwendet: Diesen Eintrag gibt es nicht mehr."));
            }

            report.Checks.Add(new CheckRun(CheckScope.Schema, $"Felder „{mapping.SchemaName}“, Version {mapping.SchemaVersion}: Datentypen, Pflichtfelder, erlaubte Werte", mapping.Fields.Count, true));
            report.Checks.Add(new CheckRun(CheckScope.Mapping, $"Quellen der Felder, Version {mapping.MappingVersion}: eindeutig und vollständig", mapping.Fields.Count, true));
        }

        var xrechnung = readable ? MakeXRechnung(electronic, corrected, places, DefaultSyntax(parts.Format)) : null;
        List<Finding> missing = xrechnung is null ? [] : [.. xrechnung.Problems, .. LossesOf(electronic, corrected, xrechnung)];
        var validation = new InvoiceValidation
        {
            InvoiceId = doc.Id,
            RevisionId = revision?.Id,
            ExtractionId = extraction.Id,
            Status = report.Status,
            Errors = report.Errors,
            Warnings = report.Warnings,
            Infos = report.Infos,
            ReportJson = CoreJson.Serialize(report),
            XRechnungReady = xrechnung?.Xml is not null,
            XRechnungMissingJson = CoreJson.Serialize(missing),
            Rules = Rules,
        };
        db.InvoiceValidation.Add(validation);
        await db.SaveChangesAsync(ct);

        _made = xrechnung is null ? null : (validation.Id, xrechnung);
        doc.CurrentValidationId = validation.Id;
        doc.ValidationStatus = validation.Status;
        doc.ErrorCount = validation.Errors;
        doc.WarningCount = validation.Warnings;
        doc.XRechnungReady = validation.XRechnungReady;
        doc.NeedsReview = validation.Errors > 0 || corrected.Unsure().Any() || report.Findings.Any(SemanticValidator.NeedsAPerson);
        await db.SaveChangesAsync(ct);
        return validation;
    }

    private static string ItemText(FieldOutcome f) => f.Item is { } i ? $" (Eintrag {i})" : "";

    /// <summary>The XRechnung the last validation made to see whether there can be one. The file that is kept right after it is the same, and with thousands of lines it takes seconds to make.</summary>
    private (long ValidationId, XRechnungResult Result)? _made;

    private XRechnungResult MakeXRechnung(ElectronicInvoice? electronic, SemanticDocument corrected, IReadOnlyDictionary<string, IReadOnlyList<int>> places, InvoiceSyntax syntax)
    {
        if (electronic is not null)
        {
            return electronic.ToXRechnung(syntax, Today);
        }

        var made = XRechnungMaker.Make(new XRechnungSource(corrected), syntax, Today);
        return made with { Problems = [.. SemanticValidator.InPlace(made.Problems, places)] };
    }

    /// <summary>What an XRechnung of this invoice could not carry, one note per syntax that is not complete, so that it is said before a file is made.</summary>
    private static IEnumerable<Finding> LossesOf(ElectronicInvoice? electronic, SemanticDocument corrected, XRechnungResult made)
    {
        if (made.Xml is null)
        {
            yield break; // No file, no loss.
        }

        var other = made.Syntax == InvoiceSyntax.Ubl ? InvoiceSyntax.Cii : InvoiceSyntax.Ubl;
        var lostInOther = electronic?.LostIn(other) ?? XRechnungMaker.LostIn(new XRechnungSource(corrected), other);
        foreach (var (syntax, lost) in new[] { (made.Syntax, made.Lost), (other, lostInOther) }.Where(r => r.Item2.Count > 0))
        {
            yield return new Finding(LostRule(syntax), Severity.Info, CheckScope.XRechnung, $"In die XRechnung ({SyntaxLabel(syntax)}) passt nicht: {string.Join(", ", XRechnungLosses.Names(lost))}.");
        }
    }

    /// <summary>The id of the note about what an XRechnung in this syntax cannot carry.</summary>
    public static string LostRule(InvoiceSyntax syntax) => syntax == InvoiceSyntax.Cii ? "XRECHNUNG-LOST-CII" : "XRECHNUNG-LOST-UBL";

    private static string SyntaxLabel(InvoiceSyntax syntax) => syntax == InvoiceSyntax.Cii ? "CII" : "UBL";

    /// <summary>
    /// The files the settings ask for, as far as there are none of the document as it is now. That one of them cannot be made is no failure of the processing: the document is read, and the history says what is missing. An XRechnung that would leave
    /// something out is not made on its own, a person decides that.
    /// </summary>
    private async Task MakeOutputsAsync(InvoiceDocument doc, CancellationToken ct)
    {
        var p = config.Current.Processing;
        var made = await GeneratedFiles.Current(db).Where(f => f.InvoiceId == doc.Id).Select(f => f.Kind).ToListAsync(ct);
        if (p.AutoPdf && doc.FileKind != nameof(FileKind.Pdf) && !made.Contains(GeneratedKind.Pdf))
        {
            await TryAsync("PDF nicht erzeugt", () => GeneratePdfAsync(doc, ct, isAutomatic: true));
        }

        if (p.AutoXRechnung && doc.XRechnungReady && !made.Any(GeneratedFiles.IsXRechnung))
        {
            await TryAsync("XRechnung nicht erzeugt", () => GenerateXRechnungAsync(doc, null, ct, onlyComplete: true));
        }

        async Task TryAsync(string title, Func<Task> make)
        {
            try
            {
                await make();
            }
            catch (InvoiceException ex)
            {
                await EventAsync(doc, title, ex.Message, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not DbUpdateException)
            {
                logger.LogError(ex, "A file for document {Id} could not be made.", doc.Id);
                await EventAsync(doc, title, "Ein unerwarteter Fehler ist aufgetreten.", ct);
            }
        }
    }

    // ------------------------------------------------------------------------------------------------------------ outputs

    /// <summary>
    /// Makes an XRechnung of the invoice with its corrections, independently of the user's schema. The file is checked with the official rules before it is kept: one that is not valid does not
    /// exist. An invoice that already is a valid XRechnung in this syntax is handed on as it came.
    /// </summary>
    /// <param name="onlyComplete">True to make no file when the invoice says something the format cannot carry.</param>
    public async Task<GeneratedFile> GenerateXRechnungAsync(InvoiceDocument doc, InvoiceSyntax? syntax, CancellationToken ct = default, bool onlyComplete = false)
    {
        var context = await LoadAsync(doc.Id, ct) ?? throw new InvoiceException("Den Beleg gibt es nicht.");
        if (context.Extraction is null || context.Format is null)
        {
            throw new InvoiceException("Der Beleg wurde noch nicht ausgelesen.");
        }

        var wanted = syntax ?? DefaultSyntax(context.Format);
        XRechnungResult made;
        if (_made is { } last && last.ValidationId == context.Doc.CurrentValidationId && last.Result.Syntax == wanted)
        {
            made = last.Result;
        }
        else
        {
            var corrected = context.Corrected.WithoutEmptyItems(out var places);
            var electronic = await ElectronicAsync(context.Doc, context.Format, context.ActiveCorrections(CorrectionScope.Source).ToList(), ct);
            made = MakeXRechnung(electronic, corrected, places, wanted);
        }

        if (made.Xml is null)
        {
            var problems = made.Problems.Select(FindingText.Plain).Distinct().ToList();
            throw new InvoiceException($"Für eine XRechnung fehlt noch etwas: {string.Join(" ", problems.Take(3))}{(problems.Count > 3 ? $" Und {problems.Count - 3} weitere." : "")}");
        }

        var lost = made.Lost.Count == 0 ? null : $"{LossMark}{string.Join(", ", XRechnungLosses.Names(made.Lost))}.";
        if (lost is not null && onlyComplete)
        {
            throw new InvoiceException($"Sie wäre nicht vollständig. {lost}");
        }

        var label = SyntaxLabel(made.Syntax);
        var name = $"{SafeStem(doc)}.xrechnung-{label.ToLowerInvariant()}.xml";
        var check = made.IsOriginal ? $"XRechnung 3.0 ({label}): das Original, unverändert" : $"XRechnung 3.0 ({label}), nach den offiziellen Regeln geprüft: 0 Fehler, {made.Warnings.Count} {(made.Warnings.Count == 1 ? "Hinweis" : "Hinweise")}";
        var file = await AddFileAsync(doc, made.Syntax == InvoiceSyntax.Cii ? GeneratedKind.XRechnungCii : GeneratedKind.XRechnungUbl, made.Xml, name, "application/xml", context, lost is null ? check : $"{check}. {lost}", ct);
        await EventAsync(doc, "XRechnung erzeugt", $"{name} ({label}). {(made.IsOriginal ? "Der Beleg war schon eine gültige XRechnung." : "")}{lost}".TrimEnd(), ct);
        return file;
    }

    /// <summary>
    /// A readable PDF of the document (for XML and images, which have no PDF of their own). There is one of them, of the data as they are now: a new one takes the place of the one before.
    /// </summary>
    /// <param name="isAutomatic">True when nobody asked for it: the history does not mention it.</param>
    public async Task<GeneratedFile> GeneratePdfAsync(InvoiceDocument doc, CancellationToken ct = default, bool isAutomatic = false)
    {
        var context = await LoadAsync(doc.Id, ct) ?? throw new InvoiceException("Den Beleg gibt es nicht.");
        if (context.Extraction is null)
        {
            throw new InvoiceException("Der Beleg wurde noch nicht ausgelesen.");
        }

        var bytes = pdf.Invoice(context);
        var name = $"{SafeStem(doc)}.ansicht.pdf";
        var before = await db.GeneratedFile.Include(f => f.StoredFile).Where(f => f.InvoiceId == doc.Id && f.Kind == GeneratedKind.Pdf).ToListAsync(ct);
        var file = await AddFileAsync(doc, GeneratedKind.Pdf, bytes, name, "application/pdf", context, "Menschenlesbare Darstellung der ausgelesenen Daten", ct);
        await RemoveFilesAsync(before, ct);
        if (!isAutomatic)
        {
            await EventAsync(doc, "PDF erzeugt", name, ct);
        }

        return file;
    }

    /// <summary>A file that is inside of an electronic invoice (BG-24), by its number on the page, from 1; null when there is none.</summary>
    public async Task<(byte[] Bytes, string Name)?> AttachmentAsync(long id, int number, CancellationToken ct = default)
    {
        var context = await LoadAsync(id, ct);
        var attachment = context?.Extracted.Items(SemanticCatalog.Attachments).ElementAtOrDefault(number - 1);
        var file = context?.Doc.Method == nameof(ExtractionMethod.EmbeddedXml) ? context.Doc.EmbeddedXmlFile : context?.Doc.OriginalFile;
        if (attachment?.Get(SemanticCatalog.AttachmentSize) is null || file is null || XmlInvoiceReader.AttachedFile(XmlNames.Load(await files.ReadAllAsync(file, ct)).Root!, attachment.Origin) is not { } bytes)
        {
            return null;
        }

        return (bytes, FileStoreService.SafeFileName(attachment.Get("BT-125") ?? attachment.Get("BT-122") ?? "Anhang"));
    }

    /// <summary>The validation report as a PDF (the page has it as HTML and JSON as well).</summary>
    public async Task<byte[]> ValidationReportPdfAsync(InvoiceDocument doc, CancellationToken ct = default)
    {
        var context = await LoadAsync(doc.Id, ct) ?? throw new InvoiceException("Den Beleg gibt es nicht.");
        return pdf.ValidationReport(context);
    }

    private async Task RemoveFilesAsync(List<GeneratedFile> generated, CancellationToken ct)
    {
        if (generated.Count == 0)
        {
            return;
        }

        var stored = generated.Select(f => f.StoredFile).OfType<StoredFile>().ToList();
        db.GeneratedFile.RemoveRange(generated);
        db.StoredFile.RemoveRange(stored);
        await db.SaveChangesAsync(ct);
        foreach (var file in stored)
        {
            try
            {
                await files.DeleteAsync(file, ct);
            }
            catch (StorageException ex)
            {
                logger.LogWarning(ex, "The file {Key} is not used any more and could not be deleted.", file.StorageKey); // the NAS does not answer: it only takes room there
            }
        }
    }

    private async Task<GeneratedFile> AddFileAsync(InvoiceDocument doc, GeneratedKind kind, byte[] bytes, string name, string contentType, InvoiceContext context, string check, CancellationToken ct)
    {
        var stored = await files.SaveAsync(bytes, name, contentType, ct);
        var generated = new GeneratedFile
        {
            InvoiceId = doc.Id,
            Kind = kind,
            StoredFile = stored,
            ExtractionId = context.Extraction?.Id,
            RevisionId = context.Revision?.Id,
            ValidationId = context.Validation?.Id,
            CorrectionId = context.Corrections.LastOrDefault()?.Id,
            Check = check,
        };
        db.GeneratedFile.Add(generated);
        await db.SaveChangesAsync(ct);
        return generated;
    }

    public static string SafeStem(InvoiceDocument doc)
        => FileStoreService.SafeFileName((doc.InvoiceNumber ?? Path.GetFileNameWithoutExtension(doc.FileName)).Replace(' ', '_').Replace('/', '-'));

    // ------------------------------------------------------------------------------------------------------------ corrections and review

    /// <summary>Writes corrections of values that nobody else can have changed meanwhile (see <see cref="EditAsync"/>).</summary>
    public Task CorrectAsync(InvoiceDocument doc, CorrectionScope scope, IReadOnlyDictionary<string, string?> changes, string? reason, long? schemaId, CancellationToken ct = default)
        => EditAsync(doc, new DocumentEdit(scope, changes) { Reason = reason, SchemaId = schemaId }, ct);

    /// <summary>
    /// Writes what a person changed and makes the data again: a new revision, a new validation and, when it is ready now, a new XRechnung. The extraction is not changed; a correction is laid
    /// over it. Values that are the same as before are no corrections, and when nothing is different nothing happens at all. A field of a field list has the address it has in the data the person
    /// saw; what is stored with it is the item of the document it stands for.
    /// </summary>
    public async Task<EditResult> EditAsync(InvoiceDocument doc, DocumentEdit edit, CancellationToken ct = default)
    {
        using var turn = await TurnAsync(doc, ct);
        var context = await LoadAsync(doc.Id, ct) ?? throw new InvoiceException("Den Beleg gibt es nicht.");
        if (context.Extraction is null)
        {
            throw new InvoiceException("Der Beleg wurde noch nicht ausgelesen.");
        }

        var item = PlaceOf(edit, context);
        string? ByWhom(string key, string? place) => context.Corrections.LastOrDefault(c => c.Scope == edit.Scope && string.Equals(c.Subject, ManualValue.SubjectOf(key, place), StringComparison.OrdinalIgnoreCase))?.UserName;
        string? Now(string key) => edit.Scope == CorrectionScope.Source ? context.Corrected.Lookup(key)?.Value : context.Schema is null ? null : Core.Schemas.SchemaData.Text(context.Schema, context.Data, key);
        var changes = new List<(string Key, string? Place, string? Value, string? Before)>();
        var conflicts = new List<EditConflict>();
        foreach (var (asked, value) in edit.IsNewItem ? WithNumber(edit, item!, context) : edit.Changes)
        {
            var field = edit.Scope == CorrectionScope.Target ? FieldOf(edit, asked, context) ?? throw new InvoiceException("Diesen Eintrag gibt es nicht mehr. Lade die Seite neu.") : null;
            var key = field?.Address ?? (item == edit.Item ? asked : item + asked[edit.Item!.Length..]);
            // Pasted text can hold characters that no XML allows (a vertical tab); one of them would break every export.
            var clean = string.IsNullOrWhiteSpace(value) ? null : XmlText.Clean(value.ReplaceLineEndings("\n")).Trim();
            var before = Now(key);
            if (IsSame(before, clean))
            {
                continue;
            }

            if (!edit.IsNewItem && edit.Shown is { } shown && !IsSame(shown(asked), before))
            {
                conflicts.Add(new EditConflict(key, before, ByWhom(key, field?.Place)));
            }

            changes.Add((key, field?.Place, clean, before));
        }

        var looked = edit.Looked.Where(k => changes.All(c => !string.Equals(c.Key, k, StringComparison.OrdinalIgnoreCase)))
            .Select(k => (Key: k, context.Corrected.Lookup(k)?.Value, Confidence: context.Corrected.Lookup(k)?.Confidence)).Where(v => v.Confidence == Confidence.Low).ToList();
        // A proposal somebody accepted meanwhile is a value by now: that it is emptied is a decision about another state.
        conflicts.AddRange(edit.Declined.Where(k => Now(k) is not null).Select(k => new EditConflict(k, Now(k), ByWhom(k, null))));
        var declined = edit.Declined.Where(k => context.Corrections.LastOrDefault(c => c.Scope == edit.Scope && string.Equals(c.Key, k, StringComparison.OrdinalIgnoreCase)) is not { Value: null, Reverted: false }).ToList();
        if (conflicts.Count > 0 || (changes.Count == 0 && looked.Count == 0 && declined.Count == 0))
        {
            return new EditResult(0, null, conflicts, item);
        }

        if (edit.SeenAccounts is { } seen && await UnseenAccountsAsync(context, changes.Select(c => (c.Key, c.Value)), seen, ct) is { Count: > 0 } accounts)
        {
            return new EditResult(0, null, [], item) { NewAccounts = accounts };
        }

        var action = Guid.NewGuid();
        var reason = string.IsNullOrWhiteSpace(edit.Reason) ? null : edit.Reason.Trim();
        InvoiceCorrection Row(string key, string? place, string? value, string? before) => new()
        {
            InvoiceId = doc.Id, Scope = edit.Scope, TargetSchemaId = edit.Scope == CorrectionScope.Target ? edit.SchemaId : null, Key = key, Place = place, Value = value, PreviousValue = before, Reason = reason,
            ActionId = action, UserName = user.Name,
        };
        db.InvoiceCorrection.AddRange(changes.Select(c => Row(c.Key, c.Place, c.Value, c.Before)).Concat(looked.Select(v => Row(v.Key, null, v.Value, v.Value))).Concat(declined.Select(k => Row(k, null, null, null))));
        foreach (var kind in edit.Scope == CorrectionScope.Source ? KindsOfOtherAddresses(context, [.. changes.Select(c => (c.Key, c.Before, c.Value))]) : [])
        {
            var row = Row(kind, null, null, context.Corrected.Get(kind));
            (row.Reverted, row.Reason) = (!context.Extracted.Has(kind), KindOfOther);
            db.InvoiceCorrection.Add(row);
        }

        var following = edit.Scope == CorrectionScope.Source ? await FollowDocumentAsync(context, [.. changes.Select(c => c.Key)], action, ct) : [];
        await db.SaveChangesAsync(ct);
        if (changes.Count > 0)
        {
            var what = item is not null && reason is not null ? $"{reason}." : $"{(changes.Count == 1 ? "1 Wert" : $"{changes.Count} Werte")} geändert{(reason is null ? "" : $": {reason}")}.";
            await EventAsync(doc, "Korrektur", what + (following.Count == 0 ? "" : $" Wieder aus dem Beleg statt von Hand: {string.Join(", ", following)}."), ct);
        }
        else if (looked.Count > 0)
        {
            await EventAsync(doc, "Werte bestätigt", string.Join(" · ", looked.Select(v => $"{SemanticCatalog.LabelOfKey(v.Key)}: „{v.Value}“")), ct);
        }

        if (declined.Count > 0)
        {
            await EventAsync(doc, "Korrektur", $"Vorschlag nicht übernommen: {string.Join(", ", declined.Select(SemanticCatalog.LabelOfKey))}.", ct);
        }

        if (edit.Scope == CorrectionScope.Target)
        {
            await RefreshAsync(doc, context.Extraction, "Korrektur", null, ct);
            return new EditResult(changes.Count, action, [], item);
        }

        var remembered = await LearnAsync(doc, context.Extraction, [.. changes.Select(c => c.Key)], ct, sawAccount: edit.SeenAccounts is not null);
        await RefreshValuesAsync(doc, context.Extraction, "Korrektur", ct);
        return new EditResult(changes.Count, action, [], item) { Remembered = remembered };
    }

    /// <summary>
    /// A person says that values read with doubt are right: each is written as a correction with the same value, so it counts as certain, and the history says who said so.
    /// </summary>
    public async Task ConfirmAsync(InvoiceDocument doc, IReadOnlyCollection<string> keys, CancellationToken ct = default)
    {
        using var turn = await TurnAsync(doc, ct);
        var context = await LoadAsync(doc.Id, ct) ?? throw new InvoiceException("Den Beleg gibt es nicht.");
        var values = keys.Distinct(StringComparer.OrdinalIgnoreCase).Select(k => (Key: k, Value: context.Corrected.Lookup(k))).Where(v => v.Value is not null && v.Value.Confidence != Confidence.High).ToList();
        if (context.Extraction is null || values.Count == 0)
        {
            return;
        }

        var action = Guid.NewGuid();
        db.InvoiceCorrection.AddRange(values.Select(v => new InvoiceCorrection
        {
            InvoiceId = doc.Id, Scope = CorrectionScope.Source, Key = v.Key, Value = v.Value!.Value, PreviousValue = v.Value.Value, UserName = user.Name, ActionId = action,
        }));
        await db.SaveChangesAsync(ct);
        await EventAsync(doc, "Werte bestätigt", string.Join(" · ", values.Select(v => $"{SemanticCatalog.LabelOfKey(v.Key)}: „{v.Value!.Value}“")), ct);
        await RefreshValuesAsync(doc, context.Extraction, "Werte bestätigt", ct);
    }

    /// <summary>Takes a correction back: the value of the extraction counts again.</summary>
    public async Task RevertCorrectionAsync(InvoiceDocument doc, long correctionId, CancellationToken ct = default)
    {
        using var turn = await TurnAsync(doc, ct);
        var correction = await db.InvoiceCorrection.FirstOrDefaultAsync(c => c.Id == correctionId && c.InvoiceId == doc.Id && !c.Ended, ct) ?? throw new InvoiceException("Die Korrektur gibt es nicht mehr.");
        var action = Guid.NewGuid();
        if (correction.Scope == CorrectionScope.Source && await LoadAsync(doc.Id, ct) is { } context)
        {
            var kind = KindThatComesBack(context, correction);
            await FollowDocumentAsync(context, kind is null ? [correction.Key] : [correction.Key, kind], action, ct);
            if (kind is not null)
            {
                db.InvoiceCorrection.Add(new InvoiceCorrection { InvoiceId = doc.Id, Scope = CorrectionScope.Source, Key = kind, Reverted = true, Reason = "Korrektur zurückgenommen", UserName = user.Name, ActionId = action });
            }
        }

        // A person takes a value of their own back: what was filled in there before may come again, unless a person had taken that away as well. One that was filled in stays away.
        var filledBefore = correction is { Scope: CorrectionScope.Source, FilledFor: null }
            ? await db.InvoiceCorrection.Where(c => c.InvoiceId == doc.Id && c.Scope == CorrectionScope.Source && c.Key == correction.Key && c.Id < correction.Id && (c.FilledFor != null || c.Reverted || c.Value == null))
                .OrderByDescending(c => c.Id).Select(c => c.FilledFor).FirstOrDefaultAsync(ct) : null;
        db.InvoiceCorrection.Add(new InvoiceCorrection
        {
            InvoiceId = doc.Id, Scope = correction.Scope, TargetSchemaId = correction.TargetSchemaId, Key = correction.Key, Place = correction.Place, Value = null,
            PreviousValue = correction.Value, Reverted = true, Reason = "Korrektur zurückgenommen", UserName = user.Name, ActionId = action, FilledFor = filledBefore,
        });
        await db.SaveChangesAsync(ct);
        var name = correction.Scope == CorrectionScope.Source ? SemanticCatalog.LabelOfKey(correction.Key) : (await definitions.NamesAsync(correction.TargetSchemaId ?? 0, [correction.Key], ct))[0];
        await EventAsync(doc, "Korrektur zurückgenommen", $"{name}: „{correction.Value}“ gilt nicht mehr.", ct);
        var extraction = await db.InvoiceExtraction.FirstAsync(e => e.Id == doc.CurrentExtractionId, ct);
        if (correction is { Scope: CorrectionScope.Source, FilledFor: null })
        {
            await LearnAsync(doc, extraction, [correction.Key], ct);
        }

        await RefreshValuesAsync(doc, extraction, "Korrektur zurückgenommen", ct);
    }

    /// <summary>Makes the data of the document again with the fields and sources in force (or in those of another schema).</summary>
    public async Task RenormalizeAsync(InvoiceDocument doc, long? schemaId, CancellationToken ct = default)
    {
        using var turn = await TurnAsync(doc, ct);
        var extraction = await db.InvoiceExtraction.FirstOrDefaultAsync(e => e.Id == doc.CurrentExtractionId, ct) ?? throw new InvoiceException("Der Beleg wurde noch nicht ausgelesen.");
        await RefreshAsync(doc, extraction, "Neu normalisiert", schemaId, ct);
        await EventAsync(doc, "Neu normalisiert", "Die Daten wurden mit den aktuellen Feldern neu erzeugt.", ct);
    }

    /// <summary>Waits until nobody else changes this document (<see cref="DocumentTurns"/>) and takes over what was written meanwhile.</summary>
    private async Task<IDisposable> TurnAsync(InvoiceDocument doc, CancellationToken ct)
    {
        var turn = await DocumentTurns.TakeAsync(doc.Id, ct);
        try
        {
            await db.Entry(doc).ReloadAsync(ct);
            return turn;
        }
        catch
        {
            turn.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Brings a document up to date after the fields or their sources changed. What was made of the invoice itself (the XRechnung, the PDF view) does not depend on them and stays what it is: current.
    /// </summary>
    public async Task UpdateAsync(long id, CancellationToken ct = default)
    {
        if (await db.Invoice.FirstOrDefaultAsync(i => i.Id == id, ct) is not { } doc)
        {
            return;
        }

        using var turn = await TurnAsync(doc, ct);
        if (doc.CurrentExtractionId is not { } extractionId || doc.ProcessingStatus is ProcessingStatus.Queued or ProcessingStatus.Processing)
        {
            return;
        }

        var extraction = await db.InvoiceExtraction.FirstAsync(e => e.Id == extractionId, ct);
        await RefreshAsync(doc, extraction, "Felder geändert", null, ct, withOutputs: false);
        await EventAsync(doc, "Felder geändert", "Die Daten wurden an die geänderten Felder angepasst.", ct);
    }

    /// <summary>
    /// The state of the rules a validation is made with. The last number counts the changes of our own checks: raise it when a change gives other results for the same invoice, and the
    /// documents that are there are validated again (<see cref="RulesUpdateWorker"/>).
    /// </summary>
    public const string Rules = $"EN {OfficialRules.En16931Version}, XRechnung {OfficialRules.XRechnungVersion}, Peppol {OfficialRules.PeppolVersion}, 1";

    /// <summary>Validates a document as it is with the present rules. Says whether the result is another one. A confirmation stays: it was given for the rules of its time.</summary>
    public async Task<bool> ValidateAgainAsync(long id, CancellationToken ct = default)
    {
        if (await db.Invoice.FirstOrDefaultAsync(i => i.Id == id, ct) is not { } doc)
        {
            return false;
        }

        using var turn = await TurnAsync(doc, ct);
        if (doc.CurrentExtractionId is not { } extractionId || doc.ProcessingStatus != ProcessingStatus.Processed)
        {
            return false;
        }

        var before = doc.ValidationStatus;
        var extraction = await db.InvoiceExtraction.FirstAsync(e => e.Id == extractionId, ct);
        await ValidateAsync(doc, extraction, await db.InvoiceRevision.FirstOrDefaultAsync(r => r.Id == doc.CurrentRevisionId, ct), ct);
        if (doc.ValidationStatus == before)
        {
            return false;
        }

        await EventAsync(doc, "Neu geprüft", $"Mit den heutigen Regeln: {ValidationLabel(doc.ValidationStatus)}, vorher {ValidationLabel(before)}.", ct);
        return true;
    }

    /// <summary>Makes the data, the validation and what is made from them again. The caller has the turn of the document (<see cref="TurnAsync"/>).</summary>
    private async Task RefreshAsync(InvoiceDocument doc, InvoiceExtraction extraction, string reason, long? schemaId, CancellationToken ct, bool withOutputs = true)
    {
        var (errors, status, contradictions) = (doc.ErrorCount, doc.ValidationStatus, await ContradictionsAsync());
        var revision = await NormalizeAsync(doc, extraction, reason, schemaId, ct);
        await ValidateAsync(doc, extraction, revision, ct);
        if (doc.ReviewedDate is not null && (doc.ErrorCount > errors || (doc.ValidationStatus == ValidationStatus.Invalid && status != ValidationStatus.Invalid) || await ContradictionsAsync() > contradictions))
        {
            // Someone checked it, but not what is wrong now: it is something to do again.
            (doc.ReviewedDate, doc.ReviewedUserId) = (null, null);
            await db.SaveChangesAsync(ct);
        }

        if (withOutputs)
        {
            // The readable view shows the values of the invoice, so it is made again when one of them changed: a link never offers the one of an earlier state.
            await MakeOutputsAsync(doc, ct);
        }

        // A document whose processing had stopped after the reading is processed now. One that could not be read at all stays what it is, whatever a person typed.
        if (doc.ProcessingStatus == ProcessingStatus.Failed && extraction.Method != nameof(ExtractionMethod.None))
        {
            doc.ProcessingStatus = ProcessingStatus.Processed;
            doc.ProcessingError = null;
            doc.ProcessedDate = clock.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
        }

        // Only asked of a document somebody has confirmed.
        async Task<int> ContradictionsAsync() => doc.ReviewedDate is not null && await db.InvoiceValidation.Where(v => v.Id == doc.CurrentValidationId).Select(v => v.ReportJson).FirstOrDefaultAsync(ct) is { } json
            ? CoreJson.Deserialize<ValidationReport>(json).Findings.Count(SemanticValidator.NeedsAPerson) : 0;
    }

    public async Task MarkReviewedAsync(InvoiceDocument doc, CancellationToken ct = default)
    {
        doc.ReviewedDate = clock.GetUtcNow().UtcDateTime;
        doc.ReviewedUserId = user.UserId;
        doc.NeedsReview = doc.ErrorCount > 0;
        await db.SaveChangesAsync(ct);
        await EventAsync(doc, Confirmed, doc.ErrorCount > 0 ? $"Mit {(doc.ErrorCount == 1 ? "1 offenen Fehler" : $"{doc.ErrorCount} offenen Fehlern")}." : "Die Werte stimmen mit dem Original überein.", ct);
        if (!doc.XRechnungReady)
        {
            completions.Add(doc); // doubtful values kept it from being completed; the person goes on with the next one meanwhile
        }
    }

    /// <summary>
    /// Takes the document out of the lists. Its rows and files stay (soft delete): the original is never destroyed by the application.
    /// </summary>
    public async Task DeleteAsync(InvoiceDocument doc, CancellationToken ct = default)
    {
        db.Invoice.Remove(doc);
        await PassOnDoublesAsync(doc, ct);
        await db.SaveChangesAsync(ct);
        previews.Remove(doc.Id);
        await EventAsync(doc, "Gelöscht", "Der Beleg wurde aus den Listen entfernt; Original und Verlauf bleiben gespeichert.", ct);
    }

    // ------------------------------------------------------------------------------------------------------------ reading

    /// <summary>The document with everything about it; with <paramref name="revisionNumber"/> the data are those of an earlier revision instead of the current ones.</summary>
    public async Task<InvoiceContext?> LoadAsync(long id, CancellationToken ct = default, int? revisionNumber = null)
    {
        var doc = await db.Invoice.Include(i => i.OriginalFile).Include(i => i.EmbeddedXmlFile).FirstOrDefaultAsync(i => i.Id == id, ct);
        if (doc is null)
        {
            return null;
        }

        var extraction = doc.CurrentExtractionId is { } e ? await db.InvoiceExtraction.AsNoTracking().FirstOrDefaultAsync(x => x.Id == e, ct) : null;
        var revision = revisionNumber is { } number ? await db.InvoiceRevision.AsNoTracking().FirstOrDefaultAsync(x => x.InvoiceId == id && x.Number == number, ct)
            : doc.CurrentRevisionId is { } r ? await db.InvoiceRevision.AsNoTracking().FirstOrDefaultAsync(x => x.Id == r, ct) : null;
        var validation = doc.CurrentValidationId is { } v ? await db.InvoiceValidation.AsNoTracking().FirstOrDefaultAsync(x => x.Id == v, ct) : null;
        var corrections = await db.InvoiceCorrection.AsNoTracking().Where(c => c.InvoiceId == id).OrderBy(c => c.Id).ToListAsync(ct);
        var generated = await db.GeneratedFile.AsNoTracking().Include(f => f.StoredFile).Where(f => f.InvoiceId == id).OrderByDescending(f => f.Id).ToListAsync(ct);
        var current = await GeneratedFiles.Current(db).Where(f => f.InvoiceId == id).Select(f => f.Id).ToListAsync(ct);
        var schemaVersion = revision is null ? null : await db.TargetSchemaVersion.AsNoTracking().FirstOrDefaultAsync(x => x.Id == revision.SchemaVersionId, ct);

        var parts = extraction is null ? null : InvoiceContext.Parse(extraction);
        var shell = new InvoiceContext { Doc = doc, Corrections = corrections };
        return new InvoiceContext
        {
            Doc = doc,
            Extraction = extraction,
            Format = parts?.Format,
            Raw = parts?.Raw ?? [],
            Extracted = parts?.Semantic ?? new SemanticDocument(),
            Corrected = parts is null ? new SemanticDocument() : InvoiceContext.Apply(parts.Semantic, shell.ActiveCorrections(CorrectionScope.Source)),
            Messages = parts?.Messages ?? [],
            Corrections = corrections,
            Revision = revision,
            Report = revision is null ? null : CoreJson.Deserialize<RevisionReport>(revision.ReportJson),
            Data = revision is null ? null : JsonNode.Parse(revision.DataJson) as JsonObject,
            Schema = schemaVersion is null ? null : DefinitionService.Definition(schemaVersion),
            Validation = validation,
            ValidationReport = validation is null ? null : CoreJson.Deserialize<ValidationReport>(validation.ReportJson),
            XRechnungMissing = validation is null ? [] : CoreJson.Deserialize<List<Finding>>(validation.XRechnungMissingJson),
            Files = generated,
            CurrentFiles = current.ToHashSet(),
        };
    }

    /// <summary>The states the data of a document had before, the newest first: each can still be opened (<see cref="LoadAsync"/> with its number).</summary>
    public Task<List<EarlierState>> EarlierStatesAsync(InvoiceDocument doc, CancellationToken ct = default)
        => db.InvoiceRevision.AsNoTracking().Where(r => r.InvoiceId == doc.Id && r.Id != doc.CurrentRevisionId).OrderByDescending(r => r.Number).Select(r => new EarlierState(r.Number, r.CreateDate, r.Reason)).ToListAsync(ct);

    /// <summary>
    /// The normalized data of a document in a schema and mapping that are not (yet) its own, without storing anything: for the preview of a draft and for
    /// exports into another schema.
    /// </summary>
    public static NormalizationResult NormalizeInMemory(InvoiceContext ctx, Core.Schemas.SchemaDefinition schema, MappingDefinition mapping, long schemaId, IReadOnlyList<Core.Schemas.KeyRename>? renames = null)
    {
        var parts = new ExtractionResultParts(ctx.Format ?? new DetectedFormat(), ctx.Raw, ctx.Extracted, ctx.Messages);
        return MappingEngine.Run(schema, mapping, BuildInput(ctx.Doc, parts, ctx.Corrected), ctx.ManualValues(schemaId, renames));
    }

    /// <summary>The value of a field of the normalized data by its address ("invoice.number", "lines[2].quantity").</summary>
    public static string? FieldText(JsonObject? data, string address)
    {
        if (data is null)
        {
            return null;
        }

        var dot = address.IndexOf('.', StringComparison.Ordinal);
        if (dot <= 0)
        {
            return null;
        }

        var group = address[..dot];
        var field = address[(dot + 1)..];
        var bracket = group.IndexOf('[', StringComparison.Ordinal);
        if (bracket > 0 && int.TryParse(group[(bracket + 1)..^1], out var index))
        {
            var array = data[group[..bracket]] as JsonArray;
            return array is not null && index >= 1 && index <= array.Count ? Core.Schemas.FieldValues.AsText(array[index - 1]?[field]) : null;
        }

        return Core.Schemas.FieldValues.AsText((data[group] as JsonObject)?[field]);
    }

    /// <param name="by">Who did it, when it was not the person whose request this is.</param>
    public async Task EventAsync(InvoiceDocument doc, string kind, string message, CancellationToken ct = default, string? by = null)
    {
        db.InvoiceEvent.Add(new InvoiceEvent { InvoiceId = doc.Id, OccurredDate = clock.GetUtcNow().UtcDateTime, Kind = kind, Message = message, UserName = by ?? user.Name ?? "System" });
        await db.SaveChangesAsync(ct);
    }

    public static string MethodLabel(ExtractionMethod m) => m switch
    {
        ExtractionMethod.Xml => "XML",
        ExtractionMethod.EmbeddedXml => "eingebettetes XML",
        ExtractionMethod.PdfText => "PDF-Text",
        ExtractionMethod.Ocr => "Texterkennung (OCR)",
        _ => "–",
    };

    public static string ValidationLabel(ValidationStatus s) => s switch
    {
        ValidationStatus.Valid => "gültig",
        ValidationStatus.Warnings => "gültig mit Hinweisen",
        ValidationStatus.Invalid => "ungültig",
        _ => "nicht geprüft",
    };
}
