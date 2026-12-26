using InvoiceMesh.Core.Mapping;
using InvoiceMesh.Core.Semantics;
using InvoiceMesh.Core.Validation;

namespace InvoiceMesh.Services.Documents;

/// <summary>
/// The findings of the validation as a person works through them: one row for each thing to put right, the cause before what follows from it, each with the page where it can be put right.
/// The report itself keeps every rule.
/// </summary>
public static class DocumentFindings
{
    /// <summary>Findings the pages already say in another way: every guessed value has its mark, and a line of its own says how many there are.</summary>
    private static readonly HashSet<string> SaidElsewhere = ["PLAUS-UNSURE", "TEXT-LINES"];

    /// <summary>The order in which the amounts of an invoice follow from each other: a wrong line makes every total below it wrong.</summary>
    private static readonly string[] Calculation = [SemanticCatalog.Lines, SemanticCatalog.Allowances, SemanticCatalog.Charges, "BT-106", "BT-107", "BT-108", "BT-109", SemanticCatalog.VatBreakdown, "BT-110", "BT-111", "BT-112", "BT-113", "BT-114", "BT-115"];

    /// <summary>What there is to put right. Without <paramref name="sources"/> a field of the user that needs a value stays one of its own.</summary>
    public static IReadOnlyList<Finding> ToDo(InvoiceContext ctx, IEnumerable<Finding> findings, FieldSources? sources = null)
    {
        var rows = findings.Where(f => !SaidElsewhere.Contains(f.RuleId)).Select(f => AtSource(f, ctx, sources)).OrderByDescending(f => f.Severity).ThenBy(PlaceOf).ToList();

        // A value that is not there breaks several rules at once ("is missing", "must not be negative", "the sum is wrong"): a person fills it in once.
        var said = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var byPlace = rows.Where(f => f.Location is not null).ToLookup(f => f.Location!, StringComparer.OrdinalIgnoreCase);
        var result = new List<Finding>();
        foreach (var f in rows)
        {
            if (f.Location is not { } key || !IsValue(key) || ctx.Corrected.Lookup(key)?.Value is { Length: > 0 })
            {
                result.Add(f);
            }
            else if (said.Add(key))
            {
                var same = byPlace[key];
                result.Add((same.FirstOrDefault(o => o.Message.Contains("fehlt", StringComparison.Ordinal)) ?? same.FirstOrDefault(o => o.RuleId != Required) ?? f) with { Severity = f.Severity });
            }
        }

        return [.. result.DistinctBy(f => (TitleOf(f), TextOf(f)))];
    }

    private const string Required = "SCHEMA-REQUIRED";

    /// <summary>
    /// A field of the user that needs a value and shows one of the document is a gap in the document: filled in there it is filled everywhere, and with the finding about the invoice itself it is
    /// the same thing.
    /// </summary>
    private static Finding AtSource(Finding f, InvoiceContext ctx, FieldSources? sources)
    {
        if (f.RuleId != Required || sources is null || ctx.Report?.Fields.FirstOrDefault(x => string.Equals(x.Address, f.Location, StringComparison.OrdinalIgnoreCase)) is not { } field
            || sources.Only(field) is not { } key || !IsValue(key))
        {
            return f;
        }

        return f with { Scope = CheckScope.Content, Location = key, Message = "In deinen Feldern ist das eine Pflichtangabe." };
    }

    private static int PlaceOf(Finding f)
    {
        if (f.Location is not { } key)
        {
            return -1;
        }

        var place = SemanticDocument.TryParseItemKey(key, out var group, out _, out _) ? group : key;
        return Array.FindIndex(Calculation, c => string.Equals(c, place, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsOwnField(Finding f) => f.Scope is CheckScope.Schema or CheckScope.Mapping;

    /// <summary>Whether the page of the document can show and change the value under this key.</summary>
    public static bool IsValue(string key)
        => SemanticDocument.TryParseItemKey(key, out var group, out _, out _) ? DocumentReview.HasGroup(group) : SemanticCatalog.Field(key) is { Group: null };

    /// <summary>What a finding is about: the value by its name, the group by its title, and else the check it comes from.</summary>
    public static string TitleOf(Finding f)
        => IsOwnField(f) ? "Meine Felder"
            : f.Location is not { } key || !key.StartsWith('B') ? ValidationReport.ScopeLabel(f.Scope)
            : IsValue(key) || SemanticDocument.TryParseItemKey(key, out _, out _, out _) ? SemanticCatalog.LabelOfKey(key).Replace(" (Code)", "", StringComparison.Ordinal)
            : DocumentReview.TitleOfGroup(key) ?? ValidationReport.ScopeLabel(f.Scope);

    /// <summary>What it says, in plain words and without what the title says already.</summary>
    public static string TextOf(Finding f)
    {
        var (title, text) = (TitleOf(f), FindingText.Plain(f));
        return text.StartsWith(title + ": ", StringComparison.OrdinalIgnoreCase) ? text[(title.Length + 2)..] : text;
    }

    /// <summary>
    /// The page where a finding can be put right: the value, the row, or the field of the user; null when it is about the file as a whole. One about a whole list leads to its only row or to the
    /// list; only when nothing is in it yet, to the form for the first one.
    /// </summary>
    public static string? LinkOf(long documentId, Finding f, SemanticDocument document)
    {
        if (f.Location is not { } key)
        {
            return null;
        }

        if (IsOwnField(f))
        {
            return $"/Invoices/Data?id={documentId}&feld={Uri.EscapeDataString(key)}";
        }

        if (SemanticDocument.TryParseItemKey(key, out var group, out var index, out _))
        {
            return $"/Invoices/Item?id={documentId}&group={group}&n={index + 1}";
        }

        if (!DocumentReview.HasGroup(key))
        {
            return SemanticCatalog.Field(key) is { Group: null } ? $"/Invoices/Details?id={documentId}&wert={Uri.EscapeDataString(key)}" : null;
        }

        var items = document.Items(key);
        var rows = Enumerable.Range(1, items.Count).Where(n => items[n - 1].All("").Any()).ToList();
        return rows.Count switch
        {
            0 => $"/Invoices/Item?id={documentId}&group={key}",
            1 => $"/Invoices/Item?id={documentId}&group={key}&n={rows[0]}",
            _ => $"/Invoices/Details?id={documentId}#g-{key}",
        };
    }
}
