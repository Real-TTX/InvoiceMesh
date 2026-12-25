// MatUi's Razor helpers (MatUi.Razor): the saved views above a list and the choice of its columns (MatDesign LIST-19). Generic: no app, no host in it. The app keeps the views.
namespace MatUi.Razor;

/// <summary>
/// One saved view of a list: a link to the list as it was saved. <see cref="Url"/> is an ordinary address of the list page (it can be linked and survives a reload), <see cref="Count"/> the number of its
/// items (null: none is shown) in the <see cref="Tone"/> "warn", "error" or none, <see cref="Active"/> the view that is shown and <see cref="Changed"/> that the list is not as this view was saved: the app
/// decides that, no script. A <see cref="Fixed"/> view belongs to the app ("All"): nobody saves, moves, renames or deletes it. <see cref="Shared"/> and <see cref="IsDefault"/> are notes in the dialog of the views.
/// </summary>
public sealed record SavedView(string Key, string Label, string Url, int? Count = null, string? Tone = null, bool Active = false, bool Changed = false, bool Fixed = false, bool Shared = false, bool IsDefault = false);

/// <summary>
/// Everything the partial <c>_MatViews</c> needs: the row of saved views, the form that saves the current one and the dialogs "New view" and "Views". It is the first child of <c>div.mat-list</c>, before
/// <c>_MatToolbar</c>. An action that is null leaves out its button and its dialog. The forms send the anti-forgery token of ASP.NET Core.
/// </summary>
public sealed class SavedViewsModel
{
    /// <summary>What every id of the row and its dialogs starts with.</summary>
    public required string Id { get; init; }

    /// <summary>The name of the row for a screen reader; without one the toolkit's ("Ansichten", "Views").</summary>
    public string Label { get => _label ?? UiTexts.Get("Views.Label"); init => _label = value; }

    public required IReadOnlyList<SavedView> Items { get; init; }

    /// <summary>POST: <c>view</c> (the key of the current view) and the state of the list (<see cref="Keep"/>). The button is there only while the current view is <see cref="SavedView.Changed"/>.</summary>
    public string? SaveAction { get; init; }

    /// <summary>POST: <c>name</c> (1 to 40 characters), <c>shared</c> and <c>default</c> ("true" when switched on) and the state of the list (<see cref="Keep"/>).</summary>
    public string? CreateAction { get; init; }

    /// <summary>POST: <c>order</c> (one per view that is not fixed, in their new order), <c>rename[key]</c> (the name of every one of them) and <c>delete</c> (the key, only from a Delete button).</summary>
    public string? ManageAction { get; init; }

    /// <summary>The dialog "New view" offers "Visible to everyone".</summary>
    public bool CanShare { get; init; }

    /// <summary>The state of the list as query values: search, filters, sort and columns as they are in the address now, without the page. A key <c>view</c> is left out.</summary>
    public IReadOnlyDictionary<string, string?> Keep { get; init; } = new Dictionary<string, string?>();

    public SavedView? Current => Items.FirstOrDefault(v => v.Active);

    /// <summary>The current view can be saved: it differs from the list and is not one of the app itself.</summary>
    public bool CanSave => SaveAction is not null && Current is { Changed: true, Fixed: false };

    /// <summary>There is a view that can be moved, renamed or deleted.</summary>
    public bool CanManage => ManageAction is not null && Items.Any(v => !v.Fixed);

    public IEnumerable<KeyValuePair<string, string?>> State => Keep.Where(p => !string.IsNullOrEmpty(p.Value) && p.Key != "view");

    private string? _label;
}

/// <summary>One column of a table in the dialog "Columns". A <see cref="Fixed"/> column (the one that names the row) is always shown.</summary>
public sealed record ColumnChoice(string Key, string Label, bool Visible, bool Fixed = false);

/// <summary>
/// Everything the partial <c>_MatColumns</c> needs: the dialog "Columns" of a list. Its form is a GET with one <c>cols</c> per chosen column, in the order of the rows; <see cref="ListQuery.Columns"/> reads
/// them. The button that opens it is drawn by the toolbar when <see cref="ToolbarModel.ColumnsDialogId"/> is <see cref="DialogId"/>.
/// </summary>
public sealed class ColumnsModel
{
    /// <summary>What every id of the dialog starts with.</summary>
    public required string Id { get; init; }

    public required string Action { get; init; }

    /// <summary>The columns in the order they are shown in, the hidden ones behind them.</summary>
    public required IReadOnlyList<ColumnChoice> Columns { get; init; }

    /// <summary>The address of the list with its own columns: the state without <c>cols</c>.</summary>
    public required string ResetUrl { get; init; }

    /// <summary>The state of the list that must survive an "Übernehmen" (search, filters, sort, view), without the page. A key <c>cols</c> is left out.</summary>
    public IReadOnlyDictionary<string, string?> Keep { get; init; } = new Dictionary<string, string?>();

    public string DialogId => Id + "-columns";

    public IEnumerable<KeyValuePair<string, string?>> State => Keep.Where(p => !string.IsNullOrEmpty(p.Value) && p.Key != "cols");
}
