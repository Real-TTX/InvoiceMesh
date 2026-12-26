using InvoiceMesh.Core.Mapping;
using InvoiceMesh.Core.Validation;

namespace InvoiceMesh.Data.Entities;

/// <summary>Where a document came from.</summary>
public enum InvoiceSource
{
    Upload,
    Demo,
    Api,
    Folder,
    Mail,
}

/// <summary>The state of the processing of a document, kept apart from the result of its validation (<see cref="ValidationStatus"/>).</summary>
public enum ProcessingStatus
{
    Queued,
    Processing,
    Processed,
    Failed,
}

/// <summary>
/// A document that came in. The original file (<see cref="OriginalFile"/>) never changes; everything that was made of it is kept beside it and can be
/// traced: the extractions (<see cref="InvoiceExtraction"/>), the corrections, the normalized revisions, the validations, the generated files and the events.
/// The columns of the list (number, date, parties, total) are a copy of the current state, for searching and sorting.
/// </summary>
public class InvoiceDocument : AuditedEntity, ISoftDeletable
{
    public string FileName { get; set; } = "";

    public string ContentType { get; set; } = "application/octet-stream";

    public long SizeBytes { get; set; }

    public string Sha256 { get; set; } = "";

    public long OriginalFileId { get; set; }

    public StoredFile? OriginalFile { get; set; }

    /// <summary>The XML of a hybrid PDF, stored next to the original as it was found inside.</summary>
    public long? EmbeddedXmlFileId { get; set; }

    public StoredFile? EmbeddedXmlFile { get; set; }

    public InvoiceSource Source { get; set; } = InvoiceSource.Upload;

    /// <summary>More about the way in: the sender and subject of a mail, the folder, the API key, the ZIP file it was in.</summary>
    public string? SourceDetail { get; set; }

    public DateTime ReceivedDate { get; set; }

    public ProcessingStatus ProcessingStatus { get; set; } = ProcessingStatus.Queued;

    public string? ProcessingError { get; set; }

    /// <summary>How often the processing was begun and not finished. It counts up when the document is taken and is set back at the end, so it only stays above zero when the program was cut off.</summary>
    public int ProcessingAttempts { get; set; }

    public DateTime? ProcessedDate { get; set; }

    public ValidationStatus ValidationStatus { get; set; } = ValidationStatus.NotValidated;

    public int ErrorCount { get; set; }

    public int WarningCount { get; set; }

    /// <summary>Values were guessed (not only read from a text), or the validation found errors: a person should look.</summary>
    public bool NeedsReview { get; set; }

    /// <summary>A person looked at it and confirmed the data (cleared by a new processing).</summary>
    public DateTime? ReviewedDate { get; set; }

    public long? ReviewedUserId { get; set; }

    /// <summary>
    /// The document that came in first with exactly the same file; null when there is none. Until a person has confirmed this one (<see cref="ReviewedDate"/>) it is open whether it is
    /// wanted at all: it belongs to what is to do and goes into no export that nobody ticked it for.
    /// </summary>
    public long? DuplicateOfId { get; set; }

    public bool XRechnungReady { get; set; }

    // ------------------------------------------------------------------------------------------- the format, as detected

    public string FileKind { get; set; } = "";

    public string? Syntax { get; set; }

    public string? Standard { get; set; }

    public string? Profile { get; set; }

    public string? FormatVersion { get; set; }

    /// <summary>"UBL", "CII", "PDF+CII", "PDF", "Scan", "Bild", "XML".</summary>
    public string FormatCode { get; set; } = "";

    public string? FormatSummary { get; set; }

    public string? Method { get; set; }

    // ------------------------------------------------------------------------------------------- a copy of the current data, for the list

    public string? InvoiceNumber { get; set; }

    public DateOnly? InvoiceDate { get; set; }

    public DateOnly? DueDate { get; set; }

    public string? SellerName { get; set; }

    public string? BuyerName { get; set; }

    public string? Currency { get; set; }

    public decimal? GrossTotal { get; set; }

    public string? TypeCode { get; set; }

    public long? CurrentExtractionId { get; set; }

    public long? CurrentRevisionId { get; set; }

    public long? CurrentValidationId { get; set; }

    /// <summary>The schema version of the current revision: OutdatedDocuments compares it with the version in force.</summary>
    public long? SchemaVersionId { get; set; }

    public long? MappingVersionId { get; set; }

    public string? Note { get; set; }

    public UpdateState UpdateState { get; set; } = UpdateState.Created;

    public string DisplayName => InvoiceNumber ?? FileName;
}

/// <summary>One run of the reader over the original: what it found (the format, the raw fields, the semantic model, the text), as JSON.</summary>
public class InvoiceExtraction : AuditedEntity
{
    public long InvoiceId { get; set; }

    public InvoiceDocument? Invoice { get; set; }

    public int Number { get; set; }

    public string Method { get; set; } = "";

    public string FormatJson { get; set; } = "{}";

    public string SourceFieldsJson { get; set; } = "[]";

    public string SemanticJson { get; set; } = "{}";

    public string MessagesJson { get; set; } = "[]";

    public string? Text { get; set; }

    /// <summary>Where the lines of <see cref="Text"/> stand on the pages of the original (a list of <see cref="Core.Extraction.TextLineBox"/>).</summary>
    public string LayoutJson { get; set; } = "[]";

    public double? OcrConfidence { get; set; }

    public string? OcrEngine { get; set; }

    public int DurationMs { get; set; }
}

public enum CorrectionScope
{
    /// <summary>A business term of the semantic model ("BT-1", "BG-25[2]/BT-129"): affects the normalized data, the validation and the XRechnung.</summary>
    Source,

    /// <summary>A field of a user's schema ("seller.costCenter", "lines[2].account"): affects only the normalized data of that schema.</summary>
    Target,
}

/// <summary>
/// A manual correction. It never changes the extraction: it is laid over it when the data are normalized, so the original value, the corrected value,
/// who and why stay visible. The newest correction of a key counts; <see cref="Reverted"/> takes a correction back.
/// </summary>
public class InvoiceCorrection : AuditedEntity
{
    public long InvoiceId { get; set; }

    public InvoiceDocument? Invoice { get; set; }

    public CorrectionScope Scope { get; set; }

    /// <summary>For <see cref="CorrectionScope.Target"/>: the schema the field belongs to.</summary>
    public long? TargetSchemaId { get; set; }

    public string Key { get; set; } = "";

    /// <summary>
    /// For a field of a list of the schema: the item of the document the value was set for ("BG-25[2]", see <see cref="ManualValue"/>). The number in <see cref="Key"/> is the one the entry had then.
    /// </summary>
    public string? Place { get; set; }

    public string? Value { get; set; }

    public string? PreviousValue { get; set; }

    public string? Reason { get; set; }

    public bool Reverted { get; set; }

    /// <summary>What a person did in one go has one id (every value of a deleted line): it is shown and taken back as one thing.</summary>
    public Guid? ActionId { get; set; }

    /// <summary>
    /// The field it was set for was deleted: it is only history. It does not even stand in the way of another field that has the same technical name now, as one that was taken back would.
    /// </summary>
    public bool Ended { get; set; }

    /// <summary>
    /// Set when no person entered the value but InvoiceMesh filled it in for an XRechnung: the supplier and the buyer it was remembered for (<see cref="Services.Suppliers.InvoiceParties.Pair"/>).
    /// Such values are only there as long as they complete the invoice. On one that was taken back it says that no person decided it; without it the value stays empty.
    /// </summary>
    public string? FilledFor { get; set; }

    /// <summary>The document a person entered the remembered value at. When it is put right there, this one follows.</summary>
    public long? FilledFromId { get; set; }

    public string? UserName { get; set; }

    /// <summary>What it is about: of the corrections of a document with the same subject the newest counts.</summary>
    public string Subject => ManualValue.SubjectOf(Key, Place);
}

/// <summary>The normalized data of a document in one schema version, made by one mapping version: never changed, a new one is made instead.</summary>
public class InvoiceRevision : AuditedEntity
{
    public long InvoiceId { get; set; }

    public InvoiceDocument? Invoice { get; set; }

    public int Number { get; set; }

    public long ExtractionId { get; set; }

    public long SchemaVersionId { get; set; }

    public TargetSchemaVersion? SchemaVersion { get; set; }

    public long MappingVersionId { get; set; }

    public MappingSetVersion? MappingVersion { get; set; }

    /// <summary>Why it was made: "Verarbeitung", "Korrektur", "Neu normalisiert".</summary>
    public string Reason { get; set; } = "";

    public string DataJson { get; set; } = "{}";

    public string ReportJson { get; set; } = "{}";

    public int CorrectionCount { get; set; }
}

/// <summary>One validation of a document: the findings and the checks that ran, as JSON, and the counts.</summary>
public class InvoiceValidation : AuditedEntity
{
    public long InvoiceId { get; set; }

    public InvoiceDocument? Invoice { get; set; }

    public long? RevisionId { get; set; }

    public long ExtractionId { get; set; }

    public ValidationStatus Status { get; set; }

    public int Errors { get; set; }

    public int Warnings { get; set; }

    public int Infos { get; set; }

    public string ReportJson { get; set; } = "{}";

    public bool XRechnungReady { get; set; }

    public string XRechnungMissingJson { get; set; } = "[]";

    /// <summary>The state of the rules it was made with (<c>InvoiceService.Rules</c>); null for those of versions that did not say it.</summary>
    public string? Rules { get; set; }
}

public enum GeneratedKind
{
    XRechnungUbl,
    XRechnungCii,
    Pdf,
    ValidationReportPdf,
    Json,
}

/// <summary>A file InvoiceMesh made of a document. Kept with what it was made from, so that it can be traced.</summary>
public class GeneratedFile : AuditedEntity
{
    public long InvoiceId { get; set; }

    public InvoiceDocument? Invoice { get; set; }

    public GeneratedKind Kind { get; set; }

    public long StoredFileId { get; set; }

    public StoredFile? StoredFile { get; set; }

    public long? ExtractionId { get; set; }

    public long? RevisionId { get; set; }

    public long? ValidationId { get; set; }

    /// <summary>The newest correction there was when the file was made; null when there was none. With it <see cref="Services.GeneratedFiles"/> knows whether the document changed since.</summary>
    public long? CorrectionId { get; set; }

    /// <summary>A check of the file after it was made (an XRechnung read back and validated): "geprüft: 0 Fehler".</summary>
    public string? Check { get; set; }
}

/// <summary>The history of a document: received, processed, corrected, generated, shared.</summary>
public class InvoiceEvent : AuditedEntity
{
    public long InvoiceId { get; set; }

    public InvoiceDocument? Invoice { get; set; }

    public DateTime OccurredDate { get; set; }

    public string Kind { get; set; } = "";

    public string Message { get; set; } = "";

    public string? UserName { get; set; }
}
