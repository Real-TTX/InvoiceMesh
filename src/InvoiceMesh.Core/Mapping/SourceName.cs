using InvoiceMesh.Core.Semantics;

namespace InvoiceMesh.Core.Mapping;

/// <summary>What a source reference of a mapping ("bt:BT-1", "head:BT-5", "xml:/Invoice/cbc:ID") means in words: people choose and read names, the reference is for the engine.</summary>
public static class SourceName
{
    private static readonly Dictionary<string, string> Meta = new(StringComparer.OrdinalIgnoreCase)
    {
        ["fileName"] = "Name der Datei", ["kind"] = "Dateityp", ["format"] = "Erkanntes Format", ["syntax"] = "Syntax", ["standard"] = "Standard", ["profile"] = "Profil", ["version"] = "Version",
        ["method"] = "Art des Auslesens", ["receivedDate"] = "Eingangsdatum", ["sha256"] = "Prüfsumme (SHA-256)", ["documentId"] = "Nummer des Belegs",
        ["index"] = "Laufende Nummer",
    };

    /// <summary>The names of the facts about the file, by their key.</summary>
    public static IReadOnlyDictionary<string, string> MetaNames => Meta;

    /// <summary>"Rechnungsnummer (BT-1)", "Rechnung: Währung (BT-5)", "Name der Datei", "XML: cbc:ID", "Text: Kundennummer".</summary>
    public static string Of(string reference)
    {
        var at = reference.IndexOf(':', StringComparison.Ordinal);
        if (at < 0)
        {
            return reference;
        }

        var kind = reference[..at];
        var rest = reference[(at + 1)..];
        return kind.ToLowerInvariant() switch
        {
            "bt" => $"{SemanticCatalog.LabelOf(rest)} ({rest})",
            "head" => $"Rechnung: {SemanticCatalog.LabelOf(rest)} ({rest})",
            "meta" => Meta.GetValueOrDefault(rest, rest),
            "xml" => "XML: " + rest[(rest.LastIndexOf('/') + 1)..],
            "text" => "Text: " + rest,
            "const" => "Fester Wert: " + rest,
            _ => reference,
        };
    }
}
