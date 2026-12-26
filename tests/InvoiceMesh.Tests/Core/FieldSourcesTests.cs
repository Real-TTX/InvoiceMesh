using InvoiceMesh.Core.Mapping;
using InvoiceMesh.Core.Schemas;
using InvoiceMesh.Core.Semantics;

namespace InvoiceMesh.Tests.Core;

/// <summary>Which value of the document a field of the user shows: a correction of the field then corrects the document, and there is one truth.</summary>
public class FieldSourcesTests
{
    private static SemanticDocument Document()
    {
        var doc = new SemanticDocument();
        doc.Set("BT-1", "RE-1");
        doc.Set("BT-5", "EUR");
        doc.Set("BT-31", "DE 811 907 980");
        doc.Set("BT-35", "Hafenstr. 12");
        doc.Set("BT-28", "Muster Handel");
        foreach (var (n, name) in new[] { (1, "Eins"), (2, "Zwei"), (3, "Drei") })
        {
            doc.Put($"BG-25[{n}]/BT-153", name, Confidence.High, null);
            doc.Put($"BG-25[{n}]/BG-27[1]/BT-139", "Rabatt " + n, Confidence.High, null);
        }

        // The first line was deleted by a person: it keeps its place, and the lines behind it keep their keys.
        doc.Put("BG-25[1]/BT-153", null, Confidence.High, null);
        doc.Put("BG-25[1]/BG-27[1]/BT-139", null, Confidence.High, null);
        return doc;
    }

    private static (FieldSources Sources, Dictionary<string, FieldOutcome> Fields) Run(params (string Target, MappingRule Rule)[] rules)
    {
        SchemaField F(string key) => new() { Key = key, Label = key, Type = FieldType.Text };
        var schema = new SchemaDefinition
        {
            Groups =
            [
                new SchemaGroup { Key = "head", Label = "Kopf", Fields = [.. rules.Where(r => r.Target.StartsWith("head.", StringComparison.Ordinal)).Select(r => F(r.Target[5..]))] },
                new SchemaGroup { Key = "lines", Label = "Positionen", Repeating = true, Fields = [F("name"), F("currency")] },
                new SchemaGroup { Key = "discounts", Label = "Nachlässe", Repeating = true, Parent = "lines", Fields = [F("reason"), F("line")] },
            ],
        };
        foreach (var (target, rule) in rules)
        {
            rule.Target = target;
        }

        var mapping = new MappingDefinition
        {
            Collections = [new CollectionBinding { Group = "lines", Source = "bg:BG-25" }, new CollectionBinding { Group = "discounts", Source = "bg:BG-27" }],
            Rules =
            [
                .. rules.Select(r => r.Rule), new MappingRule { Target = "lines.name", Sources = ["bt:BT-153"] }, new MappingRule { Target = "lines.currency", Sources = ["bt:BT-5"] },
                new MappingRule { Target = "discounts.reason", Sources = ["bt:BT-139"] }, new MappingRule { Target = "discounts.line", Sources = ["bt:BT-153"] },
            ],
        };
        var doc = Document();
        var report = MappingEngine.Run(schema, mapping, new MappingInput { Semantic = doc.WithoutEmptyItems() }).Report;
        return (new FieldSources(schema, mapping, doc), report.Fields.ToDictionary(f => f.Address));
    }

    private static MappingRule From(params string[] sources) => new() { Sources = [.. sources] };

    private static string? Only(MappingRule rule)
    {
        var (sources, fields) = Run(("head.x", rule));
        return sources.Only(fields["head.x"]);
    }

    [Fact]
    public void A_field_with_one_value_of_the_document_is_that_value()
    {
        Assert.Equal("BT-1", Only(From("bt:BT-1")));
        Assert.Equal("BT-28", Only(From("bt:BT-27", "bt:BT-28"))); // the alternative that has the value
        Assert.Equal("BT-9", Only(From("bt:BT-9"))); // the document does not have it yet: this is where it belongs
        Assert.Equal("BT-1", Only(new MappingRule { Sources = ["bt:BT-1"], Combine = CombineMode.Concat }));
    }

    [Fact]
    public void A_value_that_is_only_written_more_tidily_is_still_the_same_value()
        => Assert.Equal("BT-31", Only(new MappingRule { Sources = ["bt:BT-31"], Transforms = [new TransformStep { Op = "compact" }, new TransformStep { Op = "upper" }] }));

    [Fact]
    public void A_field_that_is_made_of_the_document_in_another_way_stands_for_itself()
    {
        Assert.Null(Only(new MappingRule { Sources = ["bt:BT-1", "bt:BT-35"], Combine = CombineMode.Concat }));
        Assert.Null(Only(new MappingRule { Sources = ["bt:BT-5"], Transforms = [new TransformStep { Op = "map", Arg = "EUR=Euro" }] }));
        Assert.Null(Only(From("meta:fileName")));
        Assert.Null(Only(From("const:4711")));
        Assert.Null(Only(From("xml:/Invoice/cbc:ID")));
    }

    [Fact]
    public void A_field_of_a_list_is_the_value_of_its_line_with_the_number_the_line_has_in_the_document()
    {
        var (sources, fields) = Run();
        Assert.Equal("Zwei", fields["lines[1].name"].Value);
        Assert.Equal("BG-25[2]/BT-153", sources.Only(fields["lines[1].name"]));
        Assert.Equal("BT-5", sources.Only(fields["lines[2].currency"]));
        Assert.Equal("Rabatt 3", fields["discounts[2].reason"].Value);
        Assert.Equal("BG-25[3]/BG-27[1]/BT-139", sources.Only(fields["discounts[2].reason"]));
        Assert.Equal("BG-25[3]/BT-153", sources.Only(fields["discounts[2].line"]));
    }

    [Fact]
    public void What_decides_a_field_are_the_sources_up_to_the_first_value_and_all_of_a_joined_one()
    {
        var (sources, fields) = Run(("head.name", From("bt:BT-27", "bt:BT-28", "bt:BT-1")), ("head.address", new MappingRule { Sources = ["bt:BT-35", "bt:BT-1"], Combine = CombineMode.Concat }));
        Assert.Equal(["BT-27", "BT-28"], sources.All(fields["head.name"]));
        Assert.Equal(["BT-35", "BT-1"], sources.All(fields["head.address"]));
    }
}
