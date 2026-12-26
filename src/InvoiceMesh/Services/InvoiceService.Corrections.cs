using InvoiceMesh.Core.Mapping;
using InvoiceMesh.Core.Output;
using InvoiceMesh.Core.Schemas;
using InvoiceMesh.Core.Semantics;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services.Documents;
using InvoiceMesh.Services.Suppliers;
using Microsoft.EntityFrameworkCore;

namespace InvoiceMesh.Services;

/// <summary>What belongs to the corrections of a document beyond writing them: what a form showed, fields that follow the document again, and taking back what was done in one go.</summary>
public sealed partial class InvoiceService
{
    /// <summary>The reason of the corrections that take a whole line away, and of those that bring it back: the history shows such an action as one thing.</summary>
    public static string DeletedReason(string item) => $"{DocumentEdit.NameOf(item)} gelöscht";

    public static string RestoredReason(string item) => $"{DocumentEdit.NameOf(item)} wiederhergestellt";

    /// <summary>The reason of the correction that takes the kind of an address away with the address it belonged to.</summary>
    private const string KindOfOther = "Die Adresse ist eine andere";

    private static bool IsSame(string? a, string? b) => string.Equals((a ?? "").ReplaceLineEndings("\n"), (b ?? "").ReplaceLineEndings("\n"), StringComparison.Ordinal);

    /// <summary>
    /// The kinds of electronic addresses that went with their address: it is an e-mail address now and the kind is one of numbers, or the other way round, and the edit does not say what the new one
    /// is. The kind of the old one would make the new one wrong; one that was entered for the new one before stays. What was filled in is worked out again anyway.
    /// </summary>
    private static List<string> KindsOfOtherAddresses(InvoiceContext context, IReadOnlyList<(string Key, string? Now)> changes)
        => [.. changes.Where(c => c.Key is "BT-34" or "BT-49" && c.Now is not null).Select(c => (Kind: SupplierTerms.SchemeOf(c.Key)!, Address: c.Now!))
            .Where(a => changes.All(c => c.Key != a.Kind) && context.Corrected.Get(a.Kind) is { } kind && !SupplierTerms.IsKindOf(a.Address, kind)
                && !context.ActiveCorrections(CorrectionScope.Source).Any(c => c.Key == a.Kind && c.FilledFor is not null)).Select(a => a.Kind)];

    /// <summary>What a person said about the kind of an address; null when they said nothing.</summary>
    private static InvoiceCorrection? KindByHand(IEnumerable<InvoiceCorrection> active, string address)
        => address is "BT-34" or "BT-49" ? active.FirstOrDefault(c => c.Scope == CorrectionScope.Source && c.FilledFor is null && c.Key == SupplierTerms.SchemeOf(address)) : null;

    /// <summary>Whether a kind was entered for another address than the one there is now.</summary>
    private static bool IsOfOther(InvoiceCorrection kind, string? address) => kind.Value is not null && (address is null || !SupplierTerms.IsKindOf(address, kind.Value));

    /// <summary>Whether a person put the kind of an address right that was filled in then: it is the kind of that one, not of another one they entered since.</summary>
    private static bool IsOfFilledIn(InvoiceContext context, InvoiceCorrection kind, string address)
        => kind.Value is not null && context.Corrections.Where(c => c.Scope == CorrectionScope.Source && c.Key == address && c.Id < kind.Id && c.ActionId != kind.ActionId).MaxBy(c => c.Id)
            is { FilledFor: not null, Reverted: false, Value: { } filled } && SupplierTerms.IsKindOf(filled, kind.Value);

    /// <summary>
    /// For whom a value was filled in before a person changed it: when they take their own back, it may come again, unless a person had taken that away as well.
    /// </summary>
    private async Task<string?> FilledBeforeAsync(InvoiceCorrection correction, CancellationToken ct)
        => correction is not { Scope: CorrectionScope.Source, FilledFor: null } ? null
            : await db.InvoiceCorrection.Where(c => c.InvoiceId == correction.InvoiceId && c.Scope == CorrectionScope.Source && c.Key == correction.Key && c.Id < correction.Id && (c.FilledFor != null || c.Reverted || c.Value == null))
                .OrderByDescending(c => c.Id).Select(c => c.FilledFor).FirstOrDefaultAsync(ct);

    /// <summary>The line an edit goes to. A new one gets the number after the last one there is now, whatever the form thought; one that was deleted meanwhile does not come back by a single value.</summary>
    private static string? PlaceOf(DocumentEdit edit, InvoiceContext context)
    {
        if (edit.Item is null || !SemanticDocument.TryParseItemKey(edit.Item + "/x", out var group, out var index, out _))
        {
            return edit.Item;
        }

        var items = context.Corrected.Items(group);
        if (edit.IsNewItem)
        {
            return $"{group}[{items.Count + 1}]";
        }

        return index < items.Count && items[index].All("").Any() ? edit.Item : throw new InvoiceException($"{DocumentEdit.NameOf(edit.Item)} ist inzwischen gelöscht.");
    }

    /// <summary>
    /// The field of the user a change is about. The entries of a list are counted again when somebody deletes a line, so the address the form was opened with may be that of another entry now: with
    /// the item of the document it stands for the right one is found, or none.
    /// </summary>
    private static FieldOutcome? FieldOf(DocumentEdit edit, string address, InvoiceContext context)
        => context.Report is not { } report || report.TargetSchemaId != edit.SchemaId ? null
            : edit.Place is null ? report.Fields.Find(f => string.Equals(f.Address, address, StringComparison.OrdinalIgnoreCase))
            : report.Fields.Find(f => string.Equals(f.Place, edit.Place, StringComparison.OrdinalIgnoreCase) && string.Equals(f.Target, SchemaDefinition.TargetOf(address), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// A new line has a number of its own, without one no invoice is valid. The form proposed the next one, and somebody else may have taken it since: then it is the one after that.
    /// </summary>
    private static IReadOnlyDictionary<string, string?> WithNumber(DocumentEdit edit, string item, InvoiceContext context)
    {
        if (!item.StartsWith(SemanticCatalog.Lines + "[", StringComparison.OrdinalIgnoreCase) || edit.Changes.Values.All(string.IsNullOrWhiteSpace))
        {
            return edit.Changes;
        }

        var (lines, key) = (context.Corrected.Items(SemanticCatalog.Lines), $"{edit.Item}/{LineNumbers.Term}");
        var number = edit.Changes.GetValueOrDefault(key);
        return string.IsNullOrWhiteSpace(number) || lines.Any(l => string.Equals(l.Get(LineNumbers.Term), number.Trim(), StringComparison.OrdinalIgnoreCase))
            ? new Dictionary<string, string?>(edit.Changes, StringComparer.OrdinalIgnoreCase) { [key] = LineNumbers.Next(lines) } : edit.Changes;
    }

    /// <summary>What a form showed when it was opened, by key. Without a state (or with one that is gone) it is what the document says now.</summary>
    public async Task<Func<string, string?>> ShownAsync(InvoiceContext ctx, FormState? opened, CorrectionScope scope, CancellationToken ct = default)
    {
        if (scope == CorrectionScope.Target)
        {
            var (schema, data) = (ctx.Schema, ctx.Data);
            if (opened is not null && opened.RevisionId != ctx.Revision?.Id
                && await db.InvoiceRevision.AsNoTracking().Include(r => r.SchemaVersion).FirstOrDefaultAsync(r => r.Id == opened.RevisionId && r.InvoiceId == ctx.Doc.Id, ct) is { } then)
            {
                (schema, data) = (DefinitionService.Definition(then.SchemaVersion!), System.Text.Json.Nodes.JsonNode.Parse(then.DataJson) as System.Text.Json.Nodes.JsonObject);
            }

            return key => schema is null ? null : SchemaData.Text(schema, data, key);
        }

        if (opened is null || opened == FormState.Of(ctx))
        {
            return key => ctx.Corrected.Lookup(key)?.Value;
        }

        var extracted = ctx.Extracted;
        if (opened.ExtractionId != ctx.Extraction?.Id && await db.InvoiceExtraction.AsNoTracking().FirstOrDefaultAsync(e => e.Id == opened.ExtractionId && e.InvoiceId == ctx.Doc.Id, ct) is { } extraction)
        {
            extracted = InvoiceContext.Parse(extraction).Semantic;
        }

        var corrections = new InvoiceContext { Doc = ctx.Doc, Corrections = [.. ctx.Corrections.Where(c => c.Id <= opened.CorrectionId)] }.ActiveCorrections(CorrectionScope.Source);
        var document = InvoiceContext.Apply(extracted, corrections);
        return key => document.Lookup(key)?.Value;
    }

    /// <summary>
    /// Fields that a person had set by hand although the document says something about them: when that value of the document is corrected, the field follows the document again. Otherwise the
    /// correction would be seen on the page of the document and an export would still write the old value. Adds the corrections (the caller saves) and returns the names of the fields.
    /// </summary>
    private async Task<IReadOnlyList<string>> FollowDocumentAsync(InvoiceContext context, IReadOnlyCollection<string> changed, Guid action, CancellationToken ct)
    {
        var manual = context.Report?.Fields.Where(f => f.Status == FieldStatus.Manual).ToList() ?? [];
        if (manual.Count == 0 || context.Schema is null || await SourcesAsync(context, ct) is not { } sources)
        {
            return [];
        }

        var keys = changed.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var names = new List<string>();
        foreach (var field in manual.Where(f => sources.All(f).Any(keys.Contains)))
        {
            if (context.CorrectionOf(field) is not { } correction)
            {
                continue;
            }

            db.InvoiceCorrection.Add(new InvoiceCorrection
            {
                InvoiceId = context.Doc.Id, Scope = CorrectionScope.Target, TargetSchemaId = correction.TargetSchemaId, Key = correction.Key, Place = correction.Place, PreviousValue = correction.Value, Reverted = true,
                Reason = "Der Wert im Beleg wurde geändert", UserName = user.Name, ActionId = action,
            });
            names.Add($"{field.GroupLabel}: {field.FieldLabel}");
        }

        return names;
    }

    /// <summary>Which values of the document the fields of its data show; null while it has no data.</summary>
    public async Task<FieldSources?> SourcesAsync(InvoiceContext context, CancellationToken ct = default)
        => context.Schema is { } schema && context.Revision is { } revision && await db.MappingSetVersion.AsNoTracking().FirstOrDefaultAsync(v => v.Id == revision.MappingVersionId, ct) is { } mapping
            ? new FieldSources(schema, DefinitionService.Definition(mapping), context.Corrected) : null;

    /// <summary>
    /// Takes back what was done in one go: every value is again what it was before that, also one that a person had corrected earlier. What was changed again since stays. Returns the line it was
    /// about, in words, or null.
    /// </summary>
    public async Task<string?> UndoAsync(InvoiceDocument doc, Guid action, CancellationToken ct = default)
    {
        using var turn = await TurnAsync(doc, ct);
        var all = await db.InvoiceCorrection.AsNoTracking().Where(c => c.InvoiceId == doc.Id && !c.Ended).OrderBy(c => c.Id).ToListAsync(ct);
        var perKey = all.ToLookup(c => (c.Scope, c.TargetSchemaId, Subject: c.Subject.ToUpperInvariant()));
        var mine = perKey.Select(g => g.ToList()).Where(g => g[^1].ActionId == action).ToList();
        if (mine.Count == 0)
        {
            throw new InvoiceException("Das ist schon zurückgenommen.");
        }

        var item = ItemOf(mine.Select(g => g[^1]));
        var again = Guid.NewGuid();
        var reason = item is null ? "Zurückgenommen" : mine[0][^1].Reason == DeletedReason(item) ? RestoredReason(item) : mine[0][^1].Reason == RestoredReason(item) ? DeletedReason(item) : "Zurückgenommen";
        List<InvoiceCorrection> rows = [.. mine.Select(g =>
        {
            var (last, before) = (g[^1], g.Count > 1 ? g[^2] : null);
            return new InvoiceCorrection
            {
                InvoiceId = doc.Id, Scope = last.Scope, TargetSchemaId = last.TargetSchemaId, Key = last.Key, Place = last.Place, PreviousValue = last.Value, Reason = before is { Reverted: false, FilledFor: not null } ? before.Reason : reason, ActionId = again, UserName = user.Name,
                Value = before is { Reverted: false } ? before.Value : null, Reverted = before is null or { Reverted: true }, FilledFor = before?.FilledFor, FilledFromId = before?.FilledFromId,
            };
        })];
        var extraction = await db.InvoiceExtraction.FirstAsync(e => e.Id == doc.CurrentExtractionId, ct);
        var read = InvoiceContext.Parse(extraction).Semantic;
        foreach (var address in rows.Where(r => r.Scope == CorrectionScope.Source).ToList())
        {
            // The kind that was entered since belongs to the address that goes now.
            var now = address.Reverted ? read.Get(address.Key) : address.Value;
            if (KindByHand(InvoiceContext.Newest(all), address.Key) is { } kind && IsOfOther(kind, now) && rows.TrueForAll(r => r.Key != kind.Key))
            {
                var isAsRead = now is null || read.Get(kind.Key) is not { } said || SupplierTerms.IsKindOf(now, said);
                rows.Add(new InvoiceCorrection
                {
                    InvoiceId = doc.Id, Scope = CorrectionScope.Source, Key = kind.Key, PreviousValue = kind.Value, Reverted = isAsRead, Reason = KindOfOther, ActionId = again, UserName = user.Name,
                    FilledFor = isAsRead ? await FilledBeforeAsync(kind, ct) : null,
                });
            }
        }

        db.InvoiceCorrection.AddRange(rows);
        await db.SaveChangesAsync(ct);
        await EventAsync(doc, "Korrektur zurückgenommen", reason == "Zurückgenommen" ? $"{(mine.Count == 1 ? "1 Wert" : $"{mine.Count} Werte")} wie vorher." : $"{reason}.", ct);
        await LearnAsync(doc, extraction, [.. mine.Select(g => g[^1]).Where(c => c is { Scope: CorrectionScope.Source, FilledFor: null }).Select(c => c.Key).Union(rows.Skip(mine.Count).Select(r => r.Key))], ct);
        await RefreshValuesAsync(doc, extraction, "Korrektur zurückgenommen", ct);
        return item is null ? null : DocumentEdit.NameOf(item);
    }

    /// <summary>The line all these corrections are about ("BG-25[2]"); null when they are about several things.</summary>
    public static string? ItemOf(IEnumerable<InvoiceCorrection> corrections)
    {
        var items = corrections.Where(c => c.Scope == CorrectionScope.Source).Select(c => SemanticDocument.TryParseItemKey(c.Key, out var group, out var index, out _) ? $"{group}[{index + 1}]" : null).Distinct().ToList();
        return items.Count == 1 ? items[0] : null;
    }
}
