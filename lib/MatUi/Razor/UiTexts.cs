// MatUi's Razor helpers (MatUi.Razor): the markup of the toolkit for the .NET apps, drawn on the server. Generic: no app, no host in it.
using System.Collections.Frozen;
using System.Globalization;
using Microsoft.Extensions.DependencyInjection;

namespace MatUi.Razor;

/// <summary>
/// The texts of MatUi's Razor helpers in German and English (and any language an app adds), one table for the process. Every helper, partial, model
/// and the dates and numbers read their words here, never a literal.
/// <list type="bullet">
/// <item><b>Which language:</b> <see cref="Language"/> when the app fixed one, else the two letters of the request's
/// <see cref="CultureInfo.CurrentUICulture"/> when the table knows them, else <see cref="FallbackLanguage"/> (German: a host without a culture – MatCloud runs
/// with invariant globalization – draws what it always drew).</item>
/// <item><b>An app's own words:</b> <see cref="Add(string, string, string)"/> (or <c>services.AddMatUiTexts(…)</c>) overrides a text or adds a language,
/// without a copy of the toolkit. A key missing in the language falls back to the fallback language, then English, then the key itself (a test holds every
/// built-in key to both languages).</item>
/// </list>
/// Placeholders are <c>{0}</c>, <c>{1}</c> (<see cref="Format"/>). Keys: <c>Area.Thing</c> (<see cref="BuiltIn"/>).
/// </summary>
public static class UiTexts
{
    private static readonly Lock Gate = new();
    private static FrozenDictionary<string, FrozenDictionary<string, string>> _table = Build(BuiltInTable(), []);
    private static readonly Dictionary<string, Dictionary<string, string>> Added = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A language the app fixes for every request (two letters), or null: the request's UI culture decides.</summary>
    public static string? Language { get; set; }

    /// <summary>The language when the UI culture names none the table knows (invariant, or a language without texts). German.</summary>
    public static string FallbackLanguage { get; set; } = "de";

    /// <summary>The built-in texts: key → language → text.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> BuiltIn { get; } =
        BuiltInTable().ToFrozenDictionary(e => e.Key, e => (IReadOnlyDictionary<string, string>)e.Value.ToFrozenDictionary(StringComparer.Ordinal), StringComparer.Ordinal);

    /// <summary>The language of the texts now (for this request).</summary>
    public static string Current
    {
        get
        {
            if (Language is { Length: > 0 } fixedLanguage)
            {
                return fixedLanguage.ToLowerInvariant();
            }

            var culture = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
            return _table.ContainsKey(culture) ? culture : FallbackLanguage;
        }
    }

    /// <summary>The text of a key in the language now.</summary>
    public static string Get(string key) => Get(key, Current);

    /// <summary>The text of a key in a language (falls back to <see cref="FallbackLanguage"/>, then English, then the key).</summary>
    public static string Get(string key, string language)
    {
        var table = _table;
        foreach (var candidate in new[] { language.ToLowerInvariant(), FallbackLanguage, "en" })
        {
            if (table.TryGetValue(candidate, out var texts) && texts.TryGetValue(key, out var text))
            {
                return text;
            }
        }

        return key;
    }

    /// <summary>A text with its placeholders filled in (invariant formatting of the arguments: format numbers with <see cref="UiHtml.Number"/> first).</summary>
    public static string Format(string key, params object?[] args) => string.Format(CultureInfo.InvariantCulture, Get(key), args);

    /// <summary>Overrides one text of a language or adds it (a language that is new becomes one the UI culture can choose).</summary>
    public static void Add(string language, string key, string text) => Add(language, new Dictionary<string, string> { [key] = text });

    /// <summary>Overrides or adds the texts of a language.</summary>
    public static void Add(string language, IReadOnlyDictionary<string, string> texts)
    {
        lock (Gate)
        {
            var lang = language.ToLowerInvariant();
            if (!Added.TryGetValue(lang, out var own))
            {
                own = new Dictionary<string, string>(StringComparer.Ordinal);
                Added[lang] = own;
            }

            foreach (var (key, text) in texts)
            {
                own[key] = text;
            }

            _table = Build(BuiltInTable(), Added);
        }
    }

    /// <summary>Takes back every text an app added and the fixed language (tests).</summary>
    public static void Reset()
    {
        lock (Gate)
        {
            Added.Clear();
            Language = null;
            FallbackLanguage = "de";
            _table = Build(BuiltInTable(), Added);
        }
    }

    /// <summary>
    /// The app's words for MatUi's Razor helpers, at its start: <c>services.AddMatUiTexts(t =&gt; t.Set("en", "Toolbar.Filter", "Filters"))</c>, or fix the
    /// language for every request (<see cref="UiTextsOptions.Language"/>). The table is the process's: what several libraries add adds up, the last one wins.
    /// </summary>
    public static IServiceCollection AddMatUiTexts(this IServiceCollection services, Action<UiTextsOptions> configure)
    {
        var options = new UiTextsOptions();
        configure(options);
        if (options.Language is not null)
        {
            Language = options.Language;
        }

        if (options.FallbackLanguage is not null)
        {
            FallbackLanguage = options.FallbackLanguage;
        }

        foreach (var (language, texts) in options.Texts)
        {
            Add(language, texts);
        }

        return services;
    }

    private static FrozenDictionary<string, FrozenDictionary<string, string>> Build(
        Dictionary<string, Dictionary<string, string>> builtIn, Dictionary<string, Dictionary<string, string>> added)
    {
        var byLanguage = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, texts) in builtIn)
        {
            foreach (var (language, text) in texts)
            {
                if (!byLanguage.TryGetValue(language, out var table))
                {
                    byLanguage[language] = table = new Dictionary<string, string>(StringComparer.Ordinal);
                }

                table[key] = text;
            }
        }

        foreach (var (language, texts) in added)
        {
            if (!byLanguage.TryGetValue(language, out var table))
            {
                byLanguage[language] = table = new Dictionary<string, string>(StringComparer.Ordinal);
            }

            foreach (var (key, text) in texts)
            {
                table[key] = text;
            }
        }

        return byLanguage.ToFrozenDictionary(e => e.Key, e => e.Value.ToFrozenDictionary(StringComparer.Ordinal), StringComparer.OrdinalIgnoreCase);
    }

    private static Dictionary<string, Dictionary<string, string>> BuiltInTable()
    {
        var table = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        void T(string key, string de, string en) => table[key] = new Dictionary<string, string>(StringComparer.Ordinal) { ["de"] = de, ["en"] = en };

        // the form field
        T("Field.Required", "Bitte ausfüllen.", "Please fill in this field.");
        T("Field.Optional", "(optional)", "(optional)");
        T("Field.CodeDigits", "Der Code hat {0} Ziffern.", "The code has {0} digits.");

        // the buttons under a form
        T("Buttons.Back", "Zurück", "Back");
        T("Buttons.Delete", "Löschen", "Delete");
        T("Buttons.DeleteConfirm", "Wirklich löschen?", "Delete it for good?");

        // the page base
        T("Page.Failed", "Das hat nicht geklappt.", "That did not work.");

        // the tab bar
        T("Tabs.Label", "Bereiche", "Sections");

        // the toolbar of a list
        T("Toolbar.List", "Liste", "List");
        T("Toolbar.Search", "Suchen", "Search");
        T("Toolbar.NewestFirst", "Neueste zuerst", "Newest first");
        T("Toolbar.OldestFirst", "Älteste zuerst", "Oldest first");
        T("Toolbar.Items", "Einträge", "entries");
        T("Toolbar.Item", "Eintrag", "entry");
        T("Toolbar.OneOf", "1 {0}", "1 {0}");
        T("Toolbar.Many", "{0} {1}", "{0} {1}");
        T("Toolbar.SomeOf", "{0} von {1}", "{0} of {1}");
        T("Toolbar.Tools", "Werkzeuge: {0}", "Tools: {0}");
        T("Toolbar.SearchIn", "{0} durchsuchen", "Search {0}");
        T("Toolbar.Filter", "Filter", "Filter");
        T("Toolbar.Sort", "Sortieren", "Sort");
        T("Toolbar.Views", "Ansicht", "View");
        T("Toolbar.ActiveFilters", "Aktive Filter", "Active filters");
        T("Toolbar.RemoveFilter", "Filter {0} entfernen", "Remove the filter {0}");
        T("Toolbar.All", "Alle", "All");
        T("Toolbar.Apply", "Anwenden", "Apply");
        T("Toolbar.ResetAll", "Alles zurücksetzen", "Reset all");
        T("Toolbar.SortBy", "Sortieren nach", "Sort by");
        T("Toolbar.Order", "Reihenfolge", "Order");
        T("Toolbar.Default", "Standard", "Default");

        // the saved views of a list and the choice of its columns
        T("Views.Label", "Ansichten", "Views");
        T("Views.Changed", "geändert", "changed");
        T("Views.Save", "Ansicht speichern", "Save view");
        T("Views.New", "Neue Ansicht", "New view");
        T("Views.Create", "Speichern", "Save");
        T("Views.Name", "Name", "Name");
        T("Views.Shared", "Für alle sichtbar", "Visible to everyone");
        T("Views.Default", "Als Standard öffnen", "Open by default");
        T("Views.Manage", "Ansichten", "Views");
        T("Views.IsDefault", "Standard", "Default");
        T("Views.IsShared", "für alle", "for everyone");
        T("Views.Move", "{0} verschieben", "Move {0}");
        T("Views.MoveTip", "Verschieben", "Move");
        T("Views.Rename", "Umbenennen", "Rename");
        T("Views.RenameOne", "{0} umbenennen", "Rename {0}");
        T("Views.Delete", "Löschen", "Delete");
        T("Views.DeleteOne", "{0} löschen", "Delete {0}");
        T("Views.DeleteConfirm", "Ansicht „{0}“ löschen?", "Delete the view “{0}”?");
        T("Views.Apply", "Übernehmen", "Apply");
        T("Columns.Title", "Spalten", "Columns");
        T("Columns.Fixed", "immer da", "always shown");
        T("Columns.Move", "{0} verschieben", "Move {0}");
        T("Columns.MoveTip", "Verschieben", "Move");
        T("Columns.Apply", "Übernehmen", "Apply");
        T("Columns.Reset", "Zurücksetzen", "Reset");

        // dialogs
        T("Dialog.Close", "Schließen", "Close");
        T("Dialog.Cancel", "Abbrechen", "Cancel");

        // the pager
        T("Pager.Label", "Seiten", "Pages");
        T("Pager.Range", "{0}–{1} von {2}", "{0}–{1} of {2}");
        T("Pager.Previous", "Vorige Seite", "Previous page");
        T("Pager.Next", "Nächste Seite", "Next page");
        T("Pager.Page", "Seite {0}", "Page {0}");

        // the empty state, the form summary
        T("Empty.Reset", "Filter zurücksetzen", "Reset the filters");
        T("Summary.Title", "Bitte prüfen", "Please check");

        // numbers and sizes
        T("Number.Group", ".", ",");
        T("Number.Decimal", ",", ".");

        // dates
        T("Dates.Months", "Jan.|Feb.|März|Apr.|Mai|Juni|Juli|Aug.|Sep.|Okt.|Nov.|Dez.", "Jan|Feb|Mar|Apr|May|Jun|Jul|Aug|Sep|Oct|Nov|Dec");
        T("Dates.Weekdays", "Sonntag|Montag|Dienstag|Mittwoch|Donnerstag|Freitag|Samstag", "Sunday|Monday|Tuesday|Wednesday|Thursday|Friday|Saturday");
        T("Dates.Today", "Heute", "Today");
        T("Dates.Yesterday", "Gestern", "Yesterday");
        T("Dates.YesterdayAt", "Gestern, {0}", "Yesterday, {0}");
        T("Dates.Day", "{0}. {1}", "{1} {0}");
        T("Dates.DayYear", "{0}. {1} {2}", "{1} {0}, {2}");
        T("Dates.At", "{0}, {1}", "{0}, {1}");
        T("Dates.Stamp", "dd.MM.yyyy, HH:mm", "yyyy-MM-dd, HH:mm");
        T("Dates.JustNow", "gerade eben", "just now");
        T("Dates.MinuteAgo", "vor 1 Minute", "1 minute ago");
        T("Dates.MinutesAgo", "vor {0} Minuten", "{0} minutes ago");
        T("Dates.HourAgo", "vor 1 Stunde", "1 hour ago");
        T("Dates.HoursAgo", "vor {0} Stunden", "{0} hours ago");
        T("Dates.DayAgo", "vor 1 Tag", "1 day ago");
        T("Dates.DaysAgo", "vor {0} Tagen", "{0} days ago");
        return table;
    }
}

/// <summary>What an app gives <see cref="UiTexts.AddMatUiTexts"/>: its own texts per language, a fixed language, the fallback language.</summary>
public sealed class UiTextsOptions
{
    /// <summary>Every request in this language (two letters); null: the UI culture decides.</summary>
    public string? Language { get; set; }

    /// <summary>The language when the UI culture names none the table knows; null keeps German.</summary>
    public string? FallbackLanguage { get; set; }

    internal Dictionary<string, Dictionary<string, string>> Texts { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>One text of a language (overrides the toolkit's, or adds a language).</summary>
    public UiTextsOptions Set(string language, string key, string text)
    {
        if (!Texts.TryGetValue(language, out var texts))
        {
            Texts[language] = texts = new Dictionary<string, string>(StringComparer.Ordinal);
        }

        texts[key] = text;
        return this;
    }
}
