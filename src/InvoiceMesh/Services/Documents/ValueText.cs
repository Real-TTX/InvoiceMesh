using System.Globalization;
using System.Text.RegularExpressions;
using InvoiceMesh.Core.Schemas;
using InvoiceMesh.Core.Semantics;

namespace InvoiceMesh.Services.Documents;

/// <summary>A value of the semantic model as a person reads it: "2026-10-01" is 01.10.2026, "1243.5" is 1.243,50 €, "HUR" is Std.</summary>
public static partial class ValueText
{
    /// <summary>The reasons that exist twice, as a text and as a code of a list: the labels have to tell them apart.</summary>
    private static readonly HashSet<string> CodesBesideText = ["BT-98", "BT-105", "BT-121", "BT-140", "BT-145"];

    /// <summary>
    /// The label of a term without what the section around it says already ("Verkäufer: Name" → "Name") and without "(Code)": what is chosen is words. Only where the same thing can also be
    /// written as text the label says which one it is.
    /// </summary>
    public static string ShortLabel(string id)
    {
        var label = SemanticCatalog.LabelOf(id).Replace(" (Code)", CodesBesideText.Contains(id) ? " (Auswahl)" : "", StringComparison.Ordinal);
        var colon = label.IndexOf(": ", StringComparison.Ordinal);
        return colon > 0 ? label[(colon + 2)..] : label;
    }

    /// <summary>The value of a term for reading; what does not have the form of its type is shown as it is.</summary>
    public static string Of(string id, string? value, string? currency)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "";
        }

        var type = SemanticCatalog.Field(id)?.Type ?? SemanticType.Text;
        var number = SemanticDocument.ParseDecimal(value);
        return type switch
        {
            SemanticType.Date => SemanticDocument.ParseDate(value) is { } date ? Fmt.Date(date) : value,
            SemanticType.Amount => number is { } amount ? Money(amount, currency, 2, 2) : value,
            SemanticType.UnitPrice => number is { } price ? Money(price, currency, 2, 4) : value,
            SemanticType.Quantity => number is { } quantity ? Number(quantity) : value,
            SemanticType.Percent => number is { } percent ? Number(percent) + " %" : value,
            SemanticType.Code => CodeNames.Of(id, value) is { } name ? $"{name} ({value})" : value,
            _ when id is "BT-84" or "BT-91" => Iban(value),
            _ when id is "BT-20" => PaymentTerms(value),
            _ when id is "BT-22" => NoteSubject().Replace(value, ""),
            _ => value,
        };
    }

    /// <summary>An amount as somebody types it into a search ("1.234,50", "1234,5 €"); null when the text is something else. A bare whole number is more often a part of a number of an invoice.</summary>
    public static decimal? TryAmount(string text)
    {
        var bare = text.Trim().TrimEnd('€', ' ');
        return (bare.Contains(',', StringComparison.Ordinal) || bare.Length < text.Trim().Length) && WrittenNumber.TryRead(bare, Notation.Form, out var amount, out _) ? amount : null;
    }

    public static string Number(decimal value) => value.ToString("#,##0.####", Fmt.Culture);

    private static string Money(decimal value, string? currency, int least, int most)
    {
        var text = value.ToString("#,##0." + new string('0', least) + new string('#', most - least), Fmt.Culture);
        return currency switch { null or "" => text, "EUR" => text + " €", _ => $"{text} {currency}" };
    }

    private static string Iban(string value)
    {
        var plain = value.Replace(" ", "", StringComparison.Ordinal);
        return plain.Length is >= 15 and <= 34 && char.IsAsciiLetterUpper(plain[0]) && char.IsAsciiLetterUpper(plain[1]) ? string.Join(' ', plain.Chunk(4).Select(c => new string(c))) : value;
    }

    /// <summary>
    /// The payment terms with the cash discounts in words. An XRechnung writes them for machines, one in a line:
    /// "#SKONTO#TAGE=14#PROZENT=2.25#" is 2,25 % Skonto within 14 days, "#VERZUG#…" is the interest after that.
    /// </summary>
    private static string PaymentTerms(string value) => CashDiscount().Replace(value, m =>
    {
        var rate = Number(SemanticDocument.ParseDecimal(m.Groups["rate"].Value) ?? 0) + " %";
        var days = m.Groups["days"].Value;
        var of = SemanticDocument.ParseDecimal(m.Groups["base"].Value) is { } amount ? $" auf {Money(amount, null, 2, 2)}" : "";
        return m.Groups["kind"].Value == "SKONTO" ? $"{rate} Skonto{of} bei Zahlung in {days} Tagen" : $"{rate} Verzugszinsen{of} nach {days} Tagen";
    });

    [GeneratedRegex(@"#(?<kind>SKONTO|VERZUG)#TAGE=(?<days>\d+)#PROZENT=(?<rate>\d+\.\d+)#(?:BASISBETRAG=(?<base>-?\d+\.\d+)#)?")]
    private static partial Regex CashDiscount();

    /// <summary>The code that says what a note is about ("#REG#" in front of what the law wants to be said).</summary>
    [GeneratedRegex("^#[A-Z]{3}#", RegexOptions.Multiline)]
    private static partial Regex NoteSubject();

    /// <summary>
    /// What a person typed into a field, in the form of the model: a date as "01.10.2026" or "2026-10-01", a number as "1.234,50", "1234,50" or "1234.50" (<see cref="Notation.Form"/>). Null with
    /// <paramref name="problem"/> set when it is not a value of the type; an empty text is a value that is taken away.
    /// </summary>
    public static string? Parse(string id, string? typed, out string? problem)
    {
        problem = null;
        var text = typed?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        switch (SemanticCatalog.Field(id)?.Type ?? SemanticType.Text)
        {
            case SemanticType.Date:
                if (SemanticDocument.ParseDate(text) is { } iso)
                {
                    return SemanticDocument.Format(iso);
                }

                if (DateOnly.TryParseExact(text, ["d.M.yyyy", "d.M.yy"], Fmt.Culture, DateTimeStyles.None, out var german))
                {
                    return SemanticDocument.Format(german);
                }

                problem = "Das ist kein Datum. Schreibe es als TT.MM.JJJJ.";
                return null;
            case SemanticType.Amount or SemanticType.UnitPrice or SemanticType.Quantity or SemanticType.Percent:
                if (WrittenNumber.TryRead(text, Notation.Form, out var number, out var why))
                {
                    return SemanticDocument.Format(number);
                }

                problem = why!.StartsWith("Meinst", StringComparison.Ordinal) ? why : "Das ist keine Zahl. Schreibe sie als 1.234,50.";
                return null;
            case SemanticType.Code:
                return id is "BT-5" or "BT-6" or "BT-40" or "BT-55" or "BT-69" or "BT-80" or "BT-159" ? text.ToUpperInvariant() : text;
            default:
                return id is "BT-84" or "BT-86" or "BT-91" ? text.Replace(" ", "", StringComparison.Ordinal).ToUpperInvariant() : text.ReplaceLineEndings("\n");
        }
    }

    /// <summary>The value as it stands in the field of a form: readable, and <see cref="Parse"/> takes it back unchanged.</summary>
    public static string ForInput(string id, string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "";
        }

        return (SemanticCatalog.Field(id)?.Type ?? SemanticType.Text) switch
        {
            SemanticType.Amount or SemanticType.UnitPrice when SemanticDocument.ParseDecimal(value) is { } money => money.ToString("0.00##########", Fmt.Culture),
            SemanticType.Quantity or SemanticType.Percent when SemanticDocument.ParseDecimal(value) is { } number => number.ToString("0.############", Fmt.Culture),
            _ => value.ReplaceLineEndings("\n"),
        };
    }

    /// <summary>
    /// Whether a field still says what the form showed. A browser sends line breaks in its own way; that is no change by a person.
    /// </summary>
    public static bool IsUntouched(string id, string? shown, string? typed)
        => string.Equals(ForInput(id, shown).ReplaceLineEndings("\n").Trim(), (typed ?? "").ReplaceLineEndings("\n").Trim(), StringComparison.Ordinal);
}
