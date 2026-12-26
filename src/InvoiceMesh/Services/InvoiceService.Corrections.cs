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
    /// The kinds of electronic addresses that went with their address: it is an e-mail address now and was a number before, or the other way round, and the edit does not say what the new one is.
    /// The kind of the old one would make the new one wrong; one that was entered for the new one before stays. What was filled in is worked out again anyway.
    /// </summary>
    private static List<string> KindsOfOtherAddresses(InvoiceContext context, IReadOnlyList<(string Key, string? Before, string? Now)> changes)
    {
        static bool IsMail(string? address) => address?.Contains('@', StringComparison.Ordinal) == true;
        return [.. changes.Where(c => c.Key is "BT-34" or "BT-49" && c is { Before: not null, Now: not null } && IsMail(c.Before) != IsMail(c.Now)).Select(c => (Kind: SupplierTerms.SchemeOf(c.Key)!, Address: c.Now!))
            .Where(a => changes.All(c => c.Key != a.Kind) && context.Corrected.Get(a.Kind) is { } kind && !SupplierTerms.IsKindOf(a.Address, kind)
                && !context.ActiveCorrections(CorrectionScope.Source).Any(c => c.Key == a.Kind && c.FilledFor is not null)).Select(a => a.Kind)];
    }

    /// <summary>The kind that went with an address, when the address of the invoice counts again: the two belong together. Null when there is none, or when a person said something about it since.</summary>
    private static string? KindThatComesBack(InvoiceContext context, InvoiceCorrection address)
        => address is { Scope: CorrectionScope.Source, Key: "BT-34" or "BT-49" } && SupplierTerms.SchemeOf(address.Key) is { } kind
            && context.ActiveCorrections(CorrectionScope.Source).Any(c => c.Key == kind && c is { Value: null, Reason: KindOfOther }) ? kind : null;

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
        db.InvoiceCorrection.AddRange(mine.Select(g =>
        {
            var (last, before) = (g[^1], g.Count > 1 ? g[^2] : null);
            return new InvoiceCorrection
            {
                InvoiceId = doc.Id, Scope = last.Scope, TargetSchemaId = last.TargetSchemaId, Key = last.Key, Place = last.Place, PreviousValue = last.Value, Reason = before is { Reverted: false, FilledFor: not null } ? before.Reason : reason, ActionId = again, UserName = user.Name,
                Value = before is { Reverted: false } ? before.Value : null, Reverted = before is null or { Reverted: true }, FilledFor = before?.FilledFor, FilledFromId = before?.FilledFromId,
            };
        }));
        await db.SaveChangesAsync(ct);
        await EventAsync(doc, "Korrektur zurückgenommen", reason == "Zurückgenommen" ? $"{(mine.Count == 1 ? "1 Wert" : $"{mine.Count} Werte")} wie vorher." : $"{reason}.", ct);
        var extraction = await db.InvoiceExtraction.FirstAsync(e => e.Id == doc.CurrentExtractionId, ct);
        await LearnAsync(doc, extraction, [.. mine.Select(g => g[^1]).Where(c => c is { Scope: CorrectionScope.Source, FilledFor: null }).Select(c => c.Key)], ct);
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
