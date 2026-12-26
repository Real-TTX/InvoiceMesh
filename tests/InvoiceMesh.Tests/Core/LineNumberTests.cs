using System.Xml.Linq;
using InvoiceMesh.Core.Extraction;
using InvoiceMesh.Core.Formats;
using InvoiceMesh.Core.Output;
using InvoiceMesh.Core.Semantics;

namespace InvoiceMesh.Tests.Core;

/// <summary>The number of a line names one line: a new line gets a free one, and no file has the same number twice.</summary>
public sealed class LineNumberTests
{
    private static List<SemanticItem> Lines(params string?[] numbers) => [.. numbers.Select(n =>
    {
        var item = new SemanticItem();
        item.Set("BT-153", "Ware");
        if (n is not null)
        {
            item.Set(LineNumbers.Term, n);
        }

        return item;
    })];

    [Fact]
    public void A_new_line_goes_on_after_the_highest_number()
    {
        Assert.Equal("1", LineNumbers.Next([]));
        Assert.Equal("4", LineNumbers.Next(Lines("1", "2", "3")));
        Assert.Equal("4", LineNumbers.Next(Lines("1", "3"))); // the second one was deleted: its number is not given again below a higher one
        Assert.Equal("31", LineNumbers.Next(Lines("010", "030", "020")));
        Assert.Equal("1", LineNumbers.Next(Lines("Porto", "1.2", "-7", "99999999999999999999999")));
    }

    [Fact]
    public void Each_line_has_a_number_of_its_own()
    {
        Assert.Equal(["1", "3", "4"], LineNumbers.Unique(Lines("1", "3", null)));
        Assert.Equal(["3", "2", "4"], LineNumbers.Unique(Lines("3", "2", null)));
        Assert.Equal(["2", "3", "4"], LineNumbers.Unique(Lines("2", null, "2")));
        Assert.Equal(["1", "2", "3"], LineNumbers.Unique(Lines(null, null, null)));
        Assert.Equal(["A", "a", "1"], LineNumbers.Unique(Lines("A", "a", "A")));
    }

    [Theory]
    [InlineData(InvoiceSyntax.Ubl, "InvoiceLine", "ID")]
    [InlineData(InvoiceSyntax.Cii, "AssociatedDocumentLineDocument", "LineID")]
    public async Task An_XRechnung_never_has_the_same_line_number_twice(InvoiceSyntax syntax, string line, string id)
    {
        var xml = Samples.Bytes("xrechnung/simple-ubl.xml");
        var doc = (await new InvoiceReader(new SpecificationRegistry()).ReadAsync(xml, "x.xml")).Semantic;
        doc.Put("BG-25[1]/BT-126", "2", Confidence.High, "Korrektur");
        doc.Put("BG-25[2]/BT-126", null, Confidence.High, "Korrektur");

        async Task<string[]> NumbersAsync(XRechnungResult made)
        {
            Assert.True(made.Xml is not null, string.Join(Environment.NewLine, made.Problems.Select(p => $"{p.RuleId} {p.Message}")));
            using var stream = new MemoryStream(made.Xml);
            var written = await XDocument.LoadAsync(stream, LoadOptions.None, default);
            return [.. written.Descendants().Where(e => e.Name.LocalName == line).Select(e => e.Elements().Single(c => c.Name.LocalName == id).Value)];
        }

        // the second line has no number: it used to be counted as "2", the number of the first one
        var counted = XRechnungMaker.Make(new XRechnungSource(doc, xml, true), syntax, new DateOnly(2026, 12, 1));
        Assert.Equal(["2", "3"], await NumbersAsync(counted));
        Assert.DoesNotContain(counted.Lost, l => l.Key is not null);

        // a number that stands twice is written once, and what is not in the file is named
        doc.Put("BG-25[2]/BT-126", "2", Confidence.High, "Korrektur");
        var twice = XRechnungMaker.Make(new XRechnungSource(doc, xml, true), syntax, new DateOnly(2026, 12, 1));
        Assert.Equal(["2", "3"], await NumbersAsync(twice));
        Assert.Contains(twice.Lost, l => l.Key == "BG-25[2]/BT-126");
    }
}
