using System.Xml.Linq;
using InvoiceMesh.Core.Extraction;
using InvoiceMesh.Core.Formats;
using InvoiceMesh.Core.Semantics;
using InvoiceMesh.Core.Validation;
using InvoiceMesh.Core.Xml;

namespace InvoiceMesh.Core.Output;

/// <summary>
/// The XML of an invoice with the corrections of a person laid over it. Its values are read from the XML itself, not from what an earlier version of the reader stored, so that the check and the
/// XRechnung always know everything the invoice says.
/// </summary>
public sealed class ElectronicInvoice
{
    private readonly byte[] _xml;
    private readonly XElement _root;
    private readonly InvoiceSyntax _syntax;
    private readonly IReadOnlyDictionary<string, IReadOnlyList<int>> _places;
    private (RuleSets Rules, List<Finding> Findings)? _checked;

    /// <param name="xml">The XML as it came.</param>
    /// <param name="correct">Lays the corrections over the values of the XML.</param>
    public ElectronicInvoice(byte[] xml, Func<SemanticDocument, SemanticDocument> correct)
    {
        _xml = xml;
        _root = XmlNames.Load(xml).Root!;
        _syntax = XmlInvoiceReader.Classify(_root).Syntax;
        var read = XmlInvoiceReader.ReadSemantic(_root, _syntax, [], out _);
        var before = Values(read);
        Doc = correct(read).WithoutEmptyItems(out _places);

        // A person who confirms a value changes nothing: the original still is the invoice.
        IsCorrected = !before.SetEquals(Values(Doc));
    }

    /// <summary>The values as they count, without the lines a person deleted.</summary>
    public SemanticDocument Doc { get; }

    /// <summary>True when a correction changed a value.</summary>
    public bool IsCorrected { get; }

    private static HashSet<(string Key, string Value)> Values(SemanticDocument doc) => [.. doc.All().Select(v => (v.Key.ToUpperInvariant(), v.Value.Value))];

    /// <summary>
    /// The official check: of the original byte for byte, or of the original with the corrections. A break of the XML schema that only the original has is no error of the corrected invoice any more;
    /// it is said as a note.
    /// </summary>
    public (List<Finding> Findings, List<CheckRun> Checks) Validate(DetectedFormat format, SpecificationRegistry registry, DateOnly today)
    {
        if (!IsCorrected)
        {
            var result = StructuredValidator.Validate(_xml, format, today);
            _checked = (format.Rules, result.Findings);
            return result;
        }

        if (Doc.Get("BT-24") != format.SpecificationId)
        {
            var identifier = Doc.Get("BT-24");
            var specification = registry.Find(identifier);
            format = format with { SpecificationId = identifier, Standard = specification?.Standard, Profile = specification?.Profile, Rules = specification?.Rules ?? RuleSets.None };
        }

        var (findings, checks) = StructuredValidator.Validate(XRechnungWriter.WriteCopy(Doc, _syntax, _root), format, today, isCorrected: true);
        var ofOriginal = new List<ExtractionMessage>();
        InvoiceReader.CheckStructure(_xml, _syntax, _root.Name.NamespaceName, format, ofOriginal);
        if (ofOriginal.Any(m => m is { Code: InvoiceReader.Xsd, Severity: MessageSeverity.Error }) && !findings.Any(f => f.RuleId == InvoiceReader.Xsd))
        {
            findings.Add(new Finding("XSD-ORIGINAL", Severity.Info, CheckScope.Structure, "Die Originaldatei hält ihr XML-Schema nicht ein. Geprüft ist die Rechnung mit deinen Korrekturen."));
        }

        return ([.. SemanticValidator.InPlace(findings, _places)], checks);
    }

    /// <summary>The XRechnung of this invoice, or why there is none. The places in the result are those of the invoice before deleted lines were taken out.</summary>
    /// <param name="syntax">Null for the syntax of the invoice.</param>
    public XRechnungResult ToXRechnung(InvoiceSyntax? syntax, DateOnly today)
    {
        var found = _checked is { } check && check.Rules == XRechnungMaker.RulesOf(Doc.Get("BT-24")) ? check.Findings : null;
        var made = XRechnungMaker.Make(new XRechnungSource(Doc, _xml, IsCorrected, found), syntax, today);
        return made with
        {
            Problems = [.. SemanticValidator.InPlace(made.Problems, _places)],
            Warnings = [.. SemanticValidator.InPlace(made.Warnings, _places)],
            Lost = InPlace(made.Lost),
        };
    }

    /// <summary>What an XRechnung in the syntax would leave out, without the check whether it is valid.</summary>
    public IReadOnlyList<XRechnungLoss> LostIn(InvoiceSyntax syntax) => InPlace(XRechnungMaker.LostIn(new XRechnungSource(Doc, _xml, IsCorrected), syntax));

    private List<XRechnungLoss> InPlace(IEnumerable<XRechnungLoss> lost) => [.. lost.Select(l => l.Key is null ? l : l with { Key = SemanticDocument.InPlace(l.Key, _places) })];
}
