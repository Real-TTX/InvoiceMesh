using InvoiceMesh.Core.Semantics;
using InvoiceMesh.Core.Validation;
using MatUi.Razor;

namespace InvoiceMesh.UiKit;

/// <summary>The options of the fields whose value is a code: the names people know, the code beside them.</summary>
public static class FieldChoices
{
    private static readonly Lazy<IReadOnlyList<Choice>> Countries = new(() =>
        [.. CodeLists.Countries.Select(c => new Choice(c, CodeNames.Of("BT-40", c) is { } name ? $"{name} ({c})" : c)).OrderBy(c => c.Label, StringComparer.Create(Services.Fmt.Culture, ignoreCase: true))]);

    private static readonly Lazy<IReadOnlyList<Choice>> Currencies = new(() =>
        [.. CodeLists.Currencies.OrderBy(c => c is "EUR" ? 0 : c is "USD" or "CHF" or "GBP" ? 1 : 2).ThenBy(c => c, StringComparer.Ordinal).Select(c => new Choice(c, c))]);

    /// <summary>The options of a term, or null when it is typed. A code the lists do not know stays selectable: the page never drops what the document says.</summary>
    public static IReadOnlyList<Choice>? Of(string id, string? current)
    {
        var known = id switch
        {
            "BT-40" or "BT-55" or "BT-69" or "BT-80" or "BT-159" => Countries.Value,
            "BT-5" or "BT-6" => Currencies.Value,
            _ => CodeNames.ChoicesOf(id)?.Select(c => new Choice(c.Code, $"{c.Name} ({c.Code})")).ToList(),
        };
        return known is null || string.IsNullOrEmpty(current) || known.Any(c => c.Value == current) ? known : [new Choice(current, current), .. known];
    }
}
