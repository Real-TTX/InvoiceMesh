using InvoiceMesh.Core.Schemas;
using InvoiceMesh.Core.Semantics;
using InvoiceMesh.Services;
using MatUi.Razor;

namespace InvoiceMesh.UiKit;

/// <summary>How the pages of the fields write values and types.</summary>
public static class SchemaUi
{
    public static readonly IReadOnlyList<Choice> Types =
    [
        .. new[] { FieldType.Text, FieldType.Date, FieldType.Money, FieldType.Decimal, FieldType.Integer, FieldType.Percent, FieldType.Boolean, FieldType.Code, FieldType.Email }
            .Select(t => new Choice(t.ToString(), FieldValues.TypeLabel(t))),
    ];

    public static string TypeIcon(FieldType type) => type switch
    {
        FieldType.Date => "calendar",
        FieldType.Money => "currency",
        FieldType.Percent => "percent",
        FieldType.Integer or FieldType.Decimal => "calculator",
        FieldType.Boolean => "toggle",
        FieldType.Code => "tag",
        FieldType.Email => "mail",
        _ => "type",
    };

    /// <summary>A value of a field as a person reads it: dates and numbers in the German way, what InvoiceMesh knows about the file in words.</summary>
    public static string ValueText(FieldType? type, string? value, string? source = null) => value is null ? "" : type switch
    {
        FieldType.Date when SemanticDocument.ParseDate(value) is { } d => Fmt.Date(d),
        FieldType.Money when SemanticDocument.ParseDecimal(value) is { } n => n.ToString("#,##0.00##", Fmt.Culture),
        FieldType.Decimal or FieldType.Percent when SemanticDocument.ParseDecimal(value) is { } n => n.ToString("#,##0.####", Fmt.Culture),
        FieldType.Boolean => value is "true" ? "ja" : "nein",
        _ => Core.Mapping.SourceName.ValueOf(source, value),
    };

    /// <summary>The page that makes a field of a value no field takes yet.</summary>
    public static string NewFieldUrl(long schemaId, Core.Mapping.UnusedSource source)
        => $"/Schemas/Field?id={schemaId.ToString(System.Globalization.CultureInfo.InvariantCulture)}&quelle={Uri.EscapeDataString(source.Reference)}{(source.List is null ? "" : $"&liste={Uri.EscapeDataString("bg:" + source.List)}")}";

    /// <summary>
    /// What a source has in the sample document, as a person reads it. Only the business terms say what kind of value they are; anything else is shown as it stands in the document.
    /// </summary>
    public static string? SourceText(string reference, string? value) => value is null ? null : Core.Mapping.SourceName.TypeOf(reference) is { } type ? ValueText(Core.Mapping.KnownFields.TypeOf(type), value) : Core.Mapping.SourceName.ValueOf(reference, value);
}
