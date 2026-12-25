using InvoiceMesh.Core.Schemas;
using InvoiceMesh.Core.Semantics;

namespace InvoiceMesh.Core.Mapping;

/// <summary>A field InvoiceMesh can add by itself: it knows its name, its type and where its value comes from.</summary>
public sealed record KnownField(string Source, SchemaField Field, MappingRule Rule)
{
    public string Label => SourceName.Of(Source);
}

/// <summary>A group such fields belong into; a list says what fills it and, when it lies in another list, in which.</summary>
public sealed record KnownGroup(SchemaGroup Group, string? List, string? OuterList, IReadOnlyList<KnownField> Fields);

/// <summary>
/// The values an invoice can have, as fields ready to be taken: in the groups, with the names and the types a new installation starts with, and for every other business term with names
/// in the same style. A person ticks what is needed instead of building each field.
/// </summary>
public static class KnownFields
{
    // The technical names of the terms the start schema leaves out, in the style of those it has.
    private static readonly Dictionary<string, string> Keys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["BT-6"] = "taxCurrency", ["BT-7"] = "taxPointDate", ["BT-11"] = "projectReference", ["BT-12"] = "contractReference", ["BT-14"] = "salesOrderReference", ["BT-19"] = "accountingReference",
        ["BT-23"] = "businessProcess", ["BT-24"] = "specification", ["BT-25"] = "precedingInvoice", ["BT-26"] = "precedingInvoiceDate", ["BT-28"] = "tradingName", ["BT-29"] = "identifier",
        ["BT-30"] = "registrationNumber", ["BT-33"] = "legalInformation", ["BT-34"] = "electronicAddress", ["BT-34-scheme"] = "electronicAddressScheme", ["BT-36"] = "addressLine2", ["BT-39"] = "region",
        ["BT-45"] = "tradingName", ["BT-46"] = "identifier", ["BT-47"] = "registrationNumber", ["BT-49"] = "electronicAddress", ["BT-49-scheme"] = "electronicAddressScheme", ["BT-51"] = "addressLine2",
        ["BT-54"] = "region", ["BT-56"] = "contact", ["BT-57"] = "phone", ["BT-58"] = "email", ["BT-70"] = "deliveryName", ["BT-81"] = "paymentMeansCode", ["BT-82"] = "paymentMeans",
        ["BT-83"] = "paymentReference", ["BT-85"] = "accountHolder", ["BT-89"] = "mandateReference", ["BT-90"] = "creditorId", ["BT-91"] = "debitedAccount", ["BT-114"] = "rounding",
        ["BT-92"] = "amount", ["BT-93"] = "base", ["BT-94"] = "percent", ["BT-95"] = "taxCategory", ["BT-96"] = "taxRate", ["BT-97"] = "reason", ["BT-98"] = "reasonCode",
        ["BT-99"] = "amount", ["BT-100"] = "base", ["BT-101"] = "percent", ["BT-102"] = "taxCategory", ["BT-103"] = "taxRate", ["BT-104"] = "reason", ["BT-105"] = "reasonCode",
        ["BT-121"] = "exemptionReasonCode", ["BT-127"] = "note", ["BT-132"] = "orderLine", ["BT-133"] = "accountingReference", ["BT-134"] = "periodStart", ["BT-135"] = "periodEnd",
        ["BT-147"] = "priceDiscount", ["BT-148"] = "grossPrice", ["BT-149"] = "priceBaseQuantity", ["BT-156"] = "buyerArticleNumber", ["BT-157"] = "gtin", ["BT-157-scheme"] = "gtinScheme",
        ["BT-159"] = "originCountry", ["BT-136"] = "amount", ["BT-137"] = "base", ["BT-138"] = "percent", ["BT-139"] = "reason", ["BT-140"] = "reasonCode", ["BT-141"] = "amount",
        ["BT-142"] = "base", ["BT-143"] = "percent", ["BT-144"] = "reason", ["BT-145"] = "reasonCode", ["BT-160"] = "name", ["BT-161"] = "value",
    };

    private static readonly Dictionary<string, (string Key, string Label)> Lists = new(StringComparer.OrdinalIgnoreCase)
    {
        [SemanticCatalog.Allowances] = ("allowances", "Nachlässe"), [SemanticCatalog.Charges] = ("charges", "Zuschläge"),
        ["BG-27"] = ("lineAllowances", "Nachlässe der Position"), ["BG-28"] = ("lineCharges", "Zuschläge der Position"), ["BG-32"] = ("itemProperties", "Eigenschaften des Artikels"),
    };

    private static readonly Lazy<IReadOnlyList<KnownGroup>> Groups = new(Build);

    public static IReadOnlyList<KnownGroup> All => Groups.Value;

    public static (KnownGroup Group, KnownField Field)? Find(string source)
    {
        foreach (var group in All)
        {
            if (group.Fields.FirstOrDefault(f => string.Equals(f.Source, source, StringComparison.OrdinalIgnoreCase)) is { } field)
            {
                return (group, field);
            }
        }

        return null;
    }

    /// <summary>
    /// The group of a schema the fields of a known group go into: the list that is filled from the same list, the group with the same technical name, or the one that already has most of
    /// these values. Null when the schema has none.
    /// </summary>
    public static SchemaGroup? GroupIn(SchemaDefinition schema, MappingDefinition mapping, KnownGroup known)
    {
        if (known.List is { } list)
        {
            return schema.Groups.FirstOrDefault(g => g.Repeating && string.Equals(mapping.CollectionOf(g.Key), list, StringComparison.OrdinalIgnoreCase));
        }

        var sources = known.Fields.Select(f => f.Source).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return schema.Groups.FirstOrDefault(g => !g.Repeating && string.Equals(g.Key, known.Group.Key, StringComparison.OrdinalIgnoreCase))
               ?? schema.Groups.Where(g => !g.Repeating).Select(g => (Group: g, Count: g.Fields.Count(f => mapping.RulesFor(SchemaDefinition.Target(g.Key, f.Key)).Any(r => r.Sources.Any(sources.Contains)))))
                   .Where(g => g.Count > 1).OrderByDescending(g => g.Count).Select(g => g.Group).FirstOrDefault();
    }

    /// <summary>Takes a known field into a schema with everything it needs: its group, the list the group is filled from, a free technical name and the rule. Returns the address of the new field.</summary>
    public static string AddTo(SchemaDefinition schema, MappingDefinition mapping, KnownGroup known, KnownField field)
    {
        var group = GroupIn(schema, mapping, known) ?? AddGroup(schema, mapping, known);
        var copy = CoreJson.Deserialize<SchemaField>(CoreJson.Serialize(field.Field));
        copy.Key = KeyNames.From(copy.Key, group.Fields.Select(f => f.Key).Concat(schema.ChildrenOf(group).Select(c => c.Key)));
        copy.Label = group.Fields.Any(f => string.Equals(f.Label, copy.Label, StringComparison.OrdinalIgnoreCase)) ? field.Label : copy.Label;
        copy.Required = false;
        group.Fields.Add(copy);
        var rule = CoreJson.Deserialize<MappingRule>(CoreJson.Serialize(field.Rule));
        rule.Target = SchemaDefinition.Target(group.Key, copy.Key);
        mapping.SetRules(rule.Target, [rule]);
        return rule.Target;
    }

    private static SchemaGroup AddGroup(SchemaDefinition schema, MappingDefinition mapping, KnownGroup known)
    {
        // A list inside a list needs the list around it, with a field that says which item it is.
        var outer = known.OuterList is null ? null : All.First(g => string.Equals(g.List, known.OuterList, StringComparison.OrdinalIgnoreCase));
        var parent = outer is null ? null : GroupIn(schema, mapping, outer);
        if (outer is not null && parent is null)
        {
            var added = AddTo(schema, mapping, outer, outer.Fields[0]);
            parent = schema.Group(added[..added.IndexOf('.', StringComparison.Ordinal)]);
        }

        var group = new SchemaGroup { Key = KeyNames.From(known.Group.Key, schema.Groups.Select(g => g.Key)), Label = known.Group.Label, Repeating = known.Group.Repeating, Parent = parent?.Key };
        var at = parent is null ? -1 : schema.Groups.IndexOf(parent);
        schema.Groups.Insert(at < 0 ? schema.Groups.Count : at + 1, group);
        if (known.List is { } list)
        {
            mapping.Collections.RemoveAll(c => string.Equals(c.Group, group.Key, StringComparison.OrdinalIgnoreCase));
            mapping.Collections.Add(new CollectionBinding { Group = group.Key, Source = list });
        }

        return group;
    }

    private static List<KnownGroup> Build()
    {
        var schema = Defaults.Schema();
        var mapping = Defaults.Mapping();
        var groups = new List<KnownGroup>();
        foreach (var group in schema.Groups)
        {
            var fields = group.Fields.Select(f =>
            {
                var rule = mapping.RulesFor(SchemaDefinition.Target(group.Key, f.Key)).First();
                return new KnownField(rule.Sources[0], f, rule);
            }).ToList();
            groups.Add(new KnownGroup(new SchemaGroup { Key = group.Key, Label = group.Label, Repeating = group.Repeating }, mapping.CollectionOf(group.Key), null, fields));
        }

        void Add(string key, IEnumerable<KnownField> fields)
        {
            var at = groups.FindIndex(g => g.Group.Key == key);
            groups[at] = groups[at] with { Fields = [.. groups[at].Fields, .. fields] };
        }

        var taken = groups.SelectMany(g => g.Fields).Select(f => f.Source).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var section in SemanticCatalog.Fields.Where(f => !taken.Contains("bt:" + f.Id)).GroupBy(f => f.Group is null ? HeaderGroup(f.Section) : f.Group))
        {
            var fields = section.Select(f => Of(f.Id, f.Label, f.Type)).ToList();
            var known = groups.FirstOrDefault(g => g.List == "bg:" + section.Key)?.Group.Key ?? (Lists.ContainsKey(section.Key) ? null : section.Key);
            if (known is not null)
            {
                Add(known, fields);
            }
            else
            {
                groups.Add(ListGroup(section.Key, null, fields));
            }
        }

        // The lists inside the lines stand right behind them.
        groups.InsertRange(groups.FindIndex(g => g.List == "bg:" + SemanticCatalog.Lines) + 1, InnerLists.All.Select(l => ListGroup(l.Id, "bg:" + l.Parent, [.. l.Terms.Select(t => Of(t.Id, t.Label, t.Type))])));
        return groups;
    }

    private static KnownGroup ListGroup(string id, string? outer, IReadOnlyList<KnownField> fields)
        => new(new SchemaGroup { Key = Lists[id].Key, Label = Lists[id].Label, Repeating = true }, "bg:" + id, outer, fields);

    private static string HeaderGroup(string section) => section switch { "Verkäufer" => "seller", "Käufer" => "buyer", "Summen" => "totals", _ => "invoice" };

    private static KnownField Of(string id, string label, SemanticType type)
    {
        var colon = label.IndexOf(": ", StringComparison.Ordinal);
        var name = colon > 0 ? label[(colon + 2)..] : label;
        var field = new SchemaField { Key = Keys.GetValueOrDefault(id) ?? KeyNames.From(name, []), Label = id == "BT-70" ? "Lieferung an" : name, Type = TypeOf(type) };
        return new KnownField("bt:" + id, field, new MappingRule { Sources = ["bt:" + id] });
    }

    /// <summary>The type of a field for a kind of value.</summary>
    public static FieldType TypeOf(SemanticType? type) => type switch
    {
        SemanticType.Date => FieldType.Date,
        SemanticType.Amount or SemanticType.UnitPrice => FieldType.Money,
        SemanticType.Quantity => FieldType.Decimal,
        SemanticType.Percent => FieldType.Percent,
        SemanticType.Code => FieldType.Code,
        _ => FieldType.Text,
    };
}
