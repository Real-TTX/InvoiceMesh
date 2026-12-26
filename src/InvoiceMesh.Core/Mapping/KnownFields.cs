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
        ["BT-54"] = "region", ["BT-56"] = "contact", ["BT-57"] = "phone", ["BT-58"] = "email", ["BT-70"] = "name", ["BT-81"] = "paymentMeansCode", ["BT-82"] = "paymentMeans",
        ["BT-83"] = "paymentReference", ["BT-85"] = "accountHolder", ["BT-89"] = "mandateReference", ["BT-90"] = "creditorId", ["BT-91"] = "debitedAccount", ["BT-114"] = "rounding",
        ["BT-92"] = "amount", ["BT-93"] = "base", ["BT-94"] = "percent", ["BT-95"] = "taxCategory", ["BT-96"] = "taxRate", ["BT-97"] = "reason", ["BT-98"] = "reasonCode",
        ["BT-99"] = "amount", ["BT-100"] = "base", ["BT-101"] = "percent", ["BT-102"] = "taxCategory", ["BT-103"] = "taxRate", ["BT-104"] = "reason", ["BT-105"] = "reasonCode",
        ["BT-121"] = "exemptionReasonCode", ["BT-127"] = "note", ["BT-132"] = "orderLine", ["BT-133"] = "accountingReference", ["BT-134"] = "periodStart", ["BT-135"] = "periodEnd",
        ["BT-147"] = "priceDiscount", ["BT-148"] = "grossPrice", ["BT-149"] = "priceBaseQuantity", ["BT-156"] = "buyerArticleNumber", ["BT-157"] = "gtin", ["BT-157-scheme"] = "gtinScheme",
        ["BT-159"] = "originCountry", ["BT-136"] = "amount", ["BT-137"] = "base", ["BT-138"] = "percent", ["BT-139"] = "reason", ["BT-140"] = "reasonCode", ["BT-141"] = "amount",
        ["BT-142"] = "base", ["BT-143"] = "percent", ["BT-144"] = "reason", ["BT-145"] = "reasonCode", ["BT-160"] = "name", ["BT-161"] = "value",
        ["BT-8"] = "taxPointCode", ["BT-15"] = "receiptReference", ["BT-16"] = "despatchReference", ["BT-17"] = "tenderReference", ["BT-18"] = "invoicedObject", ["BT-18-scheme"] = "invoicedObjectScheme",
        ["BT-29-scheme"] = "identifierScheme", ["BT-30-scheme"] = "registrationScheme", ["BT-46-scheme"] = "identifierScheme", ["BT-47-scheme"] = "registrationScheme", ["BT-87"] = "cardNumber",
        ["BT-88"] = "cardHolder", ["BT-111"] = "taxTotalInTaxCurrency", ["BT-162"] = "addressLine3", ["BT-163"] = "addressLine3",
        ["BT-59"] = "name", ["BT-60"] = "identifier", ["BT-60-scheme"] = "identifierScheme", ["BT-61"] = "registrationNumber", ["BT-61-scheme"] = "registrationScheme",
        ["BT-62"] = "name", ["BT-63"] = "vatId", ["BT-64"] = "street", ["BT-65"] = "addressLine2", ["BT-164"] = "addressLine3", ["BT-66"] = "city", ["BT-67"] = "postcode", ["BT-68"] = "region", ["BT-69"] = "country",
        ["BT-71"] = "identifier", ["BT-71-scheme"] = "identifierScheme", ["BT-75"] = "street", ["BT-76"] = "addressLine2", ["BT-165"] = "addressLine3", ["BT-77"] = "city", ["BT-78"] = "postcode",
        ["BT-79"] = "region", ["BT-80"] = "country", ["BT-122"] = "identifier", ["BT-123"] = "description", ["BT-124"] = "url", ["BT-125"] = "fileName", ["BT-125-mime"] = "fileType", ["BT-125-size"] = "size",
        ["BT-128"] = "invoicedObject", ["BT-128-scheme"] = "invoicedObjectScheme", ["BT-150"] = "priceBaseUnit", ["BT-158"] = "code", ["BT-158-scheme"] = "scheme", ["BT-158-version"] = "schemeVersion",
        ["BT-DEX-001"] = "kind", ["BT-DEX-002"] = "amount", ["BT-DEX-003"] = "description",
    };

    private static readonly Dictionary<string, (string Key, string Label)> Lists = new(StringComparer.OrdinalIgnoreCase)
    {
        [SemanticCatalog.Allowances] = ("allowances", "Nachlässe"), [SemanticCatalog.Charges] = ("charges", "Zuschläge"),
        [SemanticCatalog.LineAllowances] = ("lineAllowances", "Nachlässe der Position"), [SemanticCatalog.LineCharges] = ("lineCharges", "Zuschläge der Position"),
        [SemanticCatalog.Attributes] = ("itemProperties", "Eigenschaften des Artikels"), [SemanticCatalog.Classifications] = ("classifications", "Klassifizierungen des Artikels"),
        [SemanticCatalog.Attachments] = ("attachments", "Anhänge"), [SemanticCatalog.ThirdPartyPayments] = ("thirdPartyPayments", "Zahlungen für Dritte"),
    };

    // Who and what stands once in an invoice and the start schema has no group for.
    private static readonly Dictionary<string, (string Key, string Label)> Parts = new(StringComparer.Ordinal)
    {
        ["Lieferung"] = ("delivery", "Lieferadresse"), ["Zahlungsempfänger"] = ("payee", "Zahlungsempfänger"), ["Steuervertreter"] = ("taxRepresentative", "Steuervertreter"),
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

        // Further accounts and lines below lines have the terms of another group: those lists are made on the page of a group.
        var taken = groups.SelectMany(g => g.Fields).Select(f => f.Source).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var section in SemanticCatalog.Fields.Where(f => !taken.Contains("bt:" + f.Id) && (f.Group is null || Lists.ContainsKey(f.Group) || groups.Any(g => g.List == "bg:" + f.Group)))
                     .GroupBy(f => f.Group ?? f.Section))
        {
            var fields = section.Select(f => Of(f.Id, f.Label, f.Type)).ToList();
            if (section.First().Group is not { } list)
            {
                if (Parts.TryGetValue(section.Key, out var part))
                {
                    groups.Insert(groups.FindIndex(g => g.List is not null), new KnownGroup(new SchemaGroup { Key = part.Key, Label = part.Label }, null, null, fields));
                }
                else
                {
                    Add(section.Key switch { "Verkäufer" => "seller", "Käufer" => "buyer", "Beträge" => "totals", _ => "invoice" }, fields);
                }
            }
            else if (groups.FirstOrDefault(g => g.List == "bg:" + list) is { } known)
            {
                Add(known.Group.Key, fields);
            }
            else
            {
                var outer = SemanticCatalog.Group(list)!.Parent;
                groups.Insert(outer is null ? groups.Count : groups.FindLastIndex(g => g.List == "bg:" + outer || g.OuterList == "bg:" + outer) + 1, ListGroup(list, outer is null ? null : "bg:" + outer, fields));
            }
        }

        return groups;
    }

    private static KnownGroup ListGroup(string id, string? outer, IReadOnlyList<KnownField> fields)
        => new(new SchemaGroup { Key = Lists[id].Key, Label = Lists[id].Label, Repeating = true }, "bg:" + id, outer, fields);

    private static KnownField Of(string id, string label, SemanticType type)
    {
        var colon = label.IndexOf(": ", StringComparison.Ordinal);
        var name = colon > 0 ? label[(colon + 2)..] : label;
        var field = new SchemaField { Key = Keys.GetValueOrDefault(id) ?? KeyNames.From(name, []), Label = name, Type = TypeOf(type) };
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
