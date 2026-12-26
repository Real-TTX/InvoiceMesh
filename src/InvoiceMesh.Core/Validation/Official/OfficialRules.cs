using System.Xml;
using System.Xml.Linq;
using InvoiceMesh.Core.Extraction;
using InvoiceMesh.Core.Formats;
using InvoiceMesh.Core.Xml.XPath;

namespace InvoiceMesh.Core.Validation.Official;

/// <summary>Which of the official rule files hold for an invoice, and how strict single rules are there: the scenarios of the KoSIT's validator configuration for XRechnung.</summary>
public enum OfficialProfile
{
    /// <summary>EN 16931 alone: the rules of the CEN.</summary>
    En16931,

    /// <summary>XRechnung 3.0 (CIUS): the rules of the CEN and those of XRechnung.</summary>
    XRechnung,

    /// <summary>XRechnung 3.0 Extension: sub lines, payments of third parties, more kinds of attachments.</summary>
    XRechnungExtension,

    /// <summary>XRechnung CVD: invoices about clean vehicles.</summary>
    XRechnungCvd,
}

/// <summary>A rule of the standard an invoice does not keep.</summary>
/// <param name="RuleId">The id of the rule in the standard ("BR-CO-15", "PEPPOL-EN16931-R010").</param>
/// <param name="Severity">How bad it is in the profile of the invoice; an error means that the invoice is not valid.</param>
/// <param name="Scope">Which of the standards the rule is from.</param>
/// <param name="Text">The sentence of the standard (English for the CEN's, German for most of XRechnung's).</param>
/// <param name="Path">Where in the file, in the form of <see cref="XmlInvoiceReader.PathOf"/>: the path the values of the model name as their source.</param>
/// <param name="Value">The text of the element, when it is one with a value.</param>
/// <param name="Failure">Set when the rule could not be evaluated because the document has something in it that the rule cannot work with.</param>
public sealed record OfficialFinding(string RuleId, Severity Severity, CheckScope Scope, string Text, string Path, string? Value, string? Failure = null);

/// <summary>
/// The official rules of EN 16931 and XRechnung, applied to an invoice exactly as the KoSIT publishes them: the Schematron files next to this class are the unchanged originals (see README.md there),
/// the levels are those of the validator configuration. The result therefore is that of the official validator, without its Java. The rules Peppol adds are in a file of our own, written from
/// the published specification.
/// </summary>
public static class OfficialRules
{
    /// <summary>The versions of the rule files, for the report.</summary>
    public const string En16931Version = "1.3.16";
    public const string XRechnungVersion = "2.6.0";
    public const string PeppolVersion = "3.0";

    /// <summary>What the rules may take for one invoice. An ordinary one takes milliseconds, one with 2,000 lines some seconds.</summary>
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    /// <summary>Some rules compare every line with every tax rate. Above this number of pairs they cannot be through in time, and would only use up the memory: no invoice has 1,000 rates.</summary>
    private const long MaxPairs = 2_000_000;

    private const string XRechnungExtension = SpecificationRegistry.XRechnung30 + "#conformant#urn:xeinkauf.de:kosit:extension:xrechnung_3.0";
    private const string XRechnungCvd = SpecificationRegistry.XRechnung30 + "#compliant#urn:xeinkauf.de:kosit:xrechnung:cvd_0.9";

    private static readonly Lazy<Schematron> UblModel = new(() => Load("en16931/EN16931-UBL-validation-preprocessed.sch"));
    private static readonly Lazy<Schematron> CiiModel = new(() => Load("en16931/EN16931-CII-validation-preprocessed.sch"));
    private static readonly Lazy<Schematron> UblXRechnung = new(() => Load("xrechnung/ubl/XRechnung-UBL-validation.sch"));
    private static readonly Lazy<Schematron> CiiXRechnung = new(() => Load("xrechnung/cii/XRechnung-CII-validation.sch"));
    private static readonly Lazy<Schematron> UblPeppol = new(() => Load("peppol/Peppol-BIS-Billing-UBL.sch"));

    /// <summary>The levels the scenarios set differently from the rule files, by profile and syntax.</summary>
    private static readonly Dictionary<(OfficialProfile Profile, InvoiceSyntax Syntax), Dictionary<string, Severity>> Levels = new()
    {
        [(OfficialProfile.XRechnung, InvoiceSyntax.Ubl)] = Level((Severity.Warning, "BR-CL-21 BR-CL-23"), (Severity.Error, "UBL-CR-646")),
        [(OfficialProfile.XRechnungCvd, InvoiceSyntax.Ubl)] = Level((Severity.Warning, "BR-CL-21 BR-CL-23"), (Severity.Info, "BR-CL-13"), (Severity.Error, "UBL-CR-646")),
        [(OfficialProfile.XRechnungExtension, InvoiceSyntax.Ubl)] = Level((Severity.Warning, "BR-CL-23"),
            (Severity.Info, "BR-CL-10 BR-CL-11 BR-CL-21 BR-CL-24 BR-CL-25 BR-CL-26 BR-CO-16 UBL-CR-470 UBL-CR-646")),
        [(OfficialProfile.XRechnung, InvoiceSyntax.Cii)] = Level((Severity.Warning, "BR-CL-21 BR-CL-23"), (Severity.Error, "CII-SR-452 CII-SR-453 CII-SR-454 CII-SR-465 CII-SR-466"), (Severity.Info, "CII-SR-475 CII-SR-476")),
        [(OfficialProfile.XRechnungCvd, InvoiceSyntax.Cii)] = Level((Severity.Warning, "BR-CL-21 BR-CL-23"), (Severity.Info, "BR-CL-13 CII-SR-475 CII-SR-476"), (Severity.Error, "CII-SR-452 CII-SR-453 CII-SR-454 CII-SR-465 CII-SR-466")),
        [(OfficialProfile.XRechnungExtension, InvoiceSyntax.Cii)] = Level((Severity.Warning, "BR-CL-23"),
            (Severity.Info, "BR-CL-10 BR-CL-11 BR-CL-21 BR-CL-24 BR-CL-25 BR-CL-26 CII-SR-475 CII-SR-476"), (Severity.Error, "CII-SR-452 CII-SR-453 CII-SR-454 CII-SR-465 CII-SR-466")),
    };

    /// <summary>The profile to check with: what the invoice says it is, or the base of it when it is a specialisation without rules of its own here. Null when no official rules hold.</summary>
    public static OfficialProfile? ProfileOf(string? identifier, RuleSets rules) => identifier?.Trim() switch
    {
        XRechnungExtension => OfficialProfile.XRechnungExtension,
        XRechnungCvd => OfficialProfile.XRechnungCvd,
        _ => rules.HasFlag(RuleSets.XRechnung) ? OfficialProfile.XRechnung : rules.HasFlag(RuleSets.En16931) ? OfficialProfile.En16931 : null,
    };

    /// <summary>The ids of the rules that are applied, for the report ("which rules were checked").</summary>
    public static IReadOnlyList<string> RuleIds(OfficialProfile profile, InvoiceSyntax syntax, CheckScope scope) => scope switch
    {
        CheckScope.En16931 => [.. Model(syntax).Ids],
        CheckScope.XRechnung when profile != OfficialProfile.En16931 => [.. National(syntax).Ids],
        CheckScope.Peppol when syntax == InvoiceSyntax.Ubl => [.. UblPeppol.Value.Ids],
        _ => [],
    };

    /// <summary>Applies the rules to an invoice in UBL or CII. The structure (XSD) is a check of its own; a document that fails it gets no reliable answer here.</summary>
    /// <param name="withPeppol">Whether the rules of Peppol BIS Billing 3.0 hold as well; they exist for UBL only, the one syntax of that network.</param>
    /// <exception cref="XPathTimeoutException">The invoice has so many lines and rates that the rules were not through after <paramref name="limit"/> (<see cref="Limit"/>).</exception>
    public static IReadOnlyList<OfficialFinding> Check(XDocument invoice, InvoiceSyntax syntax, OfficialProfile profile, bool withPeppol = false, TimeSpan? limit = null)
    {
        // The rates of the invoice; in CII every line has an element of the same name.
        var lines = invoice.Descendants().LongCount(e => e.Name.LocalName is "InvoiceLine" or "CreditNoteLine" or "IncludedSupplyChainTradeLineItem");
        var rates = invoice.Descendants().LongCount(e => e.Name.LocalName == "TaxSubtotal" || (e.Name.LocalName == "ApplicableTradeTax" && e.Parent?.Name.LocalName == "ApplicableHeaderTradeSettlement"));
        if (lines * rates > MaxPairs)
        {
            throw new XPathTimeoutException();
        }

        var document = new XPathDocument(invoice, limit ?? Limit);
        var paths = new XmlInvoiceReader.ElementPaths(invoice.Root!);
        var findings = Read(Model(syntax).Apply(document), CheckScope.En16931, profile, syntax, paths, invoice).ToList();
        if (profile != OfficialProfile.En16931)
        {
            findings.AddRange(Read(National(syntax).Apply(document), CheckScope.XRechnung, profile, syntax, paths, invoice));
        }

        if (withPeppol && syntax == InvoiceSyntax.Ubl)
        {
            findings.AddRange(Read(UblPeppol.Value.Apply(document), CheckScope.Peppol, profile, syntax, paths, invoice));
        }

        return findings;
    }

    private static IEnumerable<OfficialFinding> Read(SchematronResult result, CheckScope scope, OfficialProfile profile, InvoiceSyntax syntax, XmlInvoiceReader.ElementPaths paths, XDocument invoice)
    {
        var isCreditNote = invoice.Root?.Name.LocalName == "CreditNote";
        foreach (var hit in result.Hits)
        {
            var severity = hit.Flag switch { "warning" => Severity.Warning, "information" or "info" => Severity.Info, _ => Severity.Error };

            // The only level that differs between an invoice and a credit note: the scenario of the credit note leaves UBL-CR-646 as the file has it.
            if (!(isCreditNote && hit.Id == "UBL-CR-646" && profile == OfficialProfile.XRechnung) && Levels.TryGetValue((profile, syntax), out var levels) && levels.TryGetValue(hit.Id, out var level))
            {
                severity = level;
            }

            yield return new OfficialFinding(hit.Id, severity, scope, hit.Text, paths.Of(hit.Node), ValueOf(hit.Node));
        }

        foreach (var (id, node, error) in result.Failures)
        {
            yield return new OfficialFinding(id, Severity.Error, scope, "", paths.Of(node), ValueOf(node), error);
        }
    }

    private static string? ValueOf(XObject node) => node switch
    {
        XElement { HasElements: false } e => e.Value,
        XAttribute a => a.Value,
        _ => null,
    };


    private static Schematron Model(InvoiceSyntax syntax) => (syntax == InvoiceSyntax.Cii ? CiiModel : UblModel).Value;

    private static Schematron National(InvoiceSyntax syntax) => (syntax == InvoiceSyntax.Cii ? CiiXRechnung : UblXRechnung).Value;

    private static Dictionary<string, Severity> Level(params (Severity Severity, string Ids)[] levels)
        => levels.SelectMany(l => l.Ids.Split(' ').Select(id => (id, l.Severity))).ToDictionary(p => p.id, p => p.Severity);

    private static Schematron Load(string path) => new(Read(path), include => Read("xrechnung/" + include[(include.LastIndexOf('/') + 1)..]));

    private static XDocument Read(string path)
    {
        // The separator of the folders in the name of a resource is that of the machine the build ran on.
        var assembly = typeof(OfficialRules).Assembly;
        var name = assembly.GetManifestResourceNames().First(n => n.Replace('\\', '/') == "rules/" + path);
        using var stream = assembly.GetManifestResourceStream(name)!;
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        return XDocument.Load(reader);
    }
}
