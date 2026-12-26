using InvoiceMesh.Core;
using InvoiceMesh.Core.Mapping;
using InvoiceMesh.Core.Output;
using InvoiceMesh.Core.Schemas;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace InvoiceMesh.Services;

/// <summary>One mapping of a schema as it is worked on: the draft, or the active version in the names of the fields as they are now.</summary>
public sealed class MappingWork
{
    public required MappingSet Set { get; init; }

    public MappingSetVersion? Active { get; init; }

    public MappingSetVersion? Draft { get; init; }

    public required MappingDefinition Definition { get; init; }

    public MappingDefinition? ActiveDefinition { get; init; }
}

/// <summary>
/// A schema with its mappings as it is worked on. Fields and their sources belong together for the person who edits them, so they have one draft, one activation and one history,
/// although they are stored in versions of their own.
/// </summary>
public sealed class SchemaWork
{
    public required TargetSchema Schema { get; init; }

    public TargetSchemaVersion? Active { get; init; }

    public TargetSchemaVersion? Draft { get; init; }

    public required SchemaDefinition Definition { get; init; }

    public SchemaDefinition? ActiveDefinition { get; init; }

    /// <summary>All mappings of the schema, the one for every format first.</summary>
    public required IReadOnlyList<MappingWork> Mappings { get; init; }

    /// <summary>The mapping that is looked at: the one that was asked for, otherwise the one for every format.</summary>
    public required MappingWork Mapping { get; init; }

    public bool IsVariant => Mappings.Count > 0 && Mapping != Mappings[0];

    public bool HasDraft => Draft is not null || Mappings.Any(m => m.Draft is not null);

    /// <summary>The technical names that changed since the active version.</summary>
    public IReadOnlyList<KeyRename> Renames => Draft is null ? [] : Definition.Renames;

    /// <summary>What the draft changes, in words. Before the first activation there is nothing to compare with.</summary>
    public List<DefinitionChange> Changes()
    {
        if (ActiveDefinition is null || !HasDraft)
        {
            return [];
        }

        var changes = Mappings.Count == 0 ? [] : DefinitionDiff.Changes(new(ActiveDefinition, Mappings[0].ActiveDefinition ?? new()), new(Definition, Mappings[0].Definition), Renames);
        changes.AddRange(Mappings.Skip(1).Where(m => m.Draft is not null).Select(m => new DefinitionChange(ChangeKind.Changed, $"Eigene Quellen für „{m.Set.Name}“ geändert.")));
        return changes;
    }
}

/// <summary>What a change of a draft works on. A technical name is changed through <see cref="RenameField"/> and <see cref="RenameGroup"/>, so that everything that uses it can follow.</summary>
public sealed class SchemaEdit(SchemaDefinition schema, MappingDefinition mapping)
{
    public SchemaDefinition Schema { get; } = schema;

    public MappingDefinition Mapping { get; private set; } = mapping;

    /// <summary>The names changed in this step.</summary>
    public List<KeyRename> Renames { get; private set; } = [];

    public void RenameField(SchemaGroup group, SchemaField field, string key)
    {
        var from = SchemaDefinition.Target(group.Key, field.Key);
        field.Key = key;
        Follow(from, SchemaDefinition.Target(group.Key, key));
    }

    public void RenameGroup(SchemaGroup group, string key)
    {
        var from = group.Key;
        foreach (var inner in Schema.ChildrenOf(group).ToList())
        {
            inner.Parent = key;
        }

        group.Key = key;
        Follow(from, key);
    }

    /// <summary>Takes a field into another group; what belonged to it follows. Only between groups that stand once: a value of a line is no value of the document.</summary>
    public void MoveField(SchemaGroup group, SchemaField field, SchemaGroup to)
    {
        var from = SchemaDefinition.Target(group.Key, field.Key);
        group.Fields.Remove(field);
        field.Key = KeyNames.From(field.Key, to.Fields.Select(f => f.Key));
        to.Fields.Add(field);
        Follow(from, SchemaDefinition.Target(to.Key, field.Key));
    }

    private void Follow(string from, string to)
    {
        List<KeyRename> step = [new() { From = from, To = to }];
        Mapping = Mapping.Follow(Schema, step);
        Renames = KeyRenames.Then(Renames, step);
    }
}

/// <summary>A state that was in force: the fields and all sources, as they were put in force together.</summary>
public sealed record DefinitionState(DateTime Date, string? By, string? Note, TargetSchemaVersion SchemaVersion, IReadOnlyDictionary<long, MappingSetVersion> Mappings, IReadOnlyList<DefinitionChange> Changes, bool IsCurrent);

/// <summary>What a file holds that carries a schema from one installation to another (or keeps it): the fields and where their values come from.</summary>
public sealed class SchemaFile
{
    public string InvoiceMesh { get; set; } = "schema";

    public string Name { get; set; } = "";

    public string? Description { get; set; }

    public SchemaDefinition? Schema { get; set; }

    public MappingDefinition? Mapping { get; set; }

    /// <summary>Reads such a file, or a file with only the groups of a schema or only the rules of a mapping, as older versions wrote them.</summary>
    public static SchemaFile Read(string text)
    {
        SchemaFile? file;
        try
        {
            // PostgreSQL keeps no such character, and no name has one.
            if (text.Contains('\0') || text.Contains("\\u0000", StringComparison.Ordinal))
            {
                throw new System.Text.Json.JsonException();
            }

            file = CoreJson.Deserialize<SchemaFile>(text);
            if (file.Schema is null && file.Mapping is null)
            {
                file.Schema = CoreJson.Deserialize<SchemaDefinition>(text);
                file.Mapping = CoreJson.Deserialize<MappingDefinition>(text);
                file.Schema = file.Schema.Groups is { Count: > 0 } ? file.Schema : null;
                file.Mapping = file.Mapping.Rules is { Count: > 0 } ? file.Mapping : null;
            }
        }
        catch (System.Text.Json.JsonException)
        {
            throw new DefinitionException("Das ist keine Datei mit Feldern von InvoiceMesh. Der Entwurf ist unverändert.");
        }

        if (file.Schema is null && file.Mapping is null)
        {
            throw new DefinitionException("In der Datei stehen keine Felder. Der Entwurf ist unverändert.");
        }

        file.Schema?.Repair();
        file.Mapping?.Repair();
        if (file.Schema?.Problems() is { Count: > 0 } problems)
        {
            throw new DefinitionException($"Die Datei passt nicht: {problems[0]} Der Entwurf ist unverändert.");
        }

        return file;
    }
}

/// <summary>How a mapping for some formats is set up: its name and what the documents must be.</summary>
public sealed record VariantInput(string Name, string? Syntax, string? Standard, string? Profile, string? FormatVersion, int Priority, bool IsEnabled);

/// <summary>
/// Changes the definitions of the user. Only a draft changes; it is made with the first change and goes away when it is the same as what is in force. Activating puts the fields and all
/// their sources in force in one transaction, and everything that names a field (corrections, exports) follows a new technical name in the same step.
/// </summary>
public sealed class DefinitionEditor(ImDbContext db, DefinitionService definitions, DefinitionUpdates updates, ICurrentUser user, TimeProvider clock)
{
    /// <summary>The name of the mapping every schema has: the one for every format no other mapping is for.</summary>
    public const string StandardName = "Alle Formate";

    // ------------------------------------------------------------------------------------------------------------ reading

    /// <summary>The schema as it is worked on; null when there is none with this id.</summary>
    public async Task<SchemaWork?> WorkAsync(long schemaId, long? mappingSetId = null, CancellationToken ct = default)
    {
        var schema = await db.TargetSchema.AsNoTracking().FirstOrDefaultAsync(s => s.Id == schemaId, ct);
        if (schema is null)
        {
            return null;
        }

        var versions = await db.TargetSchemaVersion.AsNoTracking().Where(v => v.TargetSchemaId == schemaId && v.State != VersionState.Retired).OrderByDescending(v => v.Number).ToListAsync(ct);
        var active = versions.FirstOrDefault(v => v.State == VersionState.Active);
        var draft = versions.FirstOrDefault(v => v.State == VersionState.Draft);
        var activeDefinition = active is null ? null : DefinitionService.Definition(active);
        var definition = draft is null ? activeDefinition ?? new SchemaDefinition() : DefinitionService.Definition(draft);

        var sets = await db.MappingSet.AsNoTracking().Where(m => m.TargetSchemaId == schemaId).ToListAsync(ct);
        var ids = sets.Select(m => m.Id).ToList();
        var mappingVersions = await db.MappingSetVersion.AsNoTracking().Where(v => ids.Contains(v.MappingSetId) && v.State != VersionState.Retired).OrderByDescending(v => v.Number).ToListAsync(ct);
        var mappings = new List<MappingWork>();
        foreach (var set in sets.Where(IsForAll).OrderByDescending(m => m.Priority).ThenBy(m => m.Id).Concat(DefinitionService.InOrder(sets.Where(m => !IsForAll(m)))))
        {
            var setActive = mappingVersions.FirstOrDefault(v => v.MappingSetId == set.Id && v.State == VersionState.Active);
            var setDraft = mappingVersions.FirstOrDefault(v => v.MappingSetId == set.Id && v.State == VersionState.Draft);
            var activeMapping = setActive is null ? null : DefinitionService.Definition(setActive);
            mappings.Add(new MappingWork
            {
                Set = set,
                Active = setActive,
                Draft = setDraft,
                ActiveDefinition = activeMapping,

                // A draft is always kept in the names of the draft of the fields; an active version still has the names that are in force.
                Definition = setDraft is not null ? DefinitionService.Definition(setDraft).Follow(definition, []) : (activeMapping ?? new MappingDefinition()).Follow(definition, draft is null ? [] : definition.Renames),
            });
        }

        var chosen = mappings.FirstOrDefault(m => m.Set.Id == mappingSetId) ?? mappings.FirstOrDefault()
                     ?? new MappingWork { Set = new MappingSet { Name = StandardName, TargetSchemaId = schemaId }, Definition = new MappingDefinition() };
        return new SchemaWork { Schema = schema, Active = active, Draft = draft, ActiveDefinition = activeDefinition, Definition = definition, Mappings = mappings, Mapping = chosen };
    }

    /// <summary>A mapping every format can get: it is on and asks for nothing.</summary>
    private static bool IsForAll(MappingSet m) => m.IsEnabled && m.Specificity == 0;

    // ------------------------------------------------------------------------------------------------------------ the draft

    /// <summary>
    /// Changes the draft of the fields and of one mapping (the one for every format, or <paramref name="mappingSetId"/>) in one step. What the mapping for every format gets, the mappings
    /// for some formats get too, as long as they had the same there.
    /// </summary>
    public async Task EditAsync(long schemaId, long? mappingSetId, Action<SchemaEdit> change, CancellationToken ct = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockAsync(schemaId, ct);
        var work = await WorkAsync(schemaId, mappingSetId, ct) ?? throw new DefinitionException("Diese Felder gibt es nicht mehr.");
        if (work.Mappings.Count == 0)
        {
            await AddStandardAsync(schemaId, null, null, ct);
            work = await WorkAsync(schemaId, null, ct) ?? throw new DefinitionException("Diese Felder gibt es nicht mehr.");
        }

        var edit = new SchemaEdit(work.Definition.Clone(), work.Mapping.Definition.Clone());
        change(edit);

        var schema = edit.Schema;
        schema.Renames = KeyRenames.KnownIn(work.ActiveDefinition, KeyRenames.Then(work.Renames, edit.Renames));
        await SaveSchemaDraftAsync(work, schema, ct);

        foreach (var mapping in work.Mappings)
        {
            var next = mapping == work.Mapping ? edit.Mapping.Follow(schema, []) : mapping.Definition.Follow(schema, edit.Renames);
            if (mapping != work.Mapping && !work.IsVariant)
            {
                Adopt(next, work.Mapping.Definition.Follow(schema, edit.Renames), edit.Mapping);
            }

            await SaveMappingDraftAsync(mapping, next, schema, ct);
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>Takes a change of the mapping for every format over, field by field, where this mapping had the same (or nothing) before.</summary>
    private static void Adopt(MappingDefinition mapping, MappingDefinition before, MappingDefinition after)
    {
        foreach (var target in before.Rules.Concat(after.Rules).Select(r => r.Target).Distinct(StringComparer.OrdinalIgnoreCase).ToList())
        {
            var (own, old, now) = (CoreJson.Serialize(mapping.RulesFor(target)), CoreJson.Serialize(before.RulesFor(target)), CoreJson.Serialize(after.RulesFor(target)));
            if (own == old && old != now)
            {
                mapping.SetRules(target, CoreJson.Deserialize<List<MappingRule>>(now));
            }
        }

        foreach (var group in before.Collections.Concat(after.Collections).Select(c => c.Group).Distinct(StringComparer.OrdinalIgnoreCase).ToList())
        {
            if (mapping.CollectionOf(group) == before.CollectionOf(group) && before.CollectionOf(group) != after.CollectionOf(group))
            {
                mapping.Collections.RemoveAll(c => string.Equals(c.Group, group, StringComparison.OrdinalIgnoreCase));
                if (after.CollectionOf(group) is { } source)
                {
                    mapping.Collections.Add(new CollectionBinding { Group = group, Source = source });
                }
            }
        }
    }

    private async Task SaveSchemaDraftAsync(SchemaWork work, SchemaDefinition schema, CancellationToken ct)
    {
        var draft = work.Draft is null ? null : await db.TargetSchemaVersion.FirstAsync(v => v.Id == work.Draft.Id, ct);
        if (work.ActiveDefinition is not null && schema.Renames.Count == 0 && Content(schema) == Content(work.ActiveDefinition))
        {
            if (draft is not null)
            {
                db.TargetSchemaVersion.Remove(draft);
            }

            return;
        }

        if (draft is null)
        {
            var number = await db.TargetSchemaVersion.Where(v => v.TargetSchemaId == work.Schema.Id).MaxAsync(v => (int?)v.Number, ct) ?? 0;
            draft = new TargetSchemaVersion { TargetSchemaId = work.Schema.Id, Number = number + 1, State = VersionState.Draft };
            db.TargetSchemaVersion.Add(draft);
        }

        draft.DefinitionJson = CoreJson.Serialize(schema);
    }

    private async Task SaveMappingDraftAsync(MappingWork mapping, MappingDefinition next, SchemaDefinition schema, CancellationToken ct)
    {
        var draft = mapping.Draft is null ? null : await db.MappingSetVersion.FirstAsync(v => v.Id == mapping.Draft.Id, ct);
        if (mapping.ActiveDefinition is not null && CoreJson.Serialize(next) == CoreJson.Serialize(mapping.ActiveDefinition.Follow(schema, schema.Renames)))
        {
            if (draft is not null)
            {
                db.MappingSetVersion.Remove(draft);
            }

            return;
        }

        draft ??= await NewMappingVersionAsync(mapping.Set.Id, VersionState.Draft, ct);
        draft.DefinitionJson = CoreJson.Serialize(next);
    }

    /// <summary>Throws the draft away. Fields that were never in force have nothing to go back to: they can only be deleted.</summary>
    public async Task DiscardAsync(long schemaId, CancellationToken ct = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockAsync(schemaId, ct);
        if (!await db.TargetSchemaVersion.AnyAsync(v => v.TargetSchemaId == schemaId && v.State == VersionState.Active, ct))
        {
            throw new DefinitionException("Diese Felder waren noch nie aktiv, es gibt keine Version davor.");
        }

        await RemoveDraftsAsync(schemaId, ct);
        await transaction.CommitAsync(ct);
    }

    private async Task RemoveDraftsAsync(long schemaId, CancellationToken ct)
    {
        await db.TargetSchemaVersion.Where(v => v.TargetSchemaId == schemaId && v.State == VersionState.Draft).ExecuteDeleteAsync(ct);
        await db.MappingSetVersion.Where(v => v.MappingSet!.TargetSchemaId == schemaId && v.State == VersionState.Draft).ExecuteDeleteAsync(ct);
    }

    // ------------------------------------------------------------------------------------------------------------ in force

    /// <summary>
    /// Puts the draft in force: the fields and the sources of every mapping, in one transaction. Rules of fields that are gone go with them, and what was set by hand for such a field ends;
    /// corrections and exports follow new technical names. The documents are brought up to date in the background afterwards. <paramref name="forNewDocuments"/>: new documents get these
    /// fields from now on.
    /// </summary>
    public async Task ActivateAsync(long schemaId, string? note, bool forNewDocuments = false, CancellationToken ct = default)
    {
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            await LockAsync(schemaId, ct);
            var work = await WorkAsync(schemaId, null, ct) ?? throw new DefinitionException("Diese Felder gibt es nicht mehr.");
            if (!work.HasDraft)
            {
                throw new DefinitionException("Es gibt keinen Entwurf, der aktiviert werden könnte.");
            }

            var problems = work.Definition.Problems();
            if (problems.Count > 0)
            {
                throw new DefinitionException(string.Join(" ", problems));
            }

            var now = clock.GetUtcNow().UtcDateTime;
            var text = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
            if (work.Draft is not null)
            {
                await db.TargetSchemaVersion.Where(v => v.TargetSchemaId == schemaId && v.State == VersionState.Active).ExecuteUpdateAsync(s => s.SetProperty(v => v.State, VersionState.Retired), ct);
                var version = await db.TargetSchemaVersion.FirstAsync(v => v.Id == work.Draft.Id, ct);
                (version.State, version.ActivatedDate, version.ActivatedBy, version.ChangeNote) = (VersionState.Active, now, user.Name, text);
            }

            foreach (var mapping in work.Mappings)
            {
                var json = CoreJson.Serialize(mapping.Definition);
                if (mapping.ActiveDefinition is not null && json == CoreJson.Serialize(mapping.ActiveDefinition))
                {
                    await db.MappingSetVersion.Where(v => v.MappingSetId == mapping.Set.Id && v.State == VersionState.Draft).ExecuteDeleteAsync(ct);
                    continue;
                }

                await db.MappingSetVersion.Where(v => v.MappingSetId == mapping.Set.Id && v.State == VersionState.Active).ExecuteUpdateAsync(s => s.SetProperty(v => v.State, VersionState.Retired), ct);
                var version = mapping.Draft is not null ? await db.MappingSetVersion.FirstAsync(v => v.Id == mapping.Draft.Id, ct) : await NewMappingVersionAsync(mapping.Set.Id, VersionState.Draft, ct);
                (version.State, version.ActivatedDate, version.ActivatedBy, version.ChangeNote, version.DefinitionJson) = (VersionState.Active, now, user.Name, text, json);
            }

            // Without a mapping for every format, a document of a format nobody thought of could not be processed at all.
            if (!work.Mappings.Any(m => IsForAll(m.Set)))
            {
                await AddStandardAsync(schemaId, work.Mappings.FirstOrDefault()?.Definition, now, ct);
            }

            await db.SaveChangesAsync(ct);
            await EndCorrectionsAsync(work, ct);
            if (work.Renames.Count > 0)
            {
                await FollowAsync(schemaId, work.Renames, ct);
            }

            if (forNewDocuments)
            {
                await SetDefaultAsync(schemaId, ct);
            }

            await transaction.CommitAsync(ct);
        }

        updates.Signal();
    }

    /// <summary>
    /// What a person set by hand for a field that is no longer there ends with it: another field that gets the same technical name has nothing to do with it. The corrections stay in the history
    /// of their documents, which also says when and by whom the field was deleted.
    /// </summary>
    private async Task EndCorrectionsAsync(SchemaWork work, CancellationToken ct)
    {
        // A field that stays is in both versions, under its name or under its new one. A name that another field took over is no longer that of the first one.
        var before = work.ActiveDefinition?.AllFields().Select(f => SchemaDefinition.Target(f.Group.Key, f.Field.Key)).ToList() ?? [];
        var taken = before.Where(t => KeyRenames.Follow(work.Renames, t) != t).Select(t => KeyRenames.Follow(work.Renames, t)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var stays = before.Where(t => work.Definition.Find(KeyRenames.Follow(work.Renames, t)) is not null && (KeyRenames.Follow(work.Renames, t) != t || !taken.Contains(t))).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var corrections = await db.InvoiceCorrection.Where(c => c.Scope == CorrectionScope.Target && c.TargetSchemaId == work.Schema.Id && !c.Ended).ToListAsync(ct);
        foreach (var document in corrections.Where(c => !stays.Contains(SchemaDefinition.TargetOf(c.Key))).GroupBy(c => c.InvoiceId))
        {
            var action = Guid.NewGuid();
            var active = new InvoiceContext { Doc = new InvoiceDocument { Id = document.Key }, Corrections = [.. document] }.ActiveCorrections().OrderBy(c => c.Id).ToList();
            db.InvoiceCorrection.AddRange(active.Select(c => new InvoiceCorrection
            {
                InvoiceId = c.InvoiceId, Scope = c.Scope, TargetSchemaId = c.TargetSchemaId, Key = c.Key, Place = c.Place, PreviousValue = c.Value, Reverted = true, Ended = true, Reason = "Feld gelöscht", UserName = user.Name, ActionId = action,
            }));
            foreach (var correction in document)
            {
                correction.Ended = true;
            }
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>Corrections and exports name fields by their technical names: they take the new ones.</summary>
    private async Task FollowAsync(long schemaId, IReadOnlyList<KeyRename> renames, CancellationToken ct)
    {
        // All new names are worked out before the first is written, so that two fields can swap their names.
        var corrections = await db.InvoiceCorrection.Where(c => c.Scope == CorrectionScope.Target && c.TargetSchemaId == schemaId && !c.Ended).Select(c => new { c.Id, c.Key }).ToListAsync(ct);
        foreach (var group in corrections.Select(c => (c.Id, c.Key, New: KeyRenames.Follow(renames, c.Key))).Where(c => c.New != c.Key).GroupBy(c => c.New).ToList())
        {
            foreach (var ids in group.Select(c => c.Id).Chunk(1000))
            {
                await db.InvoiceCorrection.Where(c => ids.Contains(c.Id)).ExecuteUpdateAsync(s => s.SetProperty(c => c.Key, group.Key), ct);
            }
        }

        foreach (var profile in await db.ExportProfile.Where(p => p.TargetSchemaId == schemaId).ToListAsync(ct))
        {
            var options = ExportService.Options(profile);
            options.Groups = [.. options.Groups.Select(g => KeyRenames.Follow(renames, g))];
            options.Exclude = [.. options.Exclude.Select(f => KeyRenames.Follow(renames, f))];
            options.Columns = [.. options.Columns.Select(f => KeyRenames.Follow(renames, f))];
            options.RowGroup = options.RowGroup is null ? null : KeyRenames.Follow(renames, options.RowGroup);
            profile.OptionsJson = CoreJson.Serialize(options);
        }

        await db.SaveChangesAsync(ct);
    }

    // ------------------------------------------------------------------------------------------------------------ history

    /// <summary>Every state that was in force, the newest first, with what it changed.</summary>
    public async Task<List<DefinitionState>> StatesAsync(long schemaId, CancellationToken ct = default)
    {
        var schemas = await db.TargetSchemaVersion.AsNoTracking().Where(v => v.TargetSchemaId == schemaId && v.ActivatedDate != null).OrderBy(v => v.Number).ToListAsync(ct);
        var mappings = await db.MappingSetVersion.AsNoTracking().Include(v => v.MappingSet).Where(v => v.MappingSet!.TargetSchemaId == schemaId && v.ActivatedDate != null).OrderBy(v => v.Number).ToListAsync(ct);
        var states = new List<DefinitionState>();
        foreach (var date in schemas.Select(v => v.ActivatedDate!.Value).Concat(mappings.Select(v => v.ActivatedDate!.Value)).Distinct().Order())
        {
            if (schemas.LastOrDefault(v => v.ActivatedDate <= date) is not { } schema)
            {
                continue;
            }

            var sets = mappings.Where(v => v.ActivatedDate <= date).GroupBy(v => v.MappingSetId).ToDictionary(g => g.Key, g => g.Last());
            var previous = states.LastOrDefault();
            var by = schema.ActivatedDate == date ? schema : null;
            var with = sets.Values.FirstOrDefault(v => v.ActivatedDate == date);
            states.Add(new DefinitionState(date, by?.ActivatedBy ?? with?.ActivatedBy, by?.ChangeNote ?? with?.ChangeNote, schema, sets, previous is null ? [] : Changes(previous, schema, sets), false));
        }

        if (states.Count > 0)
        {
            states[^1] = states[^1] with { IsCurrent = true };
        }

        states.Reverse();
        return states;
    }

    private static List<DefinitionChange> Changes(DefinitionState before, TargetSchemaVersion schema, Dictionary<long, MappingSetVersion> mappings)
    {
        var definition = DefinitionService.Definition(schema);
        var standard = Standard(mappings.Values);
        var changes = DefinitionDiff.Changes(
            new(DefinitionService.Definition(before.SchemaVersion), standard is not null && before.Mappings.GetValueOrDefault(standard.MappingSetId) is { } old ? DefinitionService.Definition(old) : new()),
            new(definition, standard is null ? new() : DefinitionService.Definition(standard)),
            before.SchemaVersion.Id == schema.Id ? [] : definition.Renames);
        changes.AddRange(mappings.Values.Where(v => v != standard && before.Mappings.GetValueOrDefault(v.MappingSetId)?.Id != v.Id).Select(v => new DefinitionChange(ChangeKind.Changed, $"Eigene Quellen für „{v.MappingSet!.Name}“ geändert.")));
        return changes;
    }

    private static MappingSetVersion? Standard(IEnumerable<MappingSetVersion> versions) => versions.OrderBy(v => IsForAll(v.MappingSet!) ? 0 : 1).ThenByDescending(v => v.MappingSet!.Priority).ThenBy(v => v.MappingSetId).FirstOrDefault();

    /// <summary>The fields and the sources of a state as a pair, for looking at them.</summary>
    public static DefinitionPair PairOf(DefinitionState state) => new(DefinitionService.Definition(state.SchemaVersion), Standard(state.Mappings.Values) is { } mapping ? DefinitionService.Definition(mapping) : new());

    /// <summary>Makes a state that was in force before the new draft. It can be tried and changed like any other; false when it is the same as what is in force.</summary>
    public async Task<bool> RestoreAsync(long schemaId, DateTime date, CancellationToken ct = default)
    {
        var states = await StatesAsync(schemaId, ct);
        var state = states.FirstOrDefault(s => s.Date == date) ?? throw new DefinitionException("Diese Version gibt es nicht.");
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockAsync(schemaId, ct);
        await RemoveDraftsAsync(schemaId, ct);

        var work = await WorkAsync(schemaId, null, ct) ?? throw new DefinitionException("Diese Felder gibt es nicht mehr.");
        var schema = DefinitionService.Definition(state.SchemaVersion);

        // The names that changed since then change back, so that corrections and exports find their fields again.
        IReadOnlyList<KeyRename> since = [];
        foreach (var version in await db.TargetSchemaVersion.AsNoTracking().Where(v => v.TargetSchemaId == schemaId && v.ActivatedDate > state.SchemaVersion.ActivatedDate).OrderBy(v => v.ActivatedDate).ToListAsync(ct))
        {
            since = KeyRenames.Then(since, DefinitionService.Definition(version).Renames);
        }

        schema.Renames = KeyRenames.KnownIn(work.ActiveDefinition, KeyRenames.Inverse([.. since.Where(r => Has(schema, r.From))]));
        await SaveSchemaDraftAsync(work, schema, ct);
        foreach (var mapping in work.Mappings.Where(m => state.Mappings.ContainsKey(m.Set.Id)))
        {
            await SaveMappingDraftAsync(mapping, DefinitionService.Definition(state.Mappings[mapping.Set.Id]).Follow(schema, []), schema, ct);
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return (await WorkAsync(schemaId, null, ct))!.HasDraft;
    }

    private static bool Has(SchemaDefinition schema, string name) => name.Contains('.', StringComparison.Ordinal) ? schema.Find(name) is not null : schema.Group(name) is not null;

    // ------------------------------------------------------------------------------------------------------------ schemas

    /// <summary>A new schema as a draft.</summary>
    public async Task<TargetSchema> CreateAsync(string name, string? description, SchemaDefinition definition, MappingDefinition mapping, CancellationToken ct = default)
    {
        definition.Renames = [];
        var schema = new TargetSchema { Name = name.Trim(), Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim() };
        schema.Versions.Add(new TargetSchemaVersion { Number = 1, State = VersionState.Draft, DefinitionJson = CoreJson.Serialize(definition) });
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        db.TargetSchema.Add(schema);
        await db.SaveChangesAsync(ct);
        await AddStandardAsync(schema.Id, mapping.Follow(definition, []), null, ct);
        await transaction.CommitAsync(ct);
        return schema;
    }

    /// <summary>A copy of a schema as it is worked on, with all its mappings, as a draft of its own.</summary>
    public async Task<TargetSchema> CopyAsync(long schemaId, string name, CancellationToken ct = default)
    {
        var work = await WorkAsync(schemaId, null, ct) ?? throw new DefinitionException("Diese Felder gibt es nicht mehr.");
        var copy = await CreateAsync(name, work.Schema.Description, work.Definition.Clone(), work.Mapping.Definition.Clone(), ct);
        foreach (var mapping in work.Mappings.Skip(1))
        {
            var set = mapping.Set;
            db.MappingSet.Add(new MappingSet
            {
                Name = set.Name, Description = set.Description, TargetSchemaId = copy.Id, Syntax = set.Syntax, Standard = set.Standard, Profile = set.Profile, FormatVersion = set.FormatVersion,
                Priority = set.Priority, IsEnabled = set.IsEnabled,
                Versions = [new MappingSetVersion { Number = 1, State = VersionState.Draft, DefinitionJson = CoreJson.Serialize(mapping.Definition) }],
            });
        }

        await db.SaveChangesAsync(ct);
        return copy;
    }

    /// <summary>Makes the content of a file the draft of a schema. A file with fields only keeps the sources of the fields that stay.</summary>
    public Task ImportAsync(long schemaId, SchemaFile file, CancellationToken ct = default) => EditAsync(schemaId, null, edit =>
    {
        if (file.Schema is { } schema)
        {
            edit.Schema.Groups.Clear();
            edit.Schema.Groups.AddRange(schema.Groups);
        }

        if (file.Mapping is { } mapping)
        {
            edit.Mapping.Rules.Clear();
            edit.Mapping.Rules.AddRange(mapping.Rules);
            edit.Mapping.Collections.Clear();
            edit.Mapping.Collections.AddRange(mapping.Collections);
        }
    }, ct);

    /// <summary>The schema as it is worked on, as a file.</summary>
    public static SchemaFile FileOf(SchemaWork work)
    {
        var schema = work.Definition.Clone();
        schema.Renames = [];
        return new SchemaFile { Name = work.Schema.Name, Description = work.Schema.Description, Schema = schema, Mapping = work.Mapping.Definition };
    }

    public async Task DescribeAsync(long schemaId, string name, string? description, CancellationToken ct = default)
    {
        var schema = await db.TargetSchema.FirstOrDefaultAsync(s => s.Id == schemaId, ct) ?? throw new DefinitionException("Diese Felder gibt es nicht mehr.");
        schema.Name = name.Trim();
        schema.Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        await db.SaveChangesAsync(ct);
    }

    /// <summary>New documents get these fields from now on. Only fields that are in force can do that.</summary>
    public async Task MakeDefaultAsync(long schemaId, CancellationToken ct = default)
    {
        if (!await db.TargetSchemaVersion.AnyAsync(v => v.TargetSchemaId == schemaId && v.State == VersionState.Active, ct))
        {
            throw new DefinitionException("Aktiviere die Felder zuerst, dann können neue Belege sie bekommen.");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await SetDefaultAsync(schemaId, ct);
        await transaction.CommitAsync(ct);
    }

    private async Task SetDefaultAsync(long schemaId, CancellationToken ct)
    {
        await db.TargetSchema.Where(s => s.IsDefault && s.Id != schemaId).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsDefault, false), ct);
        await db.TargetSchema.Where(s => s.Id == schemaId).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsDefault, true), ct);
    }

    /// <summary>Takes a schema out of use. Its documents go over to the default one; what was made of them before stays in their history.</summary>
    public async Task DeleteAsync(long schemaId, CancellationToken ct = default)
    {
        var schema = await db.TargetSchema.FirstOrDefaultAsync(s => s.Id == schemaId, ct) ?? throw new DefinitionException("Diese Felder gibt es nicht mehr.");
        if ((await definitions.SchemasAsync(ct)) is var inForce && inForce.Any(s => s.Id == schemaId) && (schema.IsDefault || inForce.Count == 1))
        {
            throw new DefinitionException("Neue Belege bekommen diese Felder. Wähle zuerst andere Felder für neue Belege.");
        }

        if (await db.ExportProfile.Where(p => p.TargetSchemaId == schemaId).Select(p => p.Name).ToListAsync(ct) is { Count: > 0 } exports)
        {
            throw new DefinitionException($"Diese Felder braucht noch der Export „{string.Join("“, „", exports)}“. Ändere oder lösche ihn zuerst.");
        }

        db.TargetSchema.Remove(schema);
        await db.SaveChangesAsync(ct);
        updates.Signal();
    }

    // ------------------------------------------------------------------------------------------------------------ mappings for some formats

    /// <summary>A mapping of its own for some formats. It starts as a copy of the one for every format, so nothing changes until a source is changed.</summary>
    public async Task<MappingSet> AddVariantAsync(long schemaId, VariantInput input, CancellationToken ct = default)
    {
        var work = await WorkAsync(schemaId, null, ct) ?? throw new DefinitionException("Diese Felder gibt es nicht mehr.");
        var now = clock.GetUtcNow().UtcDateTime;
        var set = new MappingSet { TargetSchemaId = schemaId };
        Fill(set, input);
        if (work.Mapping.ActiveDefinition is { } active)
        {
            set.Versions.Add(new MappingSetVersion { Number = 1, State = VersionState.Active, ActivatedDate = now, ActivatedBy = user.Name, DefinitionJson = CoreJson.Serialize(active) });
        }

        if (work.Mapping.Draft is not null || work.Mapping.ActiveDefinition is null)
        {
            set.Versions.Add(new MappingSetVersion { Number = set.Versions.Count + 1, State = VersionState.Draft, DefinitionJson = CoreJson.Serialize(work.Mapping.Definition) });
        }

        db.MappingSet.Add(set);
        await db.SaveChangesAsync(ct);
        updates.Signal();
        return set;
    }

    public async Task ChangeVariantAsync(long mappingSetId, VariantInput input, CancellationToken ct = default)
    {
        var set = await db.MappingSet.FirstOrDefaultAsync(m => m.Id == mappingSetId, ct) ?? throw new DefinitionException("Diese Ausnahme gibt es nicht mehr.");
        var wasForAll = IsForAll(set);
        Fill(set, input);
        if (wasForAll && !IsForAll(set))
        {
            await RequireAnotherAsync(set, ct);
        }

        await db.SaveChangesAsync(ct);
        updates.Signal();
    }

    public async Task DeleteVariantAsync(long mappingSetId, CancellationToken ct = default)
    {
        var set = await db.MappingSet.FirstOrDefaultAsync(m => m.Id == mappingSetId, ct) ?? throw new DefinitionException("Diese Ausnahme gibt es nicht mehr.");
        await RequireAnotherAsync(set, ct);
        db.MappingSet.Remove(set);
        await db.SaveChangesAsync(ct);
        updates.Signal();
    }

    /// <summary>One mapping for every format must stay: without it a document of another format could not be processed.</summary>
    private async Task RequireAnotherAsync(MappingSet set, CancellationToken ct)
    {
        var others = await db.MappingSet.AsNoTracking().Where(m => m.TargetSchemaId == set.TargetSchemaId && m.Id != set.Id && m.IsEnabled && m.Versions.Any(v => v.State != VersionState.Retired)).ToListAsync(ct);
        if (!others.Any(IsForAll))
        {
            throw new DefinitionException("Das sind die Quellen für alle Formate, sie müssen bleiben.");
        }
    }

    private static void Fill(MappingSet set, VariantInput input)
    {
        static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        (set.Name, set.Syntax, set.Standard, set.Profile, set.FormatVersion) = (input.Name.Trim(), Clean(input.Syntax), Clean(input.Standard), Clean(input.Profile), Clean(input.FormatVersion));
        (set.Priority, set.IsEnabled) = (input.Priority, input.IsEnabled);
    }

    // ------------------------------------------------------------------------------------------------------------ helpers

    private async Task AddStandardAsync(long schemaId, MappingDefinition? mapping, DateTime? activated, CancellationToken ct)
    {
        var version = new MappingSetVersion { Number = 1, DefinitionJson = CoreJson.Serialize(mapping ?? new MappingDefinition()) };
        if (activated is not null)
        {
            (version.State, version.ActivatedDate, version.ActivatedBy) = (VersionState.Active, activated, user.Name);
        }

        db.MappingSet.Add(new MappingSet { Name = StandardName, TargetSchemaId = schemaId, Versions = [version] });
        await db.SaveChangesAsync(ct);
    }

    private async Task<MappingSetVersion> NewMappingVersionAsync(long setId, VersionState state, CancellationToken ct)
    {
        var number = await db.MappingSetVersion.Where(v => v.MappingSetId == setId).MaxAsync(v => (int?)v.Number, ct) ?? 0;
        var version = new MappingSetVersion { MappingSetId = setId, Number = number + 1, State = state };
        db.MappingSetVersion.Add(version);
        return version;
    }

    // The renames say how a version came to be; whether two definitions are the same is a question of their fields.
    private static string Content(SchemaDefinition schema) => CoreJson.Serialize(schema.Groups);

    /// <summary>Two people (or two tabs) that change the same fields do it one after the other; the lock ends with the transaction.</summary>
    private Task<int> LockAsync(long schemaId, CancellationToken ct) => db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(7101, {(int)schemaId})", ct);
}
