using InvoiceMesh.Core;
using InvoiceMesh.Core.Extraction;
using InvoiceMesh.Core.Output;
using InvoiceMesh.Core.Semantics;
using InvoiceMesh.Core.Validation;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services.Suppliers;
using Microsoft.EntityFrameworkCore;

namespace InvoiceMesh.Services;

/// <summary>What the form for an XRechnung asks for.</summary>
/// <param name="NewAccounts">The supplier is known, these accounts on the invoice are not.</param>
public sealed record XRechnungForm(XRechnungGaps Gaps, IReadOnlyList<string> NewAccounts);

/// <summary>
/// Completing an invoice for an XRechnung with what is remembered of its supplier (<see cref="SupplierMemory"/>) and what follows from the invoice itself. It is all or nothing: only when nothing is
/// missing any more the values are laid over the document, as corrections that say where they come from. They are no decision of a person, so they follow the document: with every change they are
/// worked out again, and they go when they do not complete it any more.
/// </summary>
public sealed partial class InvoiceService
{
    /// <summary>Who filled a value in, for the history.</summary>
    public const string ByItself = "InvoiceMesh";

    /// <summary>What the history calls it.</summary>
    public const string Completed = "Ergänzt";

    public const string CompletionTakenBack = "Ergänzung zurückgenommen";

    /// <summary>
    /// Everything an XRechnung of the invoice still needs, with what is remembered of the supplier and what follows from the rest of the invoice as proposals (<see cref="XRechnungGaps"/>).
    /// Nothing is saved: the check is asked again with the proposals laid over the corrections.
    /// </summary>
    public async Task<XRechnungForm> XRechnungFormAsync(InvoiceContext ctx, CancellationToken ct = default)
    {
        var active = ctx.ActiveCorrections(CorrectionScope.Source).ToList();
        var parties = InvoiceParties.Of(ctx.Corrected, ctx.Extracted, ctx.Extraction?.Text);
        var memory = await suppliers.FindAsync(parties, ct) is { } match ? new SupplierMemory(match, parties, ctx.Corrected) : null;
        var gaps = await XRechnungGaps.OfAsync(ctx.Corrected, [.. ctx.XRechnungProblems], more => ProblemsAsync(ctx.Doc, ctx.Format!, ctx.Extracted, active, more, ct), key => memory?.Of(key, onlyCertain: false));
        return new XRechnungForm(gaps, memory?.NewAccounts ?? []);
    }

    /// <summary>What keeps an XRechnung from being valid once more values are laid over the corrections; the places are those of the document.</summary>
    private async Task<IReadOnlyList<Finding>> ProblemsAsync(
        InvoiceDocument doc, Core.Formats.DetectedFormat format, SemanticDocument extracted, IReadOnlyList<InvoiceCorrection> active, IReadOnlyDictionary<string, string?> more, CancellationToken ct)
    {
        List<InvoiceCorrection> corrections = [.. active, .. more.Select(m => new InvoiceCorrection { Scope = CorrectionScope.Source, Key = m.Key, Value = m.Value })];
        var corrected = InvoiceContext.Apply(extracted, corrections).WithoutEmptyItems(out var places);
        return MakeXRechnung(await ElectronicAsync(doc, format, corrections, ct), corrected, places, DefaultSyntax(format)).Problems;
    }

    /// <summary>Completes a document that was there before its supplier was known, or that has values which were put right since. False when nothing changed.</summary>
    public async Task<bool> CompleteAsync(long id, CancellationToken ct = default)
    {
        if (await db.Invoice.FirstOrDefaultAsync(i => i.Id == id, ct) is not { } doc)
        {
            return false;
        }

        using var turn = await TurnAsync(doc, ct);
        if (doc.ProcessingStatus != ProcessingStatus.Processed || doc.CurrentExtractionId is not { } extractionId)
        {
            return false;
        }

        var extraction = await db.InvoiceExtraction.AsNoTracking().FirstAsync(e => e.Id == extractionId, ct);
        // The values and what is made of them belong together: values without data would look finished to the next run. The files come after it, they are nothing that can be rolled back.
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            if (await FillInAsync(doc, extraction, doc.ReviewedDate is not null, ct) is not { } said)
            {
                return false;
            }

            await RefreshAsync(doc, extraction, Completed, null, ct, withOutputs: false);
            await EventAsync(doc, said.Kind, said.Message, ct, ByItself);
            await transaction.CommitAsync(ct);
        }

        await MakeOutputsAsync(doc, ct);
        return true;
    }

    /// <summary>A value of the invoice changed: what was filled in is worked out again, then everything that is made of the document. The caller has the turn of the document.</summary>
    private async Task RefreshValuesAsync(InvoiceDocument doc, InvoiceExtraction extraction, string reason, CancellationToken ct)
    {
        var said = await FillInAsync(doc, extraction, doc.ReviewedDate is not null, ct);
        await RefreshAsync(doc, extraction, reason, null, ct);
        if (said is { } s)
        {
            await EventAsync(doc, s.Kind, s.Message, ct, ByItself);
        }
    }

    /// <summary>
    /// Brings the filled-in values in line with the document and saves them; what is made of the document is up to the caller. Returns the entry for the history, null when nothing changed.
    /// </summary>
    /// <param name="isConfirmed">Whether a person confirmed the document. One with doubtful values waits for that: the supplier could be read wrongly as well.</param>
    private async Task<(string Kind, string Message)?> FillInAsync(InvoiceDocument doc, InvoiceExtraction extraction, bool isConfirmed, CancellationToken ct)
    {
        var corrections = await db.InvoiceCorrection.AsNoTracking().Where(c => c.InvoiceId == doc.Id && c.Scope == CorrectionScope.Source).OrderBy(c => c.Id).ToListAsync(ct);
        var active = new InvoiceContext { Doc = doc, Corrections = corrections }.ActiveCorrections(CorrectionScope.Source).ToList();
        var (filled, byHand) = (active.Where(c => c.FilledFor is not null).ToList(), active.Where(c => c.FilledFor is null).ToList());
        var parts = InvoiceContext.Parse(extraction);
        var document = InvoiceContext.Apply(parts.Semantic, byHand);
        var parties = InvoiceParties.Of(document, parts.Semantic, extraction.Text);
        var isSame = filled.Count > 0 && filled.TrueForAll(f => parties.IsPair(f.FilledFor));
        var match = await suppliers.FindAsync(parties, ct);
        if (isSame && parties.Name is null && match is { IsOneOfSeveral: true })
        {
            // An invoice without a name was completed as one of this supplier: it is still that one, although another company has the same number since.
            parties = parties with { Name = InvoiceParties.NameIn(filled[0].FilledFor!) };
            match = await suppliers.FindAsync(parties, ct);
        }

        var memory = match is null ? null : new SupplierMemory(match, parties, document);
        var mayFillIn = memory is { FillsIn: true } && (isConfirmed || !document.Unsure().Any());

        if (filled.Count == 0 && !mayFillIn)
        {
            return null;
        }

        // What a finished invoice says does not change because the supplier has another contact since, or was forgotten. What belongs to somebody else goes, and what a
        // person put right where it was entered is put right here too.
        var pair = isSame ? filled[0].FilledFor! : parties.PairOf(memory?.Supplier.NameKey);
        var stays = isSame ? filled.Where(f => f.Reason == SupplierMemory.Reason).ToDictionary(f => f.Key, StringComparer.OrdinalIgnoreCase) : [];
        var putRight = await PutRightAsync(stays.Values, parties, ct);
        var from = new Dictionary<string, long?>(StringComparer.OrdinalIgnoreCase);
        var complete = isSame ? InvoiceContext.Apply(document, filled) : document;
        var wanted = mayFillIn || isSame ? await CompletionOfAsync(doc, parts, document, byHand, Known, ct) : [];
        if (wanted.Any(w => IsRefused(corrections.FindAll(c => IsKey(c, w.Key)), w.Value.Value)) || wanted.Any(IsOnlyLikely))
        {
            wanted = [];
        }

        var action = Guid.NewGuid();
        InvoiceCorrection Row(string key, string? value, string? reason) => new()
        {
            InvoiceId = doc.Id, Scope = CorrectionScope.Source, Key = key, Value = value, PreviousValue = filled.Find(f => IsKey(f, key))?.Value, Reason = reason, Reverted = value is null, FilledFor = pair, UserName = ByItself,
            FilledFromId = reason == SupplierMemory.Reason ? from.GetValueOrDefault(key) : null, ActionId = action,
        };
        List<InvoiceCorrection> rows =
        [
            .. filled.Where(f => !wanted.ContainsKey(f.Key)).Select(f => Row(f.Key, null, null)),
            .. wanted.Where(w => !filled.Exists(f => IsKey(f, w.Key) && f.Value == w.Value.Value && f.FilledFor == pair)).Select(w => Row(w.Key, w.Value.Value, w.Value.Reason)),
        ];
        if (rows.Count == 0)
        {
            return null;
        }

        db.InvoiceCorrection.AddRange(rows);
        await db.SaveChangesAsync(ct);
        return wanted.Count == 0 ? (CompletionTakenBack, "Die Angaben passen nicht mehr zum Beleg.")
            : filled.Count == 0 ? (Completed, wanted.Count == 1 ? "1 Angabe für die XRechnung, die auf der Rechnung fehlt." : $"{wanted.Count} Angaben für die XRechnung, die auf der Rechnung fehlen.")
            : (Completed, "Die Angaben für die XRechnung sind an den Beleg angepasst.");

        KnownValue? Known(string key)
        {
            // What followed from the invoice still does, whatever was remembered since.
            if (isSame && filled.Exists(f => IsKey(f, key) && f.Reason != SupplierMemory.Reason) && XRechnungGaps.FollowsFrom(complete, key) is not null)
            {
                return null;
            }

            if (stays.TryGetValue(key, out var stay) && !IsOfOtherAddress(stay))
            {
                var follows = putRight.Contains(key) ? memory?.Follow(key, stay.FilledFromId!.Value) : (stay.Value!, stay.FilledFromId);
                from[key] = follows?.InvoiceId;
                return follows is { } f ? new KnownValue(f.Value, SupplierMemory.Reason) : null;
            }

            from[key] = memory?.Find(key)?.InvoiceId;
            return stay is not null || mayFillIn ? memory?.Of(key, onlyCertain: true) : null;
        }

        // The kind of an address a person changed since: it was the kind of the address before.
        bool IsOfOtherAddress(InvoiceCorrection stay)
            => SupplierTerms.OwnerOf(stay.Key) is { } owner && byHand.Exists(c => IsKey(c, owner) && c.Id > stay.Id && c.Value != c.PreviousValue);

        bool IsOnlyLikely(KeyValuePair<string, (string Value, string? Reason)> value)
            => value.Value.Reason != SupplierMemory.Reason && memory?.Contradicts(value.Key, value.Value.Value) == true && !filled.Exists(f => IsKey(f, value.Key) && f.Value == value.Value.Value);

        static bool IsKey(InvoiceCorrection c, string key) => string.Equals(c.Key, key, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Which of these values the document they were entered at does not say any more, or not of this supplier or for this buyer.</summary>
    private async Task<HashSet<string>> PutRightAsync(IReadOnlyCollection<InvoiceCorrection> filled, InvoiceParties parties, CancellationToken ct)
    {
        var ids = filled.Select(f => f.FilledFromId).OfType<long>().Distinct().ToList();
        if (ids.Count == 0)
        {
            return [];
        }

        var sources = (await db.InvoiceCorrection.AsNoTracking().Where(c => ids.Contains(c.InvoiceId) && c.Scope == CorrectionScope.Source).ToListAsync(ct)).GroupBy(c => c.InvoiceId).ToDictionary(g => g.Key, g => InvoiceContext.Newest(g).ToList());
        var others = new Dictionary<long, InvoiceParties>();
        foreach (var source in await db.Invoice.AsNoTracking().Where(i => ids.Contains(i.Id)).Join(db.InvoiceExtraction, i => i.CurrentExtractionId, e => e.Id, (i, e) => new { i.Id, e.SemanticJson }).ToListAsync(ct))
        {
            var read = CoreJson.Deserialize<SemanticDocument>(source.SemanticJson);
            others[source.Id] = InvoiceParties.Of(InvoiceContext.Apply(read, sources.GetValueOrDefault(source.Id, []).Where(c => c.FilledFor is null)), read, null);
        }

        return filled.Where(f => f.FilledFromId is { } id && ((sources.TryGetValue(id, out var said) && !said.Exists(c => SupplierTerms.TermOf(c.Key) == SupplierTerms.TermOf(f.Key) && c.Value == f.Value))
                || (others.TryGetValue(id, out var now) && (!now.IsSameSeller(parties) || (IsOfBuyer(f) && now.Buyer != parties.Buyer)))))
            .Select(f => f.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);

        static bool IsOfBuyer(InvoiceCorrection c) => SupplierTerms.Find(SupplierTerms.TermOf(c.Key)) is { Kind: SupplierTermKind.Buyer };
    }

    /// <summary>The values that make an XRechnung of the invoice possible, each with where it comes from; empty when something is still missing with them, or when nothing is missing without them.</summary>
    private async Task<Dictionary<string, (string Value, string? Reason)>> CompletionOfAsync(
        InvoiceDocument doc, ExtractionResultParts parts, SemanticDocument document, List<InvoiceCorrection> byHand, Func<string, KnownValue?> known, CancellationToken ct)
    {
        Task<IReadOnlyList<Finding>> CheckAsync(IReadOnlyDictionary<string, string?> more) => ProblemsAsync(doc, parts.Format, parts.Semantic, byHand, more, ct);

        var problems = doc.Method is null or nameof(ExtractionMethod.None) ? [] : await CheckAsync(new Dictionary<string, string?>());
        if (problems.Count == 0 || await XRechnungGaps.OfAsync(document, problems, CheckAsync, known) is not { IsAnswered: true } gaps)
        {
            return [];
        }

        var values = gaps.Values.Where(g => g.Proposal is not null).SelectMany(g => g.Keys.Select(k => (Key: k, Value: g.Proposal!, g.Reason))).ToDictionary(v => v.Key, v => (v.Value, v.Reason), StringComparer.OrdinalIgnoreCase);
        foreach (var key in values.Keys.ToList())
        {
            // An address keeps the kind it was entered with, also when the rules would do without.
            if (values[key].Reason == SupplierMemory.Reason && SupplierTerms.SchemeOf(key) is { } scheme && !values.ContainsKey(scheme) && !document.Has(scheme) && known(scheme) is { } kind)
            {
                values[scheme] = (kind.Value, kind.Reason);
            }
        }

        // The kind a person entered for another address would make this one wrong, and so would the kind of another address for one a person entered.
        if (new[] { "BT-34", "BT-49" }.Any(a => SupplierTerms.SchemeOf(a) is { } s && (values.ContainsKey(a) || values.ContainsKey(s)) && NowOf(a) is { } address && NowOf(s) is { } kind && !SupplierTerms.IsKindOf(address, kind)))
        {
            return [];
        }

        string? NowOf(string key) => values.TryGetValue(key, out var v) ? v.Value : document.Get(key);

        return (await CheckAsync(values.ToDictionary(v => v.Key, v => (string?)v.Value.Value, StringComparer.OrdinalIgnoreCase))).Count == 0 ? values : [];
    }

    /// <summary>Whether a person does not want a value here: they took away one that was filled in or read, or this very one that they had entered, or emptied the field of the form it was proposed in.</summary>
    /// <param name="ofKey">The corrections of the one value.</param>
    private static bool IsRefused(List<InvoiceCorrection> ofKey, string value)
        => ofKey.Where(c => !c.Ended).MaxBy(c => c.Id) is { FilledFor: null } last && (last.Reverted ? last.PreviousValue == value || ofKey.Exists(c => !c.Ended && c.FilledFor is not null) : last.Value is null);

    /// <summary>A person does not want what was filled in: the document is as it was read again, and stays so.</summary>
    public async Task TakeBackCompletionAsync(InvoiceDocument doc, CancellationToken ct = default)
    {
        using var turn = await TurnAsync(doc, ct);
        var corrections = await db.InvoiceCorrection.AsNoTracking().Where(c => c.InvoiceId == doc.Id && c.Scope == CorrectionScope.Source).ToListAsync(ct);
        var filled = new InvoiceContext { Doc = doc, Corrections = corrections }.ActiveCorrections(CorrectionScope.Source).Where(c => c.FilledFor is not null).ToList();
        if (filled.Count == 0)
        {
            throw new InvoiceException("Das ist schon zurückgenommen.");
        }

        var action = Guid.NewGuid();
        db.InvoiceCorrection.AddRange(filled.Select(f => new InvoiceCorrection
        {
            InvoiceId = doc.Id, Scope = CorrectionScope.Source, Key = f.Key, PreviousValue = f.Value, Reverted = true, Reason = CompletionTakenBack, UserName = user.Name, ActionId = action,
        }));
        await db.SaveChangesAsync(ct);
        await EventAsync(doc, CompletionTakenBack, "Für die XRechnung trägst du die Angaben selbst ein.", ct);
        await RefreshValuesAsync(doc, await db.InvoiceExtraction.FirstAsync(e => e.Id == doc.CurrentExtractionId, ct), CompletionTakenBack, ct);
    }

    /// <summary>What a person entered may help with the next invoice of this supplier, and what is taken back does not. Returns the name of the supplier when something was remembered.</summary>
    /// <param name="sawAccount">The person was told of every account that is new for the supplier (<see cref="UnseenAccountsAsync"/>).</param>
    private async Task<string?> LearnAsync(InvoiceDocument doc, InvoiceExtraction extraction, IReadOnlyCollection<string> keys, CancellationToken ct, bool sawAccount = false)
    {
        if (keys.Count == 0)
        {
            return null;
        }

        var extracted = InvoiceContext.Parse(extraction).Semantic;
        var corrections = await db.InvoiceCorrection.AsNoTracking().Where(c => c.InvoiceId == doc.Id && c.Scope == CorrectionScope.Source).ToListAsync(ct);
        var byHand = new InvoiceContext { Doc = doc, Corrections = corrections }.ActiveCorrections(CorrectionScope.Source).Where(c => c.FilledFor is null).ToList();
        return await suppliers.LearnAsync(new SupplierLesson(doc.Id, InvoiceContext.Apply(extracted, byHand), extracted, extraction.Text, keys, sawAccount) { ByHand = [.. byHand.Select(c => c.Key)] }, ct);
    }

    /// <summary>
    /// The accounts of an invoice that are new for its supplier and that the form did not name: with what the person typed the supplier is only known now, or the account is only there now.
    /// </summary>
    private async Task<IReadOnlyList<string>> UnseenAccountsAsync(InvoiceContext context, IEnumerable<(string Key, string? Value)> typed, IReadOnlyCollection<string> seen, CancellationToken ct)
    {
        var byHand = context.ActiveCorrections(CorrectionScope.Source).Where(c => c.FilledFor is null).Concat(typed.Select(t => new InvoiceCorrection { Scope = CorrectionScope.Source, Key = t.Key, Value = t.Value }));
        var document = InvoiceContext.Apply(context.Extracted, byHand);
        var parties = InvoiceParties.Of(document, context.Extracted, context.Extraction?.Text);
        return await suppliers.FindAsync(parties, ct) is { } match ? [.. new SupplierMemory(match, parties, document).NewAccounts.Except(seen)] : [];
    }
}
