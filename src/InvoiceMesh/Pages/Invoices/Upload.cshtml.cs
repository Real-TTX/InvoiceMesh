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

        var outcome = new IntakeOutcome();
        foreach (var file in Files.Take(MaxFiles))
        {
            await using var content = file.OpenReadStream();
            outcome.Add(await intake.AddAsync(file.FileName, content, InvoiceSource.Upload, user.Name is { } name ? $"hochgeladen von {name}" : null, HttpContext.RequestAborted));
        }

        var added = outcome.Added.Select(a => a.Document.Id).ToList();
        var problems = outcome.Problems;
        var duplicates = outcome.Duplicates;

        counts.Invalidate();
        if (added.Count > 0)
        {
            await log.LogAsync("Belege hochgeladen", "Invoice", added.Count == 1 ? added[0] : null, $"{added.Count} Datei(en)");
        }

        if (problems.Count > 0)
        {
            FlashError(string.Join(" ", problems));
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
