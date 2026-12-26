using InvoiceMesh.Core.Output;
using InvoiceMesh.Core.Semantics;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace InvoiceMesh.Services.Suppliers;

/// <summary>What a person entered at a document, for the memory of its supplier.</summary>
/// <param name="Document">The invoice with what people changed in it, without what was filled in.</param>
/// <param name="Extracted">The invoice as it was read.</param>
/// <param name="Text">Its pages as text, when it has any.</param>
/// <param name="Keys">The values the person changed in this go.</param>
/// <param name="SawAccount">The person was told of every account that is new for the supplier.</param>
public sealed record SupplierLesson(long InvoiceId, SemanticDocument Document, SemanticDocument Extracted, string? Text, IReadOnlyCollection<string> Keys, bool SawAccount)
{
    /// <summary>All values of the document a person entered, also earlier: they belong to somebody else once the supplier or the buyer was put right.</summary>
    public IReadOnlyCollection<string> ByHand { get; init; } = [];
}

/// <summary>A supplier in the list.</summary>
public sealed class SupplierRow
{
    public long Id { get; init; }

    public string Name { get; init; } = "";

    public string? VatId { get; init; }

    public string? TaxNumber { get; init; }

    public bool FillsIn { get; init; }

    public int Count { get; init; }

    public DateTime UpdateDate { get; init; }
}

/// <summary>A value on the page of a supplier: which one, and for whom.</summary>
public sealed record SupplierField(string Term, string? BuyerKey);

/// <summary>
/// What the invoices of a supplier do not say and a person entered once. Only values the invoice says nothing about are remembered: a corrected misreading is about one document. Everything that
/// writes here does it one after the other.
/// </summary>
public sealed class SupplierService(ImDbContext db, Completions completions, ActivityLogger log)
{
    private const int MaxAccounts = 20;

    private static readonly SemaphoreSlim Gate = new(1, 1);

    public IQueryable<SupplierRow> Rows => db.Supplier.AsNoTracking().Select(s => new SupplierRow
    {
        Id = s.Id, Name = s.Name, VatId = s.VatId, TaxNumber = s.TaxNumber, FillsIn = s.FillsIn, Count = s.Values.Count(v => v.Value != null), UpdateDate = s.UpdateDate,
    });

    public Task<Supplier?> LoadAsync(long id, CancellationToken ct = default) => db.Supplier.AsNoTracking().Include(s => s.Values).FirstOrDefaultAsync(s => s.Id == id, ct);

    /// <summary>The supplier of an invoice; null when no known one has its number, or its name and place.</summary>
    public Task<SupplierMatch?> FindAsync(InvoiceParties parties, CancellationToken ct = default) => FindAsync(db.Supplier.AsNoTracking(), parties, ct);

    private static async Task<SupplierMatch?> FindAsync(IQueryable<Supplier> suppliers, InvoiceParties parties, CancellationToken ct)
    {
        if (!parties.IsNamed)
        {
            return null;
        }

        var (vat, tax, name) = (parties.VatId, parties.TaxNumber, parties.Name);
        var candidates = await suppliers.Include(s => s.Values)
            .Where(s => (vat != null && s.VatId == vat) || (tax != null && s.TaxNumber == tax) || (name != null && s.NameKey == name)).ToListAsync(ct);
        var ranked = candidates.Select(s => (Supplier: s, Sameness: parties.SamenessWith(s), Name: name is not null && name == s.NameKey ? 2 : InvoiceParties.IsSameName(name, s.NameKey) ? 1 : 0)).Where(c => c.Sameness > 0)
            .OrderByDescending(c => c.Name).ThenByDescending(c => c.Sameness).ThenByDescending(c => parties.PostCode is not null && c.Supplier.PostCode == parties.PostCode).ThenByDescending(c => c.Supplier.UpdateDate).ToList();
        // Entries with the very name of the invoice are one company. Without a name, or with one that only fits, every other company that fits is in question, also one that is known by less.
        var isOneOfSeveral = ranked is [{ Name: 1 }, ..] && ranked.Where(c => c.Name == 1).Select(c => c.Supplier.NameKey ?? $"#{c.Supplier.Id}").Distinct().Count() > 1;
        return ranked.Count == 0 ? null : new SupplierMatch(ranked[0].Supplier, ranked[0].Name > 0, isOneOfSeveral);
    }

    // ------------------------------------------------------------------------------------------------------------ remembering

    /// <summary>What there is to learn from an entry, by term. The kind of an address goes with it and is null when the address needs none.</summary>
    /// <param name="Values">What can help the next invoice.</param>
    /// <param name="Derived">What follows from the invoice itself, and from the next one as well: it is not remembered, but it says that something else is not so.</param>
    /// <param name="TakenBack">What the person took away again, or what is about this one invoice only.</param>
    private sealed record Findings(Dictionary<SupplierTerm, string?> Values, Dictionary<SupplierTerm, string?> Derived, List<SupplierTerm> TakenBack)
    {
        public bool IsEmpty => Values.Count + Derived.Count + TakenBack.Count == 0;
    }

    /// <summary>Remembers what a person entered. Returns the name of the supplier when there was something to remember.</summary>
    public async Task<string?> LearnAsync(SupplierLesson lesson, CancellationToken ct = default)
    {
        var parties = InvoiceParties.Of(lesson.Document, lesson.Extracted, lesson.Text);
        var found = FindingsOf(lesson, lesson.Keys);
        var isRenamed = lesson.Keys.Any(InvoiceParties.Names);
        if (!isRenamed && (!parties.IsNamed || (found.IsEmpty && !lesson.SawAccount)))
        {
            return null;
        }

        await Gate.WaitAsync(ct);
        try
        {
            var match = await FindAsync(db.Supplier, parties, ct);
            var isUnclear = match is { IsOneOfSeveral: true } && parties.Name is null; // nobody can say which of two companies the invoice is from
            // Whom the document taught something before: it may have said another name or another buyer then.
            var taught = isRenamed || isUnclear ? await db.Supplier.Include(s => s.Values).Where(s => s.Values.Any(v => v.InvoiceId == lesson.InvoiceId || v.PreviousInvoiceId == lesson.InvoiceId)).ToListAsync(ct) : [];
            if (isUnclear && !isRenamed)
            {
                await CorrectAsync(taught, found, parties, lesson.InvoiceId, ct);
                return null;
            }

            // Another name is another company, also when it has the same number: it gets an entry of its own. Unless it is the one whose name or number was put right just now.
            var supplier = match is { IsCertain: true } ? match.Supplier : taught.Find(s => IsItsOwn(s, lesson));

            var moved = Unlearn(taught, supplier, parties.Buyer, lesson.InvoiceId);
            var isNew = supplier is null;
            var values = found.Values;
            // What was entered before the name was: until then nobody knew whose it is.
            var isFirst = isRenamed && (isNew || (taught.Count == 0 && !lesson.Extracted.Has("BT-27") && !lesson.Extracted.Has("BT-28")));
            if (moved.Count > 0 || isFirst)
            {
                // Of an address and its kind both or none: the kind of this one says nothing about another one that is known.
                foreach (var (term, value) in FindingsOf(lesson, lesson.ByHand).Values.Where(v => (isFirst || moved.Contains(v.Key)) && !values.ContainsKey(v.Key)
                             && (supplier is null || Known(supplier, SupplierTerms.Find(SupplierTerms.OwnerOf(v.Key.Id) ?? v.Key.Id)!, parties) is null)).ToList())
                {
                    values.Add(term, value);
                }
            }

            if (supplier is null && (!parties.IsNamed || values.Count == 0 || isUnclear))
            {
                await db.SaveChangesAsync(ct);
                await QueueAsync(taught, moved, lesson, ct);
                return null;
            }

            if (supplier is null)
            {
                supplier = new Supplier();
                db.Supplier.Add(supplier);
            }

            if (parties.PostCode is not null && supplier.PostCode is not null && parties.PostCode != supplier.PostCode)
            {
                // Another place: what is known of the old address is only a proposal from now on. Not what was entered at this very document: there the postcode was a slip.
                supplier.Values.Where(v => SupplierTerms.IsSellerAddress(v.Term) && v.InvoiceId != lesson.InvoiceId).ToList().ForEach(v => v.IsCertain = false);
            }

            // Cut like the name of the document: it also goes into messages, and a file may hold any length.
            var name = lesson.Document.Get("BT-27") ?? lesson.Document.Get("BT-28") ?? (isNew ? parties.VatId ?? parties.TaxNumber! : supplier.Name);
            supplier.Name = name.Length > InvoiceParties.MaxLength ? name[..InvoiceParties.MaxLength] : name;
            supplier.NameKey = parties.Name ?? supplier.NameKey;
            supplier.VatId = parties.VatId ?? supplier.VatId;
            supplier.TaxNumber = parties.TaxNumber ?? supplier.TaxNumber;
            supplier.PostCode = parties.PostCode ?? supplier.PostCode;
            Touch(supplier);
            // An account is known because a person was told of it, or because there was nobody to compare it with. Another company with the same number is somebody: the form names what is new there.
            var isChanged = AddAccounts(supplier, lesson.SawAccount || (isNew && match is null) ? parties.Accounts : isNew ? [.. parties.Accounts.Where(SupplierMemory.AccountsOf(match!.Supplier).Contains)] : []);
            foreach (var (term, value) in values)
            {
                isChanged |= Remember(supplier, term, value, parties, lesson.InvoiceId);
            }

            foreach (var (term, value) in found.Derived.Where(d => Known(supplier, d.Key, parties) is not null))
            {
                isChanged |= Known(supplier, term, parties) is { PreviousValue: null } known && known.InvoiceId == lesson.InvoiceId ? supplier.Values.Remove(known) : Remember(supplier, term, value, parties, lesson.InvoiceId);
            }

            foreach (var term in found.TakenBack)
            {
                isChanged |= TakeBack(supplier, term, parties, lesson.InvoiceId);
            }

            supplier.IsPending |= isChanged;
            await db.SaveChangesAsync(ct);
            if (isChanged)
            {
                completions.Add(supplier);
            }

            await QueueAsync(taught.Where(s => s != supplier), moved, lesson, ct);
            return values.Count > 0 ? supplier.Name : null;
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>Puts right what a document taught before, and remembers nothing new: for one that can be from two companies.</summary>
    private async Task CorrectAsync(List<Supplier> taught, Findings found, InvoiceParties parties, long invoiceId, CancellationToken ct)
    {
        foreach (var supplier in taught)
        {
            bool IsFromHere(SupplierTerm term) => Known(supplier, SupplierTerms.Find(SupplierTerms.OwnerOf(term.Id) ?? term.Id)!, parties) is { } known && (known.InvoiceId == invoiceId || known.PreviousInvoiceId == invoiceId);
            var isChanged = false;
            foreach (var (term, value) in found.Values.Where(v => IsFromHere(v.Key)).ToList())
            {
                isChanged |= Remember(supplier, term, value, parties, invoiceId);
            }

            foreach (var term in found.TakenBack.Concat(found.Derived.Keys))
            {
                isChanged |= TakeBack(supplier, term, parties, invoiceId);
            }

            if (isChanged)
            {
                Touch(supplier);
                supplier.IsPending = true;
                await db.SaveChangesAsync(ct);
                completions.Add(supplier);
            }
        }
    }

    /// <summary>Whether a supplier is known from this document alone, or by the very name or number that was put right in it.</summary>
    private static bool IsItsOwn(Supplier supplier, SupplierLesson lesson)
        => supplier.Values.Exists(v => v.InvoiceId == lesson.InvoiceId)
            && (supplier.Values.TrueForAll(v => v.InvoiceId is null || v.InvoiceId == lesson.InvoiceId)
                || supplier.Values.Exists(v => v.InvoiceId == lesson.InvoiceId && InvoiceParties.NamesSeller(v.Term) && lesson.Keys.Contains(v.Term, StringComparer.OrdinalIgnoreCase)));

    /// <summary>Takes back what the document taught about another supplier or for another buyer than it names now. Returns the terms.</summary>
    private HashSet<SupplierTerm> Unlearn(List<Supplier> taught, Supplier? supplier, string buyer, long invoiceId)
    {
        var terms = new HashSet<SupplierTerm>();
        foreach (var other in taught)
        {
            var wrong = other.Values.Where(v => (v.InvoiceId == invoiceId || v.PreviousInvoiceId == invoiceId) && (other != supplier || (v.BuyerKey is not null && v.BuyerKey != buyer))).ToList();
            if (wrong.Count == 0)
            {
                continue;
            }

            foreach (var value in wrong)
            {
                TakeBack(other, value, invoiceId);
                terms.UnionWith(SupplierTerms.Find(value.Term) is { } term ? [term] : []);
            }

            if (other != supplier && other.Values.Count == 0)
            {
                db.Supplier.Remove(other);
                continue;
            }

            Touch(other);
            other.IsPending = true;
        }

        return terms;
    }

    /// <summary>
    /// What has to be looked at after a document turned out to be from or for somebody else: the suppliers it taught, and the documents that took over something from it. With another buyer that is
    /// what belongs to the buyer, with another seller everything.
    /// </summary>
    private async Task QueueAsync(IEnumerable<Supplier> taught, HashSet<SupplierTerm> moved, SupplierLesson lesson, CancellationToken ct)
    {
        foreach (var other in taught.Where(s => s.IsPending && db.Entry(s).State != EntityState.Detached))
        {
            completions.Add(other);
        }

        var isOther = lesson.Keys.Any(InvoiceParties.NamesSeller);
        var keys = moved.Where(t => t.Kind == SupplierTermKind.Buyer).Select(t => t.Id).ToList();
        foreach (var id in !isOther && keys.Count == 0 ? []
                     : await db.InvoiceCorrection.AsNoTracking().Where(c => c.FilledFromId == lesson.InvoiceId && !c.Reverted && (isOther || keys.Contains(c.Key))).Select(c => c.InvoiceId).Distinct().ToListAsync(ct))
        {
            completions.AddDocument(id);
        }
    }

    /// <param name="changed">The values of the document that are looked at.</param>
    private static Findings FindingsOf(SupplierLesson lesson, IReadOnlyCollection<string> changed)
    {
        var found = new Findings([], [], []);
        var (read, now) = (lesson.Extracted.Items(SemanticCatalog.Lines), lesson.Document.Items(SemanticCatalog.Lines));
        var lines = Enumerable.Range(0, Math.Min(read.Count, now.Count)).Where(i => now[i].All("").Any()).ToList(); // a line a person took away is empty
        var groups = changed.Where(IsNew).GroupBy(SupplierTerms.TermOf, StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var group in groups)
        {
            // The kind of an address that changed as well is looked at together with the address.
            if (SupplierTerms.Find(group.Key) is not { } term || (SupplierTerms.OwnerOf(term.Id) is { } owner && groups.Exists(g => string.Equals(g.Key, owner, StringComparison.OrdinalIgnoreCase))))
            {
                continue;
            }

            // One value for all lines says something about the supplier, two different ones only about this invoice. So all lines are asked, also those the person did not touch.
            var itemGroup = SemanticCatalog.Field(term.Id)?.Group;
            var keys = itemGroup == SemanticCatalog.Lines ? lines.Select(i => $"{SemanticCatalog.Lines}[{i + 1}]/{term.Id}").Where(IsNew).ToList()
                : group.Where(k => k.Contains('/', StringComparison.Ordinal) == itemGroup is not null).ToList();
            var values = keys.Select(k => lesson.Document.Lookup(k)?.Value).Distinct(StringComparer.Ordinal).ToList();
            if (values.Count != 1)
            {
                continue;
            }

            var scheme = SupplierTerms.SchemeOf(term.Id) is { } id && !lesson.Extracted.Has(id) ? SupplierTerms.Find(id) : null;
            if (values[0] is not { } value || !SupplierTerms.IsWorthKeeping(term.Id, value) || IsNumberOfThisInvoice(term.Id, value))
            {
                found.TakenBack.Add(term);
                if (scheme is not null)
                {
                    found.TakenBack.Add(scheme);
                }

                continue;
            }

            var target = XRechnungGaps.FollowsFrom(lesson.Document, keys[0]) == value ? found.Derived : found.Values;
            target[term] = value;
            if (scheme is not null)
            {
                target[scheme] = lesson.Document.Get(scheme.Id); // an address that needs no kind any more has none
            }
        }

        return found;

        // A line a person added is not one the supplier wrote; a row of the tax is, it was only not printed.
        bool IsNew(string key) => lesson.Extracted.Lookup(key) is null
            && (!SemanticDocument.TryParseItemKey(key, out var group, out var index, out _) || group != SemanticCatalog.Lines || index < lesson.Extracted.Items(group).Count);

        // An order number as the reference of the buyer is right on one invoice only.
        bool IsNumberOfThisInvoice(string id, string value) => id == "BT-10" && NumbersOfInvoice.Any(n => InvoiceParties.Plain(lesson.Document.Get(n)) is { } number && number == InvoiceParties.Plain(value));
    }

    private static readonly string[] NumbersOfInvoice = ["BT-1", "BT-11", "BT-12", "BT-13", "BT-14", "BT-15", "BT-16", "BT-17", "BT-18"];

    private static SupplierValue? Known(Supplier supplier, SupplierTerm term, InvoiceParties parties)
        => supplier.Values.Find(v => v.Term == term.Id && v.BuyerKey == (term.Kind == SupplierTermKind.Buyer ? parties.Buyer : null));

    /// <summary>
    /// The first value is certain. Another one at another document is a proposal until it was entered a second time, and the one before is kept with it: it counts again when a person enters it or
    /// takes the new one back. When a third one comes before that, nobody knows any more which of the others was right. At the document a value was entered at, it is put right without further ado.
    /// </summary>
    private static bool Remember(Supplier supplier, SupplierTerm term, string? value, InvoiceParties parties, long invoiceId)
    {
        var isOfBuyer = term.Kind == SupplierTermKind.Buyer;
        if (Known(supplier, term, parties) is not { } known)
        {
            if (value is not null)
            {
                supplier.Values.Add(new SupplierValue { Term = term.Id, Value = value, BuyerKey = isOfBuyer ? parties.Buyer : null, BuyerName = isOfBuyer ? parties.BuyerName : null, InvoiceId = invoiceId });
            }

            return value is not null;
        }

        known.BuyerName = isOfBuyer ? parties.BuyerName ?? known.BuyerName : null;
        if (known.Value == value)
        {
            if (known.IsCertain || known.InvoiceId == invoiceId)
            {
                return false;
            }

            // The document that confirmed it is the one to put it right at.
            (known.IsCertain, known.InvoiceId, known.PreviousValue, known.PreviousInvoiceId) = (true, invoiceId, null, null);
        }
        else if (known.PreviousValue is not null && known.PreviousValue == value)
        {
            Restore(known);
        }
        else if (known.InvoiceId == invoiceId)
        {
            known.Value = value;
        }
        else if (!known.IsCertain && known.PreviousInvoiceId == invoiceId)
        {
            (known.PreviousValue, known.PreviousInvoiceId) = (value, value is null ? null : invoiceId);
        }
        else
        {
            (known.PreviousValue, known.PreviousInvoiceId) = known.IsCertain ? (known.Value, known.InvoiceId) : (null, null);
            (known.Value, known.InvoiceId, known.IsCertain) = (value, invoiceId, false);
        }

        if (known.Value is null && known.PreviousValue is null)
        {
            supplier.Values.Remove(known);
        }

        return true;
    }

    /// <summary>A person took a value away again where it had been entered: what was known before counts, or nothing.</summary>
    private static bool TakeBack(Supplier supplier, SupplierTerm term, InvoiceParties parties, long invoiceId)
    {
        if (Known(supplier, term, parties) is not { } known || (known.InvoiceId != invoiceId && known.PreviousInvoiceId != invoiceId))
        {
            return false;
        }

        TakeBack(supplier, known, invoiceId);
        return true;
    }

    private static void TakeBack(Supplier supplier, SupplierValue known, long invoiceId)
    {
        if (known.InvoiceId == invoiceId)
        {
            Restore(known);
        }
        else
        {
            (known.PreviousValue, known.PreviousInvoiceId) = (null, null);
        }

        if (known.Value is null)
        {
            supplier.Values.Remove(known);
        }

        Renumber(supplier, known.Term, known.Value);
    }

    /// <summary>A number of the supplier that no invoice prints is only known as long as it is remembered: with another one it is looked for by that.</summary>
    private static void Renumber(Supplier supplier, string term, string? value)
    {
        if (term == "BT-31")
        {
            supplier.VatId = InvoiceParties.VatOf(value);
        }
        else if (term == "BT-32")
        {
            supplier.TaxNumber = InvoiceParties.TaxNumberOf(value);
        }
    }

    private static void Restore(SupplierValue known)
        => (known.Value, known.InvoiceId, known.IsCertain, known.PreviousValue, known.PreviousInvoiceId) = (known.PreviousValue, known.PreviousInvoiceId, true, null, null);

    /// <summary>A changed value is a change of the supplier: the date of the last one is what the worker compares.</summary>
    private void Touch(Supplier supplier)
    {
        if (db.Entry(supplier).State == EntityState.Unchanged)
        {
            db.Entry(supplier).State = EntityState.Modified;
        }
    }

    private static bool AddAccounts(Supplier supplier, IReadOnlyList<string> accounts)
    {
        var known = SupplierMemory.AccountsOf(supplier);
        var added = accounts.Where(a => !known.Contains(a)).ToList();
        if (added.Count == 0)
        {
            return false;
        }

        supplier.Accounts = string.Join('\n', SupplierMemory.AccountsOf(supplier).Concat(added).TakeLast(MaxAccounts));
        return true;
    }

    // ------------------------------------------------------------------------------------------------------------ the page of a supplier

    /// <summary>Takes over what a person changed on the page: an empty field is forgotten. False when the supplier is not there any more.</summary>
    /// <param name="fillsIn">Null when the person left it as it was; so with every value and every account that is not named.</param>
    /// <param name="removedAccounts">Those that are new again: the next invoice with one of them waits for a person.</param>
    public async Task<bool> SaveAsync(long id, bool? fillsIn, IReadOnlyDictionary<SupplierField, string?> values, IReadOnlyCollection<string> removedAccounts, CancellationToken ct = default)
    {
        await Gate.WaitAsync(ct);
        try
        {
            if (await db.Supplier.Include(s => s.Values).FirstOrDefaultAsync(s => s.Id == id, ct) is not { } supplier)
            {
                return false;
            }

            Touch(supplier);
            supplier.FillsIn = fillsIn ?? supplier.FillsIn;
            supplier.Accounts = string.Join('\n', SupplierMemory.AccountsOf(supplier).Except(removedAccounts));
            var buyers = supplier.Values.Where(v => v is { BuyerKey: not null, BuyerName: not null }).GroupBy(v => v.BuyerKey!).ToDictionary(g => g.Key, g => g.First().BuyerName);
            foreach (var (field, value) in values)
            {
                var known = supplier.Values.Find(v => v.Term == field.Term && v.BuyerKey == field.BuyerKey);
                if (string.IsNullOrWhiteSpace(value))
                {
                    if (known is not null)
                    {
                        supplier.Values.Remove(known);
                    }
                }
                else if (known is null)
                {
                    supplier.Values.Add(new SupplierValue { Term = field.Term, BuyerKey = field.BuyerKey, BuyerName = field.BuyerKey is { } key ? buyers.GetValueOrDefault(key) : null, Value = value });
                }
                else if (known.Value != value)
                {
                    // Whoever writes it here says that it is so. It is no value of a document any more.
                    Settle(known);
                    known.Value = value;
                }

                Renumber(supplier, field.Term, value);
            }

            foreach (var (address, buyer) in values.Keys.Select(f => (SupplierTerms.OwnerOf(f.Term) ?? f.Term, f.BuyerKey)).Where(f => SupplierTerms.SchemeOf(f.Item1) is not null).Distinct())
            {
                // An address and its kind are one thing: who changes one of them has said that both are so. Only the kind of a number goes when an e-mail address takes its place, which needs none.
                var scheme = SupplierTerms.SchemeOf(address)!;
                var pair = supplier.Values.Where(v => v.BuyerKey == buyer && (v.Term == address || v.Term == scheme)).ToList();
                pair.ForEach(Settle);
                var isOther = !values.ContainsKey(new SupplierField(scheme, buyer)) && pair.Find(p => p.Term == address)?.Value is { } now && !SupplierTerms.IsKindOf(now, pair.Find(p => p.Term == scheme)?.Value);
                supplier.Values.RemoveAll(v => pair.Contains(v) && (v.Value is null || !pair.Exists(p => p.Term == address) || (isOther && v.Term == scheme)));
            }

            supplier.IsPending = true;
            await db.SaveChangesAsync(ct);
            completions.Add(supplier);
            await log.LogAsync("Lieferant geändert", nameof(Supplier), supplier.Id, supplier.Name);
            return true;
        }
        finally
        {
            Gate.Release();
        }
    }

    private static void Settle(SupplierValue known) => (known.InvoiceId, known.IsCertain, known.PreviousValue, known.PreviousInvoiceId) = (null, true, null, null);

    /// <summary>Forgets a supplier. The documents keep what they have. Returns the name, or null when it was gone already.</summary>
    public async Task<string?> ForgetAsync(long id, CancellationToken ct = default)
    {
        await Gate.WaitAsync(ct);
        try
        {
            if (await db.Supplier.FirstOrDefaultAsync(s => s.Id == id, ct) is not { } supplier)
            {
                return null;
            }

            db.Supplier.Remove(supplier);
            await db.SaveChangesAsync(ct);
            await log.LogAsync("Lieferant vergessen", nameof(Supplier), id, supplier.Name);
            return supplier.Name;
        }
        finally
        {
            Gate.Release();
        }
    }
}
