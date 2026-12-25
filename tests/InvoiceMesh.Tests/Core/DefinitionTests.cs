using InvoiceMesh.Core;
using InvoiceMesh.Core.Mapping;
using InvoiceMesh.Core.Schemas;
using InvoiceMesh.Services;

namespace InvoiceMesh.Tests.Core;

/// <summary>What the pages of the fields are made of: technical names from labels, the known values of an invoice, rules and changes in words, the file that carries fields.</summary>
public sealed class DefinitionTests
{
    private static SchemaDefinition Schema() => new()
    {
        Groups =
        [
            new SchemaGroup { Key = "invoice", Label = "Rechnung", Fields = [new SchemaField { Key = "number", Label = "Rechnungsnummer" }, new SchemaField { Key = "note", Label = "Bemerkung" }] },
            new SchemaGroup { Key = "lines", Label = "Positionen", Repeating = true, Fields = [new SchemaField { Key = "name", Label = "Bezeichnung" }] },
        ],
    };

    private static MappingDefinition Mapping() => new()
    {
        Rules = [new MappingRule { Target = "invoice.number", Sources = ["bt:BT-1"] }, new MappingRule { Target = "invoice.note", Sources = ["bt:BT-22"] }, new MappingRule { Target = "lines.name", Sources = ["bt:BT-153"] }],
        Collections = [new CollectionBinding { Group = "lines", Source = "bg:BG-25" }],
    };

    private static List<string> Texts(SchemaDefinition schema, MappingDefinition mapping, params KeyRename[] renames)
        => [.. DefinitionDiff.Changes(new(Schema(), Mapping()), new(schema, mapping), renames).Select(c => c.Text)];

    // ------------------------------------------------------------------------------------------------ technical names

    [Theory]
    [InlineData("Rechnungsnummer", "rechnungsnummer")]
    [InlineData("Fällig am", "faelligAm")]
    [InlineData("Straße & Haus-Nr.", "strasseHausNr")]
    [InlineData("  IBAN  ", "iban")]
    [InlineData("3. Mahnung", "mahnung")]
    [InlineData("Mahnung 3", "mahnung3")]
    [InlineData("???", "feld")]
    [InlineData(null, "feld")]
    public void A_technical_name_is_made_from_the_label(string? label, string key)
    {
        var made = KeyNames.From(label, []);
        Assert.Equal(key, made);
        Assert.True(SchemaDefinition.IsValidKey(made));
    }

    [Fact]
    public void A_technical_name_that_is_taken_gets_a_number()
    {
        Assert.Equal("nummer2", KeyNames.From("Nummer", ["nummer"]));
        Assert.Equal("nummer3", KeyNames.From("Nummer", ["NUMMER", "nummer2"]));
        Assert.True(KeyNames.From(new string('x', 200), [new string('x', 64)]).Length <= 64);
    }

    // ------------------------------------------------------------------------------------------------ the known values

    [Fact]
    public void Every_known_value_can_be_added_and_makes_a_sound_schema()
    {
        var schema = new SchemaDefinition();
        var mapping = new MappingDefinition();
        foreach (var group in KnownFields.All)
        {
            foreach (var field in group.Fields)
            {
                KnownFields.AddTo(schema, mapping, group, field);
            }
        }

        Assert.Empty(schema.Problems());
        Assert.Empty(MappingCheck.Problems(schema, mapping));
        Assert.All(schema.AllFields(), f => Assert.NotEmpty(mapping.RulesFor(SchemaDefinition.Target(f.Group.Key, f.Field.Key))));
    }

    [Fact]
    public void A_value_of_a_line_brings_its_list_along_and_finds_the_one_that_is_there()
    {
        var (schema, mapping) = (Schema(), Mapping());
        var (group, field) = KnownFields.Find("bt:BT-131")!.Value;
        var target = KnownFields.AddTo(schema, mapping, group, field);
        Assert.StartsWith("lines.", target);
        Assert.Equal(2, schema.Groups.Count);

        var (inner, amount) = KnownFields.Find("bt:BT-136")!.Value;
        var innerTarget = KnownFields.AddTo(schema, mapping, inner, amount);
        var added = schema.Groups.Single(g => innerTarget.StartsWith(g.Key + ".", StringComparison.Ordinal));
        Assert.Equal("lines", added.Parent);
        Assert.Empty(schema.Problems());
    }

    // ------------------------------------------------------------------------------------------------ in words

    [Fact]
    public void A_rule_says_in_words_what_it_does()
    {
        Assert.Equal("Rechnungsnummer", RuleText.Of(new MappingRule { Target = "a.b", Sources = ["bt:BT-1"] }));
        Assert.Equal("Rechnungsnummer, sonst „ohne“", RuleText.Of(new MappingRule { Target = "a.b", Sources = ["bt:BT-1"], DefaultValue = "ohne" }));
        Assert.Equal("Fester Wert „EUR“", RuleText.Of(new MappingRule { Target = "a.b", DefaultValue = "EUR" }));
        Assert.Equal("Wenn Name des Verkäufers ist „Muster GmbH“: Rechnungsnummer (Großbuchstaben)", RuleText.Of(new MappingRule
        {
            Target = "a.b", Sources = ["bt:BT-1"], Transforms = [new TransformStep { Op = "upper" }], Condition = new RuleCondition { Source = "bt:BT-27", Operator = ConditionOperator.Equals, Value = "Muster GmbH" },
        }));
    }

    [Fact]
    public void Nothing_changed_says_nothing() => Assert.Empty(Texts(Schema(), Mapping()));

    [Fact]
    public void Changes_are_sentences_and_the_order_comes_last()
    {
        var (schema, mapping) = (Schema(), Mapping());
        var invoice = schema.Group("invoice")!;
        invoice.Fields.Reverse();
        invoice.Fields.Add(new SchemaField { Key = "project", Label = "Projekt" });
        schema.Groups.RemoveAll(g => g.Key == "lines");
        mapping.SetRules("invoice.number", [new MappingRule { Target = "invoice.number", Sources = ["bt:BT-13"] }]);

        Assert.Equal(
        [
            "Rechnung: „Rechnungsnummer“ kommt jetzt aus: Bestellnummer; vorher: Rechnungsnummer.",
            "Rechnung: neues Feld „Projekt“, noch ohne Quelle.",
            "Liste „Positionen“ mit einem Feld entfernt.",
            "Rechnung: Reihenfolge der Felder geändert.",
        ], Texts(schema, mapping));
    }

    [Fact]
    public void A_new_technical_name_is_no_new_field()
    {
        var (schema, mapping) = (Schema(), Mapping());
        schema.Group("invoice")!.Fields[1].Key = "comment";
        KeyRename rename = new() { From = "invoice.note", To = "invoice.comment" };
        Assert.Equal(["Rechnung: technischer Name von „Bemerkung“ „note“ → „comment“."], Texts(schema, mapping.Follow(schema, [rename]), rename));
    }

    // ------------------------------------------------------------------------------------------------ before and after

    private static FieldOutcome Outcome(string target, string? value, bool required = false, FieldStatus status = FieldStatus.Mapped)
        => new(target, "Rechnung", target, null, value, value is null && status == FieldStatus.Mapped ? FieldStatus.Missing : status, required, null, null, [], []);

    private static MappingReport Report(params FieldOutcome[] fields)
    {
        var report = new MappingReport();
        report.Fields.AddRange(fields);
        return report;
    }

    [Fact]
    public void Two_results_are_compared_value_by_value()
    {
        var before = Report(Outcome("invoice.number", "R-1", required: true), Outcome("invoice.note", "alt"), Outcome("invoice.old", "weg"), Outcome("invoice.same", "gleich"), Outcome("invoice.gone", null));
        var after = Report(Outcome("invoice.number", null, required: true), Outcome("invoice.comment", "alt"), Outcome("invoice.same", "gleich"), Outcome("invoice.fresh", "neu"));
        var changes = DataComparison.Changes(before, after, [new KeyRename { From = "invoice.note", To = "invoice.comment" }]);

        Assert.Equal(["invoice.number", "invoice.fresh", "invoice.old"], changes.Select(c => c.Field));
        Assert.True(changes[0].IsWorse);
        Assert.False(changes[1].IsWorse);
        Assert.Null(changes[2].After);
    }

    [Fact]
    public void A_required_field_that_was_empty_before_did_not_get_worse()
        => Assert.Empty(DataComparison.Changes(Report(Outcome("invoice.number", null, required: true)), Report(Outcome("invoice.number", null, required: true)), []));

    // ------------------------------------------------------------------------------------------------ the file

    [Theory]
    [InlineData("{\"schema\": {\"groups\": [")]
    [InlineData("<Invoice/>")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("")]
    [InlineData("{\"name\": \"nichts\"}")]
    [InlineData("{\"schema\": {\"groups\": null}}")]
    [InlineData("{\"schema\": {\"groups\": [null]}}")]
    [InlineData("{\"schema\": {\"groups\": [{\"key\": \"a\", \"label\": \"A\", \"fields\": [{\"key\": \"x\", \"label\": \"X\"}, {\"key\": \"x\", \"label\": \"Y\"}]}]}}")]
    [InlineData("{\"schema\": {\"groups\": [{\"key\": \"nicht gültig\", \"label\": \"A\", \"fields\": []}]}}")]
    [InlineData("{\"schema\": {\"groups\": [{\"key\": \"a\", \"label\": \"A\", \"fields\": [{\"key\": \"x\", \"label\": \"X\", \"type\": \"Farbe\"}]}]}}")]
    public void A_file_that_is_not_right_gives_a_message(string text)
    {
        var ex = Assert.Throws<DefinitionException>(() => SchemaFile.Read(text));
        Assert.EndsWith("Der Entwurf ist unverändert.", ex.Message);
    }

    [Fact]
    public void A_file_brings_back_what_was_written()
    {
        var text = CoreJson.Serialize(new SchemaFile { Name = "Probe", Schema = Schema(), Mapping = Mapping() });
        var file = SchemaFile.Read(text);
        Assert.Equal("Probe", file.Name);
        Assert.Equal(["invoice", "lines"], file.Schema!.Groups.Select(g => g.Key));
        Assert.Equal("bg:BG-25", file.Mapping!.CollectionOf("lines"));
    }

    [Fact]
    public void A_file_with_only_the_groups_can_be_read_too()
    {
        var file = SchemaFile.Read("{\"groups\": [{\"key\": \"a\", \"label\": \"A\", \"fields\": [{\"key\": \"x\", \"label\": \"X\", \"allowedValues\": null}]}]}");
        Assert.NotNull(file.Schema);
        Assert.Null(file.Mapping);
        Assert.Empty(file.Schema.Groups[0].Fields[0].AllowedValues);
    }

    [Fact]
    public void A_value_is_named_after_its_group_its_item_and_its_field()
    {
        var schema = Defaults.Schema();

        Assert.Equal("Rechnung: Bemerkung", schema.NameOf("invoice.note"));
        Assert.Equal("Steuern 2: Satz", schema.NameOf("taxes[2].rate"));
        Assert.Null(schema.NameOf("invoice.gone"));
        Assert.Null(schema.NameOf("gone[1].rate"));
    }
}
