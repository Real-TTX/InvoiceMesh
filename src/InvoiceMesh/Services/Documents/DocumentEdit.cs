using System.Globalization;
using InvoiceMesh.Core.Semantics;
using InvoiceMesh.Data.Entities;

namespace InvoiceMesh.Services.Documents;

/// <summary>
/// The state of a document a form was opened with: it travels with the form, so that the answer can be compared with what the person saw and not with what somebody else wrote meanwhile.
/// </summary>
public sealed record FormState(long ExtractionId, long RevisionId, long CorrectionId)
{
    public static FormState Of(InvoiceContext ctx) => new(ctx.Extraction?.Id ?? 0, ctx.Revision?.Id ?? 0, ctx.Corrections.Count == 0 ? 0 : ctx.Corrections.Max(c => c.Id));

    public static FormState? Parse(string? text)
    {
        var parts = (text ?? "").Split('.').Select(p => long.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : -1).ToList();
        return parts.Count == 3 && !parts.Contains(-1) ? new FormState(parts[0], parts[1], parts[2]) : null;
    }

    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{ExtractionId}.{RevisionId}.{CorrectionId}");
}

/// <summary>What a person did in one go: the values that are different now, by their keys.</summary>
public sealed record DocumentEdit(CorrectionScope Scope, IReadOnlyDictionary<string, string?> Changes)
{
    public string? Reason { get; init; }

    /// <summary>The field list of the changes, when they are about fields of the user.</summary>
    public long? SchemaId { get; init; }

    /// <summary>For an entry of a list of the field list: the item of the document it stands for (<see cref="Core.Mapping.FieldOutcome.Place"/>). The keys of the changes may count it otherwise.</summary>
    public string? Place { get; init; }

    /// <summary>What the form showed under a key. With it a value that somebody else changed meanwhile is not overwritten: nothing is saved, and the answer says what is there now.</summary>
    public Func<string, string?>? Shown { get; init; }

    /// <summary>The line (or the row of the VAT, the discount) all changes are about: "BG-25[2]".</summary>
    public string? Item { get; init; }

    /// <summary>True when <see cref="Item"/> does not exist yet. It gets the next free number when it is saved: two people may add a line at the same time.</summary>
    public bool IsNewItem { get; init; }

    /// <summary>
    /// For the form that asks for everything an XRechnung needs: the accounts it named as new for the supplier. Nothing is saved while there is another new one (<see cref="EditResult.NewAccounts"/>);
    /// those that were named are known afterwards.
    /// </summary>
    public IReadOnlyCollection<string>? SeenAccounts { get; init; }

    /// <summary>The keys of proposals the person emptied, for values that are not there: they are not wanted, so nothing fills them in. The other empty fields of a form are only still open.</summary>
    public IReadOnlyCollection<string> Declined { get; init; } = [];

    /// <summary>The keys of the values the person looked at: those that were read with doubt are certain from now on.</summary>
    public IReadOnlyCollection<string> Looked { get; init; } = [];

    /// <summary>"Position 2" for "BG-25[2]": the name the labels of its values start with.</summary>
    public static string NameOf(string item)
        => SemanticCatalog.LabelOfKey(item + "/x") is var label && label.IndexOf(": ", StringComparison.Ordinal) is var end and > 0 ? label[..end] : item;
}

/// <summary>A value somebody else changed after the form was opened.</summary>
public sealed record EditConflict(string Key, string? Now, string? By);

/// <param name="Count">How many values are different now.</param>
/// <param name="Action">What can be taken back in one go (<see cref="InvoiceCorrection.ActionId"/>).</param>
/// <param name="Conflicts">Not empty: nothing was saved.</param>
/// <param name="Item">The line the changes went to; a new one may have another number than the form thought.</param>
public sealed record EditResult(int Count, Guid? Action, IReadOnlyList<EditConflict> Conflicts, string? Item)
{
    /// <summary>Not empty: nothing was saved, because nobody has told the person yet that these accounts are new for the supplier.</summary>
    public IReadOnlyList<string> NewAccounts { get; init; } = [];

    /// <summary>The supplier whose next invoice will not need all of this again; null when there was nothing to remember.</summary>
    public string? Remembered { get; init; }
}
