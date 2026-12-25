using InvoiceMesh.Core.Extraction;
using InvoiceMesh.Core.Semantics;

namespace InvoiceMesh.Core.Mapping;

/// <summary>A value of an item of a list inside a line, and where it stands in each syntax (relative to the element of the item).</summary>
public sealed record InnerTerm(string Id, string Label, SemanticType Type, string Ubl, string Cii);

/// <summary>
/// A list inside the items of another list. <paramref name="Flag"/> tells apart what the syntaxes keep in one kind of element: an allowance and a charge are the same element with
/// "false" or "true" in its indicator.
/// </summary>
public sealed record InnerList(string Id, string Label, string Parent, string Ubl, string Cii, bool? Flag, IReadOnlyList<InnerTerm> Terms);

/// <summary>
/// The lists EN 16931 has inside a line: its allowances, its charges and the attributes of its article. The semantic model of the readers has lines but nothing below them, so they are
/// read from the raw fields of the XML when a mapping asks for them. The text of a PDF or a scan does not have them: the list is empty there.
/// </summary>
public static class InnerLists
{
    private const string UblIndicator = "cbc:ChargeIndicator";
    private const string CiiIndicator = "ram:ChargeIndicator/udt:Indicator";
    private const string CiiAllowance = "ram:SpecifiedLineTradeSettlement/ram:SpecifiedTradeAllowanceCharge";

    public static readonly IReadOnlyList<InnerList> All =
    [
        new("BG-27", "Nachlässe der Position", SemanticCatalog.Lines, "cac:AllowanceCharge", CiiAllowance, false,
        [
            new("BT-136", "Nachlass der Position: Betrag", SemanticType.Amount, "cbc:Amount", "ram:ActualAmount"),
            new("BT-137", "Nachlass der Position: Basisbetrag", SemanticType.Amount, "cbc:BaseAmount", "ram:BasisAmount"),
            new("BT-138", "Nachlass der Position: Prozent", SemanticType.Percent, "cbc:MultiplierFactorNumeric", "ram:CalculationPercent"),
            new("BT-139", "Nachlass der Position: Grund", SemanticType.Text, "cbc:AllowanceChargeReason", "ram:Reason"),
            new("BT-140", "Nachlass der Position: Grund (Code)", SemanticType.Code, "cbc:AllowanceChargeReasonCode", "ram:ReasonCode"),
        ]),
        new("BG-28", "Zuschläge der Position", SemanticCatalog.Lines, "cac:AllowanceCharge", CiiAllowance, true,
        [
            new("BT-141", "Zuschlag der Position: Betrag", SemanticType.Amount, "cbc:Amount", "ram:ActualAmount"),
            new("BT-142", "Zuschlag der Position: Basisbetrag", SemanticType.Amount, "cbc:BaseAmount", "ram:BasisAmount"),
            new("BT-143", "Zuschlag der Position: Prozent", SemanticType.Percent, "cbc:MultiplierFactorNumeric", "ram:CalculationPercent"),
            new("BT-144", "Zuschlag der Position: Grund", SemanticType.Text, "cbc:AllowanceChargeReason", "ram:Reason"),
            new("BT-145", "Zuschlag der Position: Grund (Code)", SemanticType.Code, "cbc:AllowanceChargeReasonCode", "ram:ReasonCode"),
        ]),
        new("BG-32", "Eigenschaften des Artikels", SemanticCatalog.Lines, "cac:Item/cac:AdditionalItemProperty", "ram:SpecifiedTradeProduct/ram:ApplicableProductCharacteristic", null,
        [
            new("BT-160", "Eigenschaft des Artikels: Name", SemanticType.Text, "cbc:Name", "ram:Description"),
            new("BT-161", "Eigenschaft des Artikels: Wert", SemanticType.Text, "cbc:Value", "ram:Value"),
        ]),
    ];

    public static InnerList? List(string id) => All.FirstOrDefault(l => string.Equals(l.Id, id, StringComparison.OrdinalIgnoreCase));

    public static (InnerList List, InnerTerm Term)? Term(string id)
    {
        foreach (var list in All)
        {
            if (list.Terms.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase)) is { } term)
            {
                return (list, term);
            }
        }

        return null;
    }

    /// <summary>The items of a list inside one line, from the raw fields below the element of the line.</summary>
    internal static List<(SemanticItem Item, string Path)> Read(InnerList list, string origin, RawFields raw)
    {
        var isCii = origin.StartsWith("/CrossIndustryInvoice/", StringComparison.Ordinal);
        var items = new List<(SemanticItem, string)>();
        foreach (var path in raw.Elements($"{origin}/{(isCii ? list.Cii : list.Ubl)}"))
        {
            if (list.Flag is { } flag && (raw.Value($"{path}/{(isCii ? CiiIndicator : UblIndicator)}")?.Trim().ToLowerInvariant() is "true" or "1") != flag)
            {
                continue;
            }

            var item = new SemanticItem { Origin = path };
            foreach (var term in list.Terms)
            {
                var at = $"{path}/{(isCii ? term.Cii : term.Ubl)}";
                item.Set(term.Id, raw.Value(at), Confidence.High, at);
            }

            items.Add((item, path));
        }

        return items;
    }
}

/// <summary>
/// The raw fields of a document, found by a path. A step of the path without an index stands for the first element of that name that has the value; with an index it stands for that
/// element only: what is not there gives nothing, never the value of a neighbour.
/// </summary>
internal sealed class RawFields(IReadOnlyList<SourceField> fields)
{
    private readonly Dictionary<string, List<string>> _elements = new(StringComparer.Ordinal);
    private Dictionary<string, SourceField>? _byPath;
    private Dictionary<string, List<SourceField>>? _byPattern;

    public IReadOnlyList<SourceField> All => fields;

    public string? Value(string path)
    {
        if (_byPath is null || _byPattern is null)
        {
            _byPath = new Dictionary<string, SourceField>(StringComparer.Ordinal);
            _byPattern = new Dictionary<string, List<SourceField>>(StringComparer.Ordinal);
            foreach (var field in fields)
            {
                _byPath.TryAdd(field.Path, field);
                if (!_byPattern.TryGetValue(field.Pattern, out var same))
                {
                    _byPattern[field.Pattern] = same = [];
                }

                same.Add(field);
            }
        }

        if (_byPath.TryGetValue(path, out var exact))
        {
            return exact.Value;
        }

        return _byPattern.TryGetValue(SourceField.StripIndexes(path), out var candidates) ? candidates.FirstOrDefault(f => Stands(path, f.Path))?.Value : null;
    }

    /// <summary>The paths of the elements a path stands for, in the order of the document.</summary>
    public IEnumerable<string> Elements(string path)
    {
        var pattern = SourceField.StripIndexes(path);
        if (!_elements.TryGetValue(pattern, out var all))
        {
            var depth = Steps(pattern).Length;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            _elements[pattern] = all = [];
            foreach (var field in fields.Where(f => f.Pattern.StartsWith(pattern, StringComparison.Ordinal) && (f.Pattern.Length == pattern.Length || f.Pattern[pattern.Length] == '/')))
            {
                var element = "/" + string.Join("/", Steps(field.Path).Take(depth));
                if (seen.Add(element))
                {
                    all.Add(element);
                }
            }
        }

        return all.Where(e => Stands(path, e));
    }

    private static string[] Steps(string path) => path.Split('/', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Whether a path a rule names stands for an actual one: the same steps, and where the rule names an index, the same index (a single element is the first).</summary>
    private static bool Stands(string path, string actual)
    {
        if (!path.Contains('[', StringComparison.Ordinal))
        {
            return true; // the caller compared the names already
        }

        var (wanted, found) = (Steps(path), Steps(actual));
        return wanted.Length == found.Length && wanted.Zip(found).All(p => IndexOf(p.First) is not { } index || index == (IndexOf(p.Second) ?? "1"));
    }

    private static string? IndexOf(string step)
    {
        var open = step.IndexOf('[', StringComparison.Ordinal);
        return open < 0 ? null : step[(open + 1)..].TrimEnd(']').Trim();
    }
}
