using System.Linq.Expressions;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.UiKit;
using Microsoft.EntityFrameworkCore;

namespace InvoiceMesh.Services;

/// <summary>A list of fields for the overview: whether it is in force, whether a draft waits, how many fields it has and how many documents.</summary>
public sealed record SchemaRow(TargetSchema Schema, bool IsActive, bool HasDraft, int Fields, int Documents);

/// <summary>What the lists of the fields, of the sources per format and of the formats show.</summary>
public sealed class DefinitionLists(ImDbContext db)
{
    // ------------------------------------------------------------------------------------------------------------ fields

    /// <summary>A draft of the fields or of their sources: for the person who edits them it is the same one.</summary>
    private Expression<Func<TargetSchema, bool>> HasDraft
        => s => s.Versions.Any(v => v.State == VersionState.Draft) || db.MappingSetVersion.Any(v => v.State == VersionState.Draft && v.MappingSet!.TargetSchemaId == s.Id);

    public IQueryable<TargetSchema> Schemas() => db.TargetSchema.AsNoTracking().Include(s => s.Versions.Where(v => v.State != VersionState.Retired));

    public static IQueryable<TargetSchema> Search(IQueryable<TargetSchema> query, string text)
        => query.Where(s => EF.Functions.ILike(s.Name, Like.Contains(text)) || EF.Functions.ILike(s.Description ?? "", Like.Contains(text)));

    public IQueryable<TargetSchema> WithDraft(IQueryable<TargetSchema> query, bool draft)
    {
        var drafts = db.TargetSchema.Where(HasDraft).Select(s => s.Id);
        return draft ? query.Where(s => drafts.Contains(s.Id)) : query.Where(s => !drafts.Contains(s.Id));
    }

    public async Task<IReadOnlyList<SchemaRow>> RowsAsync(IReadOnlyList<TargetSchema> schemas, CancellationToken ct = default)
    {
        var ids = schemas.Select(s => s.Id).ToList();
        var drafts = await db.TargetSchema.Where(s => ids.Contains(s.Id)).Where(HasDraft).Select(s => s.Id).ToListAsync(ct);
        var documents = await db.Invoice.Where(i => i.SchemaVersionId != null).Join(db.TargetSchemaVersion, i => i.SchemaVersionId, v => v.Id, (i, v) => v.TargetSchemaId)
            .Where(id => ids.Contains(id)).GroupBy(id => id).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        return [.. schemas.Select(s => new SchemaRow(s, s.Versions.Any(v => v.State == VersionState.Active), drafts.Contains(s.Id), FieldCount(s), documents.GetValueOrDefault(s.Id)))];
    }

    private static int FieldCount(TargetSchema s)
        => (s.Versions.FirstOrDefault(v => v.State == VersionState.Draft) ?? s.Versions.FirstOrDefault(v => v.State == VersionState.Active)) is { } version ? DefinitionService.Definition(version).AllFields().Count() : 0;

    // ------------------------------------------------------------------------------------------------------------ sources for some formats

    /// <summary>The mappings that are for some formats only (or switched off); the one for every format belongs to the fields and is no entry of a list.</summary>
    public IQueryable<MappingSet> Variants() => db.MappingSet.AsNoTracking().Include(m => m.TargetSchema).Where(m => m.TargetSchema!.UpdateState != UpdateState.Deleted
        && (!m.IsEnabled || (m.Syntax ?? "") != "" || (m.Standard ?? "") != "" || (m.Profile ?? "") != "" || (m.FormatVersion ?? "") != ""));

    public static IQueryable<MappingSet> Search(IQueryable<MappingSet> query, string text)
        => query.Where(m => EF.Functions.ILike(m.Name, Like.Contains(text)) || EF.Functions.ILike(m.Standard ?? "", Like.Contains(text)) || EF.Functions.ILike(m.Profile ?? "", Like.Contains(text)));

    public Task<MappingSet?> MappingSetAsync(long id, CancellationToken ct = default) => db.MappingSet.AsNoTracking().Include(m => m.TargetSchema).FirstOrDefaultAsync(m => m.Id == id, ct);

    public Task<TargetSchema?> SchemaAsync(long id, CancellationToken ct = default) => db.TargetSchema.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct);

    /// <summary>Every list of fields by its name, the one for new documents first.</summary>
    public Task<List<TargetSchema>> NamesAsync(CancellationToken ct = default) => db.TargetSchema.AsNoTracking().OrderByDescending(s => s.IsDefault).ThenBy(s => s.Name).ToListAsync(ct);

    // ------------------------------------------------------------------------------------------------------------ formats

    /// <summary>How many documents came in each format, by the names that are stored with them.</summary>
    public async Task<IReadOnlyDictionary<(string Standard, string Profile, string Version), int>> FormatCountsAsync(CancellationToken ct = default)
        => (await db.Invoice.Where(i => i.Standard != null).GroupBy(i => new { i.Standard, i.Profile, i.FormatVersion }).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct))
            .ToDictionary(x => (x.Key.Standard!, x.Key.Profile ?? "", x.Key.FormatVersion ?? ""), x => x.Count);
}
