using InvoiceMesh.Core.Schemas;

namespace InvoiceMesh.Core.Mapping;

public enum ChangeKind
{
    Added,
    Changed,
    Removed,
    Moved,
}

/// <summary>One difference between two states of the fields and their sources, as a sentence.</summary>
public sealed record DefinitionChange(ChangeKind Kind, string Text);

/// <summary>A state of what a user defines: the fields and where their values come from. Both belong together, so they are compared together.</summary>
public sealed record DefinitionPair(SchemaDefinition Schema, MappingDefinition Mapping);

/// <summary>Says in words what changed between two states of a schema and its mapping. A new technical name is a change of the field, not a field that is gone and another that came.</summary>
public static class DefinitionDiff
{
    public static List<DefinitionChange> Changes(DefinitionPair before, DefinitionPair after, IReadOnlyList<KeyRename> renames)
    {
        var changes = new List<DefinitionChange>();
        var back = KeyRenames.Inverse(renames);
        void Add(ChangeKind kind, string text) => changes.Add(new DefinitionChange(kind, text));

        var kept = new HashSet<SchemaGroup>();
        foreach (var group in after.Schema.Groups)
        {
            if (before.Schema.Group(KeyRenames.Follow(back, group.Key)) is not { } old)
            {
                Add(ChangeKind.Added, $"Neue {Word(group)} „{group.Label}“ mit {Count(group.Fields.Count)}.");
                continue;
            }

            kept.Add(old);
            OfGroup(before, after, old, group, back, Add);
        }

        foreach (var group in before.Schema.Groups.Where(g => !kept.Contains(g)))
        {
            Add(ChangeKind.Removed, $"{Word(group)} „{group.Label}“ mit {Count(group.Fields.Count)} entfernt.");
        }

        var order = after.Schema.Groups.Select(g => before.Schema.Group(KeyRenames.Follow(back, g.Key))).OfType<SchemaGroup>().ToList();
        if (!order.SequenceEqual(before.Schema.Groups.Where(kept.Contains)))
        {
            Add(ChangeKind.Moved, "Reihenfolge der Gruppen geändert.");
        }

        // Another order changes no value: it comes after what does.
        return [.. changes.OrderBy(c => c.Kind == ChangeKind.Moved)];
    }

    private static void OfGroup(DefinitionPair before, DefinitionPair after, SchemaGroup old, SchemaGroup group, List<KeyRename> back, Action<ChangeKind, string> add)
    {
        if (old.Label != group.Label)
        {
            add(ChangeKind.Changed, $"„{old.Label}“ heißt jetzt „{group.Label}“.");
        }

        if (old.Key != group.Key)
        {
            add(ChangeKind.Changed, $"{group.Label}: technischer Name „{old.Key}“ → „{group.Key}“.");
        }

        if (old.Repeating != group.Repeating)
        {
            add(ChangeKind.Changed, group.Repeating ? $"„{group.Label}“ ist jetzt eine Liste." : $"„{group.Label}“ ist keine Liste mehr.");
        }

        if (group.Repeating && before.Mapping.CollectionOf(old.Key) is var was && after.Mapping.CollectionOf(group.Key) is var now && !string.Equals(was, now, StringComparison.OrdinalIgnoreCase))
        {
            add(ChangeKind.Changed, now is null ? $"{group.Label}: Die Liste wird nicht mehr gefüllt." : $"{group.Label}: Einträge kommen jetzt aus „{SourceName.List(now)}“{(was is null ? "" : $", vorher aus „{SourceName.List(was)}“")}.");
        }

        var kept = new HashSet<SchemaField>();
        foreach (var field in group.Fields)
        {
            var target = SchemaDefinition.Target(group.Key, field.Key);
            var oldTarget = KeyRenames.Follow(back, target);
            var source = RuleText.Of(after.Mapping.RulesFor(target));
            if (before.Schema.Find(oldTarget) is not { } found || found.Group != old)
            {
                add(ChangeKind.Added, $"{group.Label}: neues Feld „{field.Label}“{(source.Length > 0 ? $" aus: {source}" : ", noch ohne Quelle")}.");
                continue;
            }

            kept.Add(found.Field);
            OfField(group, found.Field, field, add);
            var oldSource = RuleText.Of(before.Mapping.RulesFor(oldTarget));
            if (oldSource != source)
            {
                add(ChangeKind.Changed, $"{group.Label}: „{field.Label}“ kommt jetzt aus: {(source.Length > 0 ? source : "keiner Quelle")}{(oldSource.Length > 0 ? $"; vorher: {oldSource}" : "")}.");
            }
            else if (Exact(before.Mapping.RulesFor(oldTarget)) != Exact(after.Mapping.RulesFor(target)))
            {
                add(ChangeKind.Changed, $"{group.Label}: Quelle von „{field.Label}“ geändert.");
            }
        }

        foreach (var field in old.Fields.Where(f => !kept.Contains(f)))
        {
            add(ChangeKind.Removed, $"{group.Label}: Feld „{field.Label}“ entfernt.");
        }

        var order = group.Fields.Select(f => before.Schema.Find(KeyRenames.Follow(back, SchemaDefinition.Target(group.Key, f.Key)))?.Field).OfType<SchemaField>().Where(kept.Contains).ToList();
        if (!order.SequenceEqual(old.Fields.Where(kept.Contains)))
        {
            add(ChangeKind.Moved, $"{group.Label}: Reihenfolge der Felder geändert.");
        }
    }

    private static void OfField(SchemaGroup group, SchemaField old, SchemaField field, Action<ChangeKind, string> add)
    {
        if (old.Label != field.Label)
        {
            add(ChangeKind.Changed, $"{group.Label}: „{old.Label}“ heißt jetzt „{field.Label}“.");
        }

        if (old.Key != field.Key)
        {
            add(ChangeKind.Changed, $"{group.Label}: technischer Name von „{field.Label}“ „{old.Key}“ → „{field.Key}“.");
        }

        if (old.Type != field.Type)
        {
            add(ChangeKind.Changed, $"{group.Label}: „{field.Label}“ ist jetzt {FieldValues.TypeLabel(field.Type)}, vorher {FieldValues.TypeLabel(old.Type)}.");
        }

        if (old.Required != field.Required)
        {
            add(ChangeKind.Changed, $"{group.Label}: „{field.Label}“ ist {(field.Required ? "jetzt Pflicht" : "nicht mehr Pflicht")}.");
        }

        if ((old.DefaultValue ?? "") != (field.DefaultValue ?? ""))
        {
            add(ChangeKind.Changed, field.DefaultValue is { Length: > 0 } ? $"{group.Label}: „{field.Label}“ ist ohne Wert jetzt „{field.DefaultValue}“." : $"{group.Label}: „{field.Label}“ bleibt ohne Wert jetzt leer.");
        }

        if (!old.AllowedValues.SequenceEqual(field.AllowedValues))
        {
            add(ChangeKind.Changed, field.AllowedValues.Count > 0 ? $"{group.Label}: „{field.Label}“ erlaubt jetzt {string.Join(", ", field.AllowedValues)}." : $"{group.Label}: „{field.Label}“ erlaubt jetzt jeden Wert.");
        }

        if ((old.Description ?? "") != (field.Description ?? ""))
        {
            add(ChangeKind.Changed, $"{group.Label}: Beschreibung von „{field.Label}“ geändert.");
        }
    }

    // The words of a rule leave out what hardly anyone sets (a separator, a note); a difference there is a difference all the same.
    private static string Exact(IEnumerable<MappingRule> rules) => string.Join('|', rules.Select(r => CoreJson.Serialize(new { r.Sources, r.Combine, r.Separator, r.Transforms, r.Condition, r.DefaultValue, r.IgnoreDifferences, r.Note })));

    private static string Word(SchemaGroup group) => group.Repeating ? "Liste" : "Gruppe";

    private static string Count(int fields) => fields == 1 ? "einem Feld" : $"{fields} Feldern";
}
