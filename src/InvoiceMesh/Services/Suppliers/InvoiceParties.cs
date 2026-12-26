using System.Security.Cryptography;
using System.Text;
using InvoiceMesh.Core.Extraction;
using InvoiceMesh.Core.Semantics;
using InvoiceMesh.Data.Entities;

namespace InvoiceMesh.Services.Suppliers;

/// <summary>
/// Who an invoice is from and who it is for, in a form that can be compared. A wrong supplier would put wrong values into an invoice, so only what is certain makes two of them the same.
/// </summary>
/// <param name="Buyer">The fingerprint of everything the invoice says about the buyer; empty when it says nothing.</param>
/// <param name="BuyerName">The same in words: name and address, so that two branches can be told apart.</param>
public sealed record InvoiceParties(string? VatId, string? TaxNumber, string? Name, string? PostCode, string Buyer, string? BuyerName, IReadOnlyList<string> Accounts)
{
    /// <summary>What is compared is also what is indexed: nobody has a name this long.</summary>
    public const int MaxLength = 300;

    private static readonly string[] SellerTerms = ["BT-27", "BT-28", "BT-31", "BT-32", "BT-38"];

    private static readonly string[] BuyerTerms = ["BT-44", "BT-45", "BT-50", "BT-51", "BT-53", "BT-56"];

    /// <summary>Whether a key of the document says who the invoice is from.</summary>
    public static bool NamesSeller(string key) => SellerTerms.Contains(key, StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether a key of the document says who the invoice is from or who it is for.</summary>
    public static bool Names(string key) => NamesSeller(key) || BuyerTerms.Contains(key, StringComparer.OrdinalIgnoreCase);

    /// <param name="document">The invoice with what people changed in it, without what was filled in.</param>
    /// <param name="extracted">The invoice as it was read. The buyer is what the invoice says: what a person added there is missing on the next one again.</param>
    /// <param name="text">Its pages as text. The reader takes the first account it finds; a second one below it is as new as the first.</param>
    public static InvoiceParties Of(SemanticDocument document, SemanticDocument extracted, string? text)
    {
        var said = BuyerTerms.Where(extracted.Has).Select(document.Get).OfType<string>().ToList();
        var buyer = BuyerTerms.Select(t => extracted.Has(t) ? Plain(document.Get(t)) : null).ToList();
        HashSet<string?> ofBuyer = [AccountOf(document.Get("BT-91")), AccountOf(extracted.Get("BT-91"))];
        var accounts = new[] { document.Get("BT-84") }.Concat(document.Items(SemanticCatalog.FurtherAccounts).Select(i => i.Get("BT-84"))).Concat(TextValues.FindIbans(text ?? "").Select(i => i.Iban))
            .Select(AccountOf).OfType<string>().Where(a => !ofBuyer.Contains(a)).Distinct(StringComparer.Ordinal);
        return new InvoiceParties(
            VatOf(document.Get("BT-31")), TaxNumberOf(document.Get("BT-32")), Plain(document.Get("BT-27") ?? document.Get("BT-28")), Plain(document.Get("BT-38")),
            buyer.TrueForAll(b => b is null) ? "" : Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('|', buyer)))), said.Count == 0 ? null : Cut(string.Join(", ", said)), [.. accounts]);

        static string Cut(string name) => name.Length > MaxLength ? name[..MaxLength] : name;
    }

    /// <summary>The pair of supplier and buyer as one text; what was filled in for one pair does not belong to another one.</summary>
    /// <param name="knownAs">The name of the supplier when the invoice does not say it.</param>
    public string PairOf(string? knownAs) => string.Join('#', VatId ?? TaxNumber ?? PostCode, Name ?? knownAs, Buyer);

    /// <summary>Whether a text of <see cref="PairOf"/> is about this supplier and this buyer. With a number the name may be read a little differently; without one the name is what counts.</summary>
    public bool IsPair(string? pair)
        => pair?.Split('#') is [var id, var name, var buyer] && buyer == Buyer && id == (VatId ?? TaxNumber ?? PostCode ?? "")
            && (VatId is null && TaxNumber is null ? name == Name : IsSameName(name.Length == 0 ? null : name, Name));

    /// <summary>The name of the supplier in a text of <see cref="PairOf"/>; null when nobody knew it.</summary>
    public static string? NameIn(string pair) => pair.Split('#') is [_, { Length: > 0 } name, _] ? name : null;

    /// <summary>Whether another invoice is from the same supplier, as far as both say it.</summary>
    public bool IsSameSeller(InvoiceParties other)
        => (VatId is null || other.VatId is null ? TaxNumber is null || other.TaxNumber is null || TaxNumber == other.TaxNumber : VatId == other.VatId) && IsSameName(Name, other.Name);

    /// <summary>Whether the invoice says enough about the supplier to know it again.</summary>
    public bool IsNamed => VatId is not null || TaxNumber is not null || (Name is not null && PostCode is not null);

    /// <summary>
    /// How sure it is that this is the supplier: 0 for "another one", the higher the better. A number that is there on both sides decides, but not alone: a reader that took the number of the buyer
    /// for the one of the supplier would make all suppliers one. So the name or the postcode has to say the same, unless the invoice has neither.
    /// </summary>
    public int SamenessWith(Supplier supplier)
    {
        var (sameName, samePlace) = (Name is not null && Name == supplier.NameKey, PostCode is not null && PostCode == supplier.PostCode);
        var isPlausible = sameName || samePlace || (Name is null && PostCode is null);
        return VatId is not null && supplier.VatId is not null ? (VatId == supplier.VatId && isPlausible ? 3 : 0)
            : TaxNumber is not null && supplier.TaxNumber is not null ? (TaxNumber == supplier.TaxNumber && isPlausible ? 2 : 0)
            : sameName && samePlace ? 1 : 0;
    }

    /// <summary>
    /// Whether two names in their <see cref="Plain"/> form can be the same, for a supplier whose number is the same: one has a part more, or a letter or two were read wrongly. A name that is not
    /// there contradicts nothing.
    /// </summary>
    public static bool IsSameName(string? one, string? other)
    {
        if (one is null || other is null || one.Contains(other, StringComparison.Ordinal) || other.Contains(one, StringComparison.Ordinal))
        {
            return true;
        }

        var allowed = Math.Min(one.Length, other.Length) / 8;
        if (Math.Abs(one.Length - other.Length) > allowed)
        {
            return false;
        }

        // How many letters have to be changed, added or left out to make one of the other.
        var row = Enumerable.Range(0, other.Length + 1).ToArray();
        for (var i = 1; i <= one.Length; i++)
        {
            var corner = row[0];
            row[0] = i;
            for (var j = 1; j <= other.Length; j++)
            {
                (corner, row[j]) = (row[j], Math.Min(Math.Min(row[j], row[j - 1]) + 1, corner + (one[i - 1] == other[j - 1] ? 0 : 1)));
            }
        }

        return row[^1] <= allowed;
    }

    /// <summary>Letters and digits only, small: "Muster GmbH &amp; Co. KG" and "MUSTER GmbH&amp;Co.KG" are the same.</summary>
    public static string? Plain(string? text) => text is null ? null : new string([.. text.Where(char.IsLetterOrDigit).Take(MaxLength).Select(char.ToLowerInvariant)]) is { Length: > 0 } plain ? plain : null;

    /// <summary>A VAT id as it is compared.</summary>
    public static string? VatOf(string? text) => Plain(text)?.ToUpperInvariant() is { Length: >= 7 and <= 20 } vat && char.IsAsciiLetter(vat[0]) && char.IsAsciiLetterOrDigit(vat[1]) && vat.Any(char.IsAsciiDigit) ? vat : null;

    /// <summary>A tax number as it is compared.</summary>
    public static string? TaxNumberOf(string? text) => text is null ? null : new string([.. text.Where(char.IsAsciiDigit)]) is { Length: >= 8 and <= 20 } digits ? digits : null;

    /// <summary>An account as it is compared: "DE75 5121 …" without its spaces.</summary>
    public static string? AccountOf(string? text) => Plain(text)?.ToUpperInvariant();
}
