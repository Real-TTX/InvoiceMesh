using System.Text.Json.Nodes;
using InvoiceMesh.Configuration;
using InvoiceMesh.Core;
using InvoiceMesh.Core.Extraction;
using InvoiceMesh.Core.Formats;
using InvoiceMesh.Core.Mapping;
using InvoiceMesh.Core.Schemas;
using InvoiceMesh.Core.Semantics;
using InvoiceMesh.Core.Validation;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services.Suppliers;

namespace InvoiceMesh.Services;

/// <summary>The specification table of this installation: the built-in identifiers plus those the administrator added.</summary>
public sealed class SpecificationProvider(ConfigStore config)
{
    /// <summary>The entries the administrator added.</summary>
    public IReadOnlyList<Specification> Custom => [.. config.Current.Formats.Custom.Where(c => !string.IsNullOrWhiteSpace(c.Identifier)).Select(c => c.ToSpecification())];

    public SpecificationRegistry Registry => new(Custom);
}

/// <summary>What the mapping wrote down, stored with a revision (with the names and numbers of the schema and the mapping it used).</summary>
public sealed class RevisionReport
{
    public string SchemaName { get; set; } = "";

    public int SchemaVersion { get; set; }

    public string MappingName { get; set; } = "";

    public int MappingVersion { get; set; }

    public long MappingSetId { get; set; }

    public long TargetSchemaId { get; set; }

    public List<FieldOutcome> Fields { get; set; } = [];

    public List<UnusedSource> Unused { get; set; } = [];

    public List<string> DefinitionProblems { get; set; } = [];

    /// <summary>The names of values set by hand whose field or item is not there any more: they are kept, but nothing uses them.</summary>
    public List<string> UnusedCorrections { get; set; } = [];

    public static RevisionReport Of(MappingReport report, TargetSchema schema, TargetSchemaVersion schemaVersion, MappingSet set, MappingSetVersion mappingVersion, List<string> unusedCorrections) => new()
    {
        SchemaName = schema.Name,
        SchemaVersion = schemaVersion.Number,
        TargetSchemaId = schema.Id,
        MappingName = set.Name,
        MappingVersion = mappingVersion.Number,
        MappingSetId = set.Id,
        Fields = report.Fields,
        Unused = report.Unused,
        DefinitionProblems = report.DefinitionProblems,
        UnusedCorrections = unusedCorrections,
    };
}

/// <summary>A state the data of a document had before: its number, when it was made and why.</summary>
public sealed record EarlierState(int Number, DateTime Date, string Reason);

/// <summary>
/// Everything about a document, read and deserialized once for a page: the document, its current extraction (the raw fields, the semantic model as it was
/// read and as it is after the corrections), the corrections, the current revision with its data and report, the current validation and the files.
/// </summary>
public sealed class InvoiceContext
{
    public required InvoiceDocument Doc { get; init; }

    public InvoiceExtraction? Extraction { get; init; }

    public DetectedFormat? Format { get; init; }

    public List<SourceField> Raw { get; init; } = [];

    public SemanticDocument Extracted { get; init; } = new();

    public SemanticDocument Corrected { get; init; } = new();

    /// <summary>The corrected document without the lines a person deleted: what the mapping, the outputs and the readable views are made of.</summary>
    public SemanticDocument Effective => Corrected.WithoutEmptyItems();

    public List<ExtractionMessage> Messages { get; init; } = [];

    public List<InvoiceCorrection> Corrections { get; init; } = [];

    public InvoiceRevision? Revision { get; init; }

    public RevisionReport? Report { get; init; }

    public JsonObject? Data { get; init; }

    public SchemaDefinition? Schema { get; init; }

    public InvoiceValidation? Validation { get; init; }

    public ValidationReport? ValidationReport { get; init; }

    public List<Finding> XRechnungMissing { get; init; } = [];

    /// <summary>What an XRechnung still needs, without the notes about what one could not carry.</summary>
    public IEnumerable<Finding> XRechnungProblems => XRechnungMissing.Except(XRechnungLosses);

    /// <summary>What an XRechnung could not carry, a note for each syntax that would not be complete.</summary>
    public IEnumerable<Finding> XRechnungLosses => XRechnungMissing.Where(f => f.RuleId == InvoiceService.LostRule(InvoiceSyntax.Ubl) || f.RuleId == InvoiceService.LostRule(InvoiceSyntax.Cii));

    /// <summary>What an XRechnung in this syntax could not carry, as a sentence; null when it has everything.</summary>
    public string? XRechnungLoss(InvoiceSyntax syntax) => XRechnungMissing.FirstOrDefault(f => f.RuleId == InvoiceService.LostRule(syntax))?.Message;

    public List<GeneratedFile> Files { get; init; } = [];

    /// <summary>The ids of those of <see cref="Files"/> that were made of the document as it is now (<see cref="GeneratedFiles.Current"/>).</summary>
    public IReadOnlySet<long> CurrentFiles { get; init; } = new HashSet<long>();

    public bool IsCurrent(GeneratedFile file) => CurrentFiles.Contains(file.Id);

    /// <summary>The corrections that count: the newest per value (or per field of an item), unless it was taken back.</summary>
    public IEnumerable<InvoiceCorrection> ActiveCorrections(CorrectionScope scope, long? schemaId = null)
        => Newest(Corrections.Where(c => c.Scope == scope && (scope == CorrectionScope.Source || c.TargetSchemaId == schemaId)));

    /// <summary>What was filled in because the invoice does not say it, as a sentence for whoever gets something that is made of it; null when nothing was.</summary>
    public string? FilledInNote()
        => ActiveCorrections(CorrectionScope.Source).Where(c => c.FilledFor is not null).Select(c => SemanticCatalog.LabelOfKey(SupplierTerms.TermOf(c.Key))).Distinct().ToList() is { Count: > 0 } filled
            ? $"InvoiceMesh hat ergänzt, was auf der Rechnung fehlt: {string.Join(", ", filled)}." : null;

    /// <summary>The corrections that count, of the document and of every field list: those that can be taken back.</summary>
    public IEnumerable<InvoiceCorrection> ActiveCorrections()
        => ActiveCorrections(CorrectionScope.Source).Concat(Corrections.Where(c => c.Scope == CorrectionScope.Target).GroupBy(c => c.TargetSchemaId).SelectMany(Newest));

    /// <summary>Those of the corrections of one document that count: the newest per value, unless it was taken back.</summary>
    public static IEnumerable<InvoiceCorrection> Newest(IEnumerable<InvoiceCorrection> corrections)
        => corrections.Where(c => !c.Ended).GroupBy(c => c.Subject, StringComparer.OrdinalIgnoreCase).Select(g => g.MaxBy(c => c.Id)!).Where(c => !c.Reverted);

    /// <summary>The value set by hand that a field of the current data shows; null when its value comes from the document.</summary>
    public InvoiceCorrection? CorrectionOf(FieldOutcome field)
    {
        var active = ActiveCorrections(CorrectionScope.Target, Report?.TargetSchemaId).ToLookup(c => c.Subject, StringComparer.OrdinalIgnoreCase);
        return active[ManualValue.SubjectOf(field.Address, field.Place)].FirstOrDefault() ?? active[field.Address].FirstOrDefault();
    }

    /// <summary>What was set by hand for the fields of a field list, under the names they have after <paramref name="renames"/>.</summary>
    public List<ManualValue> ManualValues(long schemaId, IReadOnlyList<KeyRename>? renames = null)
        => [.. ActiveCorrections(CorrectionScope.Target, schemaId).Select(c => new ManualValue(KeyRenames.Follow(renames ?? [], c.Key), c.Value, c.Place))];

    /// <summary>The normalized data of the loaded revision, in the order of the user's schema (null before the first normalization).</summary>
    public string? NormalizedJson() => Data is null ? null : (Schema is null ? Data : SchemaData.Ordered(Schema, Data)).ToJsonString(CoreJson.Indented);

    /// <summary>Whether <see cref="Revision"/> is one from before and not what counts now.</summary>
    public bool IsOldRevision => Revision is not null && Revision.Id != Doc.CurrentRevisionId;

    /// <summary>The extracted data: format, the semantic model as read and as corrected, the corrections, the messages and the raw fields (null before the reading).</summary>
    public string? ExtractedJson() => Extraction is null ? null : CoreJson.Serialize(new
    {
        format = Format,
        method = Extraction.Method,
        extracted = Extracted,
        corrected = Corrected,
        corrections = Corrections.Select(c => new { c.Scope, c.Key, c.Place, c.Value, c.PreviousValue, c.Reason, c.Reverted, filledIn = c.FilledFor is not null, c.UserName, c.CreateDate }),
        messages = Messages,
        rawFields = Raw,
    }, indented: true);

    /// <summary>The validation report: status, counts, whether an XRechnung can be made, the checks and the findings (null before the validation).</summary>
    public string? ReportJson() => ValidationReport is null || Validation is null ? null : CoreJson.Serialize(new
    {
        status = Validation.Status,
        ValidationReport.Errors,
        ValidationReport.Warnings,
        ValidationReport.Infos,
        xrechnungReady = Validation.XRechnungReady,
        xrechnungMissing = XRechnungMissing,
        checks = ValidationReport.Checks,
        findings = ValidationReport.Findings,
    }, indented: true);

    public static ExtractionResultParts Parse(InvoiceExtraction e) => new(
        CoreJson.Deserialize<DetectedFormat>(e.FormatJson),
        CoreJson.Deserialize<List<SourceField>>(e.SourceFieldsJson),
        CoreJson.Deserialize<SemanticDocument>(e.SemanticJson),
        CoreJson.Deserialize<List<ExtractionMessage>>(e.MessagesJson));

    /// <summary>The semantic model with the corrections of the source laid over it. A corrected value is certain: a person set it.</summary>
    public static SemanticDocument Apply(SemanticDocument extracted, IEnumerable<InvoiceCorrection> sourceCorrections)
    {
        var doc = extracted.Clone();
        foreach (var c in sourceCorrections)
        {
            doc.Put(c.Key, c.Value, Confidence.High, (c.FilledFor is null ? $"Korrektur von {c.UserName ?? "unbekannt"}" : "Ergänzt") + (string.IsNullOrWhiteSpace(c.Reason) ? "" : $": {c.Reason}"));
        }

        return doc;
    }
}

public sealed record ExtractionResultParts(DetectedFormat Format, List<SourceField> Raw, SemanticDocument Semantic, List<ExtractionMessage> Messages);
