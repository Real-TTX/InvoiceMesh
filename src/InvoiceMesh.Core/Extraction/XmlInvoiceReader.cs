using System.Globalization;
using System.Xml.Linq;
using InvoiceMesh.Core.Formats;
using InvoiceMesh.Core.Semantics;
using InvoiceMesh.Core.Xml;

namespace InvoiceMesh.Core.Extraction;

/// <summary>
/// Reads structured invoices: tells UBL from CII by the root element and its namespace, finds the standard, profile and version by the specification identifier,
/// writes every leaf of the document as a raw field and every business term of <see cref="SemanticCatalog"/> into the semantic model.
/// </summary>
public static class XmlInvoiceReader
{
    public sealed record Classification(InvoiceSyntax Syntax, string? SyntaxVersion, string? DocumentKind, string? SpecificationId, string? BusinessProcess);

    public static Classification Classify(XElement root)
    {
        var ns = root.Name.NamespaceName;
        var local = root.Name.LocalName;
        if (ns == XmlNames.UblInvoice && local == "Invoice" || ns == XmlNames.UblCreditNote && local == "CreditNote")
        {
            var version = XPathLite.Value(root, "cbc:UBLVersionID") ?? "2.1";
            return new Classification(InvoiceSyntax.Ubl, "UBL " + version, local, XPathLite.Value(root, "cbc:CustomizationID"), XPathLite.Value(root, "cbc:ProfileID"));
        }

        if (ns == XmlNames.Rsm && local == "CrossIndustryInvoice")
        {
            return new Classification(InvoiceSyntax.Cii, "CII D16B", "Invoice",
                XPathLite.Value(root, "rsm:ExchangedDocumentContext/ram:GuidelineSpecifiedDocumentContextParameter/ram:ID"),
                XPathLite.Value(root, "rsm:ExchangedDocumentContext/ram:BusinessProcessSpecifiedDocumentContextParameter/ram:ID"));
        }

        if (local == "CrossIndustryDocument" && ns == XmlNames.ZugferdV1Rsm)
        {
            // ZUGFeRD 1.0 uses other namespaces for the aggregates: found by local names.
            var guideline = root.Descendants().FirstOrDefault(e => e.Name.LocalName == "GuidelineSpecifiedDocumentContextParameter")
                ?.Elements().FirstOrDefault(e => e.Name.LocalName == "ID")?.Value.Trim();
            return new Classification(InvoiceSyntax.CiiZugferdV1, "CII D13B (ZUGFeRD 1.0)", "Invoice", guideline, null);
        }

        return new Classification(InvoiceSyntax.OtherXml, null, local, null, null);
    }

    /// <summary>Applies the specification table to a classified document, and writes down why.</summary>
    public static DetectedFormat Describe(Classification c, SpecificationRegistry registry, DetectedFormat baseFormat, List<string> evidence, bool insidePdf)
    {
        evidence.Add(c.Syntax switch
        {
            InvoiceSyntax.Ubl => $"Wurzelelement {c.DocumentKind} im Namensraum von UBL 2 → Syntax UBL ({c.SyntaxVersion}).",
            InvoiceSyntax.Cii => "Wurzelelement CrossIndustryInvoice im Namensraum von UN/CEFACT CII D16B → Syntax CII.",
            InvoiceSyntax.CiiZugferdV1 => "Wurzelelement CrossIndustryDocument (ZUGFeRD 1.0) → Syntax CII in der Fassung D13B.",
            _ => "Das XML ist keine bekannte Rechnungssyntax (weder UBL noch CII).",
        });

        var spec = registry.Find(c.SpecificationId);
        string? standard = null, profile = null, version = null, note = null;
        var rules = RuleSets.None;
        if (spec is not null)
        {
            standard = spec.Standard;
            profile = spec.Profile;
            version = spec.Version;
            rules = spec.Rules;
            note = spec.Note;
            evidence.Add($"Spezifikationskennung (BT-24) „{c.SpecificationId}“ → {spec.Standard}, Profil {spec.Profile}, Version {spec.Version}{(spec.IsBuiltIn ? "" : " (eigener Eintrag)")}.");
            if (spec.Syntaxes.Count > 0 && !spec.Syntaxes.Contains(c.Syntax))
            {
                evidence.Add($"Achtung: {spec.Standard} {spec.Profile} ist für diese Syntax nicht vorgesehen.");
            }

            // The EN 16931 identifier alone inside a PDF is the profile "EN 16931" (Comfort) of ZUGFeRD / Factur-X.
            if (insidePdf && spec.Identifier == SpecificationRegistry.En16931 && c.Syntax == InvoiceSyntax.Cii)
            {
                standard = "ZUGFeRD / Factur-X";
                version = "2.x / 1.0";
            }
        }
        else if (c.SpecificationId is not null)
        {
            evidence.Add($"Spezifikationskennung „{c.SpecificationId}“ ist nicht bekannt. Sie kann unter Einstellungen > Formate ergänzt werden.");
            standard = "Unbekannt";
            profile = c.SpecificationId;
        }
        else if (c.Syntax is InvoiceSyntax.Ubl or InvoiceSyntax.Cii)
        {
            evidence.Add("Keine Spezifikationskennung (BT-24) im Dokument: Standard und Profil sind offen.");
        }

        if (c.BusinessProcess is not null)
        {
            evidence.Add($"Geschäftsprozess (BT-23): {c.BusinessProcess}.");
        }

        return baseFormat with
        {
            Syntax = c.Syntax,
            SyntaxVersion = c.SyntaxVersion,
            DocumentKind = c.DocumentKind,
            SpecificationId = c.SpecificationId,
            BusinessProcess = c.BusinessProcess,
            Standard = standard,
            Profile = profile,
            Version = version,
            Rules = rules,
            Note = note,
            Evidence = evidence,
        };
    }

    /// <summary>How many raw fields of a document are kept: an invoice with some thousand lines. The business terms are read from the whole document whatever its size.</summary>
    public const int MaxRawFields = 40_000;

    private const int MaxRawValue = 20_000;

    /// <summary>
    /// Every leaf element and attribute of the document as a raw field, with indexes for repeated elements, at most <see cref="MaxRawFields"/>. The content of an attached file is not a field:
    /// only its size is written down.
    /// </summary>
    public static List<SourceField> Flatten(XElement root)
    {
        var fields = new List<SourceField>();
        Walk(root, "/" + root.Name.LocalName, fields);
        return fields;
    }

    // The recursion is safe: XmlNames.Load lets no document through that is deeper than MaxDepth.
    private static void Walk(XElement element, string path, List<SourceField> fields)
    {
        if (fields.Count >= MaxRawFields)
        {
            return;
        }

        foreach (var attribute in element.Attributes().Where(a => !a.IsNamespaceDeclaration && a.Value.Trim().Length > 0))
        {
            fields.Add(new SourceField($"{path}/@{attribute.Name.LocalName}", Shorten(attribute.Value.Trim())));
        }

        if (!element.HasElements)
        {
            var text = element.Value.Trim();
            if (text.Length > 0)
            {
                fields.Add(new SourceField(path, IsAttachedFile(element) ? $"(eingebettete Datei, {SizeOf(text)} Byte)" : Shorten(text)));
            }

            return;
        }

        var counts = element.Elements().GroupBy(e => e.Name).ToDictionary(g => g.Key, g => g.Count());
        var seen = new Dictionary<XName, int>();
        foreach (var child in element.Elements())
        {
            var name = XmlNames.QualifiedName(child);
            var index = seen[child.Name] = seen.GetValueOrDefault(child.Name) + 1;
            var step = counts[child.Name] > 1 ? $"{name}[{index}]" : name;
            Walk(child, $"{path}/{step}", fields);
        }
    }

    private static string Shorten(string value) => value.Length <= MaxRawValue ? value : $"{value[..100]}… (gekürzt, {value.Length} Zeichen)";

    private static bool IsAttachedFile(XElement element) => element.Name.LocalName is "EmbeddedDocumentBinaryObject" or "AttachmentBinaryObject";

    /// <summary>The size of a file in base64, without decoding it.</summary>
    private static long SizeOf(string base64)
    {
        var digits = base64.LongCount(c => !char.IsWhiteSpace(c) && c != '=');
        return digits * 3 / 4;
    }

    /// <summary>
    /// The business terms of a UBL or CII document, each with the path of the element it was read from. What the document says beyond them (a term given twice, an element the standard
    /// does not know) is in <paramref name="left"/> and in one message, so that nothing disappears without a word.
    /// </summary>
    public static SemanticDocument ReadSemantic(XElement root, InvoiceSyntax syntax, List<ExtractionMessage> messages, out IReadOnlyList<SourceField> left)
    {
        left = [];
        if (syntax is not (InvoiceSyntax.Ubl or InvoiceSyntax.Cii))
        {
            return new SemanticDocument();
        }

        var reading = new Reading(root, syntax == InvoiceSyntax.Ubl, messages);
        var doc = reading.Read();
        left = reading.Left();
        if (left.Count > 0)
        {
            messages.Add(new ExtractionMessage(MessageSeverity.Info, LeftCode, LeftText(left)));
        }

        return doc;
    }

    /// <summary>The code of the message about what the model has no place for.</summary>
    public const string LeftCode = "XML-LEFT";

    /// <summary>What the model has no place for, in one sentence.</summary>
    public static string LeftText(IReadOnlyList<SourceField> left)
    {
        const int shown = 8;
        var names = left.Take(shown).Select(f => $"{ShortPath(f.Path)} „{(f.Value.Length > 60 ? f.Value[..60] + "…" : f.Value)}“");
        return $"Nur im Original{(left.Count > shown ? $" ({left.Count} Angaben)" : "")}: {string.Join(", ", names)}{(left.Count > shown ? " …" : "")}.";
    }

    /// <summary>The last names of a path without prefixes: "Contact/ID".</summary>
    private static string ShortPath(string path) => string.Join('/', path.Split('/').TakeLast(2).Select(s => s.Contains(':', StringComparison.Ordinal) ? s[(s.IndexOf(':', StringComparison.Ordinal) + 1)..] : s));

    /// <summary>The file inside of an attachment (BG-24), found by the path the reader kept as the origin of the item. Null when the attachment has no file in it or the file is damaged.</summary>
    public static byte[]? AttachedFile(XElement root, string? origin)
    {
        var paths = new ElementPaths(root);
        var content = root.Descendants().Where(IsAttachedFile).FirstOrDefault(e => e.Ancestors().Any(a => paths.Of(a) == origin))?.Value;
        if (content is null)
        {
            return null;
        }

        try
        {
            return Convert.FromBase64String(content);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>The raw path of an element, in the form of <see cref="Flatten"/>.</summary>
    public static string PathOf(XElement element) => new ElementPaths(element.AncestorsAndSelf().Last()).Of(element);

    /// <summary>The paths of the elements of a document. The number of an element among its siblings is counted once for all of them, not for each: an invoice may have thousands of lines.</summary>
    internal sealed class ElementPaths(XElement root)
    {
        private readonly Dictionary<XElement, string> _paths = new(ReferenceEqualityComparer.Instance) { [root] = "/" + root.Name.LocalName };

        public string Of(XObject node)
        {
            if (node is XAttribute attribute)
            {
                return $"{Of(attribute.Parent!)}/@{attribute.Name.LocalName}";
            }

            var element = (XElement)node;
            if (_paths.TryGetValue(element, out var path))
            {
                return path;
            }

            var parent = Of(element.Parent!);
            foreach (var siblings in element.Parent!.Elements().GroupBy(e => e.Name))
            {
                var index = 0;
                var isOne = !siblings.Skip(1).Any();
                foreach (var sibling in siblings)
                {
                    _paths[sibling] = $"{parent}/{XmlNames.QualifiedName(sibling)}{(isOne ? "" : $"[{++index}]")}";
                }
            }

            return _paths[element];
        }
    }

    /// <summary>One pass over a document: takes the values out by the bindings of the catalog and remembers which nodes it took.</summary>
    private sealed class Reading(XElement root, bool isUbl, List<ExtractionMessage> messages)
    {
        private readonly ElementPaths _paths = new(root);
        private readonly HashSet<XObject> _taken = new(ReferenceEqualityComparer.Instance);
        private readonly SemanticDocument _doc = new();

        /// <summary>Attributes that only say which list a code is from, or repeat what the standard fixes anyway.</summary>
        private static readonly HashSet<string> SilentAttributes =
        [
            "format", "listID", "listAgencyID", "listAgencyName", "listName", "listVersionID", "listURI", "listSchemeURI", "schemeAgencyID", "schemeAgencyName", "schemeName", "schemeVersionID",
            "schemeDataURI", "schemeURI", "languageID", "unitCodeListID", "unitCodeListAgencyID", "unitCodeListAgencyName", "unitCodeListVersionID", "currencyCodeListVersionID", "characterSetCode", "encodingCode",
            "schemaLocation", "noNamespaceSchemaLocation",
        ];

        public SemanticDocument Read()
        {
            foreach (var field in SemanticCatalog.FieldsOf(null))
            {
                if (Take(root, field, "") is var (value, source))
                {
                    _doc.Set(field.Id, value, Confidence.High, source);
                }
            }

            foreach (var group in SemanticCatalog.Groups)
            {
                var items = Items(root, group, "");
                if (items.Count > 0)
                {
                    _doc.Groups[group.Id] = items;
                }
            }

            // The code of a further account is that of the first one; the standard allows no other, so only a different one is worth a value.
            foreach (var account in _doc.Items(SemanticCatalog.FurtherAccounts).Where(a => a.Get("BT-81") == _doc.Get("BT-81")))
            {
                account.Fields.Remove("BT-81");
            }

            return _doc;
        }

        /// <param name="prefix">The key of the item the group lies in, with a slash at the end; empty for a group of the document.</param>
        private List<SemanticItem> Items(XElement context, SemanticGroup group, string prefix)
        {
            var path = isUbl ? group.Ubl : group.Cii;
            var items = new List<SemanticItem>();
            foreach (var element in path is null ? [] : XPathLite.Elements(context, Resolve(path)).Skip(group.IsFurther ? 1 : 0))
            {
                var item = new SemanticItem { Origin = _paths.Of(element) };
                var inside = $"{prefix}{group.Id}[{items.Count + 1}]/";
                foreach (var field in SemanticCatalog.FieldsOf(group.Id))
                {
                    if (Take(element, field, inside) is var (value, source))
                    {
                        item.Set(field.Id, value, Confidence.High, source);
                    }
                }

                foreach (var nested in SemanticCatalog.GroupsIn(group.Id))
                {
                    var inner = Items(element, nested, inside);
                    if (inner.Count > 0)
                    {
                        item.EnsureGroup(nested.Id).AddRange(inner);
                    }
                }

                items.Add(item);
            }

            return items;
        }

        private string Resolve(string path) => !path.Contains('$', StringComparison.Ordinal) ? path
            : path.Replace("$BT-5", _doc.Get("BT-5") ?? "-", StringComparison.Ordinal).Replace("$BT-6", _doc.Get("BT-6") ?? "-", StringComparison.Ordinal);

        private (string Value, string Source)? Take(XElement context, SemanticField field, string prefix)
        {
            var path = isUbl ? field.Ubl : field.Cii;
            if (path is null || (SchemeOf(context, field, path) ?? XPathLite.Leaves(context, Resolve(path))) is not { Count: > 0 } leaves)
            {
                return null;
            }

            // UBL cannot name the order of the seller without one of the buyer; "NA" says that there is none.
            if (field.Id == "BT-13" && isUbl && XPathLite.TextOf(leaves[0]) == "NA" && XPathLite.Value(context, "cac:OrderReference/cbc:SalesOrderID") is not null)
            {
                _taken.Add(leaves[0]);
                return null;
            }

            // Notes and terms of payment may be given several times; of anything else the first one counts, and the others are left.
            var taken = field.Id is "BT-20" or "BT-22" or "BT-127" ? leaves : leaves.Take(1).ToList();
            var values = new List<string>();
            foreach (var leaf in taken)
            {
                _taken.Add(leaf);
                var text = XPathLite.TextOf(leaf);
                if (!isUbl && field.Id == "BT-22" && leaf.Parent!.Elements(XName.Get("SubjectCode", XmlNames.Ram)).FirstOrDefault() is { } subject && subject.Value.Trim().Length > 0)
                {
                    // The subject of a note (BT-21) in the notation of UBL, which has no element for it: "#AAI#Text".
                    _taken.Add(subject);
                    text = $"#{subject.Value.Trim()}#{text}";
                }

                values.Add(text);
            }

            var value = string.Join("\n", values);
            value = field.Id switch
            {
                SemanticCatalog.AttachmentSize => SizeOf(value).ToString(CultureInfo.InvariantCulture),
                "BT-8" when !isUbl => value switch { "5" => "3", "29" => "35", "72" => "432", _ => value }, // UNTDID 2475 in CII, 2005 in UBL, which the model uses.
                _ => Normalize(field, value, prefix + field.Id),
            };
            return (value, _paths.Of(taken[0]));
        }

        /// <summary>The kind of an identifier is that of the very element the identifier was taken from: a seller may have several, with and without a kind. Null when the term is no such kind.</summary>
        private IReadOnlyList<XObject>? SchemeOf(XElement context, SemanticField field, string path)
        {
            const string suffix = "-scheme", attribute = "/@schemeID";
            if (!field.Id.EndsWith(suffix, StringComparison.Ordinal) || !path.EndsWith(attribute, StringComparison.Ordinal))
            {
                return null;
            }

            var identifier = SemanticCatalog.FieldsOf(field.Group).First(f => f.Id == field.Id[..^suffix.Length]);
            var element = XPathLite.Leaves(context, Resolve((isUbl ? identifier.Ubl : identifier.Cii)!)).OfType<XElement>().FirstOrDefault();
            return element?.Attribute("schemeID") is { } scheme && XPathLite.TextOf(scheme).Length > 0 ? [scheme] : [];
        }

        /// <summary>Dates in the fixed form (CII writes <c>20261018</c>, format 102), numbers invariant without a plus sign.</summary>
        private string Normalize(SemanticField field, string value, string key)
        {
            switch (field.Type)
            {
                case SemanticType.Date:
                    if (value.Length == 8 && DateOnly.TryParseExact(value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d102))
                    {
                        return SemanticDocument.Format(d102);
                    }

                    if (DateOnly.TryParseExact(value.Length >= 10 ? value[..10] : value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var iso))
                    {
                        return SemanticDocument.Format(iso);
                    }

                    messages.Add(new ExtractionMessage(MessageSeverity.Warning, "DATE-FORMAT", $"{SemanticCatalog.Describe(field.Id)}: „{value}“ ist kein gültiges Datum; der Wert wurde unverändert übernommen.", Key: key));
                    return value;

                case SemanticType.Amount or SemanticType.UnitPrice or SemanticType.Quantity or SemanticType.Percent:
                    if (SemanticDocument.ParseDecimal(value) is { } number)
                    {
                        return SemanticDocument.Format(number);
                    }

                    messages.Add(new ExtractionMessage(MessageSeverity.Warning, "NUMBER-FORMAT", $"{SemanticCatalog.Describe(field.Id)}: „{value}“ ist keine Zahl im Format des Standards; der Wert wurde unverändert übernommen.", Key: key));
                    return value;

                default:
                    return value;
            }
        }

        // -------------------------------------------------------------------------------------------------------- what is left

        /// <summary>The texts of the document no term took, without those that say nothing of their own and without repetitions of a value that was taken.</summary>
        public IReadOnlyList<SourceField> Left()
        {
            var known = _taken.Select(n => (SourceField.StripIndexes(_paths.Of(n)), XPathLite.TextOf(n))).ToHashSet();
            var left = new List<SourceField>();
            foreach (var element in root.DescendantsAndSelf())
            {
                foreach (var node in element.Attributes().Where(a => !a.IsNamespaceDeclaration).Cast<XObject>().Concat(element.HasElements ? [] : [element]))
                {
                    var text = XPathLite.TextOf(node);
                    if (text.Length > 0 && !_taken.Contains(node) && !IsSilent(node, text) && _paths.Of(node) is var path && !known.Contains((SourceField.StripIndexes(path), text)))
                    {
                        left.Add(new SourceField(path, IsAttachedFile(element) && node == element ? $"(Datei, {SizeOf(text)} Byte)" : Shorten(text)));
                    }
                }
            }

            return left;
        }

        private bool IsSilent(XObject node, string text)
        {
            var element = node as XElement ?? node.Parent!;
            var name = element.Name.LocalName;
            var parent = element.Parent?.Name.LocalName;
            if (node is XAttribute attribute)
            {
                return SilentAttributes.Contains(attribute.Name.LocalName)
                       || !element.HasElements && XPathLite.TextOf(element).Length == 0
                       || attribute.Name.LocalName == "currencyID" && (text == _doc.Get("BT-5") || text == _doc.Get("BT-6") && name is "TaxAmount" or "TaxTotalAmount")
                       || attribute.Name.LocalName == "schemeID" && (parent is "TaxScheme" or "TaxCategory" or "ClassifiedTaxCategory" or "SpecifiedTaxRegistration" || text == "SEPA")
                       || attribute.Name.LocalName == "unitCode" && text == UnitOfLine(element);
            }

            return (name, parent) switch
            {
                ("UBLVersionID" or "LineCountNumeric", _) => true,
                ("ID", "TaxScheme") => true,
                ("ChargeIndicator", _) or ("Indicator", "ChargeIndicator") => true,
                ("TypeCode", "ApplicableTradeTax" or "CategoryTradeTax") => text == "VAT",
                ("TypeCode", "AdditionalReferencedDocument") or ("DocumentTypeCode", _) => text is "130" or "50" or "916",
                ("Name", "SpecifiedProcuringProject") => text == "Project reference" || text == _doc.Get("BT-11"),
                ("NetworkID", "CardAccount") => text is "NA" or "mapped-from-cii",
                ("BasisQuantity", "GrossPriceProductTradePrice") => SemanticDocument.ParseDecimal(text) is { } quantity && quantity == (NetBasis(element) ?? 1),
                _ => false,
            };
        }

        /// <summary>The quantity the net price is for: CII says it for the gross price as well, and the two have to be the same.</summary>
        private static decimal? NetBasis(XElement grossBasis)
            => SemanticDocument.ParseDecimal(grossBasis.Parent!.Parent!.Elements(XName.Get("NetPriceProductTradePrice", XmlNames.Ram)).Elements(grossBasis.Name).FirstOrDefault()?.Value);

        /// <summary>The unit of the quantity of the line an element is in.</summary>
        private static string? UnitOfLine(XElement element)
            => element.Ancestors().FirstOrDefault(a => a.Name.LocalName is "IncludedSupplyChainTradeLineItem" or "InvoiceLine" or "CreditNoteLine" or "SubInvoiceLine")
                ?.Descendants().FirstOrDefault(e => e.Name.LocalName is "BilledQuantity" or "InvoicedQuantity" or "CreditedQuantity")?.Attribute("unitCode")?.Value;
    }
}
