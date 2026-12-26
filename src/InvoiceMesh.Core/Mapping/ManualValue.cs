using InvoiceMesh.Core.Schemas;

namespace InvoiceMesh.Core.Mapping;

/// <summary>
/// A value a person set for a field of the field list. In a list it belongs to the item of the document it was set for (<paramref name="Place"/>) and not to a position: when a line is deleted or
/// an allowance is added, the entries of the list get other numbers, and the value stays where it was meant.
/// </summary>
/// <param name="Address">The address the field had when the value was set: "invoice.note", "lines[2].account".</param>
/// <param name="Value">Null for a field that was emptied by hand.</param>
/// <param name="Place">The item of the document: "BG-25[2]", "BG-25[2]/BG-27[1]" or the path of an XML element. Null for a field that stands once.</param>
public sealed record ManualValue(string Address, string? Value, string? Place = null)
{
    /// <summary>What the value is about: of two values with the same subject the newer one counts.</summary>
    public string Subject => SubjectOf(Address, Place);

    public static string SubjectOf(string address, string? place) => place is null ? address : $"{SchemaDefinition.TargetOf(address)}@{place}";
}
