using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Automation;
using InvoiceMesh.UiKit;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Invoices;

/// <summary>Takes documents in: any number of files at once, ZIPs unpacked. Each is stored as it came and queued; the processing runs in the background.</summary>
[RequestSizeLimit(UploadLimits.Upload)]
[RequestFormLimits(MultipartBodyLengthLimit = UploadLimits.Upload)]
public sealed class UploadModel(IntakeService intake, ActivityLogger log, NavCounts counts, ICurrentUser user) : PageModelBase
{
    public const int MaxFiles = 50;

    /// <summary>So many files that did not come in are named; a ZIP can hold hundreds.</summary>
    public const int MaxShown = 50;

    /// <param name="Added">How many documents came in.</param>
    /// <param name="Fault">Why InvoiceMesh itself took no more, when that is the reason.</param>
    /// <param name="Missing">What did not come in, one line for each file.</param>
    public sealed record UploadReport(int Added, string? Fault, IReadOnlyList<string> Missing);

    /// <summary>Set when something did not come in. It stays on the page until the person goes on: a message that disappears would take the names along.</summary>
    public UploadReport? Report { get; private set; }

    [BindProperty]
    public List<IFormFile> Files { get; set; } = [];

    public bool IsAdmin => user.IsAdmin;

    public void OnGet() => Head("Belege hochladen", null, ("Belege", "/Invoices"), ("Hochladen", null));

    public async Task<IActionResult> OnPostAsync()
    {
        OnGet();
        if (Files.Count == 0)
        {
            FlashError("Wähle mindestens eine Datei.");
            return RedirectToPage();
        }

        var files = Files.Select(f => new IncomingFile(f.FileName, f.OpenReadStream)).ToList();
        var outcome = await intake.AddAllAsync([.. files.Take(MaxFiles)], InvoiceSource.Upload, user.Name is { } name ? $"hochgeladen von {name}" : null);
        outcome.Problems.AddRange(files.Skip(MaxFiles).Select(f => $"„{f.Name}“ ist eine zu viel: Es gehen {MaxFiles} Dateien auf einmal."));

        var added = outcome.Added.Select(a => a.Document.Id).ToList();
        var duplicates = outcome.Duplicates;

        counts.Invalidate();
        if (added.Count > 0)
        {
            await log.LogAsync("Belege hochgeladen", "Invoice", added.Count == 1 ? added[0] : null, $"{added.Count} Datei(en)");
        }

        if (outcome.Problems.Count + outcome.NotTaken.Count > 0)
        {
            Report = new UploadReport(added.Count, outcome.Fault, [.. outcome.Problems, .. outcome.NotTaken]);
            return Page();
        }

        if (added.Count == 0)
        {
            return RedirectToPage();
        }

        Flash(added.Count == 1 ? duplicates > 0 ? "Der Beleg ist da. Dieselbe Datei gab es schon." : "Der Beleg ist da und wird gelesen."
            : $"{added.Count} Belege sind da und werden gelesen." + (duplicates > 0 ? $" {duplicates} davon gab es schon." : ""));
        return added.Count == 1 ? RedirectToPage("/Invoices/Details", new { id = added[0] }) : RedirectToPage("/Invoices/Index");
    }
}
