using InvoiceMesh.Core.Extraction;
using InvoiceMesh.Core.Formats;
using InvoiceMesh.Core.Semantics;
using InvoiceMesh.Core.Validation;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Documents;
using InvoiceMesh.UiKit;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Invoices;

/// <summary>
/// One line of an invoice (or a row of the VAT, an allowance, a charge) on a page of its own, beside the original. Only what a person changes becomes a correction; "Speichern und
/// nächste" goes through the lines one after the other, after the last one a new one can be entered.
/// </summary>
public sealed class ItemModel(InvoiceService invoices, PreviewService previews, NavCounts counts) : InvoicePage(invoices)
{
    public sealed record Field(string Id, string? Value);

    /// <summary>What a person fills in or checks as a rule; everything else of the group is below "Weitere Angaben".</summary>
    private static readonly Dictionary<string, (string Name, string[] Main)> Groups = new(StringComparer.OrdinalIgnoreCase)
    {
        [SemanticCatalog.Lines] = ("Position", ["BT-153", "BT-129", "BT-130", "BT-146", "BT-131", "BT-151", "BT-152"]),
        [SemanticCatalog.VatBreakdown] = ("Umsatzsteuer", ["BT-118", "BT-119", "BT-116", "BT-117"]),
        [SemanticCatalog.Allowances] = ("Nachlass", ["BT-97", "BT-92", "BT-95", "BT-96"]),
        [SemanticCatalog.Charges] = ("Zuschlag", ["BT-104", "BT-99", "BT-102", "BT-103"]),
    };

    protected override string TabKey => "document";

    [BindProperty(SupportsGet = true)]
    public string Group { get; set; } = "";

    /// <summary>The number of the item, from 1; null for a new one.</summary>
    [BindProperty(SupportsGet = true, Name = "n")]
    public int? Number { get; set; }

    public Preview Preview { get; private set; } = Preview.None;

    public IReadOnlyList<Field> Main { get; private set; } = [];

    public IReadOnlyList<Field> More { get; private set; } = [];

    public IReadOnlyList<TextLineBox> Marks { get; private set; } = [];

    public IReadOnlyList<(bool IsError, string Text)> Problems { get; private set; } = [];

    public bool IsNew { get; private set; }

    /// <summary>Values of it were read with doubt; saving the page says that a person has looked at them.</summary>
    public bool IsUnsure { get; private set; }

    public bool HasNext { get; private set; }

    public string Name => $"{Groups[Group].Name} {Number}";

    public bool ShowsInBrowser => Doc.FileKind == nameof(FileKind.Pdf) || (Doc.FileKind == nameof(FileKind.Image) && Doc.ContentType != "image/tiff");

    private async Task<bool> LoadItemAsync()
    {
        if (!Groups.ContainsKey(Group) || !await LoadAsync() || Ctx.Extraction is null)
        {
            return false;
        }

        var count = Ctx.Corrected.Items(Group).Count;
        IsNew = Number is null || Number == count + 1;
        Number ??= count + 1;
        HasNext = Number < count;
        return Number >= 1 && Number <= count + 1;
    }

    private string Key(string field) => SemanticDocument.ItemKey(Group, Number!.Value - 1, field);

    public async Task<IActionResult> OnGetAsync()
    {
        if (!await LoadItemAsync())
        {
            return NotFound();
        }

        await ShowAsync(id => Ctx.Corrected.Lookup(Key(id))?.Value);
        return Page();
    }

    private async Task ShowAsync(Func<string, string?> value)
    {
        var (name, main) = Groups[Group];
        Head(IsNew ? $"{name} hinzufügen" : $"{name} {Number}", Title, ("Belege", "/Invoices"), (Title, $"/Invoices/Details?id={Id}"), (IsNew ? "Neu" : $"{name} {Number}", null));
        ViewData["ActiveHref"] = "/Invoices";
        ViewData["Tabs"] = null;
        ViewData["TitlePill"] = null;
        ViewData["Width"] = "wide";
        ViewData["PageClass"] = "im-workpage";
        Preview = await previews.GetAsync(Ctx, HttpContext.RequestAborted);
        var review = new DocumentReview(Ctx, Preview.Lines);
        Main = [.. main.Select(f => new Field(f, value(f)))];
        More = [.. SemanticCatalog.FieldsOf(Group).Select(f => f.Id).Except(main).Select(f => new Field(f, value(f)))];
        Marks = [.. review.Groups.First(g => string.Equals(g.Group, Group, StringComparison.OrdinalIgnoreCase)).Items.FirstOrDefault(i => i.Number == Number)?.Marks ?? []];
        var prefix = $"{Group}[{Number}]/";
        IsUnsure = review.Groups.First(g => string.Equals(g.Group, Group, StringComparison.OrdinalIgnoreCase)).Unsure.Any(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        Problems = [.. (Ctx.ValidationReport?.Findings ?? []).Where(f => f.Severity != Severity.Info && f.RuleId != "PLAUS-UNSURE" && f.Location?.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) == true)
            .Select(f => (f.Severity == Severity.Error, FindingText.Plain(f)))];
    }

    /// <summary>Saves what changed. False: something does not have the form of its field, and the page shows what was typed with the message at the field.</summary>
    private async Task<IActionResult> SaveAsync(bool goOn)
    {
        if (!await LoadItemAsync())
        {
            return NotFound();
        }

        var changes = new Dictionary<string, string?>();
        foreach (var field in SemanticCatalog.FieldsOf(Group).Where(f => Request.Form.ContainsKey(f.Id)))
        {
            var parsed = ValueText.Parse(field.Id, Request.Form[field.Id], out var problem);
            if (problem is not null)
            {
                ModelState.AddModelError(field.Id, problem);
            }

            changes[Key(field.Id)] = parsed;
        }

        if (!ModelState.IsValid)
        {
            await ShowAsync(id => Request.Form[id]);
            return Page();
        }

        try
        {
            await Invoices.CorrectAsync(Doc, CorrectionScope.Source, changes, null, null, HttpContext.RequestAborted);
            await Invoices.ConfirmAsync(Doc, changes.Where(c => c.Value is not null).Select(c => c.Key).ToList(), HttpContext.RequestAborted);
            counts.Invalidate();
        }
        catch (Exception ex) when (ex is InvoiceException or DefinitionException)
        {
            FlashError(ex.Message);
            return RedirectToPage(new { id = Id, group = Group, n = Number });
        }

        if (goOn)
        {
            // After an item was entered the next one is the next new one, after an existing one the one that follows it.
            return RedirectToPage(new { id = Id, group = Group, n = Number + 1 });
        }

        Flash("Gespeichert.");
        return Back();
    }

    public Task<IActionResult> OnPostAsync() => SaveAsync(goOn: false);

    public Task<IActionResult> OnPostNextAsync() => SaveAsync(goOn: true);

    /// <summary>Takes every value of the item away: it is gone from the data, and the history can bring each value back.</summary>
    public async Task<IActionResult> OnPostDeleteAsync()
    {
        if (!await LoadItemAsync() || IsNew)
        {
            return NotFound();
        }

        var item = Ctx.Corrected.Items(Group)[Number!.Value - 1];
        await Invoices.CorrectAsync(Doc, CorrectionScope.Source, item.Fields.Keys.ToDictionary(f => Key(f), _ => (string?)null), $"{Name} gelöscht", null, HttpContext.RequestAborted);
        counts.Invalidate();
        Flash($"{Name} ist gelöscht.");
        return Back();
    }
}
