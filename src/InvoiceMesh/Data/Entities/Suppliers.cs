namespace InvoiceMesh.Data.Entities;

/// <summary>
/// A supplier whose invoices say less than an XRechnung needs. What a person entered for one of them is remembered here (<see cref="Values"/>) and filled in on the next one, so that nobody types
/// it twice. An entry comes into being by itself with the first value; <see cref="Services.Suppliers.SupplierService"/> is the only one that writes it.
/// </summary>
public class Supplier : AuditedEntity
{
    /// <summary>The name as the last invoice said it.</summary>
    public string Name { get; set; } = "";

    /// <summary>The name without spaces, signs and capitals: what is compared.</summary>
    public string? NameKey { get; set; }

    /// <summary>In capitals, without spaces.</summary>
    public string? VatId { get; set; }

    /// <summary>Only its digits.</summary>
    public string? TaxNumber { get; set; }

    public string? PostCode { get; set; }

    /// <summary>The accounts a person has seen on invoices of this supplier, one in a line. An invoice with another one is never completed by itself: that is how somebody else gets paid.</summary>
    public string? Accounts { get; set; }

    /// <summary>False when the values are only proposals on the form.</summary>
    public bool FillsIn { get; set; } = true;

    /// <summary>Something changed, and the documents that still lack it have not been looked through since. It is in the database, so that a restart does not forget them.</summary>
    public bool IsPending { get; set; }

    public List<SupplierValue> Values { get; set; } = [];
}

/// <summary>One remembered value.</summary>
public class SupplierValue : AuditedEntity
{
    public long SupplierId { get; set; }

    public Supplier? Supplier { get; set; }

    /// <summary>The business term ("BT-34").</summary>
    public string Term { get; set; } = "";

    /// <summary>
    /// For what depends on who gets the invoice (the reference of the buyer, the address for electronic mail): the fingerprint of the buyer as the invoice says it, empty when it names none. Null for what is
    /// the same for everybody.
    /// </summary>
    public string? BuyerKey { get; set; }

    public string? BuyerName { get; set; }

    /// <summary>Null only for the kind of an address, while the address it is about is a new one that needs none: <see cref="PreviousValue"/> belongs to the address before.</summary>
    public string? Value { get; set; }

    /// <summary>False after a person entered another value than before: it is proposed until it was the same twice.</summary>
    public bool IsCertain { get; set; } = true;

    /// <summary>The document it was entered at; null when it was written on the page of the supplier.</summary>
    public long? InvoiceId { get; set; }

    public InvoiceDocument? Invoice { get; set; }

    /// <summary>While it is not certain: the value before, which counts again when the person takes the new one back.</summary>
    public string? PreviousValue { get; set; }

    /// <summary>The document the value before was entered at.</summary>
    public long? PreviousInvoiceId { get; set; }
}
