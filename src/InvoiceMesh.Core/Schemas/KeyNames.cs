using System.Text;

namespace InvoiceMesh.Core.Schemas;

/// <summary>Makes the technical name of a field or a group from the name a person gave it: "Lieferschein-Nr. (Kunde)" becomes "lieferscheinNrKunde".</summary>
public static class KeyNames
{
    private const int MaxLength = 64;

    /// <summary>A valid technical name that is not among <paramref name="taken"/>; a number is added when it is.</summary>
    public static string From(string? label, IEnumerable<string> taken, string fallback = "feld")
    {
        var words = new StringBuilder();
        foreach (var c in (label ?? string.Empty).Normalize(NormalizationForm.FormC))
        {
            words.Append(c switch { 'ä' => "ae", 'ö' => "oe", 'ü' => "ue", 'Ä' => "Ae", 'Ö' => "Oe", 'Ü' => "Ue", 'ß' => "ss", _ => char.IsAsciiLetterOrDigit(c) ? c : char.IsLetter(c) ? Plain(c) : ' ' });
        }

        var key = new StringBuilder();
        foreach (var part in words.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            // A technical name begins with a letter: "3. Mahnung" is "mahnung".
            var word = key.Length == 0 ? part.TrimStart('0', '1', '2', '3', '4', '5', '6', '7', '8', '9') : part;
            if (word.Length == 0)
            {
                continue;
            }

            // "IBAN" and "USt" keep their letters inside a name; at the start everything is small.
            key.Append(key.Length == 0 ? word.All(char.IsUpper) ? word.ToLowerInvariant() : char.ToLowerInvariant(word[0]) + word[1..] : char.ToUpperInvariant(word[0]) + word[1..]);
        }

        var name = key.Length == 0 ? fallback : key.ToString();
        name = name.Length > MaxLength ? name[..MaxLength] : name;
        var used = taken.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var free = name;
        for (var i = 2; used.Contains(free); i++)
        {
            var number = i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            free = name[..Math.Min(name.Length, MaxLength - number.Length)] + number;
        }

        return free;
    }

    // "é" is the letter e with a mark: the mark goes.
    private static char Plain(char c)
    {
        var letter = c.ToString().Normalize(NormalizationForm.FormD)[0];
        return char.IsAsciiLetter(letter) ? letter : ' ';
    }
}
