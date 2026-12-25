using System.Globalization;
using System.Text.Json.Nodes;

namespace InvoiceMesh.Core.Schemas;

/// <summary>
/// Reads the data of a document in a schema. The items of a list inside a list (the allowances of a line) lie inside the item they belong to; their addresses count through the whole
/// document ("lineAllowances[3].amount"), so that an address never needs two numbers.
/// </summary>
public static class SchemaData
{
    /// <summary>The items of a repeating group in the order of their numbers; the one object of a group that does not repeat.</summary>
    public static List<JsonObject> Items(SchemaDefinition schema, SchemaGroup group, JsonObject? data)
    {
        if (data is null)
        {
            return [];
        }

        if (!group.Repeating)
        {
            return data[group.Key] is JsonObject one ? [one] : [];
        }

        var holders = group.Parent is { Length: > 0 } key && schema.Group(key) is { } parent ? Items(schema, parent, data) : [data];
        return [.. holders.SelectMany(h => h[group.Key] as JsonArray ?? []).OfType<JsonObject>()];
    }

    /// <summary>The value under an address ("invoice.number", "lines[2].quantity") as text.</summary>
    public static string? Text(SchemaDefinition schema, JsonObject? data, string address)
    {
        var dot = address.IndexOf('.', StringComparison.Ordinal);
        if (dot <= 0)
        {
            return null;
        }

        var (name, field) = (address[..dot], address[(dot + 1)..]);
        var open = name.IndexOf('[', StringComparison.Ordinal);
        var number = open > 0 && int.TryParse(name[(open + 1)..].TrimEnd(']'), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 1;
        if (schema.Group(open > 0 ? name[..open] : name) is not { } group || group.Fields.FirstOrDefault(f => string.Equals(f.Key, field, StringComparison.OrdinalIgnoreCase)) is not { } definition)
        {
            return null;
        }

        return FieldValues.AsText(Items(schema, group, data).ElementAtOrDefault(number - 1)?[definition.Key]);
    }

    /// <summary>
    /// The same data in the order of the schema. PostgreSQL keeps the keys of a <c>jsonb</c> in its own order (short names first); the reader of the file expects the order he gave
    /// his fields.
    /// </summary>
    public static JsonObject Ordered(SchemaDefinition schema, JsonObject data)
    {
        var result = new JsonObject();
        foreach (var group in schema.Groups.Where(g => g.Parent is not { Length: > 0 } && data.ContainsKey(g.Key)))
        {
            result[group.Key] = Ordered(schema, group, data[group.Key]);
        }

        CopyRest(data, result);
        return result;
    }

    private static JsonNode? Ordered(SchemaDefinition schema, SchemaGroup group, JsonNode? node)
    {
        switch (node)
        {
            case JsonArray list:
                return new JsonArray([.. list.Select(i => Ordered(schema, group, i))]);
            case JsonObject item:
                var result = new JsonObject();
                foreach (var key in group.Fields.Select(f => f.Key).Where(item.ContainsKey))
                {
                    result[key] = item[key]?.DeepClone();
                }

                foreach (var inner in schema.ChildrenOf(group).Where(c => item.ContainsKey(c.Key)))
                {
                    result[inner.Key] = Ordered(schema, inner, item[inner.Key]);
                }

                CopyRest(item, result);
                return result;
            default:
                return node?.DeepClone();
        }
    }

    // A key the schema does not know (it cannot happen, but data must never get lost on the way) goes to the end.
    private static void CopyRest(JsonObject from, JsonObject to)
    {
        foreach (var (key, value) in from.Where(p => !to.ContainsKey(p.Key)).ToList())
        {
            to[key] = value?.DeepClone();
        }
    }
}
