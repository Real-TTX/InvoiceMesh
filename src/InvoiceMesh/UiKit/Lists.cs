using Microsoft.AspNetCore.Html;

namespace InvoiceMesh.UiKit;

/// <summary>One tab of a group of tabs that are links.</summary>
public sealed record LinkTab(string Key, string Title, string Href, string? Icon = null, int? Count = null);

/// <summary>A group of tabs that are links: each one is a page of its own, the address says which is open.</summary>
public sealed record LinkTabsModel(string Label, IReadOnlyList<LinkTab> Tabs, string Selected);

/// <summary>A tool of a row: an icon button at the end of it (open, edit).</summary>
public sealed record RowAction(string Icon, string Label, string Href);

/// <param name="Primary">The name of the row: its link covers the whole row, so that a click anywhere opens it.</param>
public sealed record TableColumn(string Header, bool Numeric = false, bool HideOnPhone = false, bool Mono = false, bool Primary = false);

/// <param name="Key">What a tick of the row sends; only in a table whose rows can be chosen (<see cref="TableModel.SelectForm"/>).</param>
/// <param name="Name">The row in words, for the label of its tick.</param>
public sealed record TableRow(IReadOnlyList<IHtmlContent> Cells, IReadOnlyList<RowAction> Actions, string? Key = null, string? Name = null);

/// <summary>
/// The one table control: header, rows, the empty state, the actions at the end of a row. On a phone the rows become cards (each cell carries its
/// <c>data-label</c>). Several tables can share a page: the id makes the caption and the empty state unique.
/// </summary>
public sealed record TableModel
{
    public required string Id { get; init; }

    public required string Caption { get; init; }

    public required IReadOnlyList<TableColumn> Columns { get; init; }

    public required IReadOnlyList<TableRow> Rows { get; init; }

    public string EmptyTitle { get; init; } = "Nichts gefunden";

    public string EmptyText { get; init; } = "Ändere die Suche oder den Filter.";

    public string EmptyIcon { get; init; } = "search";

    /// <summary>The id of the form that takes the ticked rows (as <c>ids</c>); null: the rows cannot be chosen. The table stands inside an element with <c>data-selectable</c>.</summary>
    public string? SelectForm { get; init; }

    public bool HasActions => Rows.Any(r => r.Actions.Count > 0);

    /// <summary>Builds a table from items: one column definition per column, a cell for each.</summary>
    public static TableModel Of<T>(string id, string caption, IEnumerable<T> items, IReadOnlyList<(TableColumn Column, Func<T, IHtmlContent> Cell)> columns, Func<T, IReadOnlyList<RowAction>>? actions = null)
        => new()
        {
            Id = id,
            Caption = caption,
            Columns = [.. columns.Select(c => c.Column)],
            Rows = [.. items.Select(item => new TableRow([.. columns.Select(c => c.Cell(item))], actions?.Invoke(item) ?? []))],
        };
}

/// <summary>The breadcrumb a page hands to the layout (below the app name). The last item is the current page.</summary>
public static class Crumbs
{
    public static IReadOnlyList<(string Text, string? Url)> Of(params (string Text, string? Url)[] items) => items;
}
