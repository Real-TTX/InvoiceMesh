using System.Text.RegularExpressions;

namespace InvoiceMesh.Core.Schemas;

/// <summary>A technical name that changed from one version of a schema to the next: of a field ("invoice.no" to "invoice.number") or of a group ("lines" to "positions").</summary>
public sealed class KeyRename
{
    public string From { get; set; } = "";

    public string To { get; set; } = "";
}

/// <summary>
/// The technical names that changed in a version of a schema. Everything that names a field (the corrections of the documents, the rules of the mappings, the exports) follows such a
/// list, so that a renamed field keeps what belonged to it. The names on the left are those of the version before.
/// </summary>
public static partial class KeyRenames
{
    // "invoice", "invoice.number", "lines[2].quantity"
    [GeneratedRegex(@"^(?<g>[^.\[]+)(?<i>\[\d+\])?(?:\.(?<f>.+))?$")]
    private static partial Regex Address();

    /// <summary>The name of a group, of a field, or of the field of an item, after the renames.</summary>
    public static string Follow(IReadOnlyList<KeyRename> renames, string address)
    {
        if (renames.Count == 0 || Address().Match(address) is not { Success: true } m)
        {
            return address;
        }

        var (group, index, field) = (m.Groups["g"].Value, m.Groups["i"].Value, m.Groups["f"].Value);
        if (field.Length > 0 && Find(renames, SchemaDefinition.Target(group, field)) is { } target)
        {
            var dot = target.IndexOf('.', StringComparison.Ordinal);
            return target[..dot] + index + target[dot..];
        }

        return Find(renames, group) is { } renamed ? renamed + index + (field.Length > 0 ? "." + field : "") : address;
    }

    private static string? Find(IReadOnlyList<KeyRename> renames, string name) => renames.FirstOrDefault(r => string.Equals(r.From, name, StringComparison.OrdinalIgnoreCase))?.To;

    /// <summary>The renames that lead back.</summary>
    public static List<KeyRename> Inverse(IReadOnlyList<KeyRename> renames) => [.. renames.Select(r => new KeyRename { From = r.To, To = r.From })];

    /// <summary>One list for two steps: what was called A, then B, then C, is A to C; what got its old name back is no rename.</summary>
    public static List<KeyRename> Then(IReadOnlyList<KeyRename> first, IReadOnlyList<KeyRename> second)
    {
        var back = Inverse(first);
        var all = first.Select(r => new KeyRename { From = r.From, To = Follow(second, r.To) }).ToList();
        foreach (var r in second)
        {
            var from = Follow(back, r.From);
            if (!all.Any(a => string.Equals(a.From, from, StringComparison.OrdinalIgnoreCase)))
            {
                all.Add(new KeyRename { From = from, To = r.To });
            }
        }

        return [.. all.Where(r => !string.Equals(r.From, r.To, StringComparison.Ordinal))];
    }

    /// <summary>The renames without those of names the version before did not have (a field that was added and renamed in the same draft).</summary>
    public static List<KeyRename> KnownIn(SchemaDefinition? before, IReadOnlyList<KeyRename> renames)
        => before is null ? [] : [.. renames.Where(r => r.From.Contains('.', StringComparison.Ordinal) ? before.Find(r.From) is not null : before.Group(r.From) is not null)];
}
