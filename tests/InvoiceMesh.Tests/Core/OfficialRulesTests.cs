using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using InvoiceMesh.Core.Extraction;
using InvoiceMesh.Core.Formats;
using InvoiceMesh.Core.Validation;
using InvoiceMesh.Core.Validation.Official;

namespace InvoiceMesh.Tests.Core;

/// <summary>
/// The validation says about an invoice what the official validator says. The cases of Samples/xrechnung/cases.json carry its verdict; the way there and the rest of the comparison (12,000 changed
/// invoices) are described in src/InvoiceMesh.Core/Validation/Official/README.md.
/// </summary>
public class OfficialRulesTests
{
    private static readonly DateOnly Today = new(2026, 12, 1);

    public sealed record Case(string Sample, string Name, string? Find, string? Replace, bool Valid, string[] Errors)
    {
        public byte[] Xml()
        {
            var text = Samples.Text($"xrechnung/{Sample}.xml");
            return Encoding.UTF8.GetBytes(Find is null ? text : new Regex(Find, RegexOptions.Singleline).Replace(text, Replace ?? "", 1));
        }
    }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static readonly IReadOnlyList<Case> Cases = JsonSerializer.Deserialize<List<Case>>(Samples.Text("xrechnung/cases.json"), Json)!;

    public static IEnumerable<object[]> CaseNames => Cases.Select(c => new object[] { c.Sample, c.Name });

    private static async Task<List<Finding>> CheckAsync(byte[] xml)
    {
        var read = await new InvoiceReader(new SpecificationRegistry()).ReadAsync(xml, "rechnung.xml");
        return StructuredValidator.Validate(xml, read.Format, Today).Findings;
    }

    [Theory]
    [InlineData(300)] // the clock ends it
    [InlineData(1500)] // seen before anything is evaluated
    public async Task An_invoice_with_thousands_of_lines_and_rates_ends_in_time_and_does_not_count_as_valid(int times)
    {
        var text = Encoding.UTF8.GetString(Samples.Bytes("xrechnung-ubl.xml"));
        string Many(string text, string element) => Regex.Replace(text, $"<cac:{element}>.*?</cac:{element}>", m => string.Concat(Enumerable.Repeat(m.Value, times)), RegexOptions.Singleline);
        var xml = Encoding.UTF8.GetBytes(Many(Many(text, "TaxSubtotal"), "InvoiceLine"));
        var format = (await new InvoiceReader(new SpecificationRegistry()).ReadAsync(Samples.Bytes("xrechnung-ubl.xml"), "rechnung.xml")).Format;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var (findings, checks) = StructuredValidator.Validate(xml, format, Today, limit: TimeSpan.FromMilliseconds(200));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), watch.Elapsed.ToString());
        Assert.Contains(findings, f => f is { RuleId: StructuredValidator.TooLarge, Severity: Severity.Error });
        Assert.Contains(checks, c => c is { Scope: CheckScope.En16931, Performed: false });
    }

    [Fact]
    public async Task A_long_invoice_in_CII_is_checked_like_a_short_one()
    {
        var text = Encoding.UTF8.GetString(Samples.Bytes("facturx-en16931.xml"));
        var long_ = Regex.Replace(text, "<ram:IncludedSupplyChainTradeLineItem>.*</ram:IncludedSupplyChainTradeLineItem>", m => string.Concat(Enumerable.Repeat(m.Value, 800)), RegexOptions.Singleline);
        var findings = await CheckAsync(Encoding.UTF8.GetBytes(long_));
        Assert.DoesNotContain(findings, f => f.RuleId == StructuredValidator.TooLarge);
        Assert.Contains(findings, f => f.RuleId == "BR-CO-10"); // the sum of the lines
    }

    [Theory]
    [MemberData(nameof(CaseNames))]
    public async Task The_verdict_is_that_of_the_official_validator(string sample, string name)
    {
        var expected = Cases.Single(c => c.Sample == sample && c.Name == name);

        var errors = (await CheckAsync(expected.Xml())).Where(f => f.Severity == Severity.Error).ToList();

        Assert.True(expected.Valid == (errors.Count == 0), $"Official: {(expected.Valid ? "valid" : "invalid")}; ours: {string.Join(" | ", errors.Select(e => $"{e.RuleId} {e.Message}"))}");
        Assert.All(expected.Errors, rule => Assert.Contains(errors, e => e.RuleId == rule));
    }

    [Theory]
    [MemberData(nameof(CaseNames))]
    public async Task Every_finding_is_a_German_sentence(string sample, string name)
    {
        var findings = await CheckAsync(Cases.Single(c => c.Sample == sample && c.Name == name).Xml());

        // An official sentence is shown only for a rule nobody translated; none of the rules an invoice breaks in practice is among them.
        Assert.All(findings.Where(f => f.Severity != Severity.Info), f =>
        {
            Assert.DoesNotMatch(@"\b(shall|must|should|MUST|SHALL)\b", f.Message);
            Assert.EndsWith(".", f.Message);
        });
    }

    /// <summary>Not only the rules our samples break: whoever breaks another one is told in German as well. Names of elements stand in quotes and stay what they are.</summary>
    [Fact]
    public void Every_rule_of_the_files_is_said_in_German()
    {
        var assembly = typeof(OfficialRules).Assembly;
        var english = new List<string>();
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.EndsWith(".sch", StringComparison.Ordinal)))
        {
            using var stream = assembly.GetManifestResourceStream(name)!;
            foreach (var rule in XDocument.Load(stream).Descendants().Where(e => e.Name.LocalName is "assert" or "report" && e.Attribute("id") is not null))
            {
                var id = (string)rule.Attribute("id")!;
                var said = RuleTexts.Of(id, rule.Value.ReplaceLineEndings(" ")).Text;
                if (Regex.IsMatch(Regex.Replace(said, "„[^“]*“", ""), @"\b(shall|must|should|the|is|are|allowed|not|with|only|may|and|or|of|a|be|to)\b", RegexOptions.IgnoreCase) || !said.EndsWith('.'))
                {
                    english.Add($"{id}: {said}");
                }
            }
        }

        Assert.True(english.Count == 0, string.Join(Environment.NewLine, english.Distinct()));
    }

    [Theory]
    [InlineData(OfficialProfile.XRechnung, InvoiceSyntax.Ubl, CheckScope.En16931, 150)]
    [InlineData(OfficialProfile.XRechnung, InvoiceSyntax.Cii, CheckScope.En16931, 150)]
    [InlineData(OfficialProfile.XRechnung, InvoiceSyntax.Ubl, CheckScope.XRechnung, 30)]
    [InlineData(OfficialProfile.XRechnung, InvoiceSyntax.Cii, CheckScope.XRechnung, 30)]
    [InlineData(OfficialProfile.En16931, InvoiceSyntax.Ubl, CheckScope.Peppol, 50)]
    public void The_report_can_name_the_rules_it_checked(OfficialProfile profile, InvoiceSyntax syntax, CheckScope scope, int atLeast)
    {
        var ids = OfficialRules.RuleIds(profile, syntax, scope);

        Assert.True(ids.Count >= atLeast, $"{ids.Count} rules");
        Assert.Equal(ids.Count, ids.Distinct().Count());
    }

    [Theory]
    [InlineData("<cbc:EndpointID schemeID=\"0088\">[^<]*</cbc:EndpointID>", "", "PEPPOL-EN16931-R010")]
    [InlineData("<cbc:ProfileID>[^<]*</cbc:ProfileID>", "<cbc:ProfileID>billing</cbc:ProfileID>", "PEPPOL-EN16931-R007")]
    [InlineData("<cbc:ProfileID>[^<]*</cbc:ProfileID>", "", "PEPPOL-EN16931-R001")]
    [InlineData("</cbc:CreditNoteTypeCode>", "</cbc:CreditNoteTypeCode><cbc:Note>Eine.</cbc:Note><cbc:Note>Noch eine.</cbc:Note>", "PEPPOL-EN16931-R002")]
    public async Task Rules_of_Peppol(string find, string replace, string rule)
    {
        var text = Samples.Text("peppol-creditnote.xml");
        Assert.DoesNotContain(await CheckAsync(Encoding.UTF8.GetBytes(text)), f => f.Severity == Severity.Error);
        Assert.Matches(find, text);

        var findings = await CheckAsync(Encoding.UTF8.GetBytes(new Regex(find).Replace(text, replace, 1)));

        Assert.Contains(findings, f => f.Scope == CheckScope.Peppol && Regex.IsMatch(f.RuleId, rule));
    }

    [Fact]
    public async Task An_invoice_with_thousands_of_lines_is_checked_in_a_few_seconds()
    {
        var text = Samples.Text("xrechnung/simple-ubl.xml");
        var line = Regex.Match(text, "<cac:InvoiceLine>.*?</cac:InvoiceLine>", RegexOptions.Singleline).Value;
        var many = text.Replace(line, string.Concat(Enumerable.Range(1, 3000).Select(i => line.Replace("Zeitschrift [...]</cbc:ID>", $"{i}</cbc:ID>", StringComparison.Ordinal))), StringComparison.Ordinal);
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var findings = await CheckAsync(Encoding.UTF8.GetBytes(many));

        Assert.Contains(findings, f => f.RuleId == "BR-CO-10");
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), $"{watch.Elapsed.TotalSeconds:0.0} s");
    }

    [Fact]
    public void Ids_in_a_row_are_one_range()
        => Assert.Equal("BR-02, BR-03, BR-10 bis BR-12, BR-AE-01, BR-DE-23-a, BR-DE-23-b", RuleRanges.Text(["BR-12", "BR-02", "BR-DE-23-b", "BR-10", "BR-03", "BR-AE-01", "BR-11", "BR-DE-23-a", "BR-02"]));
}
