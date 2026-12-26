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
    /// <summary>What one request takes. With more files or bytes the script of the page sends several requests, one after the other.</summary>
    public const int MaxFiles = 50;

    public const long MaxRound = UploadLimits.Upload - UploadLimits.Form;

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

        var outcome = await TakeAsync();
        var problems = outcome.Problems.ToList();
        if (Files.Count > MaxFiles)
        {
            problems.Add($"Auf einmal gehen {MaxFiles} Dateien. Lade die letzten {Files.Count - MaxFiles} noch einmal hoch.");
        }

        return Redirect(Tell(outcome.Added.Count, outcome.Duplicates, problems, outcome.Added.Count == 1 ? outcome.Added[0].Document.Id : null));
    }

    /// <summary>
    /// One of several rounds: the script sends the next one with what came of the ones before, and the last answer says where to go. A round that fails leaves the documents of the others.
    /// </summary>
    public async Task<IActionResult> OnPostRoundAsync(int added, int doubles, string? problems, bool last)
    {
        var outcome = Files.Count == 0 ? new IntakeOutcome() : await TakeAsync();
        List<string> all = [.. string.IsNullOrEmpty(problems) ? [] : new[] { problems }, .. outcome.Problems];
        (added, doubles) = (added + outcome.Added.Count, doubles + outcome.Duplicates);
        return new JsonResult(new { added, doubles, problems = string.Join(" ", all), url = last ? Tell(added, doubles, all, null) : null });
    }

    private async Task<IntakeOutcome> TakeAsync()
    {
        var outcome = new IntakeOutcome();
        foreach (var file in Files.Take(MaxFiles))
        {
            await using var content = file.OpenReadStream();
            outcome.Add(await intake.AddAsync(file.FileName, content, InvoiceSource.Upload, user.Name is { } name ? $"hochgeladen von {name}" : null, HttpContext.RequestAborted));
        }

        counts.Invalidate();
        if (outcome.Added.Count > 0)
        {
            await log.LogAsync("Belege hochgeladen", "Invoice", outcome.Added.Count == 1 ? outcome.Added[0].Document.Id : null, $"{outcome.Added.Count} Datei(en)");
        }

        return outcome;
    }

    /// <summary>Says what came of the upload on the page that comes next, and which one that is.</summary>
    private string Tell(int added, int doubles, IReadOnlyCollection<string> problems, long? only)
    {
        if (problems.Count > 0)
        {
            FlashError(string.Join(" ", problems));
        }

        if (added == 0)
        {
            return "/Invoices/Upload";
        }

        Flash(added == 1 ? doubles > 0 ? "Der Beleg ist da. Dieselbe Datei gab es schon." : "Der Beleg ist da und wird gelesen."
            : $"{Fmt.Integer(added)} Belege sind da und werden gelesen." + (doubles > 0 ? $" {Fmt.Integer(doubles)} davon gab es schon." : ""));
        return only is null ? "/Invoices" : $"/Invoices/Details?id={only}";
    }
}
