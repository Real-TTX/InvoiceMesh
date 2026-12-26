using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using InvoiceMesh.Core;
using InvoiceMesh.Core.Output;
using InvoiceMesh.Core.Schemas;
using InvoiceMesh.Core.Validation;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace InvoiceMesh.Services;

/// <summary>Which documents a person exports.</summary>
public enum ExportScope
{
    /// <summary>The ones ticked in the list of documents.</summary>
    Selected,

    /// <summary>Those processed or corrected since the last download with this profile, and those that were left out of it.</summary>
    New,

    /// <summary>Those nobody has to look at (any more).</summary>
    Done,

    /// <summary>Those a person should look at.</summary>
    Review,

    /// <summary>A span of invoice dates or days of receipt.</summary>
    Period,

    All,
}

/// <summary>The answer to "which documents": the scope and, for a period, its days.</summary>
/// <param name="WithDoubles">With the files that came in twice and that nobody has decided about; they are left out, so that no invoice is booked two times.</param>
public sealed record ExportChoice(ExportScope Scope, IReadOnlyList<long> Ids, DateOnly? From = null, DateOnly? To = null, bool ByReceipt = false, bool OnlyValid = true, bool WithDoubles = false);

/// <summary>A document that is not in the file, and why.</summary>
public sealed record SkippedDocument(long Id, string Name, string Reason);

/// <summary>The data of a document for an export and the revision they are of.</summary>
public sealed record CollectedRecord(ExportRecord Record, long? RevisionId);

public sealed record CollectedRecords(SchemaDefinition Schema, IReadOnlyList<CollectedRecord> Records, IReadOnlyList<SkippedDocument> Skipped);

/// <summary>The start of a file as a person sees it before the download: a table for CSV, text for JSON and XML.</summary>
public sealed record ExportPreview(int Documents, int Shown, ExportTable? Table, string? Text, IReadOnlyList<SkippedDocument> Skipped);

/// <summary>
/// Runs a configured export over documents: the normalized data in the export's schema (the stored revision when it was made with the versions in force,
/// otherwise normalized for the export without storing anything), written as JSON, CSV or XML by the options of the export.
/// </summary>
public sealed class ExportService(ImDbContext db, DefinitionService definitions, InvoiceService invoices, ActivityLogger log, TimeProvider clock)
{
    /// <summary>The most documents of one file: a person is told to choose fewer, a planned export takes the rest with its next run.</summary>
    public const int MaxDocuments = 5000;

    private const int PreviewDocuments = 10;

    private const int PreviewLines = 60;

    public sealed record ExportResult(byte[] Bytes, string ContentType, string FileName, int Count, IReadOnlyList<SkippedDocument> Skipped);

    public static ExportOptions Options(ExportProfile p) => CoreJson.Deserialize<ExportOptions>(p.OptionsJson);

    // ------------------------------------------------------------------------------------------------ the profiles

    public Task<List<ExportProfile>> ProfilesAsync(CancellationToken ct = default) => db.ExportProfile.AsNoTracking().OrderBy(p => p.Name).ToListAsync(ct);

    public IQueryable<ExportProfile> Profiles => db.ExportProfile.AsNoTracking().Include(e => e.TargetSchema);

    public Task<ExportProfile?> FindAsync(long id, CancellationToken ct = default) => Profiles.FirstOrDefaultAsync(p => p.Id == id, ct);

    /// <summary>The profile that was used last; without one the first of the list.</summary>
    public Task<ExportProfile?> LastUsedAsync(CancellationToken ct = default)
        => Profiles.OrderBy(p => p.LastExportDate == null).ThenByDescending(p => p.LastExportDate).ThenBy(p => p.Name).FirstOrDefaultAsync(ct);

    /// <summary>The planned exports that use a profile: it cannot be deleted while there are any.</summary>
    public Task<List<string>> PlansOfAsync(long profileId, CancellationToken ct = default) => db.ExportPlan.Where(p => p.ExportProfileId == profileId).OrderBy(p => p.Name).Select(p => p.Name).ToListAsync(ct);

    /// <summary>The fields a schema offers in its active version; null when it has none.</summary>
    public async Task<SchemaDefinition?> SchemaAsync(long schemaId, CancellationToken ct = default)
        => await definitions.ActiveSchemaVersionAsync(schemaId, ct) is { } version ? DefinitionService.Definition(version) : null;

    public async Task<ExportProfile> SaveAsync(long? id, string name, string? description, long schemaId, ExportOptions options, CancellationToken ct = default)
    {
        var profile = id is { } known
            ? await db.ExportProfile.FirstOrDefaultAsync(p => p.Id == known, ct) ?? throw new DefinitionException("Dieses Profil gibt es nicht mehr.")
            : db.ExportProfile.Add(new ExportProfile()).Entity;
        profile.Name = name.Trim();
        profile.Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        profile.TargetSchemaId = schemaId;
        profile.OptionsJson = CoreJson.Serialize(options);
        await db.SaveChangesAsync(ct);
        await log.LogAsync(id is null ? "Exportprofil angelegt" : "Exportprofil geändert", nameof(ExportProfile), profile.Id, profile.Name);
        return profile;
    }

    /// <summary>Deletes a profile. False when planned exports still use it.</summary>
    public async Task<bool> DeleteAsync(long id, CancellationToken ct = default)
    {
        if (await db.ExportPlan.AnyAsync(p => p.ExportProfileId == id, ct))
        {
            return false;
        }

        if (await db.ExportProfile.FirstOrDefaultAsync(p => p.Id == id, ct) is { } profile)
        {
            db.ExportProfile.Remove(profile);
            await db.SaveChangesAsync(ct);
            await log.LogAsync("Exportprofil gelöscht", nameof(ExportProfile), profile.Id, profile.Name);
        }

        return true;
    }

    // ------------------------------------------------------------------------------------------------ which documents

    /// <summary>The documents of a choice without those that are left out of the file.</summary>
    private IQueryable<InvoiceDocument> Query(ExportChoice choice, ExportProfile profile)
    {
        var query = Candidates(choice, profile);

        // What a person ticked is exported, whatever its state.
        if (choice.Scope == ExportScope.Selected)
        {
            return query;
        }

        if (!choice.WithDoubles && choice.Scope != ExportScope.Review)
        {
            query = query.Where(i => i.DuplicateOfId == null || i.ReviewedDate != null); // the same file came in twice: a person decides first which one counts
        }

        return choice.OnlyValid ? query.Where(i => i.ValidationStatus != ValidationStatus.Invalid) : query;
    }

    /// <summary>All documents of a choice, also those that will be left out: <see cref="RememberAsync"/> works out from them what the profile still owes.</summary>
    private IQueryable<InvoiceDocument> Candidates(ExportChoice choice, ExportProfile profile)
    {
        var query = db.Invoice.AsNoTracking().Where(i => i.ProcessingStatus == ProcessingStatus.Processed);
        switch (choice.Scope)
        {
            case ExportScope.Selected:
                return query.Where(i => choice.Ids.Contains(i.Id));
            case ExportScope.New when profile.LastExportDate is { } last:
                var owed = profile.LeftOutIds ?? [];
                // A double that was left out so far is new on the day a person confirms it. What was only filled in for the XRechnung makes no old invoice new: it was exported long ago.
                query = query.Where(i => i.ProcessedDate > last || (i.DuplicateOfId != null && i.ReviewedDate > last) || owed.Contains(i.Id)
                    || db.InvoiceCorrection.Any(c => c.InvoiceId == i.Id && c.CreateDate > last && !(c.FilledFor != null && c.UserName == InvoiceService.ByItself)));
                break;
            case ExportScope.Done:
                query = query.Where(DocumentViews.Done);
                break;
            case ExportScope.Review:
                query = query.Where(DocumentViews.Review);
                break;
            case ExportScope.Period when choice.ByReceipt:
                if (choice.From is { } from)
                {
                    var start = Fmt.UtcFromLocal(from.ToDateTime(TimeOnly.MinValue));
                    query = query.Where(i => i.ReceivedDate >= start);
                }

                if (choice.To is { } to)
                {
                    var end = Fmt.UtcFromLocal(to.AddDays(1).ToDateTime(TimeOnly.MinValue));
                    query = query.Where(i => i.ReceivedDate < end);
                }

                break;
            case ExportScope.Period:
                query = choice.From is { } first ? query.Where(i => i.InvoiceDate >= first) : query;
                query = choice.To is { } until ? query.Where(i => i.InvoiceDate <= until) : query;
                break;
        }

        return query;
    }

    public Task<int> CountAsync(ExportChoice choice, ExportProfile profile, CancellationToken ct = default) => Query(choice, profile).CountAsync(ct);

    /// <summary>The ids of the documents of a choice, the newest first.</summary>
    public Task<List<long>> SelectAsync(ExportChoice choice, ExportProfile profile, CancellationToken ct = default)
        => Query(choice, profile).OrderByDescending(i => i.ReceivedDate).ThenByDescending(i => i.Id).Select(i => i.Id).ToListAsync(ct);

    // ------------------------------------------------------------------------------------------------ the data

    /// <summary>The data of documents in the active version of a schema, in the order of the ids.</summary>
    public async Task<CollectedRecords> CollectAsync(long schemaId, IReadOnlyList<long> ids, CancellationToken ct = default)
    {
        var version = await definitions.ActiveSchemaVersionAsync(schemaId, ct) ?? throw new DefinitionException("Die Felder dieses Exports sind nicht aktiv. Öffne sie und aktiviere sie.");
        var schema = DefinitionService.Definition(version);
        var outdated = (await new OutdatedDocuments(db).IdsAsync(schemaId, ct: ct)).ToHashSet();
        var records = new List<CollectedRecord>(ids.Count);
        var skipped = new List<SkippedDocument>();
        foreach (var chunk in ids.Chunk(200))
        {
            var docs = await db.Invoice.AsNoTracking().Where(i => chunk.Contains(i.Id)).Select(i => new { i.Id, i.InvoiceNumber, i.FileName, i.CurrentRevisionId }).ToDictionaryAsync(i => i.Id, ct);
            var current = docs.Values.Select(d => d.CurrentRevisionId).ToList();
            var ready = await db.InvoiceRevision.AsNoTracking().Where(r => current.Contains(r.Id) && r.SchemaVersionId == version.Id).Select(r => new { r.InvoiceId, r.DataJson }).ToDictionaryAsync(r => r.InvoiceId, r => r.DataJson, ct);
            foreach (var id in chunk)
            {
                if (!docs.TryGetValue(id, out var doc))
                {
                    continue;
                }

                if (!outdated.Contains(id) && ready.TryGetValue(id, out var json) && JsonNode.Parse(json) is JsonObject data)
                {
                    records.Add(new CollectedRecord(new ExportRecord(id, doc.InvoiceNumber, data), doc.CurrentRevisionId));
                    continue;
                }

                // Another schema, or fields or sources that changed a moment ago (DefinitionUpdateWorker is still at it): made for this export, nothing is stored.
                var name = doc.InvoiceNumber ?? doc.FileName;
                var ctx = await invoices.LoadAsync(id, ct);
                if (ctx?.Extraction is null || ctx.Format is null)
                {
                    skipped.Add(new SkippedDocument(id, name, "nicht ausgelesen"));
                }
                else if (await definitions.SelectMappingAsync(schemaId, ctx.Format, ct) is not { } mapping)
                {
                    skipped.Add(new SkippedDocument(id, name, "für sein Format ist nicht festgelegt, woher die Werte kommen"));
                }
                else
                {
                    var made = InvoiceService.NormalizeInMemory(ctx, schema, DefinitionService.Definition(mapping.Version), schemaId).Data;
                    records.Add(new CollectedRecord(new ExportRecord(id, doc.InvoiceNumber, made), doc.CurrentRevisionId));
                }
            }
        }

        return new CollectedRecords(schema, records, skipped);
    }

    // ------------------------------------------------------------------------------------------------ the file

    /// <summary>The name of the profile and the moment, to the second. Where a file is written, one that has this name already is kept as well (FreeName).</summary>
    public string FileName(ExportProfile profile, string extension)
        => Storage.FileStoreService.SafeFileName($"{profile.Name.Replace(' ', '-')}-{Fmt.Local(clock.GetUtcNow().UtcDateTime).ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}.{extension}");

    public async Task<ExportResult> RunAsync(ExportProfile profile, IReadOnlyList<long> invoiceIds, CancellationToken ct = default)
    {
        var data = await CollectAsync(profile.TargetSchemaId, invoiceIds, ct);
        var (bytes, type, extension) = Exporter.Write([.. data.Records.Select(r => r.Record)], data.Schema, Options(profile));
        return new ExportResult(bytes, type, FileName(profile, extension), data.Records.Count, data.Skipped);
    }

    /// <summary>The file a person downloads. What the profile exported last is remembered when the choice was "new" or "all": the next "new" starts there.</summary>
    public async Task<ExportResult> DownloadAsync(ExportProfile profile, ExportChoice choice, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var ids = await SelectAsync(choice, profile, ct);
        if (ids.Count == 0)
        {
            throw new DefinitionException("Dazu gibt es keine Belege.");
        }

        if (ids.Count > MaxDocuments)
        {
            throw new DefinitionException($"Das sind {Fmt.Integer(ids.Count)} Belege. Mehr als {Fmt.Integer(MaxDocuments)} gehen nicht in eine Datei: Wähle einen kürzeren Zeitraum.");
        }

        var result = await RunAsync(profile, ids, ct);
        await RememberAsync(profile, choice, ids, result, now, ct);

        await log.LogAsync("Export heruntergeladen", nameof(ExportProfile), profile.Id, $"{profile.Name}: {UiKit.Ui.CountNoun(result.Count, "Belege")}{(result.Skipped.Count > 0 ? $", {result.Skipped.Count} ausgelassen" : "")}");
        return result;
    }

    /// <summary>
    /// Writes down where the next "new" starts, and which documents are still owed: those of the choice that are not in the file, whatever the reason. A download of single documents or of a
    /// period moves nothing, but what it holds is not owed any more.
    /// </summary>
    private async Task RememberAsync(ExportProfile profile, ExportChoice choice, IReadOnlyList<long> ids, ExportResult result, DateTime now, CancellationToken ct)
    {
        var exported = ids.Except(result.Skipped.Select(s => s.Id)).ToHashSet();
        var moves = choice.Scope is ExportScope.New or ExportScope.All;
        List<long> owed = moves
            ? [.. (await Candidates(choice, profile).Where(i => i.ProcessedDate <= now).Select(i => i.Id).ToListAsync(ct)).Where(id => !exported.Contains(id)).Order()]
            : [.. (profile.LeftOutIds ?? []).Where(id => !exported.Contains(id))];
        var last = moves ? now : profile.LastExportDate;
        await db.ExportProfile.Where(p => p.Id == profile.Id).ExecuteUpdateAsync(s => s.SetProperty(p => p.LastExportDate, last).SetProperty(p => p.LeftOutIds, owed), ct);
    }

    /// <summary>The first rows of the file these documents would make with these options.</summary>
    public async Task<ExportPreview> PreviewAsync(long schemaId, ExportOptions options, IReadOnlyList<long> ids, CancellationToken ct = default)
    {
        var data = await CollectAsync(schemaId, [.. ids.Take(PreviewDocuments)], ct);
        IReadOnlyList<ExportRecord> records = [.. data.Records.Select(r => r.Record)];
        if (options.Format == ExportFormat.Csv)
        {
            return new ExportPreview(ids.Count, records.Count, Exporter.Table(records, data.Schema, options, PreviewDocuments), null, data.Skipped);
        }

        var lines = Encoding.UTF8.GetString(Exporter.Write([.. records.Take(2)], data.Schema, options).Bytes).Split('\n');
        var text = string.Join('\n', lines.Take(PreviewLines).Select(l => l.Length > 400 ? l[..400] + " …" : l.TrimEnd('\r'))) + (lines.Length > PreviewLines ? "\n…" : "");
        return new ExportPreview(ids.Count, Math.Min(2, records.Count), null, text, data.Skipped);
    }

    /// <summary>The newest documents that have data: what the preview of a profile shows.</summary>
    public Task<List<long>> NewestAsync(int take, CancellationToken ct = default)
        => db.Invoice.AsNoTracking().Where(i => i.ProcessingStatus == ProcessingStatus.Processed).OrderByDescending(i => i.ReceivedDate).Select(i => i.Id).Take(take).ToListAsync(ct);
}
