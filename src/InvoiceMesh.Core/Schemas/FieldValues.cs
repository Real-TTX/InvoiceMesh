using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace InvoiceMesh.Core.Schemas;

/// <summary>Turns the text a mapping produced into the typed value of a field of a schema, and says why when it cannot.</summary>
public static class FieldValues
{
    /// <summary>The typed value of what a person typed into the program: "1.250" is one thousand two hundred and fifty.</summary>
    public static bool TryConvert(SchemaField field, string text, out JsonNode? value, out string? message) => TryConvert(field, text, Notation.German, out value, out message);

    /// <summary>
    /// The typed value: a JSON number for numbers, <c>yyyy-MM-dd</c> for dates, true or false. What does not fit the type, or could mean two things, is refused with a message;
    /// it is never bent into shape.
    /// </summary>
    public static bool TryConvert(SchemaField field, string text, Notation notation, out JsonNode? value, out string? message)
    {
        value = null;
        message = null;
        var t = text.Trim();
        switch (field.Type)
        {
            case FieldType.Integer:
                if (!WrittenNumber.TryRead(t, notation, out var whole, out message))
                {
                    return false;
                }

                if (whole != Math.Truncate(whole) || Math.Abs(whole) > long.MaxValue)
                {
                    message = $"„{t}“ ist keine ganze Zahl.";
                    return false;
                }

                value = JsonValue.Create((long)whole);
                return true;

            case FieldType.Decimal or FieldType.Money or FieldType.Percent:
                if (!WrittenNumber.TryRead(t, notation, out var number, out message))
                {
                    return false;
                }

                value = JsonValue.Create(number);
                return true;

            case FieldType.Date:
                if (!WrittenDate.TryRead(t, notation, out var date, out message))
                {
                    return false;
                }

                value = JsonValue.Create(date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                return true;

            case FieldType.Boolean:
                switch (t.ToLowerInvariant())
                {
                    case "true" or "ja" or "yes" or "oui" or "1" or "x" or "wahr":
                        value = JsonValue.Create(true);
                        return true;
                    case "false" or "nein" or "no" or "non" or "0" or "falsch":
                        value = JsonValue.Create(false);
                        return true;
                    default:
                        message = $"„{t}“ ist weder ja noch nein.";
                        return false;
                }

            case FieldType.Email:
                if (!Regex.IsMatch(t, @"^[^@\s]+@[^@\s]+\.[^@\s]+$"))
                {
                    message = $"„{t}“ ist keine E-Mail-Adresse.";
                    return false;
                }

                break;
        }

        if (field.AllowedValues.Count > 0 && !field.AllowedValues.Contains(t, StringComparer.OrdinalIgnoreCase))
        {
            message = $"„{t}“ ist nicht erlaubt (erlaubt: {string.Join(", ", field.AllowedValues)}).";
            return false;
        }

        value = JsonValue.Create(t);
        return true;
    }

    /// <summary>A typed value as text again, for tables, CSV and XML: numbers invariant, dates as yyyy-MM-dd.</summary>
    public static string? AsText(JsonNode? node) => node switch
    {
        null => null,
        JsonValue v when v.TryGetValue<decimal>(out var d) => d.ToString(CultureInfo.InvariantCulture),
        JsonValue v when v.TryGetValue<long>(out var l) => l.ToString(CultureInfo.InvariantCulture),
        JsonValue v when v.TryGetValue<bool>(out var b) => b ? "true" : "false",
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        _ => node.ToJsonString(),
    };

    public static string TypeLabel(FieldType type) => type switch
    {
        FieldType.Text => "Text",
        FieldType.Integer => "Ganze Zahl",
        FieldType.Decimal => "Zahl",
        FieldType.Money => "Betrag",
        FieldType.Percent => "Prozent",
        FieldType.Date => "Datum",
        FieldType.Boolean => "Ja/Nein",
        FieldType.Code => "Code",
        _ => "E-Mail",
    };
}
