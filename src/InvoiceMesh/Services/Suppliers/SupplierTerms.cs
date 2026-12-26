using System.Text.RegularExpressions;
using InvoiceMesh.Core.Semantics;

namespace InvoiceMesh.Services.Suppliers;

public enum SupplierTermKind
{
    /// <summary>Of the supplier itself: the same on every invoice.</summary>
    Seller,

    /// <summary>Of the buyer, as this supplier writes to them.</summary>
    Buyer,

    /// <summary>Of the goods and the payment: likely the same, never certain.</summary>
    Invoice,
}

/// <summary>A business term that is worth remembering.</summary>
public sealed record SupplierTerm(string Id, SupplierTermKind Kind);

/// <summary>
/// What is remembered of a supplier. Amounts, dates and numbers of an invoice are never among it, and neither is an account: what the invoice does not say about these a person has to look up. What
/// decides about money (the terms and the kind of payment, the tax) is only ever proposed.
/// </summary>
public static partial class SupplierTerms
{
    public static readonly IReadOnlyList<SupplierTerm> All =
    [
        .. Of(SupplierTermKind.Seller, "BT-27", "BT-34", "BT-34-scheme", "BT-41", "BT-42", "BT-43", "BT-29", "BT-29-scheme", "BT-30", "BT-30-scheme", "BT-31", "BT-32", "BT-35", "BT-36", "BT-38", "BT-37", "BT-39", "BT-40"),
        .. Of(SupplierTermKind.Buyer, "BT-10", "BT-44", "BT-49", "BT-49-scheme", "BT-46", "BT-46-scheme", "BT-48", "BT-50", "BT-51", "BT-53", "BT-52", "BT-54", "BT-55"),
        .. Of(SupplierTermKind.Invoice, "BT-130", "BT-20", "BT-81", "BT-151", "BT-118", "BT-120", "BT-121"),
    ];

    private static readonly Dictionary<string, SupplierTerm> ById = All.ToDictionary(t => t.Id, StringComparer.OrdinalIgnoreCase);

    private const string Scheme = "-scheme";

    private const string Mail = "EM";

    private static readonly string[] SellerAddress = ["BT-35", "BT-36", "BT-37", "BT-38", "BT-39"];

    public static SupplierTerm? Find(string id) => ById.GetValueOrDefault(id);

    /// <summary>The term of a key of the document: "BT-130" for "BG-25[2]/BT-130".</summary>
    public static string TermOf(string key) => key[(key.LastIndexOf('/') + 1)..];

    /// <summary>The term the kind of an address or a number belongs to ("BT-34" for "BT-34-scheme"), or null.</summary>
    public static string? OwnerOf(string id) => id.EndsWith(Scheme, StringComparison.OrdinalIgnoreCase) ? id[..^Scheme.Length] : null;

    public static string? SchemeOf(string id) => ById.ContainsKey(id + Scheme) ? id + Scheme : null;

    /// <summary>Whether an electronic address can be of a kind: an e-mail address is no number of a register, and nothing else is an e-mail address.</summary>
    public static bool IsKindOf(string address, string? kind) => address.Contains('@', StringComparison.Ordinal) ? string.IsNullOrWhiteSpace(kind) || kind == Mail : !string.IsNullOrWhiteSpace(kind) && kind != Mail;

    public static bool IsSellerAddress(string id) => SellerAddress.Contains(id, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Whether a value may be filled in without a person. A unit only when it is the one that says nothing: hours on an invoice about paper would be wrong. A Leitweg-ID belongs to one office,
    /// and paper does not say for certain which one an invoice went to.
    /// </summary>
    public static bool IsCertain(string id, string value) => Find(id) switch
    {
        null => false,
        { Kind: SupplierTermKind.Invoice } => id == "BT-130" && CodeNames.Unit(value) == CodeNames.Unit("C62"),
        _ => id != "BT-10" || !LeitwegId().IsMatch(value.Trim()),
    };

    /// <summary>Whether two values say the same: a transfer (30) and a SEPA transfer (58) are both one.</summary>
    public static bool IsSame(string id, string one, string other) => one == other || (id == "BT-81" && one is "30" or "58" && other is "30" or "58");

    /// <summary>Whether a value can be one for the next invoice too: payment terms with a day or an amount in them belong to one invoice.</summary>
    public static bool IsWorthKeeping(string id, string value) => value.Length <= 1000 && (id != "BT-20" || !DayOrAmount().IsMatch(value));

    private static IEnumerable<SupplierTerm> Of(SupplierTermKind kind, params string[] ids) => ids.Select(id => new SupplierTerm(id, kind));

    [GeneratedRegex("^[0-9]{2,12}(-[A-Za-z0-9]{1,30})?-[0-9]{2}$")]
    private static partial Regex LeitwegId();

    [GeneratedRegex(@"\d{1,2}\.\s?\d{1,2}\.|\d{4}-\d{2}-\d{2}|\d{1,2}/\d{1,2}/\d{2}|\d{1,2}\.\s?\p{L}{3,9}\.?\s+\d{4}|BASISBETRAG|\d[.,]\d{2}\s*(?:€|EUR)", RegexOptions.IgnoreCase)]
    private static partial Regex DayOrAmount();
}
