using System.Text;
using System.Text.RegularExpressions;
using InvoiceMesh.Core.Extraction;
using InvoiceMesh.Core.Semantics;
using Xunit.Abstractions;

namespace InvoiceMesh.Tests.Core;

/// <summary>
/// The corpus of the text reader: invented invoices of many countries and layouts (<c>Samples/Corpus/*.txt</c>), each with the values a person reads from them below a line <c>%%</c>.
/// Every invoice is read in three forms: as printed (columns by position), flattened (a wide gap is three spaces, no blank lines: what text recognition delivers), and drawn as a PDF
/// (<see cref="PaperPdf"/>) and read back from its text layer. A value that is expected and right counts as right, one that differs or that the invoice does not say counts as wrong, one that is not there as missing.
/// The files: <c>BT-n = value</c>; <c>% rate | basis | tax</c>; <c>- reason | percent | amount</c> for a discount, <c>+</c> for a charge;
/// <c>&gt; number | name | quantity | unit | price | VAT rate | amount | description | article</c> for a line, <c>&gt;- reason | percent | amount | basis</c> for the discount of the line above; <c>ocr = 90</c> for text that came from a scan.
/// </summary>
public partial class TextCorpusTests(ITestOutputHelper output)
{
    public enum Form
    {
        Printed,
        Flat,
        Pdf,
    }

    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "Samples", "Corpus");

    private static IEnumerable<string> Files => Directory.GetFiles(Folder, "*.txt").Select(f => Path.GetFileNameWithoutExtension(f)!).Order(StringComparer.Ordinal);

    public static TheoryData<string> Names => [.. Files];

    private sealed record Expected(string Text, Dictionary<string, string> Values, double? Ocr);

    /// <summary>What a comparison found: how many values are right, and the others with what was expected and what was read.</summary>
    private sealed record Score(int Right, List<string> Wrong, List<string> Missing, int WrongAndSure);

    [Theory]
    [MemberData(nameof(Names))]
    public void An_invoice_is_read_completely_and_nothing_wrong(string name)
    {
        var score = Compare(name, Form.Printed);
        Assert.True(score.Wrong.Count == 0 && score.Missing.Count == 0, Explain(name, score));
    }

    /// <summary>Without blank lines and columns some blocks cannot be told apart. Then a value may be missing, and a wrong one has to be marked as unsure.</summary>
    [Theory]
    [InlineData(Form.Printed)]
    [InlineData(Form.Flat)]
    [InlineData(Form.Pdf)]
    public void The_corpus_is_read_in_every_form(Form form)
    {
        var names = Files.ToList();
        Assert.True(names.Count >= 40);
        int right = 0, wrong = 0, missing = 0, wrongAndSure = 0;
        foreach (var name in names)
        {
            var score = Compare(name, form);
            right += score.Right;
            wrong += score.Wrong.Count;
            missing += score.Missing.Count;
            wrongAndSure += score.WrongAndSure;
            if (score.Wrong.Count + score.Missing.Count > 0)
            {
                output.WriteLine(Explain(name, score));
            }
        }

        var line = $"{form}: {names.Count} invoices, {right} right, {wrong} wrong, {missing} missing ({100.0 * right / (right + wrong + missing):0.0} % right)";
        output.WriteLine(line);
        if (Environment.GetEnvironmentVariable("INVOICEMESH_CORPUS_OUT") is { Length: > 0 } file)
        {
            File.AppendAllText(file, line + "\n");
        }

        Assert.Equal(0, wrongAndSure);
        Assert.True(wrong <= 1 && right >= 0.99 * (right + wrong + missing), line);
    }

    /// <summary>
    /// The name of a company is often only in the picture of its letterhead. Every invoice of the corpus is read without the name of the seller, and without that of the buyer: no street takes the place of
    /// the name, the address stays where it belongs, and the other company is not taken for the one without a name.
    /// </summary>
    [Theory]
    [InlineData(Form.Printed)]
    [InlineData(Form.Flat)]
    [InlineData(Form.Pdf)]
    public void A_company_without_a_name_keeps_its_address(Form form)
    {
        var problems = new List<string>();
        var checkedInvoices = 0;
        foreach (var name in Files)
        {
            var expected = Load(name);
            foreach (var (term, terms) in new[] { ("BT-27", (string[])["BT-35", "BT-36", "BT-37", "BT-38", "BT-40"]), ("BT-44", ["BT-50", "BT-51", "BT-52", "BT-53", "BT-55"]) })
            {
                if (expected.Values.GetValueOrDefault(term) is not { } company || !expected.Values.ContainsKey(terms[3]))
                {
                    continue;
                }

                if (term == "BT-44" && TextStreets.IsNameOfHouse(expected.Values.GetValueOrDefault("BT-50") ?? ""))
                {
                    continue; // "Castle House" below "Bill to:" is the name of the customer, as far as anybody can tell
                }

                checkedInvoices++;
                var doc = TextInvoiceExtractor.Extract(Of(expected.Text.Replace(company, new string(' ', company.Length), StringComparison.Ordinal), form), expected.Ocr).Semantic;
                foreach (var value in new[] { "BT-27", "BT-44" }.Select(doc.Value).OfType<SemanticValue>().Where(v => TextStreets.KindOf(v.Value) != TextStreets.Kind.None))
                {
                    problems.Add($"{name} without {term}: the street \"{value.Value}\" is read as a name");
                }

                var other = term == "BT-27" ? "BT-44" : "BT-27";
                foreach (var key in terms.Append(other).Where(k => doc.Get(k) != expected.Values.GetValueOrDefault(k)))
                {
                    // without columns and blank lines two addresses side by side cannot be told apart
                    if (form != Form.Flat || doc.Value(key) is { Confidence: not Confidence.Low })
                    {
                        problems.Add($"{name} without {term}: {key} expected \"{expected.Values.GetValueOrDefault(key)}\", read \"{doc.Get(key)}\"");
                    }
                }
            }
        }

        Assert.True(checkedInvoices > 200);
        Assert.True(problems.Count == 0, string.Join('\n', problems));
    }

    [Fact]
    public void Every_street_of_the_corpus_is_known_as_one_and_no_name_is()
    {
        foreach (var values in Files.Select(f => Load(f).Values))
        {
            Assert.All(new[] { "BT-35", "BT-50" }.Select(values.GetValueOrDefault).OfType<string>(), s => Assert.True(TextStreets.CanBeStreet(s), s));
            Assert.All(new[] { "BT-27", "BT-44" }.Select(values.GetValueOrDefault).OfType<string>(), s => Assert.True(TextStreets.KindOf(s) == TextStreets.Kind.None, s));
        }
    }

    private static string Explain(string name, Score score)
        => $"{name}: {score.Right} right" + string.Concat(score.Wrong.Select(w => "\n  WRONG   " + w)) + string.Concat(score.Missing.Select(m => "\n  MISSING " + m));

    private static Score Compare(string name, Form form)
    {
        var expected = Load(name);
        var doc = TextInvoiceExtractor.Extract(Of(expected.Text, form), expected.Ocr).Semantic;
        var read = doc.All().ToDictionary(v => v.Key, v => v.Value, StringComparer.Ordinal);

        var (right, sure) = (0, 0);
        void Sure(SemanticValue value) => sure += value.Confidence == Confidence.Low ? 0 : 1;
        var wrong = new List<string>();
        var missing = new List<string>();
        foreach (var (key, value) in expected.Values)
        {
            if (!read.TryGetValue(key, out var got))
            {
                missing.Add($"{key}: {value}");
            }
            else if (Same(value, got.Value))
            {
                right++;
            }
            else
            {
                wrong.Add($"{key}: expected \"{value}\", read \"{got.Value}\" ({got.Confidence}, {got.Source})");
                Sure(got);
            }
        }

        foreach (var (key, value) in read.Where(r => !expected.Values.ContainsKey(r.Key)))
        {
            wrong.Add($"{key}: not in the invoice, read \"{value.Value}\" ({value.Confidence}, {value.Source})");
            Sure(value);
        }

        return new Score(right, wrong, missing, sure);
    }

    private static string Of(string text, Form form) => form switch
    {
        Form.Flat => WideGap().Replace(string.Join('\n', text.Split('\n').Where(l => l.Trim().Length > 0).Select(l => l.Trim())), "   "),
        Form.Pdf => PdfContent.Read(PaperPdf.Of(text)).Text,
        _ => text,
    };

    private static bool Same(string expected, string read)
        => expected == read || decimal.TryParse(expected, System.Globalization.CultureInfo.InvariantCulture, out var a) && SemanticDocument.ParseDecimal(read) is { } b && a == b && !expected.StartsWith('0');

    private static Expected Load(string name)
    {
        var parts = File.ReadAllText(Path.Combine(Folder, name + ".txt"), Encoding.UTF8).Replace("\r\n", "\n", StringComparison.Ordinal).Split("\n%%\n");
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        double? ocr = null;
        void Item(string group, string row, params string[] fields)
        {
            var index = values.Keys.Where(k => k.StartsWith(group + "[", StringComparison.Ordinal)).Select(k => k[..k.IndexOf(']', StringComparison.Ordinal)]).Distinct().Count();
            var cells = row[1..].Split('|').Select(c => c.Trim()).ToList();
            for (var i = 0; i < Math.Min(cells.Count, fields.Length); i++)
            {
                if (cells[i].Length > 0)
                {
                    values[SemanticDocument.ItemKey(group, index, fields[i])] = cells[i];
                }
            }
        }

        foreach (var row in parts[1].Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            switch (row[0])
            {
                case '>' when row.StartsWith(">-", StringComparison.Ordinal):
                    Item($"{values.Keys.Last(k => k.StartsWith(SemanticCatalog.Lines + "[", StringComparison.Ordinal)).Split('/')[0]}/{SemanticCatalog.LineAllowances}", row[1..], "BT-139", "BT-138", "BT-136", "BT-137");
                    break;
                case '>':
                    Item(SemanticCatalog.Lines, row, "BT-126", "BT-153", "BT-129", "BT-130", "BT-146", "BT-152", "BT-131", "BT-154", "BT-155");
                    break;
                case '%':
                    Item(SemanticCatalog.VatBreakdown, row, "BT-119", "BT-116", "BT-117");
                    break;
                case '-':
                    Item(SemanticCatalog.Allowances, row, "BT-97", "BT-94", "BT-92");
                    break;
                case '+':
                    Item(SemanticCatalog.Charges, row, "BT-104", "BT-101", "BT-99");
                    break;
                default:
                    var at = row.IndexOf(" = ", StringComparison.Ordinal);
                    if (row.StartsWith("ocr", StringComparison.Ordinal))
                    {
                        ocr = double.Parse(row[(at + 3)..], System.Globalization.CultureInfo.InvariantCulture);
                    }
                    else
                    {
                        values[row[..at]] = row[(at + 3)..];
                    }

                    break;
            }
        }

        return new Expected(parts[0], values, ocr);
    }

    [GeneratedRegex(@" {2,}")]
    private static partial Regex WideGap();
}
