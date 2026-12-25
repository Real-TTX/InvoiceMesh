using InvoiceMesh.Core.Extraction;
using InvoiceMesh.Core.Schemas;
using InvoiceMesh.Core.Semantics;

namespace InvoiceMesh.Core.Mapping;

/// <summary>A source a person can choose: its name, the part of the list it stands in, and what a real document has there.</summary>
public sealed record SourceOption(string Reference, string Label, string Section, string? Sample = null);

/// <summary>A list of the document a list of the schema can be filled from, and how many items the sample document has in it.</summary>
public sealed record ListOption(string Source, string Label, int Count);

/// <summary>
/// Everything a field can be filled from, by name and with the value of a sample document: the business terms, what the text or the XML of the sample says besides them, and the facts
/// about the file.
/// </summary>
public static class SourceCatalog
{
    private const string InText = "Nur im Text dieses Belegs";
    private const string InFile = "Nur in der Datei dieses Belegs";
    private const string AboutFile = "Über die Datei";

    // Elements that hold no data of the invoice: flags, the name of the tax scheme, the files inside the file.
    private static readonly HashSet<string> Technical = new(StringComparer.Ordinal)
    {
        "UBLVersionID", "ChargeIndicator", "Indicator", "LineCountNumeric", "EmbeddedDocumentBinaryObject", "AttachmentBinaryObject", "TestIndicator", "TaxScheme/ID", "ApplicableTradeTax/TypeCode",
        "CategoryTradeTax/TypeCode",
    };

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, HashSet<string>> KnownByRoot = new(StringComparer.Ordinal);

    /// <summary>The sources of a field that stands once in the document.</summary>
    public static List<SourceOption> Document(MappingInput? sample) => [.. Header(sample, "bt:"), .. sample is null ? [] : Raw(sample).Where(o => !IsInList(o.Reference)), .. Facts(sample, false)];

    /// <summary>
    /// The sources of a field of a list: first the values of the item, then those of the item it lies in, then those of the document.
    /// </summary>
    public static List<SourceOption> Item(MappingInput? sample, string? collection, string? outerCollection = null)
    {
        var options = new List<SourceOption>();
        if (collection is not null)
        {
            options.AddRange(OfList(sample, collection, outerCollection));
        }

        options.Add(new SourceOption("meta:index", SourceName.Of("meta:index"), options.FirstOrDefault()?.Section ?? "Eintrag", "1"));
        if (outerCollection is not null)
        {
            options.AddRange(OfList(sample, outerCollection, null).Where(o => o.Reference.StartsWith("bt:", StringComparison.Ordinal)));
        }

        return [.. options, .. Header(sample, "head:"), .. Facts(sample, false)];
    }

    /// <summary>The lists a list of the schema can be filled from; inside the list <paramref name="outer"/> those of its items.</summary>
    public static List<ListOption> Lists(MappingInput? sample, string? outer = null)
    {
        var raw = new RawFields(sample?.Raw ?? []);
        if (outer is not null)
        {
            var origins = OriginsOf(sample, raw, outer);
            return [.. InnerLists.All.Where(l => string.Equals("bg:" + l.Parent, outer, StringComparison.OrdinalIgnoreCase)).Select(l => new ListOption("bg:" + l.Id, l.Label, origins.Sum(o => InnerLists.Read(l, o, raw).Count)))];
        }

        var options = SemanticCatalog.Groups.Select(g => new ListOption("bg:" + g.Id, SourceName.List(g.Id), sample?.Semantic.Items(g.Id).Count ?? 0)).ToList();

        // What the XML of the sample repeats and no list of the standard stands for: attachments, notes, instalments.
        var known = SemanticCatalog.Groups.SelectMany(g => PathsOf(sample, g.Ubl, g.Cii)).ToHashSet(StringComparer.Ordinal);
        foreach (var list in (sample?.Raw ?? []).Where(f => f.Path.StartsWith('/') && f.Path.Contains("[2]", StringComparison.Ordinal))
                     .Select(f => SourceField.StripIndexes(f.Path[..(f.Path.IndexOf("[2]", StringComparison.Ordinal) + 3)])).Distinct().Where(p => !known.Any(k => p == k || p.StartsWith(k + "/", StringComparison.Ordinal))))
        {
            options.Add(new ListOption("xml:" + list, SourceName.List("xml:" + list), raw.Elements(list).Count()));
        }

        return options;
    }

    /// <summary>
    /// What a document says besides the business terms: the lines "Label: Wert" of a text whose value no term took, and the elements of an XML that no term stands for.
    /// </summary>
    public static IEnumerable<SourceOption> Raw(MappingInput input)
    {
        var taken = input.Semantic.Fields.Values.Concat(input.Semantic.Groups.Values.SelectMany(g => g).SelectMany(i => i.Fields.Values)).SelectMany(v => Forms(v.Value, Notation.Plain)).ToHashSet(StringComparer.Ordinal);
        foreach (var line in input.Raw.Where(f => f.Path.StartsWith("text:", StringComparison.OrdinalIgnoreCase)).DistinctBy(f => f.Path, StringComparer.OrdinalIgnoreCase))
        {
            if (!Forms(line.Value, Notation.Unknown).Any(taken.Contains))
            {
                yield return new SourceOption(line.Path, SourceName.Of(line.Path), InText, Short(line.Value));
            }
        }

        if (input.Raw.FirstOrDefault(f => f.Path.StartsWith('/')) is not { } first)
        {
            yield break;
        }

        var known = KnownByRoot.GetOrAdd(first.Path.Split('/')[1], Known);
        foreach (var element in input.Raw.Where(f => f.Path.StartsWith('/') && !f.Path.Contains("/@", StringComparison.Ordinal)).GroupBy(f => f.Pattern, StringComparer.Ordinal))
        {
            if (!known.Contains(element.Key) && !IsTechnical(element.Key))
            {
                yield return new SourceOption("xml:" + element.Key, SourceName.Of("xml:" + element.Key), InFile, Short(element.First().Value));
            }
        }
    }

    private static IEnumerable<SourceOption> Header(MappingInput? sample, string kind)
        => SemanticCatalog.FieldsOf(null).Select(f => new SourceOption(kind + f.Id, SourceName.Of(kind + f.Id), f.Section, Short(sample?.Semantic.Get(f.Id))));

    private static IEnumerable<SourceOption> Facts(MappingInput? sample, bool withIndex)
        => SourceName.MetaNames.Where(m => withIndex || m.Key != "index").Select(m => new SourceOption("meta:" + m.Key, m.Value, AboutFile, Short(sample?.Meta.GetValueOrDefault(m.Key))));

    private static IEnumerable<SourceOption> OfList(MappingInput? sample, string collection, string? outer)
    {
        var (kind, id) = SourceName.Split(collection);
        var section = SourceName.List(collection);
        var raw = new RawFields(sample?.Raw ?? []);
        List<string> origins;
        if (kind == "bg")
        {
            if (InnerLists.List(id) is { } inner)
            {
                var items = OriginsOf(sample, raw, outer ?? "bg:" + inner.Parent).SelectMany(o => InnerLists.Read(inner, o, raw)).ToList();
                foreach (var term in inner.Terms)
                {
                    yield return new SourceOption("bt:" + term.Id, SourceName.Of("bt:" + term.Id), section, Short(items.Select(i => i.Item.Get(term.Id)).FirstOrDefault(v => v is not null)));
                }

                yield break;
            }

            foreach (var field in SemanticCatalog.FieldsOf(id))
            {
                yield return new SourceOption("bt:" + field.Id, SourceName.Of("bt:" + field.Id), section, Short(sample?.Semantic.Items(id).Select(i => i.Get(field.Id)).FirstOrDefault(v => v is not null)));
            }

            origins = OriginsOf(sample, raw, collection);
        }
        else
        {
            origins = [.. OriginsOf(sample, raw, collection)];
        }

        // What the element of the item has besides the terms; in a raw list that is everything.
        if (origins.Count == 0 || sample is null)
        {
            yield break;
        }

        var known = KnownByRoot.GetOrAdd(origins[0].Split('/')[1], Known);
        var prefix = SourceField.StripIndexes(origins[0]);
        foreach (var element in sample.Raw.Where(f => f.Path.StartsWith(prefix, StringComparison.Ordinal) && f.Pattern.StartsWith(prefix, StringComparison.Ordinal)).GroupBy(f => f.Pattern, StringComparer.Ordinal))
        {
            if (element.Key.Length == prefix.Length)
            {
                yield return new SourceOption("xml:.", SourceName.Of("xml:."), section, Short(element.First().Value));
            }
            else if (element.Key[prefix.Length] == '/' && (kind == "xml" || (!known.Contains(element.Key) && !element.Key.Contains("/@", StringComparison.Ordinal) && !IsTechnical(element.Key))))
            {
                var reference = "xml:" + element.Key[(prefix.Length + 1)..];
                yield return new SourceOption(reference, SourceName.Of(reference), kind == "xml" ? section : InFile, Short(element.First().Value));
            }
        }
    }

    private static List<string> OriginsOf(MappingInput? sample, RawFields raw, string collection)
    {
        var (kind, id) = SourceName.Split(collection);
        return kind == "bg" ? [.. (sample?.Semantic.Items(id) ?? []).Where(i => i.Origin?.StartsWith('/') == true).Select(i => i.Origin!)] : [.. raw.Elements(id)];
    }

    private static bool IsInList(string reference)
    {
        var (kind, path) = SourceName.Split(reference);
        return kind == "xml" && SemanticCatalog.Groups.SelectMany(g => new[] { g.Ubl, g.Cii }).Where(p => p is not null).SelectMany(p => p!.Split('|')).Select(SourceField.StripIndexes)
            .Any(p => path.Contains($"/{p}/", StringComparison.Ordinal));
    }

    private static IEnumerable<string> PathsOf(MappingInput? sample, string? ubl, string? cii)
    {
        var root = sample?.Raw.FirstOrDefault(f => f.Path.StartsWith('/'))?.Path.Split('/')[1];
        var path = root == "CrossIndustryInvoice" ? cii : ubl;
        return root is null || path is null ? [] : Alternatives(path).Select(p => $"/{root}/{p}");
    }

    // A predicate may hold a slash and its own alternatives never do, so the predicates go first.
    private static IEnumerable<string> Alternatives(string path) => SourceField.StripIndexes(path).Split('|');

    /// <summary>The paths of a syntax the business terms stand for.</summary>
    private static HashSet<string> Known(string root)
    {
        var cii = root == "CrossIndustryInvoice";
        var known = new HashSet<string>(StringComparer.Ordinal);
        if (!cii && root is not ("Invoice" or "CreditNote"))
        {
            return known;
        }

        foreach (var field in SemanticCatalog.Fields)
        {
            var bases = field.Group is null ? [""] : Alternatives((cii ? SemanticCatalog.Group(field.Group)!.Cii : SemanticCatalog.Group(field.Group)!.Ubl) ?? "").Select(p => p + "/");
            foreach (var path in Alternatives((cii ? field.Cii : field.Ubl) ?? ""))
            {
                known.UnionWith(bases.Select(b => $"/{root}/{b}{path}"));
            }
        }

        foreach (var list in InnerLists.All)
        {
            foreach (var line in Alternatives((cii ? SemanticCatalog.Group(list.Parent)!.Cii : SemanticCatalog.Group(list.Parent)!.Ubl) ?? ""))
            {
                known.UnionWith(list.Terms.Select(t => $"/{root}/{line}/{(cii ? list.Cii : list.Ubl)}/{(cii ? t.Cii : t.Ubl)}"));
            }
        }

        return known;
    }

    private static bool IsTechnical(string path)
    {
        var steps = path.Split('/').Select(s => s[(s.IndexOf(':', StringComparison.Ordinal) + 1)..]).ToArray();
        return Technical.Contains(steps[^1]) || (steps.Length > 1 && Technical.Contains($"{steps[^2]}/{steps[^1]}"));
    }

    /// <summary>The forms a value can be compared in: "01.10.2026" of the text is the 2026-10-01 the reader made of it, and an IBAN is the same with and without spaces.</summary>
    private static IEnumerable<string> Forms(string value, Notation notation)
    {
        yield return TextValues.CompactId(value);
        if (WrittenNumber.TryRead(value, notation, out var number, out _))
        {
            yield return "#" + SemanticDocument.Format(number);
        }

        if (WrittenDate.TryRead(value, notation, out var date, out _))
        {
            yield return "@" + SemanticDocument.Format(date);
        }
    }

    private static string? Short(string? value) => value is { Length: > 120 } ? value[..117] + "..." : value;
}
