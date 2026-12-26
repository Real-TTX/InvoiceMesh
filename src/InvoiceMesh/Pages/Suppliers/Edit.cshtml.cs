using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services.Documents;
using InvoiceMesh.Services.Suppliers;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Suppliers;

/// <summary>
/// What is remembered of a supplier: its own details, for each buyer what this supplier leaves out about them, and the accounts that are known. An empty field is forgotten. Only what the person
/// changed is saved: the page may be open while somebody else enters a value at an invoice.
/// </summary>
public sealed class EditModel(SupplierService suppliers) : PageModelBase
{
    /// <param name="Shown">What the field was opened with; it travels with the form.</param>
    public sealed record FieldModel(string Term, string Name, string Label, string? Value, string? Shown, string? Hint, string? BuyerKey);

    public sealed record Part(string Title, string Icon, IReadOnlyList<FieldModel> Fields);

    /// <summary>What nearly every supplier leaves out: the fields are there also when nothing is remembered yet.</summary>
    private static readonly HashSet<string> Usual = ["BT-34", "BT-34-scheme", "BT-41", "BT-42", "BT-43", "BT-10", "BT-49", "BT-49-scheme"];

    /// <summary>The names of the fields that say what another field was opened with.</summary>
    public const string Was = "was:";

    [BindProperty(SupportsGet = true)]
    public long Id { get; set; }

    [BindProperty]
    public bool FillsIn { get; set; }

    public bool FilledInBefore { get; private set; }

    public string Name { get; private set; } = "";

    public IReadOnlyList<Part> Parts { get; private set; } = [];

    /// <summary>The accounts that are known, and whether the person leaves them so.</summary>
    public IReadOnlyList<(string Account, bool IsKept)> Accounts { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync()
    {
        if (await suppliers.LoadAsync(Id, HttpContext.RequestAborted) is not { } supplier)
        {
            return NotFound();
        }

        (FillsIn, FilledInBefore) = (supplier.FillsIn, supplier.FillsIn);
        Accounts = [.. SupplierMemory.AccountsOf(supplier).Select(a => (a, true))];
        Show(supplier, null);
        return Page();
    }

    /// <param name="form">What the person typed, when the page comes back with it.</param>
    private void Show(Supplier supplier, IFormCollection? form)
    {
        Name = supplier.Name;
        Head(supplier.Name, supplier.VatId ?? supplier.TaxNumber, ("Lieferanten", "/Suppliers"), (supplier.Name, null));
        ViewData["ActiveHref"] = "/Suppliers";
        List<Part> parts = [new("Verkäufer", "store", FieldsOf(SupplierTermKind.Seller, null))];
        foreach (var buyer in supplier.Values.Where(v => v.BuyerKey is not null).GroupBy(v => v.BuyerKey!).OrderBy(g => g.Max(v => v.BuyerName), StringComparer.CurrentCultureIgnoreCase).ThenBy(g => g.Key, StringComparer.Ordinal))
        {
            var name = buyer.OrderByDescending(v => v.UpdateDate).Select(v => v.BuyerName).FirstOrDefault(n => n is not null);
            parts.Add(new(name is null ? "Käufer ohne Namen" : $"Käufer {name}", "user", FieldsOf(SupplierTermKind.Buyer, buyer.Key)));
        }

        if (FieldsOf(SupplierTermKind.Invoice, null) is { Count: > 0 } others)
        {
            parts.Add(new("Rechnung", "file-text", others));
        }

        Parts = parts;

        // A field that was on the page stays there, also when somebody forgot its value meanwhile.
        List<FieldModel> FieldsOf(SupplierTermKind kind, string? buyerKey)
            => [.. SupplierTerms.All.Where(t => t.Kind == kind).Select(t => (t.Id, Name: NameOf(t.Id, buyerKey), Known: supplier.Values.Find(v => v.Term == t.Id && v.BuyerKey == buyerKey)))
                .Where(t => t.Known is not null || Usual.Contains(t.Id) || form?.ContainsKey(Was + t.Name) == true)
                .Select(t => new FieldModel(t.Id, t.Name, ValueText.ShortLabel(t.Id), Posted(t.Name, t.Known), Posted(Was + t.Name, t.Known), HintOf(t.Known), buyerKey))];

        string? Posted(string name, SupplierValue? now) => form?.ContainsKey(name) == true ? form[name].ToString() : now?.Value;
    }

    private static string? HintOf(SupplierValue? known)
        => known?.Value is not { } value ? null
            : known.PreviousValue is not null ? "Wird nur vorgeschlagen: Vorher war es ein anderer Wert."
            : !known.IsCertain || known.BuyerKey == "" || !SupplierTerms.IsCertain(known.Term, value) ? "Wird nur vorgeschlagen." : null;

    public static string SwitchOf(string account) => $"a:{account}";

    private static string NameOf(string term, string? buyerKey) => buyerKey is null ? $"v:{term}" : $"v:{buyerKey}:{term}";

    /// <param name="accounts">The accounts the page showed, each with a switch of its own.</param>
    public async Task<IActionResult> OnPostAsync(string[] accounts)
    {
        var ct = HttpContext.RequestAborted;
        if (await suppliers.LoadAsync(Id, ct) is not { } supplier)
        {
            return NotFound();
        }

        var form = Request.Form;
        FilledInBefore = form[Was + nameof(FillsIn)] == bool.TrueString;
        Accounts = [.. SupplierMemory.AccountsOf(supplier).Select(a => (a, !accounts.Contains(a) || form[SwitchOf(a)].Contains("true")))];
        Show(supplier, form);
        var fields = Parts.SelectMany(p => p.Fields).Where(f => form.ContainsKey(f.Name)).ToList();
        var changed = fields.Where(f => !ValueText.IsUntouched(f.Term, f.Shown, f.Value)).ToList();
        var values = new Dictionary<SupplierField, string?>();
        var conflicts = new HashSet<string>();
        foreach (var field in changed)
        {
            var value = ValueText.Parse(field.Term, field.Value, out var problem);
            var now = supplier.Values.Find(v => v.Term == field.Term && v.BuyerKey == field.BuyerKey)?.Value;
            if (problem is not null)
            {
                ModelState.AddModelError(field.Name, problem);
            }
            else if (value != now && !ValueText.IsUntouched(field.Term, now, field.Shown))
            {
                conflicts.Add(field.Name);
                ModelState.AddModelError(field.Name, $"Inzwischen {(now is null ? "ist der Wert entfernt" : $"steht hier „{now}“")}. „Speichern“ nimmt deinen Wert.");
            }

            values[new SupplierField(field.Term, field.BuyerKey)] = value;
        }

        // Whoever empties the last value of a buyer takes the whole card away; what somebody typed on it meanwhile must not vanish without a word.
        if (form.Keys.Any(k => k.StartsWith(Was + "v:", StringComparison.Ordinal) && fields.TrueForAll(f => Was + f.Name != k) && !ValueText.IsUntouched("BT-10", form[k].ToString(), form[k[Was.Length..]].ToString())))
        {
            ModelState.AddModelError("", "Diesen Käufer hat inzwischen jemand gelöscht. Trage die Angaben bei einem Beleg ein.");
        }

        foreach (var scheme in fields.Where(f => f.Term is "BT-34-scheme" or "BT-49-scheme" && (string.IsNullOrWhiteSpace(f.Value) || f.Value == "EM")))
        {
            // An e-mail address says itself what it is, and nothing else is one.
            var address = fields.Find(f => f.BuyerKey == scheme.BuyerKey && f.Term == SupplierTerms.OwnerOf(scheme.Term));
            if (address is not null && !string.IsNullOrWhiteSpace(address.Value) && !address.Value.Contains('@', StringComparison.Ordinal) && (changed.Contains(address) || changed.Contains(scheme)))
            {
                ModelState.AddModelError(scheme.Name, "Wähle die Art der Adresse.");
            }
        }

        if (!ModelState.IsValid)
        {
            // What is there now was said: saving once more is a decision.
            Parts = [.. Parts.Select(p => p with { Fields = [.. p.Fields.Select(f => conflicts.Contains(f.Name) ? f with { Shown = supplier.Values.Find(v => v.Term == f.Term && v.BuyerKey == f.BuyerKey)?.Value } : f)] })];
            return Page();
        }

        List<string> removed = [.. Accounts.Where(a => !a.IsKept).Select(a => a.Account)];
        bool? fillsIn = FillsIn == FilledInBefore ? null : FillsIn;
        if ((values.Count > 0 || removed.Count > 0 || fillsIn is not null) && !await suppliers.SaveAsync(Id, fillsIn, values, removed, ct))
        {
            return NotFound();
        }

        Flash("Gespeichert.");
        return RedirectToPage("/Suppliers/Index");
    }

    public async Task<IActionResult> OnPostDeleteAsync()
    {
        if (await suppliers.ForgetAsync(Id, HttpContext.RequestAborted) is { } name)
        {
            Flash($"„{name}“ ist gelöscht.");
        }

        return RedirectToPage("/Suppliers/Index");
    }
}
