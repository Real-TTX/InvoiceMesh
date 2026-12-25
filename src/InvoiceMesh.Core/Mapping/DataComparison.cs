using InvoiceMesh.Core.Schemas;

namespace InvoiceMesh.Core.Mapping;

/// <summary>A value that differs between two results of the same document. <see cref="Before"/> or <see cref="After"/> is null where there is none.</summary>
public sealed record ValueChange(FieldOutcome? Old, FieldOutcome? New, string Group, string Field, string? Before, string? After)
{
    /// <summary>A required field that had a value and has none now, or a value that does not fit the field any more.</summary>
    public bool IsWorse => New is not null && ((New.Required && New.Value is null) || New.Status == FieldStatus.Invalid) && !(Old is not null && ((Old.Required && Old.Value is null) || Old.Status == FieldStatus.Invalid));
}

/// <summary>Compares the data of a document before and after a change of the fields or their sources, following new technical names.</summary>
public static class DataComparison
{
    public static List<ValueChange> Changes(MappingReport before, MappingReport after, IReadOnlyList<KeyRename> renames)
    {
        var old = new Dictionary<string, FieldOutcome>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in before.Fields)
        {
            old[KeyRenames.Follow(renames, f.Address)] = f;
        }

        var changes = new List<ValueChange>();
        foreach (var f in after.Fields)
        {
            old.Remove(f.Address, out var was);
            var change = new ValueChange(was, f, f.GroupLabel, f.FieldLabel, was?.Value, f.Value);
            if ((was?.Value ?? "") != (f.Value ?? "") || change.IsWorse)
            {
                changes.Add(change);
            }
        }

        // What is left has no field any more; an empty one is no loss.
        changes.AddRange(old.Values.Where(f => f.Value is not null).Select(f => new ValueChange(f, null, f.GroupLabel, f.FieldLabel, f.Value, null)));
        return changes;
    }
}
