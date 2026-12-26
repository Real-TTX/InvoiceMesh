using System.Globalization;
using InvoiceMesh.Core.Mapping;
using InvoiceMesh.Core.Schemas;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.UiKit;
using MatUi.Razor;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Schemas;

/// <summary>
/// What the pages of one list of fields share: the fields and their sources as they are worked on, the tabs, the draft, and the document everything is tried with. Which document that is
/// stays remembered in a cookie, so it is chosen once and not on every page.
/// </summary>
public abstract class SchemaPage(DefinitionEditor editor, DefinitionPreview preview) : PageModelBase
{
    private const string SampleCookie = "im-sample";

    [BindProperty(SupportsGet = true)]
    public long Id { get; set; }

    /// <summary>The mapping that is worked on when it is not the one for every format.</summary>
    [BindProperty(SupportsGet = true, Name = "fuer")]
    public long? For { get; set; }

    /// <summary>The document chosen just now.</summary>
    [BindProperty(SupportsGet = true, Name = "beispiel")]
    public long? SampleId { get; set; }

    public SchemaWork Work { get; private set; } = null!;

    public InvoiceContext? Sample { get; private set; }

    public MappingInput? SampleInput { get; private set; }

    public IReadOnlyList<Choice> SampleChoices { get; private set; } = [];

    protected DefinitionEditor Editor => editor;

    protected DefinitionPreview Preview => preview;

    protected abstract string TabKey { get; }

    protected CancellationToken Aborted => HttpContext.RequestAborted;

    /// <summary>The query that keeps the mapping that is worked on, for the links between the pages.</summary>
    public string ForQuery => For is null ? "" : $"&fuer={For}";

    public string EditUrl => $"/Schemas/Edit?id={Id}{ForQuery}";

    protected async Task<bool> LoadAsync(string? title = null)
    {
        if (await editor.WorkAsync(Id, For, Aborted) is not { } work)
        {
            return false;
        }

        Work = work;
        For = work.IsVariant ? work.Mapping.Set.Id : null;
        var name = work.Schema.Name;
        Head(title ?? name, null, title is null ? [("Meine Felder", "/Schemas"), (name, null)] : [("Meine Felder", "/Schemas"), (name, EditUrl), (title, null)]);
        ViewData["ActiveHref"] = "/Schemas";
        if (title is null)
        {
            ViewData["TitlePill"] = StatePill(work);
            ViewData["Tabs"] = new LinkTabsModel("Bereiche der Felder",
            [
                new("fields", "Felder", EditUrl, "columns"),
                new("test", "Testen", $"/Schemas/Test?id={Id}{ForQuery}", "flask"),
                new("versions", "Versionen", $"/Schemas/Versions?id={Id}", "history"),
                new("settings", "Einstellungen", $"/Schemas/Settings?id={Id}", "settings"),
            ], TabKey);
        }

        return true;
    }

    public static Microsoft.AspNetCore.Html.IHtmlContent StatePill(SchemaWork work) => StatePill(work.Active is not null, work.HasDraft);

    public static Microsoft.AspNetCore.Html.IHtmlContent StatePill(bool isActive, bool hasDraft)
        => !isActive ? Ui.Pill("Noch nicht aktiv", "warn", "clock") : Labels.Pill(hasDraft ? VersionState.Draft : VersionState.Active);

    /// <summary>Loads the document the fields are tried with, and the choice of others.</summary>
    protected async Task LoadSampleAsync()
    {
        var set = Work.IsVariant ? Work.Mapping.Set : null;
        var wanted = SampleId ?? (long.TryParse(Request.Cookies[SampleCookie], NumberStyles.None, CultureInfo.InvariantCulture, out var kept) ? kept : null);
        Sample = await preview.SampleAsync(wanted, set, Aborted);
        SampleInput = Sample is null ? null : DefinitionPreview.InputOf(Sample);
        SampleChoices = [.. (await preview.SamplesAsync(set, Aborted)).Select(s => new Choice(s.Id.ToString(CultureInfo.InvariantCulture), s.Title, s.Hint))];
        if (SampleId is not null && Sample is not null)
        {
            Response.Cookies.Append(SampleCookie, Sample.Doc.Id.ToString(CultureInfo.InvariantCulture), new CookieOptions { HttpOnly = true, SameSite = SameSiteMode.Lax, Secure = Request.IsHttps, MaxAge = TimeSpan.FromDays(90), IsEssential = true });
        }
    }

    /// <summary>The outcome of the sample document: with the mapping that is worked on, whatever the format of the document says.</summary>
    protected NormalizationResult? TryOut(SchemaDefinition? schema = null, MappingDefinition? mapping = null)
        => Sample is null ? null : InvoiceService.NormalizeInMemory(Sample, schema ?? Work.Definition, mapping ?? (Work.IsVariant ? Work.Mapping : DefinitionPreview.MappingFor(Work, Sample.Format)).Definition, Id, Work.Renames);

    protected static async Task<string?> TryAsync(Func<Task> action)
    {
        try
        {
            await action();
            return null;
        }
        catch (DefinitionException ex)
        {
            return ex.Message;
        }
    }
}
