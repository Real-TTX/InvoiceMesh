using System.Text;
using System.Text.Json.Nodes;
using InvoiceMesh.Core.Extraction;
using InvoiceMesh.Core.Formats;
using InvoiceMesh.Core.Mapping;
using InvoiceMesh.Core.Output;
using InvoiceMesh.Core.Schemas;
using InvoiceMesh.Core.Semantics;

namespace InvoiceMesh.Tests.Core;

/// <summary>What the rules of a mapping do with a document: sources that are not there, values that agree, conditions, lists inside lists, and what is found before a document comes.</summary>
public class MappingRuleTests
{
    private const string Allowance = "<cac:AllowanceCharge><cbc:ChargeIndicator>{0}</cbc:ChargeIndicator><cbc:AllowanceChargeReason>{1}</cbc:AllowanceChargeReason><cbc:Amount currencyID=\"EUR\">{2}</cbc:Amount></cac:AllowanceCharge>";

    private static async Task<MappingInput> ReadAsync(string xml)
    {
        var r = await new InvoiceReader(new SpecificationRegistry()).ReadAsync(Encoding.UTF8.GetBytes(xml), "x.xml");
        return new MappingInput { Semantic = r.Semantic, Raw = r.SourceFields, Meta = new Dictionary<string, string> { ["syntax"] = r.Format.Syntax.ToString() } };
    }

    /// <summary>The sample invoice; its first line has two allowances and a charge, its second line one allowance.</summary>
    private static Task<MappingInput> WithAllowancesAsync()
    {
        const string end = "</cbc:LineExtensionAmount>";
        var xml = Samples.Text("xrechnung-ubl.xml");
        var second = xml.LastIndexOf(end, StringComparison.Ordinal) + end.Length;
        xml = xml.Insert(second, string.Format(Allowance, "false", "Mängel", "3.00"));
        var first = xml.IndexOf(end, xml.IndexOf("<cac:InvoiceLine>", StringComparison.Ordinal), StringComparison.Ordinal) + end.Length;
        return ReadAsync(xml.Insert(first, string.Format(Allowance, "false", "Rabatt", "1.00") + string.Format(Allowance, "true", "Express", "9.00") + string.Format(Allowance, "false", "Treue", "2.00")));
    }

    private static MappingInput Text(params (string Label, string Value)[] lines)
        => new() { Raw = [.. lines.Select(l => new SourceField("text:" + l.Label, l.Value))] };

    private static SchemaDefinition One(FieldType type = FieldType.Text, bool required = false)
        => new() { Groups = [new SchemaGroup { Key = "g", Label = "Rechnung", Fields = [new SchemaField { Key = "f", Label = "Feld", Type = type, Required = required }] }] };

    private static MappingDefinition Rules(params MappingRule[] rules) => new() { Rules = [.. rules] };

    private static FieldOutcome Run(SchemaDefinition schema, MappingInput input, params MappingRule[] rules) => MappingEngine.Run(schema, Rules(rules), input).Report.Fields[0];

    /// <summary>The pages show "Eingebettetes XML": a condition written like that means the same as the code of the data, and reads in words.</summary>
    [Theory]
    [InlineData("method", "EmbeddedXml", "Eingebettetes XML", true)]
    [InlineData("method", "EmbeddedXml", "embeddedxml", true)]
    [InlineData("method", "EmbeddedXml", "XML", false)]
    [InlineData("syntax", "Ubl", "UBL", true)]
    [InlineData("kind", "Image", "Bild", true)]
    [InlineData("fileName", "Ubl", "Ubl", true)]
    public void What_is_known_about_the_file_compares_in_words_and_as_code(string fact, string code, string written, bool same)
    {
        var input = new MappingInput { Raw = [], Meta = new Dictionary<string, string> { [fact] = code } };
        var condition = new RuleCondition { Source = "meta:" + fact, Operator = ConditionOperator.Equals, Value = written };
        var outcome = Run(One(), input, new MappingRule { Target = "g.f", DefaultValue = "ja", Condition = condition });
        Assert.Equal(same ? "ja" : null, outcome.Value);
        Assert.Contains($"„{SourceName.ValueOf("meta:" + fact, code)}“", RuleText.Of(new RuleCondition { Source = "meta:" + fact, Operator = ConditionOperator.Equals, Value = code }));
    }

    // ------------------------------------------------------------------------------------------------ values

    [Theory]
    [InlineData("2,5", FieldType.Decimal, "2.5", FieldStatus.Mapped)]
    [InlineData("2,5", FieldType.Integer, null, FieldStatus.Invalid)]
    [InlineData("KST 47-12", FieldType.Money, null, FieldStatus.Invalid)]
    [InlineData("1.250", FieldType.Money, null, FieldStatus.Invalid)]
    public void A_value_of_the_paper_is_read_right_or_refused(string text, FieldType type, string? expected, FieldStatus status)
    {
        var outcome = Run(One(type), Text(("Betrag", text)), new MappingRule { Target = "g.f", Sources = ["text:Betrag"] });

        Assert.Equal(status, outcome.Status);
        Assert.Equal(expected ?? text, outcome.Value);
        Assert.Equal(expected, MappingEngine.Run(One(type), Rules(new MappingRule { Target = "g.f", Sources = ["text:Betrag"] }), Text(("Betrag", text))).Data["g"]!["f"]?.ToJsonString());
    }

    [Fact]
    public void An_unclear_number_becomes_clear_by_saying_how_it_is_written()
    {
        var outcome = Run(One(FieldType.Money), Text(("Betrag", "1.250")), new MappingRule { Target = "g.f", Sources = ["text:Betrag"], Transforms = [new TransformStep { Op = "number", Arg = "," }] });

        Assert.Equal((FieldStatus.Mapped, "1250"), (outcome.Status, outcome.Value));
    }

    [Fact]
    public void Values_that_are_equal_in_the_field_are_no_conflict()
    {
        var input = Text(("A", "60,00 EUR"), ("B", "DE 811 907 980"));
        input.Semantic.Set("BT-115", "60.00");
        input.Semantic.Set("BT-31", "de811907980");

        Assert.Equal(FieldStatus.Mapped, Run(One(FieldType.Money), input, new MappingRule { Target = "g.f", Sources = ["bt:BT-115", "text:A"] }).Status);
        Assert.Equal(FieldStatus.Mapped, Run(One(), input, new MappingRule { Target = "g.f", Sources = ["bt:BT-31", "text:B"], Transforms = [new TransformStep { Op = "compact" }] }).Status);
        Assert.Equal(FieldStatus.Mapped, Run(One(FieldType.Money), input, new MappingRule { Target = "g.f", Sources = ["bt:BT-115", "const:0"] }).Status);

        var conflict = Run(One(FieldType.Money), input, new MappingRule { Target = "g.f", Sources = ["bt:BT-115", "text:B"] });
        Assert.Equal((FieldStatus.Conflict, "60.00"), (conflict.Status, conflict.Value));
        Assert.Contains("Zahlbetrag: „60.00“", conflict.Message);
    }

    [Fact]
    public async Task An_index_that_does_not_exist_gives_nothing()
    {
        var input = await ReadAsync(Samples.Text("xrechnung-ubl.xml"));
        string? Of(string path) => Run(One(), input, new MappingRule { Target = "g.f", Sources = ["xml:" + path] }).Value;

        Assert.Equal("Beratung", Of("/Invoice/cac:InvoiceLine[1]/cac:Item/cbc:Name"));
        Assert.Equal("Fachbuch", Of("/Invoice/cac:InvoiceLine[2]/cac:Item/cbc:Name"));
        Assert.Null(Of("/Invoice/cac:InvoiceLine[3]/cac:Item/cbc:Name"));
        Assert.Null(Of("/Invoice/cbc:ID[2]"));
        Assert.Equal("RE-2026-0815", Of("/Invoice/cbc:ID[1]")); // a single element is the first of its name
        Assert.Equal("Beratung", Of("/Invoice/cac:InvoiceLine/cac:Item/cbc:Name"));
    }

    // ------------------------------------------------------------------------------------------------ conditions

    [Fact]
    public void The_rule_with_a_condition_stands_before_the_one_without()
    {
        var mapping = Rules(new MappingRule { Target = "g.f", Sources = ["bt:BT-1"] });
        mapping.SetRules("g.f", [mapping.Rules[0], new MappingRule { Target = "g.f", Sources = ["const:Gutschrift"], Condition = new RuleCondition { Source = "bt:BT-3", Value = "381" } }]);
        var input = new MappingInput();
        input.Semantic.Set("BT-1", "RE-1");
        input.Semantic.Set("BT-3", "381");

        Assert.Equal("Gutschrift", MappingEngine.Run(One(), mapping, input).Report.Fields[0].Value);
        input.Semantic.Set("BT-3", "380");
        Assert.Equal("RE-1", MappingEngine.Run(One(), mapping, input).Report.Fields[0].Value);
        Assert.Empty(MappingCheck.Problems(One(), mapping));

        mapping.Rules.Reverse();
        Assert.Contains(MappingCheck.Problems(One(), mapping), p => p.Text.Contains("wirkt nie", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("bt:BT-112", "1.000,00", true)]
    [InlineData("bt:BT-112", "1000", true)]
    [InlineData("bt:BT-112", "100", false)]
    [InlineData("bt:BT-2", "18.10.2026", true)]
    [InlineData("bt:BT-1", "815", false)]
    [InlineData("bt:BT-1", "0815", true)]
    public void A_condition_compares_amounts_and_dates_by_what_they_mean(string source, string expected, bool holds)
    {
        var input = new MappingInput();
        input.Semantic.Set("BT-1", "0815");
        input.Semantic.Set("BT-2", "2026-10-18");
        input.Semantic.Set("BT-112", "1000.0");

        Assert.Equal(holds ? "ja" : null, Run(One(), input, new MappingRule { Target = "g.f", Sources = ["const:ja"], Condition = new RuleCondition { Source = source, Value = expected } }).Value);
    }

    [Fact]
    public async Task In_a_list_a_value_of_the_invoice_is_found_too()
    {
        var schema = new SchemaDefinition { Groups = [new SchemaGroup { Key = "p", Label = "Positionen", Repeating = true, Fields = [new SchemaField { Key = "f", Label = "Währung" }] }] };
        var mapping = new MappingDefinition { Collections = [new CollectionBinding { Group = "p", Source = "bg:BG-25" }], Rules = [new MappingRule { Target = "p.f", Sources = ["bt:BT-5"], Condition = new RuleCondition { Source = "bt:BT-3", Value = "380" } }] };

        var result = MappingEngine.Run(schema, mapping, await ReadAsync(Samples.Text("xrechnung-ubl.xml")));

        Assert.Empty(result.Report.DefinitionProblems);
        Assert.Equal(["EUR", "EUR"], result.Report.Fields.Select(f => f.Value));
    }

    // ------------------------------------------------------------------------------------------------ lists inside lists

    private static (SchemaDefinition, MappingDefinition) Nested() => (
        new SchemaDefinition
        {
            Groups =
            [
                new SchemaGroup { Key = "lines", Label = "Positionen", Repeating = true, Fields = [new SchemaField { Key = "name", Label = "Name" }] },
                new SchemaGroup { Key = "discounts", Label = "Nachlässe", Repeating = true, Parent = "lines", Fields = [new SchemaField { Key = "line", Label = "Position" }, new SchemaField { Key = "reason", Label = "Grund" }, new SchemaField { Key = "amount", Label = "Betrag", Type = FieldType.Money }] },
            ],
        },
        new MappingDefinition
        {
            Collections = [new CollectionBinding { Group = "lines", Source = "bg:BG-25" }, new CollectionBinding { Group = "discounts", Source = "bg:BG-27" }],
            Rules =
            [
                new MappingRule { Target = "lines.name", Sources = ["bt:BT-153"] },
                new MappingRule { Target = "discounts.line", Sources = ["bt:BT-126"] },
                new MappingRule { Target = "discounts.reason", Sources = ["bt:BT-139"] },
                new MappingRule { Target = "discounts.amount", Sources = ["bt:BT-136"] },
            ],
        });

    [Fact]
    public async Task The_allowances_of_a_line_lie_in_their_line()
    {
        var (schema, mapping) = Nested();
        var result = MappingEngine.Run(schema, mapping, await WithAllowancesAsync(), [new ManualValue("discounts[3].reason", "von Hand", "BG-25[2]/BG-27[1]")]);

        Assert.Empty(schema.Problems());
        Assert.Empty(result.Report.DefinitionProblems);
        Assert.Equal("""[{"name":"Beratung","discounts":[{"line":"1","reason":"Rabatt","amount":1},{"line":"1","reason":"Treue","amount":2}]},{"name":"Fachbuch","discounts":[{"line":"2","reason":"von Hand","amount":3}]}]""",
            result.Data["lines"]!.ToJsonString(InvoiceMesh.Core.CoreJson.Options));
        Assert.Equal("3", SchemaData.Text(schema, result.Data, "discounts[3].amount"));
        Assert.Contains(result.Report.Fields, f => f is { Address: "discounts[3].amount", OuterItem: 2, GroupLabel: "Nachlässe (Positionen 2)" });
        Assert.DoesNotContain("discounts", SchemaData.Ordered(schema, result.Data).Select(p => p.Key));
    }

    /// <summary>The allowances of the lines, with lines and allowances taken out or added as a person does it: a deleted item keeps its place in the document and has no values.</summary>
    private static async Task<MappingInput> ChangedAsync(Action<SemanticDocument> change)
    {
        var input = await WithAllowancesAsync();
        change(input.Semantic);
        return new MappingInput { Semantic = input.Semantic.WithoutEmptyItems(out var places), Places = places, Raw = input.Raw, Meta = input.Meta };
    }

    private static void Empty(SemanticDocument doc, string item)
    {
        foreach (var key in doc.All().Select(v => v.Key).Where(k => k.StartsWith(item + "/", StringComparison.Ordinal)).ToList())
        {
            doc.Put(key, null, Confidence.High, "Korrektur");
        }
    }

    [Fact]
    public async Task A_value_set_by_hand_stays_with_its_item_whatever_is_deleted_or_added_before_it()
    {
        var (schema, mapping) = Nested();
        ManualValue[] manual = [new("lines[2].name", "Fachbuch, gebunden", "BG-25[2]"), new("discounts[3].reason", "von Hand", "BG-25[2]/BG-27[1]")];

        var before = MappingEngine.Run(schema, mapping, await ChangedAsync(_ => { }), manual);
        Assert.Contains(before.Report.Fields, f => f is { Address: "discounts[3].reason", Value: "von Hand", Place: "BG-25[2]/BG-27[1]" });

        // the first line is deleted: the second one is now the first, with its own values
        var deleted = MappingEngine.Run(schema, mapping, await ChangedAsync(d => Empty(d, "BG-25[1]")), manual);
        Assert.Equal("""[{"name":"Fachbuch, gebunden","discounts":[{"line":"2","reason":"von Hand","amount":3}]}]""", deleted.Data["lines"]!.ToJsonString(InvoiceMesh.Core.CoreJson.Options));
        Assert.Empty(deleted.Report.UnusedOverrides);
        Assert.Contains(deleted.Report.Fields, f => f is { Address: "lines[1].name", Place: "BG-25[2]" });

        // an allowance of the first line is deleted, then one is added: the numbers of the list change, the value does not move
        var fewer = MappingEngine.Run(schema, mapping, await ChangedAsync(d => Empty(d, "BG-25[1]/BG-27[1]")), manual);
        Assert.Equal(["Treue", "von Hand"], fewer.Report.Fields.Where(f => f.Target == "discounts.reason").Select(f => f.Value));
        var more = MappingEngine.Run(schema, mapping, await ChangedAsync(d => d.Put("BG-25[1]/BG-27[3]/BT-139", "Skonto", Confidence.High, "Korrektur")), manual);
        Assert.Equal(["Rabatt", "Treue", "Skonto", "von Hand"], more.Report.Fields.Where(f => f.Target == "discounts.reason").Select(f => f.Value));
    }

    [Fact]
    public async Task A_value_set_by_hand_for_a_deleted_item_is_named_and_makes_no_entry()
    {
        var (schema, mapping) = Nested();

        var result = MappingEngine.Run(schema, mapping, await ChangedAsync(d => Empty(d, "BG-25[2]")), [new("lines[2].name", "Hand", "BG-25[2]"), new("discounts[3].reason", "Hand", "BG-25[2]/BG-27[1]")]);

        Assert.Equal(["Beratung"], result.Data["lines"]!.AsArray().Select(l => (string)l!["name"]!));
        Assert.DoesNotContain(result.Report.Fields, f => f.Status == FieldStatus.Manual);
        Assert.Equal(["discounts[3].reason", "lines[2].name"], result.Report.UnusedOverrides.Order());
    }

    [Fact]
    public async Task A_value_that_was_stored_without_its_item_counts_for_the_entry_with_its_number()
    {
        var (schema, mapping) = Nested();

        var result = MappingEngine.Run(schema, mapping, await WithAllowancesAsync(), [new("lines[2].name", "Hand")]);

        Assert.Equal(["Beratung", "Hand"], result.Data["lines"]!.AsArray().Select(l => (string)l!["name"]!));
        Assert.Empty(result.Report.UnusedOverrides);
    }

    [Fact]
    public async Task A_correction_inside_a_line_reaches_the_field_that_shows_it()
    {
        var (schema, mapping) = Nested();
        var input = await WithAllowancesAsync();
        input.Semantic.Put("BG-25[2]/BG-27[1]/BT-139", "Bruch", Confidence.High, "Korrektur");
        input.Semantic.Put("BG-25[2]/BG-27[2]/BT-139", "Neu", Confidence.High, "Korrektur");

        var data = MappingEngine.Run(schema, mapping, input).Data["lines"]!;

        Assert.Equal(["Bruch", "Neu"], data[1]!["discounts"]!.AsArray().Select(d => (string)d!["reason"]!));
        Assert.Null(data[1]!["discounts"]![1]!["amount"]);
    }

    [Fact]
    public void A_further_account_has_only_what_it_says_itself()
    {
        var input = new MappingInput { Semantic = new SemanticDocument() };
        input.Semantic.Set("BT-84", "DE1");
        input.Semantic.Set("BT-86", "BIC1");
        input.Semantic.Put($"{SemanticCatalog.FurtherAccounts}[1]/BT-84", "DE2", Confidence.High, null);
        var schema = new SchemaDefinition { Groups = [new SchemaGroup { Key = "accounts", Label = "Konten", Repeating = true, Fields = [new SchemaField { Key = "iban", Label = "IBAN" }, new SchemaField { Key = "bic", Label = "BIC" }, new SchemaField { Key = "main", Label = "Hauptkonto" }] }] };
        var mapping = new MappingDefinition
        {
            Collections = [new CollectionBinding { Group = "accounts", Source = "bg:" + SemanticCatalog.FurtherAccounts }],
            Rules = [new MappingRule { Target = "accounts.iban", Sources = ["bt:BT-84"] }, new MappingRule { Target = "accounts.bic", Sources = ["bt:BT-86"] }, new MappingRule { Target = "accounts.main", Sources = ["head:BT-84"] }],
        };

        var used = MappingEngine.Run(schema, mapping, input);
        var unused = MappingEngine.Run(One(), Rules(new MappingRule { Target = "g.f", Sources = ["bt:BT-84"] }), input).Report.Unused;

        Assert.Empty(used.Report.DefinitionProblems);
        Assert.Equal("""[{"iban":"DE2","bic":null,"main":"DE1"}]""", used.Data["accounts"]!.ToJsonString());
        Assert.Contains(unused, u => u is { Reference: "bt:BT-84", List: SemanticCatalog.FurtherAccounts, Label: "IBAN / Kontokennung (Weitere Bankverbindungen)", Value: "DE2" });
    }

    [Fact]
    public async Task A_raw_path_from_the_line_makes_the_same_list()
    {
        var (schema, mapping) = Nested();
        mapping.Collections[1].Source = "xml:cac:AllowanceCharge";
        mapping.Rules = [new MappingRule { Target = "discounts.line", Sources = ["xml:../cbc:ID"] }, new MappingRule { Target = "discounts.reason", Sources = ["xml:cbc:AllowanceChargeReason"] }];

        var data = MappingEngine.Run(schema, mapping, await WithAllowancesAsync()).Data["lines"]!;

        Assert.Equal(["Rabatt", "Express", "Treue"], data[0]!["discounts"]!.AsArray().Select(d => (string)d!["reason"]!));
        Assert.Equal("2", (string)data[1]!["discounts"]![0]!["line"]!);
    }

    [Fact]
    public async Task Every_export_format_carries_a_list_inside_a_list()
    {
        var (schema, mapping) = Nested();
        var record = new ExportRecord(7, "RE-1", MappingEngine.Run(schema, mapping, await WithAllowancesAsync()).Data);
        string Write(ExportOptions options) => Encoding.UTF8.GetString(Exporter.Write([record], schema, options).Bytes).TrimStart('\uFEFF').ReplaceLineEndings("\n");

        var json = JsonNode.Parse(Write(new ExportOptions()))![0]!;
        Assert.Equal("Treue", (string)json["lines"]![0]!["discounts"]![1]!["reason"]!);
        Assert.Null(json["discounts"]);
        Assert.Contains("<discounts>\n          <Item>\n            <line>1</line>", Write(new ExportOptions { Format = ExportFormat.Xml }));
        Assert.Equal("id;lines.name;discounts.line;discounts.reason;discounts.amount\n7;Beratung;1;Rabatt;1\n7;Beratung;1;Treue;2\n7;Fachbuch;2;Mängel;3\n",
            Write(new ExportOptions { Format = ExportFormat.Csv, CsvLayout = CsvLayout.ItemPerRow, RowGroup = "discounts" }));

        // Without the lines in the export the allowances stand by themselves instead of getting lost.
        Assert.Equal(3, JsonNode.Parse(Write(new ExportOptions { Groups = ["discounts"] }))![0]!["discounts"]!.AsArray().Count);
    }

    [Fact]
    public async Task Chosen_columns_keep_their_order_also_with_a_list_inside_a_list()
    {
        var (schema, mapping) = Nested();
        var data = MappingEngine.Run(schema, mapping, await WithAllowancesAsync()).Data;
        string Write(ExportOptions options) => Encoding.UTF8.GetString(Exporter.Write([new ExportRecord(7, "RE-1", data)], schema, options).Bytes).TrimStart('\uFEFF').ReplaceLineEndings("\n");
        List<string> columns = ["discounts.amount", "lines.name", "discounts.reason"];
        var csv = new ExportOptions { Format = ExportFormat.Csv, CsvLayout = CsvLayout.ItemPerRow, RowGroup = "discounts", Columns = columns };

        Assert.Equal("id;discounts.amount;lines.name;discounts.reason\n7;1;Beratung;Rabatt\n7;2;Beratung;Treue\n7;3;Fachbuch;Mängel\n", Write(csv));
        Assert.Equal(3, Exporter.Table([new ExportRecord(7, "RE-1", data)], schema, csv, 2).RowCount);
        Assert.Equal("Treue", (string)JsonNode.Parse(Write(new ExportOptions { Columns = columns }))![0]!["lines"]![0]!["discounts"]![1]!["reason"]!);

        // an allowance that moves to another line, or another amount, is a change for the recipient; the same data made again are none
        var before = Exporter.Fingerprint(data, schema, csv);
        Assert.Equal(before, Exporter.Fingerprint((JsonObject)data.DeepClone(), schema, csv));
        var changed = (JsonObject)data.DeepClone();
        changed["lines"]![1]!["discounts"]![0]!["amount"] = 4;
        Assert.NotEqual(before, Exporter.Fingerprint(changed, schema, csv));
        var moved = (JsonObject)data.DeepClone();
        var item = moved["lines"]![0]!["discounts"]![1]!;
        moved["lines"]![0]!["discounts"]!.AsArray().RemoveAt(1);
        moved["lines"]![1]!["discounts"]!.AsArray().Insert(0, item);
        Assert.NotEqual(before, Exporter.Fingerprint(moved, schema, csv));
    }

    [Fact]
    public void An_export_with_chosen_columns_says_which_groups_it_would_lose()
    {
        var (now, _) = Nested();
        var (next, _) = Nested();
        next.Groups.RemoveAll(g => g.Key == "discounts");

        Assert.Equal(["discounts"], new ExportOptions { Columns = ["lines.name", "discounts.amount"] }.Losing(now, next, []).Select(g => g.Key));
        Assert.Empty(new ExportOptions { Columns = ["lines.name"] }.Losing(now, next, []));
    }

    [Fact]
    public void A_list_can_only_lie_in_a_list()
    {
        var (schema, _) = Nested();
        schema.Groups[0].Repeating = false;
        Assert.Contains(schema.Problems(), p => p.Contains("kann nicht in", StringComparison.Ordinal));

        (schema, _) = Nested();
        schema.Groups[0].Fields.Add(new SchemaField { Key = "discounts", Label = "Doppelt" });
        Assert.Contains(schema.Problems(), p => p.Contains("mehrfach", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------------------------------------------ renames

    [Fact]
    public void Renames_lead_from_the_old_name_to_the_newest_and_back()
    {
        var renames = KeyRenames.Then([new KeyRename { From = "invoice.no", To = "invoice.nr" }], [new KeyRename { From = "invoice.nr", To = "invoice.number" }, new KeyRename { From = "lines", To = "items" }]);
        renames = KeyRenames.Then(renames, [new KeyRename { From = "items.qty", To = "items.quantity" }]);

        Assert.Equal("invoice.number", KeyRenames.Follow(renames, "invoice.no"));
        Assert.Equal("items[2].quantity", KeyRenames.Follow(renames, "lines[2].qty"));
        Assert.Equal("items[2].name", KeyRenames.Follow(renames, "lines[2].name"));
        Assert.Equal("items", KeyRenames.Follow(renames, "lines"));
        Assert.Equal("seller.name", KeyRenames.Follow(renames, "seller.name"));
        Assert.Equal("lines[2].qty", KeyRenames.Follow(KeyRenames.Inverse(renames), "items[2].quantity"));
        Assert.Empty(KeyRenames.Then(renames[..1], [new KeyRename { From = "invoice.number", To = "invoice.no" }]));
    }

    [Fact]
    public void Two_fields_can_swap_their_names()
    {
        List<KeyRename> swap = [new() { From = "g.a", To = "g.b" }, new() { From = "g.b", To = "g.a" }];

        Assert.Equal(("g.b", "g.a"), (KeyRenames.Follow(swap, "g.a"), KeyRenames.Follow(swap, "g.b")));
    }

    [Fact]
    public void A_mapping_follows_its_schema()
    {
        var mapping = Defaults.Mapping();
        var schema = Defaults.Schema();
        schema.Groups.RemoveAll(g => g.Key == "taxes");
        schema.Group("lines")!.Key = "items";
        schema.Group("invoice")!.Fields.RemoveAll(f => f.Key == "note");
        schema.Group("invoice")!.Fields[0].Key = "no";

        var next = mapping.Follow(schema, [new KeyRename { From = "lines", To = "items" }, new KeyRename { From = "invoice.number", To = "invoice.no" }]);

        Assert.Empty(MappingCheck.Problems(schema, next));
        Assert.Equal("bg:BG-25", next.CollectionOf("items"));
        Assert.Equal(["bt:BT-1"], next.RulesFor("invoice.no").Single().Sources);
        Assert.Contains(MappingCheck.Problems(schema, mapping), p => p is { Kind: MappingProblemKind.Orphan, Target: "invoice.note" });
    }

    // ------------------------------------------------------------------------------------------------ what is left over

    [Fact]
    public async Task What_no_field_takes_is_listed_from_the_text_and_the_XML_too()
    {
        var text = Text(("Kundennummer", "K-4711"), ("Rechnungsdatum", "18.10.2026"), ("Zahlbetrag", "1.190,00 €"));
        text.Semantic.Set("BT-2", "2026-10-18");
        text.Semantic.Set("BT-115", "1190");
        var unused = MappingEngine.Run(One(), new MappingDefinition(), text).Report.Unused;
        Assert.Equal(["bt:BT-115", "bt:BT-2", "text:Kundennummer"], unused.Select(u => u.Reference)); // the two others are the terms already
        Assert.DoesNotContain(MappingEngine.Run(One(), Rules(new MappingRule { Target = "g.f", Sources = ["text:Kundennummer"] }), text).Report.Unused, u => u.Reference == "text:Kundennummer");

        var xml = await ReadAsync(Samples.Text("xrechnung-ubl.xml").Replace("<cac:InvoiceLine>", "<cac:PaymentTerms><cbc:Amount currencyID=\"EUR\">12.00</cbc:Amount></cac:PaymentTerms><cac:InvoiceLine>", StringComparison.Ordinal));
        unused = MappingEngine.Run(Defaults.Schema(), Defaults.Mapping(), xml).Report.Unused;
        Assert.Contains(unused, u => u is { Reference: "xml:/Invoice/cac:PaymentTerms/cbc:Amount", Label: "Payment Terms › Amount", Value: "12.00" });
        Assert.DoesNotContain(unused, u => u.Reference.Contains("TaxScheme", StringComparison.Ordinal) || u.Reference.Contains('@', StringComparison.Ordinal));
    }

    [Fact]
    public void A_correction_whose_field_is_gone_is_named()
    {
        var report = MappingEngine.Run(One(), new MappingDefinition(), new MappingInput(), [new ManualValue("g.f", "x"), new ManualValue("g.alt", "y")]).Report;

        Assert.Equal(["g.alt"], report.UnusedOverrides);
    }

    // ------------------------------------------------------------------------------------------------ mistakes are found before a document comes

    [Theory]
    [InlineData("bt:BT-999", "gibt es nicht")]
    [InlineData("bt:BT-153", "nur in der Liste „Positionen“")]
    [InlineData("head:BT-153", "gibt es nicht")]
    [InlineData("meta:wetter", "gibt es nicht")]
    [InlineData("xyz:1", "gibt es nicht")]
    [InlineData("xml:cbc:ID", "muss mit / beginnen")]
    [InlineData("xml:/Invoice/cac:Party[cbc:ID='1']/cbc:ID", "kein Pfad")]
    public void A_source_that_can_never_have_a_value_is_a_problem(string source, string expected)
        => Assert.Contains(MappingCheck.Problems(One(), Rules(new MappingRule { Target = "g.f", Sources = [source] })), p => p.Text.Contains(expected, StringComparison.Ordinal));

    [Fact]
    public void Paths_and_labels_are_not_refused()
        => Assert.Empty(MappingCheck.Problems(One(), Rules(new MappingRule { Target = "g.f", Sources = ["xml:/Invoice/cac:InvoiceLine[2]/cbc:ID", "xml:/Invoice/cbc:ID/@schemeID", "text:Ihre Kundennummer", "const:1"] })));

    [Fact]
    public void A_list_without_a_source_is_a_problem()
    {
        var schema = Defaults.Schema();
        var mapping = Defaults.Mapping();
        Assert.Empty(MappingCheck.Problems(schema, mapping));
        mapping.Collections.RemoveAll(c => c.Group == "lines");

        Assert.Contains(MappingCheck.Problems(schema, mapping), p => p.Text.Contains("„Positionen“ bleibt leer", StringComparison.Ordinal));
    }

    [Fact]
    public void A_condition_that_cannot_work_is_a_problem()
        => Assert.Contains(MappingCheck.Problems(One(), Rules(new MappingRule { Target = "g.f", Sources = ["bt:BT-1"], Condition = new RuleCondition { Source = "bt:BT-1", Operator = ConditionOperator.Matches, Value = "(" } })),
            p => p.Text.Contains("regulärer Ausdruck", StringComparison.Ordinal));

    // ------------------------------------------------------------------------------------------------ names

    [Theory]
    [InlineData("bt:BT-1", "Rechnungsnummer")]
    [InlineData("bt:BT-27", "Name des Verkäufers")]
    [InlineData("bt:BT-55", "Land des Käufers")]
    [InlineData("bt:BT-130", "Einheit der Position")]
    [InlineData("bt:BT-120", "Befreiungsgrund der Steuer")]
    [InlineData("bt:BT-121", "Befreiungsgrund (Code) der Steuer")]
    [InlineData("head:BT-5", "Währung")]
    [InlineData("meta:fileName", "Name der Datei")]
    [InlineData("text:Kundennummer", "Kundennummer")]
    [InlineData("const:EUR", "Fester Wert „EUR“")]
    [InlineData("xml:/Invoice/cac:TaxRepresentativeParty/cac:PartyName/cbc:Name", "Tax Representative Party › Name")]
    [InlineData("bg:BG-25", "Positionen")]
    public void A_source_has_a_name(string reference, string expected) => Assert.Equal(expected, SourceName.Of(reference));

    [Fact]
    public async Task The_sources_to_choose_from_carry_the_values_of_a_document()
    {
        var input = await WithAllowancesAsync();

        var document = SourceCatalog.Document(input);
        Assert.Contains(document, o => o is { Reference: "bt:BT-1", Label: "Rechnungsnummer", Section: "Rechnung", Sample: "RE-2026-0815" });
        Assert.Equal(document.Count, document.Select(o => o.Reference).Distinct().Count());

        var line = SourceCatalog.Item(input, "bg:BG-25");
        Assert.Equal("bt:BT-126", line[0].Reference);
        Assert.Contains(line, o => o is { Reference: "head:BT-5", Sample: "EUR" });

        var inner = SourceCatalog.Item(input, "bg:BG-27", "bg:BG-25");
        Assert.Contains(inner, o => o is { Reference: "bt:BT-136", Sample: "1" });
        Assert.Contains(inner, o => o is { Reference: "bt:BT-126", Sample: "1" });
        Assert.Contains(SourceCatalog.Lists(input), l => l is { Source: "bg:BG-25", Count: 2 });
        Assert.Contains(SourceCatalog.Lists(input, "bg:BG-25"), l => l is { Source: "bg:BG-27", Count: 3 });
        Assert.NotEmpty(SourceCatalog.Document(null));
    }
}
