using InvoiceMesh.Core.Semantics;
using InvoiceMesh.Core.Validation;

namespace InvoiceMesh.Tests.Core;

/// <summary>A line a person deleted is no line any more for the rules and the outputs, and the other lines keep the keys under which they are changed.</summary>
public sealed class ItemPlaceTests
{
    private static SemanticDocument ThreeLines()
    {
        var doc = new SemanticDocument();
        doc.Set("BT-1", "R-1");
        foreach (var (name, i) in new[] { "Erste", "Zweite", "Dritte" }.Select((n, i) => (n, i)))
        {
            doc.Put(SemanticDocument.ItemKey(SemanticCatalog.Lines, i, "BT-153"), name, Confidence.High, null);
        }

        return doc;
    }

    [Fact]
    public void An_emptied_line_is_left_out_and_the_places_of_the_others_are_known()
    {
        var doc = ThreeLines();
        doc.Items(SemanticCatalog.Lines)[1].Fields.Clear();

        var effective = doc.WithoutEmptyItems(out var places);
        Assert.Equal(["Erste", "Dritte"], effective.Items(SemanticCatalog.Lines).Select(l => l.Get("BT-153")));
        Assert.Equal([0, 2], places[SemanticCatalog.Lines]);
        Assert.Equal("R-1", effective.Get("BT-1"));
        Assert.Equal(3, doc.Items(SemanticCatalog.Lines).Count);

        // a finding about the second line that is left points to the third place, where the page changes it
        var finding = new Finding("BR-24", Severity.Error, CheckScope.En16931, "Fehlt.", SemanticDocument.ItemKey(SemanticCatalog.Lines, 1, "BT-131"));
        Assert.Equal(SemanticDocument.ItemKey(SemanticCatalog.Lines, 2, "BT-131"), SemanticValidator.InPlace([finding], places).Single().Location);
    }

    [Fact]
    public void A_document_without_empty_lines_is_not_copied()
    {
        var doc = ThreeLines();
        Assert.Same(doc, doc.WithoutEmptyItems(out var places));
        Assert.Equal([0, 1, 2], places[SemanticCatalog.Lines]);
    }
}
