using InvoiceMesh.Core.Mapping;
using InvoiceMesh.Core.Schemas;
using InvoiceMesh.Services;
using InvoiceMesh.UiKit;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Schemas;

/// <summary>Many fields at once: everything InvoiceMesh knows about invoices and these fields do not have yet, with the value of a real document beside it. Ticked ones are added with their source.</summary>
public sealed class AddModel(DefinitionEditor editor, DefinitionPreview preview, NavCounts counts) : SchemaPage(editor, preview)
{
    /// <summary>The key of the group for values that belong to no other: the first one that stands once.</summary>
    private const string FirstGroup = "invoice";

    public sealed record Offer(string Source, string Label, string? Value, FieldType Type);

    public sealed record OfferGroup(string Title, IReadOnlyList<Offer> Offers);

    /// <summary>What is ticked already, when another page sent somebody here for it.</summary>
    [BindProperty(SupportsGet = true, Name = "quelle")]
    public string? Source { get; set; }

    public IReadOnlyList<OfferGroup> Offers { get; private set; } = [];

    /// <summary>Whether the list starts with only what the sample document has.</summary>
    public bool OnlyFilled { get; private set; }

    protected override string TabKey => "fields";

    public async Task<IActionResult> OnGetAsync()
    {
        if (!await LoadAsync("Felder hinzufügen"))
        {
            return NotFound();
        }

        await LoadSampleAsync();
        var used = Work.Mapping.Definition.Rules.SelectMany(r => r.Sources).Select(s => s.StartsWith("head:", StringComparison.OrdinalIgnoreCase) ? "bt:" + s[5..] : s).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var values = SourceCatalog.Document(SampleInput).Concat(KnownFields.All.Where(g => g.List is not null).SelectMany(g => SourceCatalog.Item(SampleInput, g.List, g.OuterList)))
            .DistinctBy(o => o.Reference, StringComparer.OrdinalIgnoreCase).ToDictionary(o => o.Reference, o => o.Sample, StringComparer.OrdinalIgnoreCase);

        // Under the name the group has here, when it was renamed.
        Offers = [.. KnownFields.All.Select(g => new OfferGroup(KnownFields.GroupIn(Work.Definition, Work.Mapping.Definition, g)?.Label ?? g.Group.Label,
            [.. g.Fields.Where(f => !used.Contains(f.Source)).Select(f => new Offer(f.Source, f.Field.Label, SchemaUi.SourceText(f.Source, values.GetValueOrDefault(f.Source)), f.Field.Type))])).Where(g => g.Offers.Count > 0)];
        if (SampleInput is not null && SourceCatalog.Raw(SampleInput).Where(o => !used.Contains(o.Reference)).Select(o => new Offer(o.Reference, o.Label, o.Sample, FieldType.Text)).ToList() is { Count: > 0 } raw)
        {
            Offers = [.. Offers, new OfferGroup("Nur in diesem Beleg", raw)];
        }

        OnlyFilled = Offers.Any(g => g.Offers.Any(o => o.Value is not null));
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(string[] pick)
    {
        if (!await LoadAsync("Felder hinzufügen"))
        {
            return NotFound();
        }

        if (pick.Length == 0)
        {
            FlashError("Hake an, was du brauchst.");
            return Redirect($"/Schemas/Add?id={Id}");
        }

        if (await TryAsync(() => Editor.EditAsync(Id, null, edit => Add(edit.Schema, edit.Mapping, pick), Aborted)) is { } error)
        {
            FlashError(error);
            return Redirect($"/Schemas/Add?id={Id}");
        }

        counts.Invalidate();
        Flash(pick.Length == 1 ? "Ein Feld ist dazugekommen." : $"{pick.Length} Felder sind dazugekommen.");
        return Redirect(EditUrl);
    }

    private static void Add(SchemaDefinition schema, MappingDefinition mapping, IEnumerable<string> sources)
    {
        foreach (var source in sources.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (KnownFields.Find(source) is { } known)
            {
                KnownFields.AddTo(schema, mapping, known.Group, known.Field);
                continue;
            }

            if (SourceName.Split(source).Kind is not ("text" or "xml"))
            {
                continue;
            }

            var group = schema.Groups.FirstOrDefault(g => !g.Repeating);
            if (group is null)
            {
                schema.Groups.Insert(0, group = new SchemaGroup { Key = KeyNames.From(FirstGroup, schema.Groups.Select(g => g.Key)), Label = "Rechnung" });
            }

            var label = SourceName.Of(source).Split(" › ")[^1];
            var field = new SchemaField { Label = label, Key = KeyNames.From(label, group.Fields.Select(f => f.Key)) };
            group.Fields.Add(field);
            var target = SchemaDefinition.Target(group.Key, field.Key);
            mapping.SetRules(target, [new MappingRule { Target = target, Sources = [source] }]);
        }
    }
}
