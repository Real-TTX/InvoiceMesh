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

        var outcome = await TakeAsync();
        var missing = Missing(outcome);
        if (missing.Count > 0)
        {
            Report = new UploadReport(outcome.Added.Count, outcome.Fault, missing);
            return Page();
        }

        return Redirect(Tell(outcome.Added.Count, outcome.Duplicates, outcome.Added.Count == 1 ? outcome.Added[0].Document.Id : null));
    }

    /// <summary>
    /// One of several rounds: the script sends the next one with what came of the ones before, and the last answer says where to go. A round that fails leaves the documents of the others.
    /// </summary>
    /// <param name="missing">What did not come in so far, one line for each file.</param>
    public async Task<IActionResult> OnPostRoundAsync(int added, int doubles, string? fault, string? missing, bool last)
    {
        var outcome = Files.Count == 0 ? new IntakeOutcome() : await TakeAsync();
        List<string> all = [.. Lines(missing), .. Missing(outcome)];
        (added, doubles) = (added + outcome.Added.Count, doubles + outcome.Duplicates);
        return new JsonResult(new { added, doubles, fault = outcome.Fault ?? fault ?? "", missing = string.Join('\n', all), url = last && all.Count == 0 ? Tell(added, doubles, null) : null });
    }

    /// <summary>What did not come in of several rounds, on the page like after a single one: the script brings what the answers said.</summary>
    public IActionResult OnPostReport(int added, string? fault, string? missing)
    {
        OnGet();
        Report = new UploadReport(Math.Max(0, added), string.IsNullOrEmpty(fault) ? null : fault, Lines(missing));
        return Page();
    }

    private static List<string> Lines(string? text) => [.. (text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    private static List<string> Missing(IntakeOutcome outcome) => [.. outcome.Problems, .. outcome.NotTaken];

    private async Task<IntakeOutcome> TakeAsync()
    {
        var files = Files.Select(f => new IncomingFile(f.FileName, f.OpenReadStream)).ToList();
        var outcome = await intake.AddAllAsync([.. files.Take(MaxFiles)], InvoiceSource.Upload, user.Name is { } name ? $"hochgeladen von {name}" : null);
        outcome.Problems.AddRange(files.Skip(MaxFiles).Select(f => $"„{f.Name}“ ist eine zu viel: Es gehen {MaxFiles} Dateien auf einmal."));

        counts.Invalidate();
        if (outcome.Added.Count > 0)
        {
            await log.LogAsync("Belege hochgeladen", "Invoice", outcome.Added.Count == 1 ? outcome.Added[0].Document.Id : null, $"{outcome.Added.Count} Datei(en)");
        }

        return outcome;
    }

    /// <summary>Says what came of the upload on the page that comes next, and which one that is.</summary>
    private string Tell(int added, int doubles, long? only)
    {
        if (added == 0)
        {
            return "/Invoices/Upload";
        }

        Flash(added == 1 ? doubles > 0 ? "Der Beleg ist da. Dieselbe Datei gab es schon." : "Der Beleg ist da und wird gelesen."
            : $"{Fmt.Integer(added)} Belege sind da und werden gelesen." + (doubles > 0 ? $" {Fmt.Integer(doubles)} davon gab es schon." : ""));
        return only is null ? "/Invoices" : $"/Invoices/Details?id={only}";
    }
}
