using System.Xml.Linq;
using InvoiceMesh.Core.Xml.XPath;

namespace InvoiceMesh.Tests.Core;

/// <summary>The engine behind the official rules: what it leaves out to be fast must not change a result.</summary>
public class XPathTests
{
    private static readonly XDocument Invoice = XDocument.Parse("""
        <i><line n="1"><a>3</a><b>x</b></line><line n="2"><b>4</b><a>5</a></line><line n="3"><a>text</a></line><total>8</total></i>
        """);

    private static string Run(string expression, string? from = null)
    {
        var document = new XPathDocument(Invoice);
        var context = new XPathContext(document, _ => null, (_, _) => null).With(Invoice);
        if (from is not null)
        {
            context = context.With(XPathExpression.Parse(from, new Dictionary<string, string>()).Evaluate(context)[0]);
        }

        var parsed = XPathExpression.Parse(expression, new Dictionary<string, string>());
        var first = string.Join(' ', parsed.Evaluate(context).Select(XPathValues.StringOf));

        // The second time the answer may come from memory.
        Assert.Equal(first, string.Join(' ', parsed.Evaluate(context).Select(XPathValues.StringOf)));
        return first;
    }

    [Theory]
    [InlineData("/i/line/a", "3 5 text")]
    [InlineData("/i/line/a | /i/line/b", "3 x 4 5 text")]
    [InlineData("/i/total | /i/line/b", "x 4 8")]
    [InlineData("/i/line/none", "")]
    [InlineData("/i/none/a", "")]
    [InlineData("count(/i/none) + count(/i/line)", "3")]
    [InlineData("/i/line[@n = '2']/a", "5")]
    [InlineData("/i/line[none]/a", "")]
    [InlineData("exists(/i/line/none) or exists(/i/total)", "true")]
    public void Paths_find_the_nodes_in_the_order_of_the_document(string expression, string expected) => Assert.Equal(expected, Run(expression));

    [Theory]
    [InlineData("a", "5")]
    [InlineData("b | a", "4 5")]
    [InlineData("../total", "8")]
    [InlineData("/i/line/a", "3 5 text")]
    public void A_path_from_the_root_is_the_same_everywhere_and_another_one_is_not(string expression, string expected) => Assert.Equal(expected, Run(expression, "/i/line[2]"));

    [Fact]
    public void An_error_in_a_condition_is_not_skipped_because_a_later_name_is_missing()
        => Assert.Throws<XPathException>(() => Run("/i/line[xs:decimal(a) > 1]/none"));
}
