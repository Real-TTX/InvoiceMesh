using System.Text.RegularExpressions;
using InvoiceMesh.Core.Extraction;
using InvoiceMesh.Core.Semantics;

namespace InvoiceMesh.Core.Mapping;

/// <summary>What a source reference of a mapping ("bt:BT-1", "head:BT-5", "xml:/Invoice/cbc:ID") means in words: people choose and read names, the reference is for the engine.</summary>
public static partial class SourceName
{
    private static readonly Dictionary<string, string> Meta = new(StringComparer.OrdinalIgnoreCase)
    {
        ["fileName"] = "Name der Datei", ["kind"] = "Dateityp", ["format"] = "Erkanntes Format", ["syntax"] = "Syntax", ["standard"] = "Standard", ["profile"] = "Profil", ["version"] = "Version",
        ["method"] = "Art des Auslesens", ["receivedDate"] = "Eingangsdatum", ["sha256"] = "Prüfsumme (SHA-256)", ["documentId"] = "Nummer des Belegs",
        ["index"] = "Laufende Nummer",
    };

    // The catalog names a term "Verkäufer: Name"; as a source it reads "Name des Verkäufers".
    private static readonly Dictionary<string, string> Owners = new(StringComparer.Ordinal)
    {
        ["Verkäufer"] = "des Verkäufers", ["Käufer"] = "des Käufers", ["Lieferung an"] = "der Lieferadresse", ["Position"] = "der Position", ["Steuer"] = "der Steuer", ["Nachlass"] = "des Nachlasses",
        ["Zuschlag"] = "des Zuschlags", ["Eigenschaft"] = "der Artikeleigenschaft", ["Klassifizierung"] = "der Klassifizierung", ["Anhang"] = "des Anhangs", ["Steuervertreter"] = "des Steuervertreters",
        ["Zahlungsempfänger"] = "des Zahlungsempfängers", ["Zahlung für Dritte"] = "der Zahlung für Dritte",
    };

    [GeneratedRegex(@"(?<=[a-z0-9])(?=[A-Z])")]
    private static partial Regex Words();

    /// <summary>The names of the facts about the file, by their key.</summary>
    public static IReadOnlyDictionary<string, string> MetaNames => Meta;

    /// <summary>"Rechnungsnummer", "Name des Verkäufers", "Name der Datei", "Kundennummer", "Fester Wert „EUR“".</summary>
    public static string Of(string reference)
    {
        var (kind, rest) = Split(reference);
        return kind switch
        {
            "bt" or "head" => Term(rest),
            "meta" => Meta.GetValueOrDefault(rest, rest),
            "xml" => Element(rest),
            "text" => rest,
            "const" => $"Fester Wert „{rest}“",
            "bg" => List(rest),
            _ => reference,
        };
    }

    // The codes InvoiceMesh itself writes about a file. The data and the exports keep them; people read the words.
    private static readonly Dictionary<string, Dictionary<string, string>> Codes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["kind"] = new(StringComparer.OrdinalIgnoreCase) { ["Pdf"] = "PDF", ["Xml"] = "XML", ["Image"] = "Bild", ["Unknown"] = "Unbekannt" },
        ["syntax"] = new(StringComparer.OrdinalIgnoreCase) { ["Ubl"] = "UBL", ["Cii"] = "CII", ["None"] = "Keine" },
        ["method"] = new(StringComparer.OrdinalIgnoreCase) { ["Xml"] = "XML", ["EmbeddedXml"] = "Eingebettetes XML", ["PdfText"] = "PDF-Text", ["Ocr"] = "Texterkennung (OCR)", ["None"] = "Nicht gelesen" },
    };

    /// <summary>The value of a source in words, when InvoiceMesh wrote it as a code: "UBL" for "Ubl" of the syntax, "Texterkennung (OCR)" for "Ocr" of the method. Any other value as it is.</summary>
    public static string ValueOf(string? reference, string value)
        => reference is not null && Split(reference) is { Kind: "meta" } source && Codes.TryGetValue(source.Name, out var words) && words.TryGetValue(value, out var word) ? word : value;

    /// <summary>The kind of a reference ("bt", "xml") and what follows it.</summary>
    public static (string Kind, string Name) Split(string reference)
    {
        var at = reference.IndexOf(':', StringComparison.Ordinal);
        return at <= 0 ? ("", reference) : (reference[..at].ToLowerInvariant(), reference[(at + 1)..]);
    }

    /// <summary>What kind of value a source holds, as far as it is known: only the business terms say it.</summary>
    public static SemanticType? TypeOf(string reference)
    {
        var (kind, id) = Split(reference);
        return kind is not ("bt" or "head") ? null : SemanticCatalog.Field(id)?.Type;
    }

    /// <summary>The name of a list: "Positionen", "Steuersätze".</summary>
    public static string List(string source)
    {
        var (kind, rest) = Split(source);
        if (kind == "xml")
        {
            return Element(rest);
        }

        var id = kind == "bg" ? rest : source;
        return id.ToUpperInvariant() switch
        {
            SemanticCatalog.Lines => "Positionen",
            SemanticCatalog.VatBreakdown => "Steuersätze",
            SemanticCatalog.Allowances => "Nachlässe auf die Rechnung",
            SemanticCatalog.Charges => "Zuschläge auf die Rechnung",
            _ => SemanticCatalog.Group(id)?.Label ?? id,
        };
    }

    /// <summary>The name of a term in a list. Where the list repeats what stands elsewhere too (a further bank account, a line below a line), the list is named with it.</summary>
    public static string InList(string id, string list)
        => string.Equals(SemanticCatalog.Field(id)?.Group, list, StringComparison.OrdinalIgnoreCase) ? Term(id) : $"{Term(id)} ({List(list)})";

    private static string Term(string id)
    {
        if (SemanticCatalog.Field(id) is not { Label: var label } field)
        {
            return id;
        }

        var colon = label.IndexOf(": ", StringComparison.Ordinal);
        var owner = colon < 0 ? null : field.Group switch
        {
            SemanticCatalog.LineAllowances => "des Nachlasses der Position",
            SemanticCatalog.LineCharges => "des Zuschlags der Position",
            _ => Owners.GetValueOrDefault(label[..colon]),
        };
        var name = owner is null ? label : $"{label[(colon + 2)..]} {owner}";

        // "(Code)" says something only where the same value exists as a text too.
        return name.Contains(" (Code)", StringComparison.Ordinal) && !HasTextOfItsOwn(label) ? name.Replace(" (Code)", string.Empty, StringComparison.Ordinal) : name;
    }

    private static bool HasTextOfItsOwn(string label)
    {
        var plain = label.Replace(" (Code)", string.Empty, StringComparison.Ordinal);
        return SemanticCatalog.Fields.Any(f => f.Label == plain || f.Label == plain + " (Text)");
    }

    // "/Invoice/cac:TaxRepresentativeParty/cac:PartyName/cbc:Name" reads "Tax Representative Party › Name": the last name, and the first above it that says more than "party".
    private static string Element(string path)
    {
        var steps = SourceField.StripIndexes(path).Split('/', StringSplitOptions.RemoveEmptyEntries).Where(s => s is not ("." or "..")).Select(s => s[(s.LastIndexOf(':') + 1)..].TrimStart('@')).ToList();
        if (steps.Count == 0)
        {
            return "Wert des Eintrags";
        }

        var above = steps.Take(steps.Count - 1).Skip(path.StartsWith('/') ? 1 : 0).LastOrDefault(s => s is not ("Party" or "PartyName" or "PartyLegalEntity" or "PartyIdentification" or "DateTimeString"));
        return above is null ? Readable(steps[^1]) : $"{Readable(above)} › {Readable(steps[^1])}";
    }

    private static string Readable(string name) => Words().Replace(name, " ");
}
