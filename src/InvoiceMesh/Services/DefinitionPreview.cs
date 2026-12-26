using InvoiceMesh.Core.Formats;
using InvoiceMesh.Core.Mapping;
using InvoiceMesh.Core.Schemas;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace InvoiceMesh.Services;

/// <summary>A document the fields can be tried with.</summary>
public sealed record SampleChoice(long Id, string Title, string Hint);

/// <summary>A document in the state in force and in the state of the draft.</summary>
public sealed record DraftResult(NormalizationResult? Before, NormalizationResult After, MappingWork Mapping, List<ValueChange> Changes);

/// <summary>What the draft does to one field, over all documents that were looked at, with one of them as an example.</summary>
public sealed record ImpactField(string Group, string Field, int Documents, bool IsWorse, string? Before, string? After, long InvoiceId, string Invoice);

/// <summary>An export and the groups it would lose.</summary>
public sealed record ExportLoss(long Id, string Name, IReadOnlyList<string> Groups);

/// <summary>What activating the draft would do to the documents there are.</summary>
public sealed record DraftImpact(int Total, int Checked, int Changed, int Worse, IReadOnlyList<ImpactField> Fields);

/// <summary>
/// Tries the fields and their sources on real documents without storing anything. It runs the same engine as the processing: what is shown here is what a document will get.
/// </summary>
public sealed class DefinitionPreview(ImDbContext db, InvoiceService invoices)
{
    /// <summary>So many of the newest documents are looked at before the draft is activated: enough to see what changes, and still an answer at once.</summary>
    public const int ImpactLimit = 100;

    /// <summary>The exports the draft takes something from, with the names of the groups: "Buchhaltung" and "Positionen".</summary>
    public async Task<List<ExportLoss>> ExportsAsync(SchemaWork work, CancellationToken ct = default)
        => work.ActiveDefinition is not { } active ? [] : [.. (await db.ExportProfile.AsNoTracking().Where(p => p.TargetSchemaId == work.Schema.Id).OrderBy(p => p.Name).ToListAsync(ct))
            .Select(p => new ExportLoss(p.Id, p.Name, [.. ExportService.Options(p).Losing(active, work.Definition, work.Renames).Select(g => g.Label)]))
            .Where(l => l.Groups.Count > 0)];

    private IQueryable<InvoiceDocument> Readable => db.Invoice.AsNoTracking().Where(i => i.CurrentExtractionId != null && i.CurrentRevisionId != null);

    /// <summary>The newest documents to choose from; for a mapping of some formats only documents it is for.</summary>
    public async Task<List<SampleChoice>> SamplesAsync(MappingSet? set = null, CancellationToken ct = default)
        => [.. (await NewestAsync(set, ct)).Take(100).Select(i => new SampleChoice(i.Id, i.InvoiceNumber ?? i.FileName, string.Join(" · ", new[] { i.SellerName, i.FormatCode }.Where(s => !string.IsNullOrWhiteSpace(s)))))];

    /// <summary>The document to try the fields with: the one that was chosen, otherwise the newest with the values of an invoice.</summary>
    public async Task<InvoiceContext?> SampleAsync(long? id, MappingSet? set = null, CancellationToken ct = default)
    {
        var chosen = id is null ? null : await Readable.FirstOrDefaultAsync(i => i.Id == id, ct);
        if (chosen is null || !Fits(set, chosen))
        {
            var newest = (await NewestAsync(set, ct)).ToList();
            chosen = newest.Find(i => i.InvoiceNumber is not null) ?? newest.FirstOrDefault();
        }

        return chosen is null ? null : await invoices.LoadAsync(chosen.Id, ct);
    }

    private async Task<IEnumerable<InvoiceDocument>> NewestAsync(MappingSet? set, CancellationToken ct)
        => (await Readable.OrderByDescending(i => i.ReceivedDate).ThenByDescending(i => i.Id).Take(set is null ? 100 : 1000).ToListAsync(ct)).Where(i => Fits(set, i));

    private static bool Fits(MappingSet? set, InvoiceDocument doc) => set is null || DefinitionService.Fits(set, OutdatedDocuments.FormatOf(doc.Syntax, doc.Standard, doc.Profile, doc.FormatVersion));

    public static MappingInput InputOf(InvoiceContext ctx) => InvoiceService.BuildInput(ctx.Doc, new ExtractionResultParts(ctx.Format ?? new DetectedFormat(), ctx.Raw, ctx.Extracted, ctx.Messages), ctx.Corrected);

    /// <summary>The mapping a document of this format gets, of those that are worked on.</summary>
    public static MappingWork MappingFor(SchemaWork work, DetectedFormat? format, bool inForce = false)
        => DefinitionService.InOrder(work.Mappings.Where(m => m.Set.IsEnabled && (!inForce || m.ActiveDefinition is not null) && DefinitionService.Fits(m.Set, format ?? new DetectedFormat())).Select(m => m.Set)).FirstOrDefault() is { } set
            ? work.Mappings.First(m => m.Set == set) : work.Mapping;

    /// <summary>A document with the draft, and before that with what is in force.</summary>
    public static DraftResult Compare(SchemaWork work, InvoiceContext ctx)
    {
        var mapping = MappingFor(work, ctx.Format);
        var after = InvoiceService.NormalizeInMemory(ctx, work.Definition, mapping.Definition, work.Schema.Id, work.Renames);
        var before = work.ActiveDefinition is null ? null : InvoiceService.NormalizeInMemory(ctx, work.ActiveDefinition, MappingFor(work, ctx.Format, inForce: true).ActiveDefinition ?? new MappingDefinition(), work.Schema.Id);
        return new DraftResult(before, after, mapping, before is null ? [] : DataComparison.Changes(before.Report, after.Report, work.Renames));
    }

    /// <summary>What activating the draft would change in the newest documents that have these fields.</summary>
    public async Task<DraftImpact> ImpactAsync(SchemaWork work, CancellationToken ct = default)
    {
        var mine = Readable.Where(i => db.TargetSchemaVersion.Any(v => v.Id == i.SchemaVersionId && v.TargetSchemaId == work.Schema.Id));
        var total = await mine.CountAsync(ct);
        var documents = await mine.OrderByDescending(i => i.ReceivedDate).ThenByDescending(i => i.Id).Take(ImpactLimit).ToListAsync(ct);
        if (work.ActiveDefinition is null || documents.Count == 0)
        {
            return new DraftImpact(total, 0, 0, 0, []);
        }

        var found = new List<(ValueChange Change, InvoiceDocument Doc)>();
        foreach (var part in documents.Chunk(20))
        {
            var ids = part.Select(d => d.Id).ToList();
            var extractionIds = part.Select(d => d.CurrentExtractionId!.Value).ToList();
            var extractions = await db.InvoiceExtraction.AsNoTracking().Where(e => extractionIds.Contains(e.Id)).ToDictionaryAsync(e => e.InvoiceId, ct);
            var corrections = (await db.InvoiceCorrection.AsNoTracking().Where(c => ids.Contains(c.InvoiceId)).OrderBy(c => c.Id).ToListAsync(ct)).ToLookup(c => c.InvoiceId);
            foreach (var doc in part)
            {
                var parts = InvoiceContext.Parse(extractions[doc.Id]);
                var own = corrections[doc.Id].ToList();
                var ctx = new InvoiceContext
                {
                    Doc = doc, Format = parts.Format, Raw = parts.Raw, Extracted = parts.Semantic, Corrections = own,
                    Corrected = InvoiceContext.Apply(parts.Semantic, new InvoiceContext { Doc = doc, Corrections = own }.ActiveCorrections(CorrectionScope.Source)),
                };
                found.AddRange(Compare(work, ctx).Changes.Select(c => (c, doc)));
            }
        }

        // One line per field, whatever items of its list the changes are in.
        var fields = found.GroupBy(f => (f.Change.New ?? f.Change.Old)!.Target).Select(g =>
        {
            // The example is one where something gets lost, if there is one: that is what a person has to see.
            var (change, doc) = g.OrderByDescending(f => f.Change.IsWorse).First();
            var label = work.Definition.Find(g.Key)?.Group.Label ?? work.ActiveDefinition.Find(g.Key)?.Group.Label ?? change.Group;
            return new ImpactField(label, change.Field, g.Select(f => f.Doc.Id).Distinct().Count(), change.IsWorse, change.Before, change.After, doc.Id, doc.DisplayName);
        }).OrderByDescending(f => f.IsWorse).ThenByDescending(f => f.Documents).ToList();
        return new DraftImpact(total, documents.Count, found.Select(f => f.Doc.Id).Distinct().Count(), found.Where(f => f.Change.IsWorse).Select(f => f.Doc.Id).Distinct().Count(), fields);
    }
}
