using System.Globalization;
using System.Xml.Linq;
using InvoiceMesh.Core.Extraction;
using InvoiceMesh.Core.Formats;
using InvoiceMesh.Core.Semantics;
using InvoiceMesh.Core.Validation.Official;
using InvoiceMesh.Core.Xml;
using InvoiceMesh.Core.Xml.XPath;

namespace InvoiceMesh.Core.Validation;

/// <summary>
/// Validates an invoice in UBL or CII as the official validator does: its structure against the XML schema, then the official rules of its standard. Whether the invoice is valid follows from these two
/// alone. <see cref="SemanticValidator"/> knows many of the same rules and says more about them (which amount is stated, which one was expected): where both found the same, its words are used;
/// what it finds alone is not said, because the official rules do not share it.
/// </summary>
public static class StructuredValidator
{
    /// <summary>The rules were not through in time: nobody knows whether the invoice is valid, so it does not count as valid.</summary>
    public const string TooLarge = "RULES-TOO-LARGE";

    /// <param name="xml">The file; for a corrected invoice the one <see cref="Output.XRechnungWriter.WriteCopy"/> made.</param>
    /// <param name="format">What the file was detected as: decides which rules hold.</param>
    /// <param name="isCorrected">True when the file is the original with the corrections of a person: the messages say so.</param>
    /// <param name="limit">How long the official rules may take; <see cref="OfficialRules.Limit"/> when it is not given.</param>
    public static (List<Finding> Findings, List<CheckRun> Checks) Validate(byte[] xml, DetectedFormat format, DateOnly today, bool isCorrected = false, TimeSpan? limit = null)
    {
        var findings = new List<Finding>();
        var checks = new List<CheckRun>();
        var document = XmlNames.Load(xml);
        var root = document.Root!;
        var syntax = XmlInvoiceReader.Classify(root).Syntax;
        var model = XmlInvoiceReader.ReadSemantic(root, syntax, [], out _);
        var identifier = model.Get("BT-24");

        var isSound = CheckStructure(xml, syntax, root, format, isCorrected, findings, checks);

        // An invoice that does not say what it is, is measured by the standard itself.
        var rules = format.Rules == RuleSets.None && identifier is null ? RuleSets.En16931 : format.Rules;
        var (own, ownChecks) = SemanticValidator.Validate(model, new ValidationOptions(true, today, 0m));
        var profile = OfficialRules.ProfileOf(identifier, rules);
        if (profile is null)
        {
            // There are no official rules for the format (Minimum, Basic WL): what an invoice on paper has to say is all that can be asked of it.
            var (content, contentChecks) = SemanticValidator.Validate(model, new ValidationOptions(false, today));
            findings.AddRange(content);
            checks.AddRange(contentChecks);
            return (findings, checks);
        }

        var withPeppol = rules.HasFlag(RuleSets.Peppol) && syntax == InvoiceSyntax.Ubl;
        IReadOnlyList<OfficialFinding> official;
        try
        {
            official = OfficialRules.Check(document, syntax, profile.Value, withPeppol, limit);
        }
        catch (XPathTimeoutException)
        {
            findings.Add(new Finding(TooLarge, Severity.Error, CheckScope.En16931, "Die Rechnung ist zu umfangreich für die offiziellen Regeln. Teile sie auf, oder prüfe sie mit einem anderen Programm."));
            findings.AddRange(own.Where(f => f.Severity == Severity.Error || f.Scope == CheckScope.Plausibility));
            checks.Add(new CheckRun(CheckScope.En16931, $"EN 16931, offizielle Regeln {OfficialRules.En16931Version}", 0, false, "Die Prüfung wurde abgebrochen, weil sie zu lange dauert."));
            checks.AddRange(ownChecks.Where(c => c.Scope == CheckScope.Plausibility));
            return (findings, checks);
        }


        // A file with a broken structure is not valid whatever the rules say. They are applied all the same, because they name what is missing in better words; a rule that cannot be evaluated only
        // repeats what the schema said.
        findings.AddRange(Merge(ForProfile(isSound ? official : official.Where(f => f.Failure is null), format, root), own, model));
        findings.AddRange(own.Where(f => f.Scope == CheckScope.Plausibility && (f.RuleId != "PLAUS-LINE" || profile == OfficialProfile.En16931 && !withPeppol)));
        if (rules.HasFlag(RuleSets.Peppol) && !withPeppol)
        {
            findings.Add(new Finding("PEPPOL-SYNTAX", Severity.Error, CheckScope.Peppol, "Peppol BIS Billing gibt es nur im Format UBL."));
        }

        checks.Add(Run(CheckScope.En16931, $"EN 16931, offizielle Regeln {OfficialRules.En16931Version}", profile.Value, syntax));
        checks.Add(profile != OfficialProfile.En16931
            ? Run(CheckScope.XRechnung, $"XRechnung 3.0, offizielle Regeln {OfficialRules.XRechnungVersion}", profile.Value, syntax)
            : new CheckRun(CheckScope.XRechnung, "XRechnung 3.0", 0, false, "Die Rechnung ist keine XRechnung."));
        checks.Add(withPeppol
            ? Run(CheckScope.Peppol, "Peppol BIS Billing 3.0, ohne Länderregeln", profile.Value, syntax)
            : new CheckRun(CheckScope.Peppol, "Peppol BIS Billing 3.0", 0, false, "Die Rechnung ist keine Peppol-Rechnung in UBL."));
        checks.AddRange(ownChecks.Where(c => c.Scope == CheckScope.Plausibility));
        return (findings, checks);
    }

    private static CheckRun Run(CheckScope scope, string title, OfficialProfile profile, InvoiceSyntax syntax)
    {
        var ids = OfficialRules.RuleIds(profile, syntax, scope);
        return new CheckRun(scope, title, ids.Count, true) { Rules = ids };
    }

    /// <summary>The structure against the XML schema. Returns false when it breaks what the standard requires.</summary>
    private static bool CheckStructure(byte[] xml, InvoiceSyntax syntax, XElement root, DetectedFormat format, bool isCorrected, List<Finding> findings, List<CheckRun> checks)
    {
        var messages = new List<ExtractionMessage>();
        InvoiceReader.CheckStructure(xml, syntax, root.Name.NamespaceName, format, messages);
        if (messages.Count == 0)
        {
            checks.Add(new CheckRun(CheckScope.Structure, "Gegen das offizielle XML-Schema", 0, false, "Für dieses XML gibt es kein Schema in InvoiceMesh."));
            return true;
        }

        findings.AddRange(messages.Where(m => m.Code == InvoiceReader.Xsd).Select(m => new Finding(m.Code, SeverityOf(m.Severity), CheckScope.Structure, isCorrected ? "Mit den Korrekturen: " + m.Text : m.Text)));
        checks.Add(new CheckRun(CheckScope.Structure, $"Gegen das XML-Schema {(syntax == InvoiceSyntax.Cii ? XmlSchemas.CiiSchema : XmlSchemas.UblSchema)}: Elemente, Reihenfolge, Anzahl, Datentypen", 1, true));
        return messages.All(m => m.Severity != MessageSeverity.Error);
    }

    public static Severity SeverityOf(MessageSeverity severity) => severity switch
    {
        MessageSeverity.Error => Severity.Error,
        MessageSeverity.Warning => Severity.Warning,
        _ => Severity.Info,
    };

    /// <summary>
    /// The profile Extended of ZUGFeRD and Factur-X goes beyond EN 16931 on purpose: the rules that only say "this element is not part of EN 16931" do not hold for it, and with lines below lines
    /// the sums over all lines are no error.
    /// </summary>
    private static IEnumerable<OfficialFinding> ForProfile(IEnumerable<OfficialFinding> official, DetectedFormat format, XElement root)
    {
        if (format.Profile?.Contains("Extended", StringComparison.OrdinalIgnoreCase) != true)
        {
            return official;
        }

        var hasSubLines = root.Descendants().Any(e => e.Name.LocalName is "ParentLineID" or "LineStatusReasonCode");
        return official.Where(f => !f.RuleId.StartsWith("CII-", StringComparison.Ordinal))
            .Select(f => hasSubLines && f.Severity == Severity.Error && (f.RuleId == "BR-CO-10" || f.RuleId.EndsWith("-08", StringComparison.Ordinal)) ? f with { Severity = Severity.Warning } : f);
    }

    /// <summary>The official findings in our words, each at the value it is about.</summary>
    public static IEnumerable<Finding> Merge(IEnumerable<OfficialFinding> official, IReadOnlyList<Finding> own, SemanticDocument model)
    {
        var places = new Places(model);
        var ownById = own.Where(f => f.Scope != CheckScope.Plausibility).ToLookup(f => f.RuleId, StringComparer.Ordinal);
        foreach (var rule in official.GroupBy(f => f.RuleId).OrderBy(g => SumOrder(g.Key)))
        {
            var said = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var isFailure = rule.All(f => f.Failure is not null);
            if (!isFailure)
            {
                foreach (var finding in ownById[rule.Key])
                {
                    said.Add(ItemOf(finding.Location));
                    yield return finding with { Severity = rule.First().Severity, Scope = rule.First().Scope };
                }
            }

            foreach (var hit in rule)
            {
                var text = RuleTexts.Of(rule.Key, hit.Text);
                var key = places.KeyOf(hit.Path, text.Term);
                if (said.Contains(ItemOf(key)) && ownById[rule.Key].Any())
                {
                    continue;
                }

                var message = hit.Failure is null ? text.Text : hit.Value is { Length: > 0 and <= 60 } value ? $"„{value}“ hat nicht die Form, die der Standard verlangt." : "Ein Wert hat nicht die Form, die der Standard verlangt.";
                yield return new Finding(rule.Key, hit.Severity, hit.Scope, Prefix(key) + message, key, hit.Value is { Length: <= 200 } ? hit.Value : null);
            }
        }
    }

    /// <summary>The sums in the order they are calculated in, after everything else: a wrong net makes the total wrong and the total the amount due, and the first one is the one to look at.</summary>
    private static int SumOrder(string rule) => rule.StartsWith("BR-CO-1", StringComparison.Ordinal) && int.TryParse(rule.AsSpan(6), CultureInfo.InvariantCulture, out var number) ? number : 0;

    /// <summary>"Position 2: " for a key inside of an item, nothing for a term of the document.</summary>
    public static string Prefix(string? key)
    {
        if (key is null || !SemanticDocument.TryParseItemKey(key, out _, out _, out _))
        {
            return "";
        }

        var label = SemanticCatalog.LabelOfKey(key);
        return label[..(label.IndexOf(": ", StringComparison.Ordinal) + 2)];
    }

    /// <summary>The item a key is in ("BG-25[2]/BG-27[1]"), or nothing for a term of the document.</summary>
    private static string ItemOf(string? key) => key is null || !key.Contains("]/", StringComparison.Ordinal) ? "" : key[..(key.LastIndexOf("]/", StringComparison.Ordinal) + 1)];

    /// <summary>Which value of the model stands at a place in the file.</summary>
    private sealed class Places
    {
        private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);
        private readonly Dictionary<string, (string Key, string Group)> _items = new(StringComparer.Ordinal);

        public Places(SemanticDocument model)
        {
            foreach (var (key, value) in model.All())
            {
                if (value.Source is not null)
                {
                    _values.TryAdd(value.Source, key);
                }
            }

            Add(model.Groups, "");
        }

        private void Add(Dictionary<string, List<SemanticItem>>? groups, string prefix)
        {
            foreach (var (group, items) in groups ?? [])
            {
                for (var i = 0; i < items.Count; i++)
                {
                    var key = $"{prefix}{group}[{i + 1}]";
                    if (items[i].Origin is { } origin)
                    {
                        _items.TryAdd(origin, (key, group));
                    }

                    Add(items[i].Groups, key + "/");
                }
            }
        }

        /// <summary>The key of the value at the path; else the term the rule is about, in the item the path is in; null when the rule is about no single value.</summary>
        public string? KeyOf(string path, string? term)
        {
            if (_values.TryGetValue(path, out var key))
            {
                // The kind of an address is an attribute of it: a rule that misses the kind names the element, and what a person has to fill in is the kind.
                return term is not null && term.EndsWith("-scheme", StringComparison.Ordinal) && (key + "-scheme").EndsWith(term, StringComparison.Ordinal) ? key + "-scheme" : key;
            }

            for (var place = path; place.Length > 0; place = place[..Math.Max(place.LastIndexOf('/'), 0)])
            {
                if (_items.TryGetValue(place, out var item))
                {
                    if (term is null)
                    {
                        return _values.FirstOrDefault(v => v.Key.StartsWith(path + "/", StringComparison.Ordinal)).Value;
                    }

                    if (SemanticCatalog.FieldsOf(item.Group).Any(f => f.Id == term))
                    {
                        return $"{item.Key}/{term}";
                    }
                }
            }

            return term;
        }
    }
}
