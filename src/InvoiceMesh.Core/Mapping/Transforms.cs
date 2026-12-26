using System.Globalization;
using System.Text.RegularExpressions;
using InvoiceMesh.Core.Extraction;
using InvoiceMesh.Core.Schemas;

namespace InvoiceMesh.Core.Mapping;

/// <summary>What an argument of an operation is, so that a page can offer the right field for it.</summary>
public enum ArgKind
{
    /// <summary>A text; its spaces count.</summary>
    Text,

    /// <summary>A number ("0,5").</summary>
    Number,

    /// <summary>A small whole number (decimals, a length).</summary>
    Count,

    /// <summary>A place in the text; people count from 1, the definition from 0.</summary>
    Place,

    /// <summary>Which part of a divided text: 0 the first, -1 the last.</summary>
    Part,

    /// <summary>The character before the decimals.</summary>
    DecimalSeparator,

    /// <summary>The order of day and month, or formats of its own.</summary>
    DateOrder,

    /// <summary>Pairs "old=new", one per line (or separated by semicolons).</summary>
    Table,

    /// <summary>A regular expression.</summary>
    Pattern,
}

/// <summary>An argument of an operation: what it is called and what it is.</summary>
public sealed record TransformArg(string Label, ArgKind Kind, bool Required = false);

/// <summary>An operation of the transformation, for the pages: its name, what it does and its arguments.</summary>
public sealed record TransformInfo(string Op, string Label, string Description, TransformArg? Arg = null, TransformArg? Arg2 = null);

/// <summary>
/// The changes a rule can make to a value, in order. They are data (an operation and up to two arguments), so a new rule needs no program code;
/// a new kind of operation is one entry here. Regular expressions run with a time limit.
/// </summary>
public static class Transforms
{
    /// <summary>The formats of the two orders of day and month a page offers.</summary>
    public const string DayFirst = "d/M/yyyy;d/M/yy;d-M-yyyy;d-M-yy;d.M.yyyy;d.M.yy";

    /// <inheritdoc cref="DayFirst"/>
    public const string MonthFirst = "M/d/yyyy;M/d/yy;M-d-yyyy;M-d-yy;M.d.yyyy;M.d.yy";

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(200);

    public static readonly IReadOnlyList<TransformInfo> All =
    [
        new("upper", "Großbuchstaben", "„de“ wird „DE“."),
        new("lower", "Kleinbuchstaben", "„Info@Example.COM“ wird „info@example.com“."),
        new("trim", "Leerzeichen am Rand entfernen", "Vorne und hinten."),
        new("collapse", "In eine Zeile schreiben", "Zeilenumbrüche und mehrere Leerzeichen werden zu einem Leerzeichen."),
        new("firstline", "Nur die erste Zeile", "Der Rest fällt weg."),
        new("digits", "Nur Ziffern", "„+49 (40) 123“ wird „4940123“."),
        new("compact", "Ohne Leerzeichen, Punkte und Striche", "„DE 811 907.980“ wird „DE811907980“."),
        new("text", "Text ersetzen", "Jede Stelle, genau so geschrieben.", new("Text", ArgKind.Text, true), new("Ersetzen durch", ArgKind.Text)),
        new("prefix", "Text davor", "Der Text steht vor dem Wert.", new("Text", ArgKind.Text, true)),
        new("suffix", "Text dahinter", "Der Text steht hinter dem Wert.", new("Text", ArgKind.Text, true)),
        new("substring", "Ausschnitt", "Einige Zeichen des Werts.", new("Ab Zeichen", ArgKind.Place, true), new("Anzahl", ArgKind.Count)),
        new("split", "Teilen und einen Teil nehmen", "Aus „RE-2026-0815“ wird mit „-“ der letzte Teil „0815“.", new("Trennzeichen", ArgKind.Text), new("Teil", ArgKind.Part)),
        new("map", "Werte übersetzen", "Zum Beispiel „380“ in „Rechnung“.", new("Tabelle", ArgKind.Table, true), new("Sonst", ArgKind.Text)),
        new("number", "Zahl lesen", "Wenn nicht klar ist, was „1.250“ heißt.", new("Vor den Nachkommastellen steht", ArgKind.DecimalSeparator)),
        new("date", "Datum lesen", "Wenn nicht klar ist, was „10/11/2026“ heißt.", new("Schreibweise", ArgKind.DateOrder)),
        new("round", "Runden", "Kaufmännisch.", new("Nachkommastellen", ArgKind.Count)),
        new("multiply", "Malnehmen", "Mit „-1“ wird aus einer Gutschrift ein negativer Betrag.", new("Mit", ArgKind.Number, true)),
        new("default", "Wenn leer, dann", "Gilt, wenn bis hierher kein Wert da ist.", new("Wert", ArgKind.Text, true)),
        new("replace", "Muster ersetzen", "Mit einem regulären Ausdruck.", new("Muster", ArgKind.Pattern, true), new("Ersetzen durch", ArgKind.Text)),
    ];

    public static TransformInfo? Info(string op) => All.FirstOrDefault(t => string.Equals(t.Op, op, StringComparison.OrdinalIgnoreCase));

    /// <summary>The step in a few words, for the lists: what is replaced, to how many decimals it is rounded.</summary>
    public static string Describe(TransformStep step) => step.Op.ToLowerInvariant() switch
    {
        "text" => string.IsNullOrEmpty(step.Arg2) ? $"„{step.Arg}“ entfernen" : $"„{step.Arg}“ durch „{step.Arg2}“ ersetzen",
        "replace" => $"Muster „{step.Arg}“ durch „{step.Arg2}“ ersetzen",
        "prefix" => $"„{step.Arg}“ davor",
        "suffix" => $"„{step.Arg}“ dahinter",
        "substring" => $"Ab Zeichen {(Int(step.Arg) ?? 0) + 1}" + (Int(step.Arg2) is { } n ? $", {n} Zeichen" : ""),
        "split" => $"An „{(string.IsNullOrEmpty(step.Arg) ? " " : step.Arg)}“ teilen: {PartName(Int(step.Arg2) ?? 0)}",
        "map" => $"Übersetzen ({Pairs(step.Arg).Count})",
        "number" => step.Arg switch { "," => "Zahl mit Komma lesen", "." => "Zahl mit Punkt lesen", _ => "Zahl lesen" },
        "date" => step.Arg switch { DayFirst => "Datum lesen, Tag zuerst", MonthFirst => "Datum lesen, Monat zuerst", _ => "Datum lesen" },
        "round" => $"Runden auf {Int(step.Arg) ?? 2} Stellen",
        "multiply" => $"Mal {step.Arg}",
        "default" => $"Wenn leer, dann „{step.Arg}“",
        _ => Info(step.Op)?.Label ?? step.Op,
    };

    /// <summary>"erster Teil", "letzter Teil".</summary>
    public static string PartName(int index) => index switch
    {
        0 => "erster Teil",
        1 => "zweiter Teil",
        2 => "dritter Teil",
        -1 => "letzter Teil",
        -2 => "vorletzter Teil",
        < 0 => $"{-index}. Teil von hinten",
        _ => $"{index + 1}. Teil",
    };

    /// <summary>The pairs of a table: one per line, or in one line separated by semicolons.</summary>
    public static List<(string From, string To)> Pairs(string? table)
    {
        var pairs = new List<(string, string)>();
        foreach (var pair in (table ?? string.Empty).ReplaceLineEndings("\n").Split(table?.Contains('\n', StringComparison.Ordinal) == true ? '\n' : ';', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=', StringComparison.Ordinal);
            if (eq > 0)
            {
                pairs.Add((pair[..eq].Trim(), pair[(eq + 1)..].Trim()));
            }
        }

        return pairs;
    }

    /// <summary>What is wrong with a step itself, whatever the value: an operation that does not exist, a factor that is no number.</summary>
    public static string? Problem(TransformStep step)
    {
        if (Info(step.Op) is not { } info)
        {
            return $"Die Änderung „{step.Op}“ gibt es nicht.";
        }

        if (info.Arg is { Required: true } arg && string.IsNullOrEmpty(step.Arg))
        {
            return $"„{info.Label}“: „{arg.Label}“ fehlt.";
        }

        switch (step.Op.ToLowerInvariant())
        {
            case "multiply" when !WrittenNumber.TryRead(step.Arg!, Notation.German, out _, out var problem):
                return $"„{info.Label}“: {problem}";
            case "round" when !string.IsNullOrWhiteSpace(step.Arg) && Int(step.Arg) is not (>= 0 and <= 10):
                return $"„{info.Label}“: „{step.Arg}“ ist keine Zahl von 0 bis 10.";
            case "substring" when Int(step.Arg) is not >= 0 || (!string.IsNullOrWhiteSpace(step.Arg2) && Int(step.Arg2) is not > 0):
                return $"„{info.Label}“: die Angaben sind keine ganzen Zahlen.";
            case "split" when !string.IsNullOrWhiteSpace(step.Arg2) && Int(step.Arg2) is null:
                return $"„{info.Label}“: „{step.Arg2}“ ist kein Teil.";
            case "number" when step.Arg is not (null or "" or "," or "."):
                return $"„{info.Label}“: nur Komma oder Punkt.";
            case "map" when Pairs(step.Arg).Count == 0:
                return $"„{info.Label}“: schreibe je Zeile „alt = neu“.";
            case "replace":
                try
                {
                    _ = new Regex(step.Arg!, RegexOptions.None, RegexTimeout);
                }
                catch (ArgumentException)
                {
                    return $"„{info.Label}“: „{step.Arg}“ ist kein gültiger regulärer Ausdruck.";
                }

                break;
        }

        return null;
    }

    /// <summary>Applies one step to a value a program wrote.</summary>
    public static string? Apply(string? value, TransformStep step, out string? error)
    {
        var notation = Notation.Plain;
        return Apply(value, step, ref notation, out error);
    }

    /// <summary>
    /// Applies one step. An error (a date in no given format) leaves the value as it was and says why. <paramref name="notation"/> says who wrote the value and changes with it:
    /// a number that was read is written by the program from then on.
    /// </summary>
    public static string? Apply(string? value, TransformStep step, ref Notation notation, out string? error)
    {
        error = null;
        var op = step.Op.ToLowerInvariant();
        if (op == "default")
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                notation = Notation.German;
                return step.Arg;
            }

            return value;
        }

        if (value is null)
        {
            return null;
        }

        try
        {
            switch (op)
            {
                case "trim":
                    return value.Trim();
                case "collapse":
                    return Regex.Replace(value, @"\s+", " ", RegexOptions.None, RegexTimeout).Trim();
                case "upper":
                    return value.ToUpperInvariant();
                case "lower":
                    return value.ToLowerInvariant();
                case "firstline":
                    return value.Trim().Split('\n')[0].Trim();
                case "digits":
                    return new string([.. value.Where(char.IsAsciiDigit)]);
                case "compact":
                    return TextValues.CompactId(value);
                case "text":
                    return string.IsNullOrEmpty(step.Arg) ? value : value.Replace(step.Arg, step.Arg2 ?? string.Empty, StringComparison.Ordinal);
                case "replace":
                    return Regex.Replace(value, step.Arg ?? string.Empty, step.Arg2 ?? string.Empty, RegexOptions.None, RegexTimeout);
                case "prefix":
                    return (step.Arg ?? string.Empty) + value;
                case "suffix":
                    return value + (step.Arg ?? string.Empty);
                case "substring":
                    {
                        var start = Math.Clamp(Int(step.Arg) ?? 0, 0, value.Length);
                        var length = Int(step.Arg2);
                        return length is { } n ? value.Substring(start, Math.Clamp(n, 0, value.Length - start)) : value[start..];
                    }

                case "split":
                    {
                        var separator = string.IsNullOrEmpty(step.Arg) ? " " : step.Arg.Replace("\\n", "\n", StringComparison.Ordinal).Replace("\\t", "\t", StringComparison.Ordinal);
                        var parts = value.Split(separator, StringSplitOptions.TrimEntries);
                        var index = Int(step.Arg2) ?? 0;
                        if (index < 0)
                        {
                            index = parts.Length + index;
                        }

                        return index >= 0 && index < parts.Length ? parts[index] : null;
                    }

                case "date":
                    return Date(value, step.Arg, notation, out error);
                case "number":
                    {
                        if (step.Arg is "," or "." ? !WrittenNumber.TryRead(value, step.Arg[0], out var number, out error) : !WrittenNumber.TryRead(value, notation, out number, out error))
                        {
                            return value;
                        }

                        notation = Notation.Plain;
                        return Text(number);
                    }

                case "round":
                    if (!WrittenNumber.TryRead(value, notation, out var exact, out error))
                    {
                        return value;
                    }

                    notation = Notation.Plain;
                    return Math.Round(exact, Math.Clamp(Int(step.Arg) ?? 2, 0, 10), MidpointRounding.AwayFromZero).ToString(CultureInfo.InvariantCulture);
                case "multiply":
                    // The factor was typed by a person: "0,5" and "0.5" are a half.
                    if (!WrittenNumber.TryRead(value, notation, out var factor1, out error) || !WrittenNumber.TryRead(step.Arg ?? string.Empty, Notation.German, out var factor2, out error))
                    {
                        return value;
                    }

                    notation = Notation.Plain;
                    return Text(factor1 * factor2);
                case "map":
                    {
                        if (Pairs(step.Arg).FirstOrDefault(p => string.Equals(p.From, value.Trim(), StringComparison.OrdinalIgnoreCase)) is { From: not null } pair)
                        {
                            notation = Notation.German;
                            return pair.To;
                        }

                        if (string.IsNullOrEmpty(step.Arg2))
                        {
                            return value;
                        }

                        notation = Notation.German;
                        return step.Arg2;
                    }

                default:
                    error = $"Die Änderung „{step.Op}“ gibt es nicht.";
                    return value;
            }
        }
        catch (RegexMatchTimeoutException)
        {
            error = "Das Muster brauchte zu lange und wurde abgebrochen.";
            return value;
        }
        catch (OverflowException)
        {
            error = $"„{value.Trim()}“ ist zu groß zum Rechnen.";
            return value;
        }
        catch (ArgumentException)
        {
            error = $"„{step.Arg}“ ist kein gültiger regulärer Ausdruck.";
            return value;
        }
    }

    private static string Text(decimal value) => value.ToString("0.############", CultureInfo.InvariantCulture);

    private static int? Int(string? text) => int.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture, out var i) ? i : null;

    private static string Date(string value, string? formats, Notation notation, out string? error)
    {
        error = null;
        var t = value.Trim();
        if (DateOnly.TryParseExact(t, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var iso))
        {
            return iso.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        var list = (formats ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var culture in new[] { CultureInfo.InvariantCulture, CultureInfo.GetCultureInfo("de-DE"), CultureInfo.GetCultureInfo("en-US"), CultureInfo.GetCultureInfo("fr-FR") })
        {
            if (list.Length > 0 && DateTime.TryParseExact(t, list, culture, DateTimeStyles.AllowWhiteSpaces, out var d))
            {
                return d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            }
        }

        // Without a format of its own (or with one of the two orders, for "18. Oktober 2026") the general reader decides.
        if (list.Length == 0 || formats is DayFirst or MonthFirst)
        {
            if (WrittenDate.TryRead(t, notation, out var read, out error))
            {
                return read.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            }

            return value;
        }

        error = $"„{t}“ ist kein Datum in der Schreibweise {string.Join(" oder ", list)}.";
        return value;
    }
}
