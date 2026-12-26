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
public sealed record SupplierLesson(long InvoiceId, SemanticDocument Document, SemanticDocument Extracted, string? Text, IReadOnlyCollection<string> Keys, bool SawAccount);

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

    /// <summary>The supplier of an invoice; null when there is none it certainly is.</summary>
    public Task<Supplier?> FindAsync(InvoiceParties parties, CancellationToken ct = default) => FindAsync(db.Supplier.AsNoTracking(), parties, ct);

    private static async Task<Supplier?> FindAsync(IQueryable<Supplier> suppliers, InvoiceParties parties, CancellationToken ct)
    {
        if (!parties.IsNamed)
        {
            return null;
        }

        var (vat, tax, name) = (parties.VatId, parties.TaxNumber, parties.Name);
        var candidates = await suppliers.Include(s => s.Values)
            .Where(s => (vat != null && s.VatId == vat) || (tax != null && s.TaxNumber == tax) || (name != null && s.NameKey == name)).ToListAsync(ct);
        return candidates.Select(s => (Supplier: s, Sameness: parties.SamenessWith(s))).Where(c => c.Sameness > 0).OrderByDescending(c => c.Sameness).ThenByDescending(c => c.Supplier.UpdateDate).FirstOrDefault().Supplier;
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
        var found = FindingsOf(lesson);
        if (!parties.IsNamed || (found.IsEmpty && !lesson.SawAccount))
        {
            return null;
        }

        await Gate.WaitAsync(ct);
        try
        {
            var supplier = await FindAsync(db.Supplier, parties, ct);
            var isNew = supplier is null;
            if (supplier is null)
            {
                if (found.Values.Count == 0)
                {
                    return null;
                }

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
            var isChanged = (isNew || lesson.SawAccount) && AddAccounts(supplier, parties.Accounts);
            foreach (var (term, value) in found.Values)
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

            return found.Values.Count > 0 ? supplier.Name : null;
        }
        finally
        {
            Gate.Release();
        }
    }

    private static Findings FindingsOf(SupplierLesson lesson)
    {
        var found = new Findings([], [], []);
        var (read, now) = (lesson.Extracted.Items(SemanticCatalog.Lines), lesson.Document.Items(SemanticCatalog.Lines));
        var lines = Enumerable.Range(0, Math.Min(read.Count, now.Count)).Where(i => now[i].All("").Any()).ToList(); // a line a person took away is empty
        var groups = lesson.Keys.Where(IsNew).GroupBy(SupplierTerms.TermOf, StringComparer.OrdinalIgnoreCase).ToList();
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
    /// takes the new one back. At the document a value was entered at, it is put right without further ado.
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

            (known.IsCertain, known.PreviousValue, known.PreviousInvoiceId) = (true, null, null);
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
            if (known.IsCertain)
            {
                (known.PreviousValue, known.PreviousInvoiceId) = (known.Value, known.InvoiceId);
            }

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

        return true;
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
                    (known.InvoiceId, known.Value, known.IsCertain, known.PreviousValue, known.PreviousInvoiceId) = (null, value, true, null, null);
                }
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
