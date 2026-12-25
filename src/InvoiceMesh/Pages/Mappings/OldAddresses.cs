using System.Globalization;
using InvoiceMesh.Services;

namespace InvoiceMesh.Pages.Mappings;

/// <summary>
/// The addresses the mappings had as pages of their own. The sources belong to the fields now; bookmarks and the links of other pages lead there.
/// </summary>
public static class OldAddresses
{
    public static void MapOldMappingAddresses(this WebApplication app)
    {
        app.MapGet("/Mappings/Edit", (long? id, long? schema, DefinitionLists lists) => ToAsync(lists, id, schema, (s, f) => $"/Schemas/Edit?id={s}{f}"));
        app.MapGet("/Mappings/Test", (long? id, long? sample, DefinitionLists lists) => ToAsync(lists, id, null, (s, f) => string.Create(CultureInfo.InvariantCulture, $"/Schemas/Test?id={s}{f}{(sample is null ? "" : $"&beispiel={sample}")}")));
        app.MapGet("/Mappings/Versions", (long? id, DefinitionLists lists) => ToAsync(lists, id, null, (s, _) => $"/Schemas/Versions?id={s}"));
        app.MapGet("/Mappings/Rule", (long? id, string? target, DefinitionLists lists) => ToAsync(lists, id, null, (s, f) =>
            target?.Split('.') is [{ Length: > 0 } group, { Length: > 0 } field] ? $"/Schemas/Field?id={s}&group={Uri.EscapeDataString(group)}&field={Uri.EscapeDataString(field)}{f}" : $"/Schemas/Edit?id={s}{f}"));
    }

    /// <summary>The page of the schema a mapping belongs to; the mapping itself is named only when it is one for some formats.</summary>
    private static async Task<IResult> ToAsync(DefinitionLists lists, long? id, long? schema, Func<string, string, string> url)
    {
        if (id is null)
        {
            return Results.LocalRedirect(schema is null ? "/Mappings" : string.Create(CultureInfo.InvariantCulture, $"/Mappings/Variant?schema={schema}"));
        }

        var set = await lists.MappingSetAsync(id.Value);
        return set is null ? Results.NotFound() : Results.LocalRedirect(url(set.TargetSchemaId.ToString(CultureInfo.InvariantCulture), set.IsEnabled && set.Specificity == 0 ? "" : $"&fuer={set.Id.ToString(CultureInfo.InvariantCulture)}"));
    }
}
