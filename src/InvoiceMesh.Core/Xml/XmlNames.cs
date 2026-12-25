using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace InvoiceMesh.Core.Xml;

/// <summary>
/// The namespaces of the e-invoice syntaxes and the prefixes InvoiceMesh writes them with. A document may use any prefix it likes; paths in InvoiceMesh
/// (bindings, raw source fields, mappings) always use these, so that a mapping written for one supplier works for the next.
/// </summary>
public static class XmlNames
{
    public const string UblInvoice = "urn:oasis:names:specification:ubl:schema:xsd:Invoice-2";
    public const string UblCreditNote = "urn:oasis:names:specification:ubl:schema:xsd:CreditNote-2";
    public const string Cbc = "urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2";
    public const string Cac = "urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2";
    public const string Ext = "urn:oasis:names:specification:ubl:schema:xsd:CommonExtensionComponents-2";
    public const string Rsm = "urn:un:unece:uncefact:data:standard:CrossIndustryInvoice:100";
    public const string Ram = "urn:un:unece:uncefact:data:standard:ReusableAggregateBusinessInformationEntity:100";
    public const string Udt = "urn:un:unece:uncefact:data:standard:UnqualifiedDataType:100";
    public const string Qdt = "urn:un:unece:uncefact:data:standard:QualifiedDataType:100";

    /// <summary>ZUGFeRD 1.0 (2014): CII in an older version (D13B "CrossIndustryDocument"). It is recognised; its fields are offered as raw fields.</summary>
    public const string ZugferdV1Rsm = "urn:ferd:CrossIndustryDocument:invoice:1p0";

    public static readonly IReadOnlyDictionary<string, string> PrefixToNamespace = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["ubl"] = UblInvoice,
        ["cn"] = UblCreditNote,
        ["cbc"] = Cbc,
        ["cac"] = Cac,
        ["ext"] = Ext,
        ["rsm"] = Rsm,
        ["ram"] = Ram,
        ["udt"] = Udt,
        ["qdt"] = Qdt,
    };

    private static readonly Dictionary<string, string> NamespaceToPrefix = PrefixToNamespace.ToDictionary(p => p.Value, p => p.Key, StringComparer.Ordinal);

    /// <summary>The prefix InvoiceMesh writes a namespace with: a known one, or the document's own, or none.</summary>
    public static string PrefixOf(XElement element)
    {
        var ns = element.Name.NamespaceName;
        if (ns.Length == 0)
        {
            return string.Empty;
        }

        if (NamespaceToPrefix.TryGetValue(ns, out var known))
        {
            return known;
        }

        return element.GetPrefixOfNamespace(element.Name.Namespace) ?? "ns";
    }

    /// <summary>The name of an element in a path: <c>cbc:ID</c>.</summary>
    public static string QualifiedName(XElement element)
    {
        var prefix = PrefixOf(element);
        return prefix.Length == 0 ? element.Name.LocalName : prefix + ":" + element.Name.LocalName;
    }

    /// <summary>
    /// Limits no invoice comes near (the schemas of UBL and CII are less than twenty levels deep, and an invoice with ten thousand lines has about 400 000 elements). They are checked before
    /// a tree is built: a file of a few hundred kilobytes that nests 50 000 elements would otherwise fill the stack, which ends the whole program and cannot be caught.
    /// </summary>
    public const int MaxDepth = 100;

    public const int MaxElements = 600_000;

    /// <summary>
    /// Parses XML safely: no DTD, no external entities, limits on its depth and size. An e-invoice never needs any of these, and an attacker would.
    /// </summary>
    /// <exception cref="XmlException">The XML is damaged or beyond the limits; <see cref="Explain"/> says it in words.</exception>
    public static XDocument Load(byte[] bytes)
    {
        using (var scan = XmlReader.Create(new MemoryStream(bytes), Settings()))
        {
            var elements = 0;
            while (scan.Read())
            {
                if (scan.Depth > MaxDepth)
                {
                    throw new XmlLimitException("Das XML ist tiefer verschachtelt, als eine Rechnung es sein kann.");
                }

                if (scan.NodeType == XmlNodeType.Element && ++elements > MaxElements)
                {
                    throw new XmlLimitException("Das XML hat mehr Elemente, als InvoiceMesh lesen kann.");
                }
            }
        }

        using var reader = XmlReader.Create(new MemoryStream(bytes), Settings());
        return XDocument.Load(reader, LoadOptions.None);
    }

    private static XmlReaderSettings Settings()
    {
        // Invoices come in the character sets of Windows as well (windows-1252); .NET knows them only after this.
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersFromEntities = 1024,
            MaxCharactersInDocument = 64L * 1024 * 1024,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
        };
    }

    /// <summary>Why XML cannot be read, in words for a person. The message of the parser is English and stays in the history of the document.</summary>
    public static string Explain(XmlException ex)
    {
        if (ex is XmlLimitException)
        {
            return ex.Message;
        }

        if (ex.Message.Contains("DTD", StringComparison.Ordinal))
        {
            return "Das XML enthält eine DTD. Solche Dateien liest InvoiceMesh aus Sicherheitsgründen nicht; eine E-Rechnung braucht keine.";
        }

        var place = ex.LineNumber > 0 ? $" (Zeile {ex.LineNumber})" : "";
        return ex.Message.Contains("encoding", StringComparison.OrdinalIgnoreCase)
            ? $"Das XML ist in einer anderen Zeichenkodierung geschrieben, als es angibt{place}. Lass dir die Datei noch einmal schicken."
            : $"Das XML ist beschädigt oder unvollständig{place}. Lass dir die Datei noch einmal schicken.";
    }

    /// <summary>Whether the first bytes look like XML (after a byte order mark and white space), in UTF-8 or UTF-16.</summary>
    public static bool LooksLikeXml(ReadOnlySpan<byte> bytes)
    {
        // UTF-16: every character of the start has a zero beside it, before it (big endian) or after it. Without a byte order mark the declaration "<?" must follow.
        if (bytes.Length >= 4 && (bytes[0] == 0xFF && bytes[1] == 0xFE || bytes[0] == 0xFE && bytes[1] == 0xFF || bytes[0] == '<' && bytes[1] == 0 && bytes[2] == '?' || bytes[0] == 0 && bytes[1] == '<' && bytes[2] == 0 && bytes[3] == '?'))
        {
            var (character, zero) = bytes[0] is 0xFF or (byte)'<' ? (0, 1) : (1, 0);
            var at = bytes[0] is 0xFF or 0xFE ? 2 : 0;
            while (at + 1 < bytes.Length && bytes[at + zero] == 0 && bytes[at + character] is (byte)' ' or (byte)'\r' or (byte)'\n' or (byte)'\t')
            {
                at += 2;
            }

            return at + 1 < bytes.Length && bytes[at + zero] == 0 && bytes[at + character] == (byte)'<';
        }

        var i = 0;
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            i = 3;
        }

        while (i < bytes.Length && bytes[i] is (byte)' ' or (byte)'\r' or (byte)'\n' or (byte)'\t')
        {
            i++;
        }

        return i < bytes.Length && bytes[i] == (byte)'<';
    }
}

/// <summary>XML beyond the limits of <see cref="XmlNames.Load"/>; its message is for a person.</summary>
public sealed class XmlLimitException(string message) : XmlException(message);
