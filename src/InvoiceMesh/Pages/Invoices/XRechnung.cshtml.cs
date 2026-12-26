using InvoiceMesh.Core.Extraction;
using InvoiceMesh.Core.Output;
using InvoiceMesh.Core.Semantics;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Documents;
using InvoiceMesh.Services.Suppliers;
using InvoiceMesh.UiKit;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Invoices;

/// <summary>
/// Everything an XRechnung of a document still needs in one form beside the original, with one "Speichern". What follows from the rest of the invoice stands in the fields as a proposal with its
/// reason; nothing is saved that the person did not see.
/// </summary>
public sealed class XRechnungModel(InvoiceService invoices, PreviewService previews, NavCounts counts) : InvoicePage(invoices)
{
    /// <summary>One field; the value of several lines is one field with all their keys.</summary>
    public sealed record Entry(XRechnungGap Gap, string Name, string Keys, string Label, string? Value, string? Hint);

    public sealed record Part(string Title, IReadOnlyList<Entry> Entries);

    protected override string TabKey => "document";

    public Preview Preview { get; private set; } = Preview.None;

    public IReadOnlyList<Part> Parts { get; private set; } = [];

    /// <summary>What cannot be answered with a value here, each with the page where it can.</summary>
    public IReadOnlyList<ReviewTask> Others { get; private set; } = [];

    public bool HasProposals { get; private set; }

    /// <summary>The supplier is known, but nobody has seen these accounts on an earlier invoice yet. Whoever saves the form was told.</summary>
    public IReadOnlyList<string> NewAccounts { get; private set; } = [];

    /// <summary>The page came back only because of a new account: saving once more takes everything as it is.</summary>
    public bool IsHeldByAccount { get; private set; }

    public bool IsRefused { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        if (!await LoadAsync())
        {
            return NotFound();
        }

        if (!CanPrepareXRechnung)
        {
            return RedirectToPage("/Invoices/Files", new { id = Id });
        }

        await ShowAsync(null);
        return Page();
    }

    /// <param name="typed">What the person typed, when the page comes back with it.</param>
    private async Task ShowAsync(Func<string, string?>? typed)
    {
        Head("XRechnung vorbereiten", Title, ("Belege", "/Invoices"), (Title, $"/Invoices/Details?id={Id}"), ("XRechnung", null));
        ViewData["ActiveHref"] = "/Invoices";
        ViewData["Tabs"] = null;
        ViewData["TitlePill"] = null;
        ViewData["Width"] = "wide";
        ViewData["PageClass"] = "im-workpage";
        Preview = await previews.GetAsync(Ctx, HttpContext.RequestAborted);
        var (gaps, accounts) = await Invoices.XRechnungFormAsync(Ctx, HttpContext.RequestAborted);
        NewAccounts = [.. NewAccounts.Union(accounts)];
        Parts = [.. gaps.Values.GroupBy(TitleOf).Select(g => new Part(g.Key, [.. g.Select(gap => EntryOf(gap, typed))]))];
        Others = [.. DocumentFindings.ToDo(Ctx, gaps.Others).Select(f => new ReviewTask(f.Severity, DocumentFindings.TitleOf(f), DocumentFindings.TextOf(f), null, DocumentFindings.LinkOf(Id, f, Ctx.Corrected), f.RuleId))];
        HasProposals = typed is null && gaps.Values.Any(g => g.Proposal is not null);
    }

    /// <summary>The section a field stands in: a line by its number, everything of the document by the part it belongs to.</summary>
    private static string TitleOf(XRechnungGap gap)
        => gap.Keys.Count > 1 ? "Positionen"
            : SemanticDocument.TryParseItemKey(gap.Keys[0], out var group, out var index, out _) ? DocumentEdit.NameOf($"{group}[{index + 1}]")
            : SemanticCatalog.Field(gap.Id)?.Section ?? "Rechnung";

    private static Entry EntryOf(XRechnungGap gap, Func<string, string?>? typed)
    {
        var name = NameOf(gap.Keys[0]);
        var hint = gap.Proposal is not null ? $"Vorschlag: {gap.Reason?.TrimEnd('.')}." : gap.Rule is { } rule && (gap.Current is not null || gap.IsConditional || HasAlternative(rule)) ? FindingText.Plain(rule) : null;
        if (gap.Keys.Count > 1)
        {
            hint = $"Für {gap.Keys.Count} Positionen.{(hint is null ? "" : " " + hint)}";
        }

        return new Entry(gap, name, string.Join(' ', gap.Keys), ValueText.ShortLabel(gap.Id), typed is null ? gap.Current ?? gap.Proposal : typed(name), hint);
    }

    private static bool HasAlternative(Core.Validation.Finding rule) => rule.Message.Contains(" oder ", StringComparison.Ordinal) || rule.Message.Contains("bei Behörden", StringComparison.Ordinal);

    private static string NameOf(string key) => "v:" + key;

    private static bool IsAccount(string text) => InvoiceParties.AccountOf(text) == text;

    /// <summary>Saves what is filled in; what is still empty stays on the page.</summary>
    /// <param name="keys">For each field the values it stands for.</param>
    /// <param name="accounts">The new accounts the form named.</param>
    public async Task<IActionResult> OnPostAsync(string[] keys, string? opened, string[] accounts)
    {
        if (!await LoadAsync())
        {
            return NotFound();
        }

        var ct = HttpContext.RequestAborted;
        var shown = await Invoices.ShownAsync(Ctx, FormState.Parse(opened), CorrectionScope.Source, ct);
        var changes = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var places in keys.Select(k => k.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Where(p => p.Length > 0 && p.All(DocumentFindings.IsValue)))
        {
            var id = places[0][(places[0].LastIndexOf('/') + 1)..];
            string? typed = Request.Form[NameOf(places[0])];
            if (string.IsNullOrWhiteSpace(typed))
            {
                continue;
            }

            var value = ValueText.Parse(id, typed, out var problem);
            if (problem is not null)
            {
                ModelState.AddModelError(NameOf(places[0]), problem);
            }

            foreach (var key in places.Where(k => !ValueText.IsUntouched(id, shown(k), typed)))
            {
                changes[key] = value;
                names[key] = NameOf(places[0]);
            }
        }

        if (!ModelState.IsValid)
        {
            return await RefuseAsync();
        }

        string? remembered;
        try
        {
            var result = await Invoices.EditAsync(Doc, new DocumentEdit(CorrectionScope.Source, changes) { Reason = "Für die XRechnung", Shown = shown, SeenAccounts = accounts }, ct);
            remembered = result.Remembered;
            if (result.Conflicts.Count > 0)
            {
                await LoadAsync();
                foreach (var c in result.Conflicts)
                {
                    ModelState.AddModelError(names.GetValueOrDefault(c.Key, NameOf(c.Key)), ConflictText(c, ValueText.Of(c.Key[(c.Key.LastIndexOf('/') + 1)..], c.Now, Ctx.Corrected.Get("BT-5"))));
                }

                return await RefuseAsync();
            }

            if (result.NewAccounts.Count > 0)
            {
                (NewAccounts, IsHeldByAccount) = ([.. accounts.Where(IsAccount).Union(result.NewAccounts)], true);
                return await RefuseAsync();
            }

            counts.Invalidate();
        }
        catch (Exception ex) when (ex is InvoiceException or DefinitionException)
        {
            FlashError(ex.Message);
            return RedirectToPage(new { id = Id });
        }

        await LoadAsync();
        Flash((Doc.XRechnungReady ? "Alle Angaben sind da. Du kannst die XRechnung jetzt erstellen." : changes.Count == 0 ? "Es fehlen noch Angaben." : "Gespeichert. Es fehlen noch Angaben.") + RememberedText(remembered));
        return Doc.XRechnungReady ? Back("/Invoices/Files") : RedirectToPage(new { id = Id });
    }

    private async Task<IActionResult> RefuseAsync()
    {
        IsRefused = true;
        await ShowAsync(name => Request.Form[name]);
        return Page();
    }
}
