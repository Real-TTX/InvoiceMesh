using InvoiceMesh.Core.Output;
using InvoiceMesh.Core.Semantics;
using InvoiceMesh.Data.Entities;

namespace InvoiceMesh.Services.Suppliers;

/// <summary>The supplier an invoice is likely from.</summary>
/// <param name="IsSameName">The name on the invoice does not say that it is another company with the same number.</param>
/// <param name="IsOneOfSeveral">Another one fits as well: two companies of one group have the same number, and the invoice does not say which of them it is from.</param>
public sealed record SupplierMatch(Supplier Supplier, bool IsSameName, bool IsOneOfSeveral)
{
    public bool IsCertain => IsSameName && !IsOneOfSeveral;
}

/// <summary>What is remembered of a supplier, as it applies to one invoice.</summary>
/// <param name="document">The invoice with what people changed in it, without what was filled in.</param>
public sealed class SupplierMemory(SupplierMatch match, InvoiceParties parties, SemanticDocument document)
{
    /// <summary>Where a remembered value comes from, as a part of a sentence. It is also what tells it from one that follows from the invoice.</summary>
    public const string Reason = "wie zuletzt bei diesem Lieferanten";

    private readonly HashSet<string> _accounts = AccountsOf(match.Supplier);

    public Supplier Supplier => match.Supplier;

    /// <summary>The accounts on the invoice nobody has seen on one of this supplier yet.</summary>
    public IReadOnlyList<string> NewAccounts => [.. parties.Accounts.Where(a => !_accounts.Contains(a))];

    public bool HasNewAccount => NewAccounts.Count > 0;

    /// <summary>
    /// Whether what is certain may be filled in without a person. Not when the invoice has another name than the supplier although the number is the same, or none and there are two of them: two
    /// companies of one group share a tax number and an address, but not the contact.
    /// </summary>
    public bool FillsIn => Supplier.FillsIn && !HasNewAccount && match.IsCertain;

    /// <summary>The value for a key of the document; null when there is none, or none that is certain.</summary>
    public KnownValue? Of(string key, bool onlyCertain)
    {
        var id = SupplierTerms.TermOf(key);
        if (SupplierTerms.Find(id) is not { } term || (term.Kind != SupplierTermKind.Invoice && key.Contains('/', StringComparison.Ordinal)) || Find(key) is not { Value: { } value } row)
        {
            return null;
        }

        // The kind of an address belongs to that address: it says nothing about another one.
        if (SupplierTerms.OwnerOf(id) is { } owner && document.Get(owner) is { } said && SupplierTerms.Find(owner) is { } ownerTerm && Remembered(ownerTerm)?.Value != said)
        {
            return null;
        }

        // Neither can an address have the kind that was known before it: the one of an e-mail address is none of a number.
        if (id is "BT-34-scheme" or "BT-49-scheme" && (document.Get(SupplierTerms.OwnerOf(id)!) ?? Remembered(SupplierTerms.Find(SupplierTerms.OwnerOf(id)!)!)?.Value) is { } address && !SupplierTerms.IsKindOf(address, value))
        {
            return null;
        }

        return !onlyCertain || (row.IsCertain && SupplierTerms.IsCertain(id, value) && Fits(term)) ? new KnownValue(value, Reason) : null;
    }

    /// <summary>
    /// What a value that was filled in is now that it was put right at the document it came from: what that document says today, else what is certain. Null when there is nothing any more, or
    /// nothing that may be filled in without a person, or when the supplier turned out to be another one.
    /// </summary>
    public (string Value, long? InvoiceId)? Follow(string key, long from)
    {
        var row = match.IsCertain ? Find(key) : null;
        var (value, invoice) = row is null ? (null, null) : row.InvoiceId == from ? (row.Value, from) : row.PreviousInvoiceId == from ? (row.PreviousValue, from) : row.IsCertain ? (row.Value, row.InvoiceId) : (null, (long?)null);
        return value is not null && SupplierTerms.IsCertain(SupplierTerms.TermOf(key), value) ? (value, invoice) : null;
    }

    /// <summary>
    /// Whether a person said something else for this supplier than what follows from the invoice. Then that is no answer, only a proposal: somebody chose a direct debit although an account stands
    /// on the invoice. In a line or a tax row the invoice itself decides.
    /// </summary>
    public bool Contradicts(string key, string value)
        => !key.Contains('/', StringComparison.Ordinal) && Find(key) is { Value: { } said } && !SupplierTerms.IsSame(SupplierTerms.TermOf(key), said, value);

    /// <summary>What is remembered for a key of the document, certain or not.</summary>
    public SupplierValue? Find(string key) => SupplierTerms.Find(SupplierTerms.TermOf(key)) is { } term ? Remembered(term) : null;

    private SupplierValue? Remembered(SupplierTerm term)
        => Supplier.Values.Find(v => v.Term == term.Id && v.BuyerKey == (term.Kind == SupplierTermKind.Buyer ? parties.Buyer : null));

    /// <summary>
    /// A buyer the invoice does not name can be anybody. The rest of an address belongs to the part the invoice says: a supplier that moved would get a street in the old town.
    /// </summary>
    private bool Fits(SupplierTerm term)
        => term.Kind == SupplierTermKind.Buyer ? parties.Buyer.Length > 0
            : !SupplierTerms.IsSellerAddress(term.Id) || (document.Get("BT-38") is null ? document.Get("BT-35") is null && document.Get("BT-37") is null : parties.PostCode == Supplier.PostCode);

    public static HashSet<string> AccountsOf(Supplier supplier) => [.. (supplier.Accounts ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
}
