using System.ComponentModel.DataAnnotations;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.UiKit;
using MatUi.Razor;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Invoices;

/// <summary>Makes a link that shows this document to somebody without an account (the role "Anonym"): for a time, optionally with a password, with or without downloads.</summary>
public sealed class ShareModel(InvoiceService invoices, ShareService shares, ActivityLogger log) : InvoicePage(invoices)
{
    public sealed class InputModel
    {
        [Required(ErrorMessage = "Gib dem Link einen Titel."), StringLength(200)]
        public string Title { get; set; } = "";

        [StringLength(200)]
        public string? RecipientName { get; set; }

        [StringLength(2000)]
        public string? Message { get; set; }

        [Range(1, 365, ErrorMessage = "Zwischen 1 und 365 Tagen.")]
        public int Days { get; set; } = 30;

        public bool UsePassword { get; set; }

        [StringLength(200, MinimumLength = 8, ErrorMessage = "Mindestens 8 Zeichen.")]
        public string? Password { get; set; }

        public bool AllowOriginal { get; set; } = true;

        public bool AllowGenerated { get; set; } = true;
    }

    protected override string TabKey => "document";

    [BindProperty]
    public InputModel Input { get; set; } = new();

    public List<ShareLink> Existing { get; private set; } = [];

    public string LinkOf(ShareLink l) => shares.LinkOf(l);

    public DateTime Now => DateTime.UtcNow;

    public List<Choice> Times => [.. new[] { 7, 30, 90, 365, Input.Days }.Where(d => d is >= 1 and <= 365).Distinct().Order().Select(d => new Choice(d.ToString(System.Globalization.CultureInfo.InvariantCulture), d == 7 ? "1 Woche" : d == 365 ? "1 Jahr" : Ui.CountNoun(d, "Tage")))];

    public async Task<IActionResult> OnGetAsync()
    {
        if (!await PrepareAsync())
        {
            return NotFound();
        }

        Input = new InputModel { Title = Title, Days = shares.DefaultDays };
        return Page();
    }

    private async Task<bool> PrepareAsync()
    {
        if (!await LoadAsync())
        {
            return false;
        }

        Head($"{Title} freigeben", null, ("Belege", "/Invoices"), (Title, $"/Invoices/Details?id={Id}"), ("Freigeben", null));
        ViewData.Remove("Tabs");
        ViewData.Remove("TitlePill");
        ViewData["Width"] = "narrow";
        Existing = await shares.OfInvoiceAsync(Id, HttpContext.RequestAborted);
        return true;
    }

    /// <summary>Whoever can hand a document on can stop that again, without an administrator.</summary>
    public async Task<IActionResult> OnPostRevokeAsync(long link)
    {
        if (!await LoadAsync() || !(await shares.OfInvoiceAsync(Id, HttpContext.RequestAborted)).Exists(l => l.Id == link) || await shares.RevokeAsync(link, HttpContext.RequestAborted) is null)
        {
            return NotFound();
        }

        Flash("Widerrufen. Wer den Link hat, sieht nichts mehr.");
        return RedirectToPage(new { id = Id });
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (Input.UsePassword && string.IsNullOrWhiteSpace(Input.Password))
        {
            ModelState.AddModelError("Input.Password", "Gib ein Passwort ein.");
        }

        if (!Input.UsePassword)
        {
            ModelState.Remove("Input.Password");
        }

        if (!ModelState.IsValid)
        {
            return await PrepareAsync() ? Page() : NotFound();
        }

        var doc = await TrackedAsync();
        if (doc is null)
        {
            return NotFound();
        }

        var link = await shares.CreateAsync(doc, Input.AllowOriginal, Input.AllowGenerated, Input.Title, Input.Message, Input.Days, Input.UsePassword ? Input.Password : null, Input.RecipientName);
        await Invoices.EventAsync(doc, "Freigegeben", $"Link „{link.Title}“{(link.RecipientName is null ? "" : $" für {link.RecipientName}")}, gültig bis {Fmt.Date(link.ExpiresDate)}.");
        await log.LogAsync("Freigabe angelegt", nameof(ShareLink), link.Id, link.Title);
        Flash("Der Link ist angelegt. Kopiere ihn und gib ihn weiter.");
        return RedirectToPage(new { id = Id });
    }
}
