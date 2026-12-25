// MatUi's Razor helpers (MatUi.Razor): the markup of the toolkit for the .NET apps, drawn on the server. Generic: no app, no host in it.
using System.Web;
using Microsoft.AspNetCore.Http;

namespace MatUi.Razor;

public sealed record FilterOption(string Value, string Label);

/// <summary>One filter of the filter dialog: up to four choices are options to tap, more are a select picker; both with "Alle" / "All".</summary>
public sealed record FilterField(string Name, string Label, IReadOnlyList<FilterOption> Options, string? Selected);

public sealed record SortOption(string Value, string Label);

/// <summary>A way to show a list (list or tiles): the link that shows it, its icon and its name.</summary>
public sealed record ViewOption(string Url, string Icon, string Label, bool Active);

/// <summary>
/// Everything the toolbar partial (<c>_Toolbar</c>) needs: the search as a field in the toolbar, Filter and Sort as buttons that open a dialog
/// at its right end (MatDesign LIST-02, LIST-03). All fields belong to ONE GET form, so every dialog sends the whole state. Several toolbars on one
/// page work: every id starts with <see cref="Id"/>.
/// </summary>
public sealed class ToolbarModel
{
    public required string Id { get; init; }

    public required string Action { get; init; }

    /// <summary>Names the list for screen readers ("Verlauf").</summary>
    public string Label { get => _label ?? UiTexts.Get("Toolbar.List"); init => _label = value; }

    public string? Search { get; init; }

    public string SearchPlaceholder { get => _searchPlaceholder ?? UiTexts.Get("Toolbar.Search"); init => _searchPlaceholder = value; }

    public IReadOnlyList<FilterField> Filters { get; init; } = [];

    public IReadOnlyList<SortOption> SortOptions { get; init; } = [];

    public string? Sort { get; init; }

    public bool Descending { get; init; }

    public string DefaultSort { get; init; } = string.Empty;

    public bool DefaultDescending { get; init; }

    /// <summary>The names of the two orders in the sort dialog (a list by date: newest / oldest first; by name: A–Z / Z–A).</summary>
    public string DescendingLabel { get => _descendingLabel ?? UiTexts.Get("Toolbar.NewestFirst"); init => _descendingLabel = value; }

    public string AscendingLabel { get => _ascendingLabel ?? UiTexts.Get("Toolbar.OldestFirst"); init => _ascendingLabel = value; }

    /// <summary>The ways to show the list (list, tiles), as a switch at the end of the toolbar; empty: none.</summary>
    public IReadOnlyList<ViewOption> Views { get; init; } = [];

    /// <summary>The id of the dialog "Columns" (<see cref="ColumnsModel.DialogId"/>): the toolbar has a button that opens it. Null: no button.</summary>
    public string? ColumnsDialogId { get; init; }

    public int Total { get; init; }

    public int Matching { get; init; }

    /// <summary>The noun in the plural ("Einträge") and for one ("Eintrag"); without one the toolkit's (Einträge / entries).</summary>
    public string Noun { get => _noun ?? UiTexts.Get("Toolbar.Items"); init => _noun = value; }

    public string NounOne { get => _nounOne ?? UiTexts.Get("Toolbar.Item"); init => _nounOne = value; }

    /// <summary>Query values that are neither search, filter nor sort and must survive an "Anwenden".</summary>
    public IReadOnlyDictionary<string, string?> Keep { get; init; } = new Dictionary<string, string?>();

    public string Counted(int n) => n == 1 ? UiTexts.Format("Toolbar.OneOf", NounOne) : UiTexts.Format("Toolbar.Many", UiHtml.Number(n), Noun);

    public string CountText => Matching == Total ? Counted(Total) : UiTexts.Format("Toolbar.SomeOf", UiHtml.Number(Matching), Counted(Total));

    private string? _label;
    private string? _searchPlaceholder;
    private string? _descendingLabel;
    private string? _ascendingLabel;
    private string? _noun;
    private string? _nounOne;

    public bool SearchActive => !string.IsNullOrWhiteSpace(Search);

    public int ActiveFilters => Filters.Count(f => !string.IsNullOrEmpty(f.Selected));

    public bool SortActive => !string.IsNullOrEmpty(Sort) && (Sort != DefaultSort || Descending != DefaultDescending);

    public bool AnyActive => SearchActive || ActiveFilters > 0;

    public string SortLabel => SortOptions.FirstOrDefault(o => o.Value == (Sort ?? DefaultSort))?.Label ?? string.Empty;

    /// <summary>The address of a page of the list, with every tool in effect.</summary>
    public string UrlWithPage(int page)
    {
        var url = UrlWithout(string.Empty);
        return page <= 1 ? url : url + (url.Contains('?') ? "&" : "?") + "page=" + page;
    }

    /// <summary>The address of the list with no tool in effect (what the list is about, <see cref="Keep"/>, stays).</summary>
    public string UrlReset()
    {
        var query = string.Join("&", Keep.Where(p => !string.IsNullOrEmpty(p.Value)).Select(p => $"{HttpUtility.UrlEncode(p.Key)}={HttpUtility.UrlEncode(p.Value)}"));
        return query.Length == 0 ? Action : $"{Action}?{query}";
    }

    /// <summary>The address of the list with every tool in effect except <paramref name="remove"/>.</summary>
    public string UrlWithout(string remove)
    {
        var pairs = new List<(string, string?)>();
        foreach (var (k, v) in Keep)
        {
            pairs.Add((k, v));
        }

        if (remove != "q" && SearchActive)
        {
            pairs.Add(("q", Search));
        }

        foreach (var f in Filters.Where(f => !string.IsNullOrEmpty(f.Selected) && f.Name != remove))
        {
            pairs.Add((f.Name, f.Selected));
        }

        if (remove != "sort" && SortActive)
        {
            pairs.Add(("sort", Sort));
            pairs.Add(("dir", Descending ? "desc" : "asc"));
        }

        var query = string.Join("&", pairs.Where(p => !string.IsNullOrEmpty(p.Item2)).Select(p => $"{HttpUtility.UrlEncode(p.Item1)}={HttpUtility.UrlEncode(p.Item2)}"));
        return query.Length == 0 ? Action : $"{Action}?{query}";
    }
}

/// <summary>Pagination (MatDesign LIST-06): directly under the list. The page number is a query value, never a route value.</summary>
public sealed class PagerModel
{
    public required int Page { get; init; }

    public required int PageSize { get; init; }

    public required int Total { get; init; }

    public required Func<int, string> Url { get; init; }

    public int Pages => Math.Max(1, (int)Math.Ceiling(Total / (double)PageSize));

    public int From => Total == 0 ? 0 : (Page - 1) * PageSize + 1;

    public int To => Math.Min(Total, Page * PageSize);

    /// <summary>The page numbers to show: first, last and two on each side of the current one; <c>0</c> stands for a gap.</summary>
    public IReadOnlyList<int> Window()
    {
        var shown = new SortedSet<int> { 1, Pages };
        for (var p = Page - 2; p <= Page + 2; p++)
        {
            if (p >= 1 && p <= Pages)
            {
                shown.Add(p);
            }
        }

        var result = new List<int>();
        var last = 0;
        foreach (var p in shown)
        {
            if (last != 0 && p - last > 1)
            {
                result.Add(0);
            }

            result.Add(p);
            last = p;
        }

        return result;
    }
}

/// <summary>The empty state of a list (MatDesign LIST-11): the first item to create, or the tools to reset.</summary>
public sealed record EmptyStateModel(string Icon, string Title, string Text, bool First, string? ActionUrl = null, string? ActionLabel = null, string? ResetUrl = null);

/// <summary>Reading the common list parameters from a query string.</summary>
public static class ListQuery
{
    public static int Page(HttpRequest request) => int.TryParse(request.Query["page"], out var p) && p > 0 ? p : 1;

    public static string? Text(HttpRequest request, string name)
    {
        var value = request.Query[name].ToString().Trim();
        return value.Length == 0 ? null : value;
    }

    /// <summary>One of the allowed values of a query value, or null.</summary>
    public static string? Choice(HttpRequest request, string name, params string[] allowed)
    {
        var value = Text(request, name);
        return value is not null && allowed.Contains(value, StringComparer.Ordinal) ? value : null;
    }

    /// <summary>
    /// The columns a list shows, in their order (the query value <c>cols</c>: repeated, as the dialog of <c>_MatColumns</c> sends it, or joined with commas, as an address the app writes). Only the
    /// <paramref name="allowed"/> keys pass, each once; the <paramref name="fixedKeys"/> are always there (one that is missing comes first); without a known key the <paramref name="defaults"/> hold.
    /// </summary>
    public static IReadOnlyList<string> Columns(HttpRequest request, IReadOnlyCollection<string> allowed, IReadOnlyList<string> defaults, params string[] fixedKeys)
    {
        var chosen = request.Query["cols"].ToString().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(key => allowed.Contains(key, StringComparer.Ordinal)).Distinct(StringComparer.Ordinal).ToList();
        if (chosen.Count == 0)
        {
            return defaults;
        }

        chosen.InsertRange(0, fixedKeys.Where(key => !chosen.Contains(key, StringComparer.Ordinal)).ToList());
        return chosen;
    }

    public static bool Descending(HttpRequest request, bool byDefault = false)
        => request.Query["dir"].ToString() switch
        {
            var d when string.Equals(d, "desc", StringComparison.OrdinalIgnoreCase) => true,
            var d when string.Equals(d, "asc", StringComparison.OrdinalIgnoreCase) => false,
            _ => byDefault,
        };
}
