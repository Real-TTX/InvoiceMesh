using InvoiceMesh.Core.Extraction;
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
    /// <param name="Hint">Where a value that was filled in comes from.</param>
    public sealed record Field(string Id, string? Value, string? Hint);

    /// <summary>What a person fills in or checks as a rule; everything else of the group is below "Weitere Angaben".</summary>
    /// <remarks>An item of a group that is not here has no page (there is none that a document shows).</remarks>
    private static readonly Dictionary<string, (string Name, string[] Main)> Groups = new(StringComparer.OrdinalIgnoreCase)
    {
        [SemanticCatalog.Lines] = ("Position", ["BT-153", "BT-129", "BT-130", "BT-146", "BT-131", "BT-151", "BT-152"]),
        [SemanticCatalog.VatBreakdown] = ("Umsatzsteuer", ["BT-118", "BT-119", "BT-116", "BT-117"]),
        [SemanticCatalog.Allowances] = ("Nachlass", ["BT-97", "BT-92", "BT-95", "BT-96"]),
        [SemanticCatalog.Charges] = ("Zuschlag", ["BT-104", "BT-99", "BT-102", "BT-103"]),
        [SemanticCatalog.Attachments] = ("Anhang", ["BT-122", "BT-123", "BT-124"]),
        [SemanticCatalog.FurtherAccounts] = ("Bankverbindung", ["BT-84", "BT-85", "BT-86", "BT-81"]),
        [SemanticCatalog.FurtherInvoices] = ("Vorausgegangene Rechnung", ["BT-25", "BT-26"]),
        [SemanticCatalog.FurtherSellerIds] = ("Kennung", ["BT-29", "BT-29-scheme"]),
        [SemanticCatalog.ThirdPartyPayments] = ("Zahlung für Dritte", ["BT-DEX-001", "BT-DEX-002", "BT-DEX-003"]),
    };

    /// <summary>An item inside of this one: an allowance of the line, a property of the article. A new one has no values yet.</summary>
    /// <param name="Path">Its place in the item ("BG-27[1]"); the names of its fields start with it.</param>
    public sealed record NestedItem(string Path, string Title, IReadOnlyList<Field> Fields, bool IsNew);

    protected override string TabKey => "document";

    [BindProperty(SupportsGet = true)]
    public string Group { get; set; } = "";

    /// <summary>The number of the item, from 1; null for a new one.</summary>
    [BindProperty(SupportsGet = true, Name = "n")]
    public int? Number { get; set; }

    /// <summary>True for the form of a new item: the number it was opened with may belong to one that somebody else added meanwhile.</summary>
    [BindProperty]
    public bool AddsNew { get; set; }

    public Preview Preview { get; private set; } = Preview.None;

    public IReadOnlyList<Field> Main { get; private set; } = [];

    public IReadOnlyList<Field> More { get; private set; } = [];

    /// <summary>What is inside of the item, each with its fields; for a line also an empty allowance and an empty charge to fill in.</summary>
    public IReadOnlyList<NestedItem> Nested { get; private set; } = [];

    public IReadOnlyList<TextLineBox> Marks { get; private set; } = [];

    public IReadOnlyList<(bool IsError, string Text)> Problems { get; private set; } = [];

    public bool IsNew { get; private set; }

    private bool IsNewLine => IsNew && string.Equals(Group, SemanticCatalog.Lines, StringComparison.OrdinalIgnoreCase);

    /// <summary>Values of it were read with doubt; saving the page says that a person has looked at them.</summary>
    public bool IsUnsure { get; private set; }

    /// <summary>The number of the item that follows, without the ones that were deleted; null after the last one.</summary>
    public int? Next { get; private set; }

    /// <summary>The item was there and somebody deleted it.</summary>
    private bool IsGone { get; set; }

    /// <summary>What the person typed was not saved: the fields show it, with the reason at the field.</summary>
    public bool IsRefused { get; private set; }

    public string Name => DocumentEdit.NameOf($"{Group}[{Number}]");

    private async Task<bool> LoadItemAsync()
    {
        if (!Groups.ContainsKey(Group) || !await LoadAsync() || Ctx.Extraction is null)
        {
            return false;
        }

        var items = Ctx.Corrected.Items(Group);
        IsNew = AddsNew || Number is null || Number == items.Count + 1;
        Number = IsNew ? items.Count + 1 : Number;
        if (Number < 1 || Number > items.Count + 1)
        {
            return false;
        }

        bool HasValues(int number) => items[number - 1].All("").Any();
        Next = Enumerable.Range(Number!.Value + 1, Math.Max(0, items.Count - Number.Value)).Where(HasValues).Select(n => (int?)n).FirstOrDefault();
        IsGone = !IsNew && !HasValues(Number.Value);
        return true;
    }

    private string Key(string field) => SemanticDocument.ItemKey(Group, Number!.Value - 1, field);

    public async Task<IActionResult> OnGetAsync()
    {
        if (!await LoadItemAsync())
        {
            return NotFound();
        }

        if (IsGone)
        {
            FlashError($"{Name} ist gelöscht. Im Verlauf kannst du das zurücknehmen.");
            return Back();
        }

        await ShowAsync(id => Ctx.Corrected.Lookup(Key(id))?.Value ?? (id == LineNumbers.Term && IsNewLine ? LineNumbers.Next(Ctx.Corrected.Items(Group)) : null));
        return Page();
    }

    private async Task ShowAsync(Func<string, string?> value)
    {
        var (name, main) = Groups[Group];
        if (IsNewLine)
        {
            // The number is filled in, and a person has to see what is filled in.
            main = [LineNumbers.Term, .. main];
        }

        Head(IsNew ? $"{name} hinzufügen" : Name, Title, ("Belege", "/Invoices"), (Title, $"/Invoices/Details?id={Id}"), (IsNew ? "Neu" : Name, null));
        ViewData["ActiveHref"] = "/Invoices";
        ViewData["Tabs"] = null;
        ViewData["TitlePill"] = null;
        ViewData["Width"] = "wide";
        ViewData["PageClass"] = "im-workpage";
        Preview = await previews.GetAsync(Ctx, HttpContext.RequestAborted);
        var review = new DocumentReview(Ctx, Preview.Lines, Preview.IsRendered, only: Group);
        string? HintOf(string field) => IsNew ? null : review.HintOf(Key(field));
        Main = [.. main.Select(f => new Field(f, value(f), HintOf(f)))];
        More = [.. SemanticCatalog.FieldsOf(Group).Select(f => f.Id).Except(main).Where(f => f != SemanticCatalog.AttachmentSize).Select(f => new Field(f, value(f), HintOf(f)))];
        Nested = [.. NestedOf(IsNew ? null : Ctx.Corrected.Items(Group)[Number!.Value - 1], Group, "", value, HintOf)];
        Marks = IsNew ? [] : review.MarksOf(Group, Number!.Value);
        var prefix = $"{Group}[{Number}]/";
        IsUnsure = review.Groups[0].Unsure.Any(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        Problems = IsNew ? [] : [.. ToDo.Where(f => f.Location?.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) == true).Select(f => (f.Severity == Severity.Error, TextIn(f)))];
    }

    /// <summary>What a finding says on the page of the item: "Position 2: Der Nettobetrag fehlt." without the position.</summary>
    private string TextIn(Finding f) => FindingText.Plain(f) is var text && text.StartsWith(Name + ": ", StringComparison.Ordinal) ? text[(Name.Length + 2)..] : text;

    private static IEnumerable<NestedItem> NestedOf(SemanticItem? item, string group, string prefix, Func<string, string?> value, Func<string, string?> hint)
    {
        foreach (var nested in SemanticCatalog.GroupsIn(group))
        {
            var items = item?.Items(nested.Id) ?? [];
            var canAdd = prefix.Length == 0 && nested.Id is SemanticCatalog.LineAllowances or SemanticCatalog.LineCharges;
            for (var i = 0; i < items.Count + (canAdd ? 1 : 0); i++)
            {
                var path = $"{prefix}{nested.Id}[{i + 1}]";
                var isNew = i == items.Count;
                var inside = isNew ? [] : NestedOf(items[i], nested.Id, path + "/", value, hint).ToList();
                if (!isNew && inside.Count == 0 && !items[i].All("").Any())
                {
                    continue; // every value of it was taken away
                }

                var title = SemanticCatalog.LabelOfKey($"{path}/{SemanticCatalog.FieldsOf(nested.Id).First().Id}");
                yield return new NestedItem(path, isNew ? $"{nested.ItemLabel} der Position hinzufügen" : title[..title.IndexOf(": ", StringComparison.Ordinal)], [.. SemanticCatalog.FieldsOf(nested.Id).Select(f => new Field(f.Id, value($"{path}/{f.Id}"), isNew ? null : hint($"{path}/{f.Id}")))], isNew);
                foreach (var deeper in inside)
                {
                    yield return deeper;
                }
            }
        }
    }

    /// <summary>Saves what is different from what the form showed. When something does not have the form of its field, or somebody else changed it meanwhile, the page shows what was typed with the reason at the field.</summary>
    private async Task<IActionResult> SaveAsync(bool goOn, string? opened)
    {
        if (!await LoadItemAsync())
        {
            return NotFound();
        }

        if (IsGone)
        {
            FlashError($"{Name} ist inzwischen gelöscht.");
            return Back();
        }

        var shown = IsNew ? _ => null : await Invoices.ShownAsync(Ctx, FormState.Parse(opened), CorrectionScope.Source, HttpContext.RequestAborted);
        var changes = new Dictionary<string, string?>();
        var nested = NestedOf(IsNew ? null : Ctx.Corrected.Items(Group)[Number!.Value - 1], Group, "", _ => null, _ => null);
        foreach (var (name, id) in SemanticCatalog.FieldsOf(Group).Select(f => (Name: f.Id, f.Id)).Concat(nested.SelectMany(n => n.Fields.Select(f => (Name: $"{n.Path}/{f.Id}", f.Id)))).Where(f => Request.Form.ContainsKey(f.Name)))
        {
            if (ValueText.IsUntouched(id, shown(Key(name)), Request.Form[name]))
            {
                continue;
            }

            var parsed = ValueText.Parse(id, Request.Form[name], out var problem);
            if (problem is not null)
            {
                ModelState.AddModelError(name, problem);
            }

            changes[Key(name)] = parsed;
        }

        // Its number alone is no line.
        if (IsNew && ModelState.IsValid && !changes.Any(c => c.Value is not null && c.Key != Key(LineNumbers.Term)))
        {
            ModelState.AddModelError("", "Gib mindestens einen Wert ein.");
        }

        if (!ModelState.IsValid)
        {
            return await RefuseAsync();
        }

        string? remembered;
        try
        {
            var looked = IsNew ? [] : Ctx.Corrected.Items(Group)[Number!.Value - 1].All($"{Group}[{Number}]").Select(v => v.Key).ToList();
            var edit = new DocumentEdit(CorrectionScope.Source, changes) { Shown = shown, Item = $"{Group}[{Number}]", IsNewItem = IsNew, Looked = looked };
            var result = await Invoices.EditAsync(Doc, edit, HttpContext.RequestAborted);
            if (result.Conflicts.Count > 0)
            {
                await LoadItemAsync(); // the fields say what is there now
                foreach (var c in result.Conflicts)
                {
                    var field = c.Key[(c.Key.IndexOf('/', StringComparison.Ordinal) + 1)..];
                    ModelState.AddModelError(field, ConflictText(c, ValueText.Of(field[(field.LastIndexOf('/') + 1)..], c.Now, Ctx.Corrected.Get("BT-5"))));
                }

                return await RefuseAsync();
            }

            remembered = result.Remembered;
            counts.Invalidate();
        }
        catch (Exception ex) when (ex is InvoiceException or DefinitionException)
        {
            FlashError(ex.Message);
            return Back();
        }

        Flash("Gespeichert." + RememberedText(remembered));

        // After an item was entered the next one is the next new one, after an existing one the one that follows it.
        return goOn ? RedirectToPage(new { id = Id, group = Group, n = IsNew ? null : Next }) : Back();
    }

    private async Task<IActionResult> RefuseAsync()
    {
        IsRefused = true;
        await ShowAsync(id => Request.Form[id]);
        return Page();
    }

    public Task<IActionResult> OnPostAsync(string? opened) => SaveAsync(goOn: false, opened);

    public Task<IActionResult> OnPostNextAsync(string? opened) => SaveAsync(goOn: true, opened);

    /// <summary>Takes every value of the item away: it is gone from the data, and one click brings it back as it was.</summary>
    public async Task<IActionResult> OnPostDeleteAsync()
    {
        if (!await LoadItemAsync() || IsNew)
        {
            return NotFound();
        }

        if (!IsGone)
        {
            var item = $"{Group}[{Number}]";
            var values = Ctx.Corrected.Items(Group)[Number!.Value - 1].All(item).ToDictionary(v => v.Key, _ => (string?)null);
            var result = await Invoices.EditAsync(Doc, new DocumentEdit(CorrectionScope.Source, values) { Reason = InvoiceService.DeletedReason(item) }, HttpContext.RequestAborted);
            counts.Invalidate();
            if (result.Action is { } action)
            {
                OfferUndo($"{Name} ist gelöscht.", action);
            }
        }

        return Back();
    }
}
