using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.UiKit;
using MatUi.Razor;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Exports;

/// <summary>
/// Exporting: which documents (?ids= from the list, ?view= for one of its views, a period, everything), which profile, the first rows of the file, and the
/// download. The choice is shown at once; there is no step in between.
/// </summary>
public sealed class IndexModel(ExportService exports, TimeProvider clock) : PageModelBase
{
    /// <summary>The documents ticked in the list, separated by commas.</summary>
    [BindProperty(SupportsGet = true, Name = "ids")]
    public string? Ids { get; set; }

    /// <summary>Where the page was opened from: review, done.</summary>
    [BindProperty(SupportsGet = true, Name = "view")]
    public string? View { get; set; }

    [BindProperty(SupportsGet = true, Name = "profile")]
    public long? ProfileId { get; set; }

    [BindProperty(SupportsGet = true, Name = "scope")]
    public ExportScope? Scope { get; set; }

    [BindProperty(SupportsGet = true, Name = "from")]
    public DateOnly? From { get; set; }

    [BindProperty(SupportsGet = true, Name = "to")]
    public DateOnly? To { get; set; }

    /// <summary>invoice: the date of the invoice; receipt: the day it came in.</summary>
    [BindProperty(SupportsGet = true, Name = "by")]
    public string By { get; set; } = "invoice";

    [BindProperty(SupportsGet = true, Name = "valid")]
    public bool OnlyValid { get; set; } = true;

    public ExportProfile? Profile { get; private set; }

    public List<Choice> Profiles { get; private set; } = [];

    public List<Choice> Scopes { get; private set; } = [];

    public ExportPreview? Preview { get; private set; }

    /// <summary>How many documents of the choice are left out because they are invalid.</summary>
    public int Invalid { get; private set; }

    /// <summary>How many are left out because the same file came in twice and nobody has decided about it.</summary>
    public int Doubles { get; private set; }

    /// <summary>There is no document at all yet.</summary>
    public bool IsEmpty { get; private set; }

    /// <summary>What to say when no document fits.</summary>
    public string Nothing { get; private set; } = "Wähle andere Belege.";

    public string? Problem { get; private set; }

    private IReadOnlyList<long> Selected => IdList.Parse(Ids);

    private ExportChoice Choice => new(Scope!.Value, Selected, From, To, By == "receipt", OnlyValid);

    public async Task<IActionResult> OnGetAsync()
    {
        if (Scope is null && Enum.TryParse<ExportScope>(View, ignoreCase: true, out var view) && view is ExportScope.Review or ExportScope.Done)
        {
            Scope = view;
            // Whoever comes from the documents to look at wants to have them, and most of them are there because they are invalid.
            OnlyValid = view != ExportScope.Review;
        }

        if (From is null && To is null)
        {
            // Whoever wants a period mostly wants the month that is over.
            var month = Fmt.Today(clock);
            To = month.AddDays(-month.Day);
            From = To.Value.AddDays(1 - To.Value.Day);
        }

        await LoadAsync();
        return Page();
    }

    /// <summary>The page with another choice (exchange.js takes the parts that change out of it).</summary>
    public async Task<IActionResult> OnPostPreviewAsync()
    {
        await LoadAsync();
        return Page();
    }

    public async Task<IActionResult> OnPostDownloadAsync()
    {
        await LoadAsync();
        if (Profile is null)
        {
            return Page();
        }

        try
        {
            var file = await exports.DownloadAsync(Profile, Choice, HttpContext.RequestAborted);
            Response.Headers.CacheControl = "no-store";
            return File(file.Bytes, file.ContentType, file.FileName);
        }
        catch (DefinitionException ex)
        {
            Problem = ex.Message;
            return Page();
        }
    }

    private async Task LoadAsync()
    {
        Head("Exporte", null, ("Exporte", null));
        ViewData["Tabs"] = ExportTabs.Of("now", User.IsInRole(nameof(UserRole.Admin)));
        ViewData["ActiveHref"] = "/Exports";
        var ct = HttpContext.RequestAborted;
        Profile = (ProfileId is { } id ? await exports.FindAsync(id, ct) : null) ?? await exports.LastUsedAsync(ct);
        if (Profile is null)
        {
            return;
        }

        ProfileId = Profile.Id;
        Profiles = [.. (await exports.ProfilesAsync(ct)).Select(p => new Choice(p.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), p.Name))];
        if (Scope is null || (Scope == ExportScope.Selected && Selected.Count == 0) || (Scope == ExportScope.New && Profile.LastExportDate is null))
        {
            Scope = Selected.Count > 0 ? ExportScope.Selected : ExportScope.New;
            if (Scope == ExportScope.New && (Profile.LastExportDate is null || await exports.CountAsync(Choice, Profile, ct) == 0))
            {
                Scope = ExportScope.All;
            }
        }

        async Task<string> Label(string text, ExportScope scope) => $"{text} ({Fmt.Integer(await exports.CountAsync(Choice with { Scope = scope }, Profile, ct))})";
        Scopes = [];
        if (Selected.Count > 0)
        {
            Scopes.Add(new Choice(nameof(ExportScope.Selected), await Label("Ausgewählte", ExportScope.Selected)));
        }

        if (Profile.LastExportDate is { } last)
        {
            Scopes.Add(new Choice(nameof(ExportScope.New), await Label("Neue und geänderte", ExportScope.New), $"seit dem Export am {Fmt.Moment(last)}"));
        }

        Scopes.Add(new Choice(nameof(ExportScope.All), await Label("Alle", ExportScope.All)));
        Scopes.Add(new Choice(nameof(ExportScope.Done), await Label("Fertige", ExportScope.Done)));
        Scopes.Add(new Choice(nameof(ExportScope.Review), await Label("Zu prüfen", ExportScope.Review)));
        Scopes.Add(new Choice(nameof(ExportScope.Period), "Zeitraum"));

        try
        {
            var ids = await exports.SelectAsync(Choice, Profile, ct);
            Preview = await exports.PreviewAsync(Profile.TargetSchemaId, ExportService.Options(Profile), ids, ct);
            Nothing = Scope == ExportScope.New && Profile.LastExportDate is { } since ? $"Seit dem Export am {Fmt.Moment(since)} ist nichts Neues da." : Nothing;

            // Everything that is left out is said, each document once: a double counts as a double, whether it is valid or not.
            var decided = await exports.CountAsync(Choice with { OnlyValid = false }, Profile, ct);
            Invalid = Scope == ExportScope.Selected || !OnlyValid ? 0 : decided - ids.Count;
            Doubles = await exports.CountAsync(Choice with { OnlyValid = false, WithDoubles = true }, Profile, ct) - decided;
            IsEmpty = ids.Count == 0 && await exports.CountAsync(new ExportChoice(ExportScope.All, [], OnlyValid: false, WithDoubles: true), Profile, ct) == 0;
        }
        catch (DefinitionException ex)
        {
            Problem = ex.Message;
        }
    }
}
