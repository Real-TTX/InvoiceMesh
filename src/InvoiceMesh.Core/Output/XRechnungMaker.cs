using System.Xml.Linq;
using InvoiceMesh.Core.Extraction;
using InvoiceMesh.Core.Formats;
using InvoiceMesh.Core.Semantics;
using InvoiceMesh.Core.Validation;
using InvoiceMesh.Core.Xml;

namespace InvoiceMesh.Core.Output;

/// <summary>What an XRechnung is made of.</summary>
/// <param name="Doc">The values as they count: read, with the corrections, without the lines a person deleted.</param>
/// <param name="Xml">The XML of an electronic invoice; null for the text of a PDF or a scan.</param>
/// <param name="IsCorrected">True when a person changed a value: then the original is not the answer any more.</param>
/// <param name="Checked">What was checked already: with thousands of lines the official rules take seconds, and the XRechnung often is that very file.</param>
public sealed record XRechnungSource(SemanticDocument Doc, byte[]? Xml = null, bool IsCorrected = false, CheckedXml? Checked = null);

/// <summary>A file and what the official check found in it.</summary>
public sealed record CheckedXml(byte[] Xml, RuleSets Rules, IReadOnlyList<Finding> Findings);

/// <summary>A value of the invoice that the XRechnung cannot carry.</summary>
/// <param name="Key">The key in the model, or null for something only the original has.</param>
/// <param name="IsWholeItem">True when nothing of the item (a line, an account, an attachment) the value belongs to is in the file.</param>
public sealed record XRechnungLoss(string? Key, string Label, string Value, bool IsWholeItem = false);

/// <summary>The losses in few words, for a sentence: "Vorausgegangene Rechnung 2, 24 × Unterposition".</summary>
public static class XRechnungLosses
{
    /// <summary>What is not carried, each thing once: a line below a line is one thing, not its nine values.</summary>
    public static IReadOnlyList<string> Names(IEnumerable<XRechnungLoss> losses)
    {
        var things = losses.Select(NameOf).Distinct(StringComparer.Ordinal).GroupBy(n => n.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9', ' '), StringComparer.Ordinal);
        return [.. things.SelectMany(kind => kind.Count() > 2 ? [$"{kind.Count()} × {kind.Key}"] : kind.AsEnumerable())];
    }

    private static string NameOf(XRechnungLoss loss)
    {
        var colon = loss.Label.IndexOf(": ", StringComparison.Ordinal);
        if (!loss.IsWholeItem || colon < 0)
        {
            return $"{loss.Label} „{(loss.Value.Length > 40 ? loss.Value[..40] + "…" : loss.Value)}“";
        }

        // "Position 1, Unterposition 3: Menge" is about the line below the line: the innermost item is what is missing.
        var item = loss.Label[..colon];
        return item[(item.LastIndexOf(", ", StringComparison.Ordinal) is var comma and >= 0 ? comma + 2 : 0)..];
    }
}

/// <summary>The XRechnung of an invoice, or why there is none.</summary>
/// <param name="Xml">The file; null when it would not be valid.</param>
/// <param name="Problems">What keeps it from being valid. Empty when <paramref name="Xml"/> is there.</param>
/// <param name="Lost">What the invoice says and the file does not.</param>
/// <param name="IsOriginal">True when the invoice already was a valid XRechnung in this syntax: the file is the original, byte for byte.</param>
public sealed record XRechnungResult(InvoiceSyntax Syntax, byte[]? Xml, IReadOnlyList<Finding> Problems, IReadOnlyList<Finding> Warnings, IReadOnlyList<XRechnungLoss> Lost, bool IsOriginal = false);

/// <summary>
/// Makes an XRechnung and does not let go of one that is not valid: the file is written, checked with the XML schema and the official rules like any incoming invoice, read back and compared with the
/// invoice it was made of. What the format has no room for is named, so that nobody finds out from the recipient.
/// </summary>
public static class XRechnungMaker
{
    private static readonly SpecificationRegistry Registry = new();

    /// <param name="syntax">The syntax to write; null for the one of the source (UBL for a scan).</param>
    public static XRechnungResult Make(XRechnungSource source, InvoiceSyntax? syntax, DateOnly today)
    {
        var root = source.Xml is null ? null : XmlNames.Load(source.Xml).Root;
        var original = root is null ? InvoiceSyntax.None : XmlInvoiceReader.Classify(root).Syntax;
        var chosen = syntax ?? (original == InvoiceSyntax.Cii ? InvoiceSyntax.Cii : InvoiceSyntax.Ubl);

        if (IsAnswer(source, original, chosen))
        {
            var bytes = source.Xml!;
            var found = Check(source, bytes, source.Doc.Get("BT-24"), today);
            if (!found.Any(IsError))
            {
                return new XRechnungResult(chosen, bytes, [], Warnings(found), [], IsOriginal: true);
            }
        }

        var xml = XRechnungWriter.Write(source.Doc, chosen, root);
        var findings = Check(source, xml, XRechnungWriter.SpecificationOf(source.Doc, chosen), today);
        var problems = findings.Where(IsError).ToList();

        // A term that is not there breaks the schema as well, in words nobody needs next to "the invoice number is missing".
        if (problems.Any(p => p.Scope != CheckScope.Structure))
        {
            problems.RemoveAll(p => p.Scope == CheckScope.Structure);
        }

        // The rules have nothing against a credit note with a minus, but it says the opposite of what the paper says.
        if (source.Xml is null && SemanticValidator.CreditNoteWithMinus(source.Doc, Severity.Error, CheckScope.XRechnung) is { } minus)
        {
            problems.Insert(0, minus);
        }

        return new XRechnungResult(chosen, problems.Count == 0 ? xml : null, problems, Warnings(findings), Lost(source, root, original, xml));
    }

    /// <summary>What an XRechnung in the syntax would leave out, without the check whether it is valid.</summary>
    public static IReadOnlyList<XRechnungLoss> LostIn(XRechnungSource source, InvoiceSyntax syntax)
    {
        var root = source.Xml is null ? null : XmlNames.Load(source.Xml).Root;
        var original = root is null ? InvoiceSyntax.None : XmlInvoiceReader.Classify(root).Syntax;
        return IsAnswer(source, original, syntax) ? [] : Lost(source, root, original, XRechnungWriter.Write(source.Doc, syntax, root));
    }

    /// <summary>What the official check finds in a file; not made again for the same bytes under the same rules.</summary>
    private static IReadOnlyList<Finding> Check(XRechnungSource source, byte[] xml, string? specification, DateOnly today)
    {
        var format = FormatOf(specification);
        return source.Checked is { } done && done.Rules == format.Rules && done.Xml.AsSpan().SequenceEqual(xml) ? done.Findings : StructuredValidator.Validate(xml, format, today).Findings;
    }

    /// <summary>True when the invoice is an XRechnung in the wanted syntax and nobody corrected it: if it is valid, nothing has to be made.</summary>
    private static bool IsAnswer(XRechnungSource source, InvoiceSyntax original, InvoiceSyntax wanted)
        => !source.IsCorrected && source.Xml is not null && original == wanted && IsXRechnung(source.Doc.Get("BT-24"));

    private static bool IsError(Finding f) => f.Severity == Severity.Error;

    private static List<Finding> Warnings(IEnumerable<Finding> findings) => [.. findings.Where(f => f.Severity == Severity.Warning)];

    private static bool IsXRechnung(string? specification) => specification is SpecificationRegistry.XRechnung30 or XRechnungWriter.Extension or XRechnungWriter.CleanVehicles;

    private static DetectedFormat FormatOf(string? specification)
        => new() { Kind = FileKind.Xml, SpecificationId = specification, Standard = "XRechnung", Rules = Registry.Find(specification)?.Rules ?? RuleSets.En16931 | RuleSets.XRechnung };

    /// <summary>What is not in the file: the values of the model that are missing when it is read again, the files, and what only the original says.</summary>
    private static List<XRechnungLoss> Lost(XRechnungSource source, XElement? root, InvoiceSyntax original, byte[] xml)
    {
        var written = XmlNames.Load(xml).Root!;
        var back = XmlInvoiceReader.ReadSemantic(written, XmlInvoiceReader.Classify(written).Syntax, [], out _).All().ToDictionary(v => v.Key, v => v.Value.Value, StringComparer.OrdinalIgnoreCase);
        var items = back.Keys.Select(ItemOf).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var lost = source.Doc.All()
            .Where(v => (!back.TryGetValue(v.Key, out var there) || IsOtherNumber(v.Key, v.Value.Value, there)) && v.Key is not ("BT-24" or "BT-23") && !IsWithout(source.Doc, v.Key, v.Value.Value))
            .Select(v => new XRechnungLoss(v.Key, SemanticCatalog.LabelOfKey(v.Key), v.Value.Value, ItemOf(v.Key) is { Length: > 0 } item && !items.Contains(item)))
            .ToList();
        if (root is not null && original is InvoiceSyntax.Ubl or InvoiceSyntax.Cii)
        {
            XmlInvoiceReader.ReadSemantic(root!, original, [], out var left);
            lost.AddRange(left.Select(f => new XRechnungLoss(null, f.Path[(f.Path.LastIndexOf(':') + 1)..], f.Value)));
        }

        return lost;
    }

    /// <summary>The number of a line that another line has too cannot stand in the file, which names every line by a number of its own.</summary>
    private static bool IsOtherNumber(string key, string value, string written) => key.EndsWith("/" + LineNumbers.Term, StringComparison.OrdinalIgnoreCase) && value != written;

    /// <summary>The item a key is in ("BG-25[1]/BG-DEX-01[3]"), or nothing for a term of the document.</summary>
    private static string ItemOf(string key) => key.LastIndexOf(']') is var end and > 0 ? key[..(end + 1)] : "";

    /// <summary>A value that says nothing without its neighbour, or says "none": a currency for a VAT total that is not there, a discount of 0.</summary>
    private static bool IsWithout(SemanticDocument doc, string key, string value)
        => key.EndsWith("BT-147", StringComparison.Ordinal) && SemanticDocument.ParseDecimal(value) == 0
           || key.EndsWith("BT-81", StringComparison.Ordinal) && key.StartsWith(SemanticCatalog.FurtherAccounts, StringComparison.Ordinal) && value == doc.Get("BT-81");
}
