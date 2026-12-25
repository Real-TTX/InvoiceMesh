using System.ComponentModel.DataAnnotations;
using InvoiceMesh.Configuration;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Processing;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace InvoiceMesh.Pages.Admin;

/// <summary>How documents are processed: what is taken in, the languages of the text recognition, what is made by itself (XRechnung, PDF view), the tolerance of the sums.</summary>
public sealed class ProcessingModel(ConfigStore config, ActivityLogger log, TesseractOcr ocr) : PageModelBase
{
    public sealed class InputModel
    {
        /// <summary>The codes of the languages, joined by the picker with commas.</summary>
        [Required(ErrorMessage = "Bitte wähle mindestens eine Sprache.")]
        public string OcrLanguages { get; set; } = "";

        public bool AutoXRechnung { get; set; }

        public XRechnungSyntaxChoice XRechnungSyntax { get; set; }

        public bool AutoPdf { get; set; }

        [Range(0, 1, ErrorMessage = "Bitte gib einen Betrag von 0 bis 1 ein.")]
        public decimal Tolerance { get; set; }

        [Range(1, 200, ErrorMessage = "Bitte gib 1 bis 200 MB ein.")]
        public int MaxUploadMb { get; set; }

        /// <summary>A file that is already there is taken in once more (with a note); false refuses it.</summary>
        public bool TakeDuplicates { get; set; }
    }

    [BindProperty]
    public InputModel Input { get; set; } = new();

    public bool OcrAvailable => ocr.IsAvailable;

    public List<SelectListItem> Languages => [.. OcrLanguages.Available.Union(OcrLanguages.Split(config.Current.Processing.OcrLanguages)).Select(c => new SelectListItem(OcrLanguages.NameOf(c), c))];

    public static readonly List<SelectListItem> Syntaxes =
        [new("Wie das Original", nameof(XRechnungSyntaxChoice.Auto)), new("Immer UBL", nameof(XRechnungSyntaxChoice.Ubl)), new("Immer CII", nameof(XRechnungSyntaxChoice.Cii))];

    public static readonly List<SelectListItem> Duplicates = [new("Annehmen", "true"), new("Ablehnen", "false")];

    public void OnGet()
    {
        Prepare();
        var p = config.Current.Processing;
        Input = new InputModel
        {
            OcrLanguages = string.Join(", ", OcrLanguages.Split(p.OcrLanguages)), AutoXRechnung = p.AutoXRechnung, XRechnungSyntax = p.XRechnungSyntax, AutoPdf = p.AutoPdf,
            Tolerance = p.Tolerance, MaxUploadMb = p.MaxUploadMb, TakeDuplicates = p.WarnDuplicates,
        };
    }

    public async Task<IActionResult> OnPostAsync()
    {
        Prepare();
        var allowed = Languages.Select(l => l.Value).ToHashSet(StringComparer.Ordinal);
        var languages = (Input.OcrLanguages ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(allowed.Contains).Distinct().ToList();
        if (languages.Count == 0 && ModelState.GetFieldValidationState("Input.OcrLanguages") != Microsoft.AspNetCore.Mvc.ModelBinding.ModelValidationState.Invalid)
        {
            ModelState.AddModelError("Input.OcrLanguages", "Bitte wähle mindestens eine Sprache.");
        }

        if (!ModelState.IsValid)
        {
            return Page();
        }

        config.Update(c =>
        {
            c.Processing.OcrLanguages = string.Join('+', languages);
            c.Processing.AutoXRechnung = Input.AutoXRechnung;
            c.Processing.XRechnungSyntax = Input.XRechnungSyntax;
            c.Processing.AutoPdf = Input.AutoPdf;
            c.Processing.Tolerance = Input.Tolerance;
            c.Processing.MaxUploadMb = Input.MaxUploadMb;
            c.Processing.WarnDuplicates = Input.TakeDuplicates;
        });
        await log.LogAsync("Verarbeitung eingestellt", "Settings");
        Flash("Gespeichert. Es gilt für die nächsten Belege.");
        return RedirectToPage();
    }

    private void Prepare()
    {
        Head("Verarbeitung", null, ("Einstellungen", null), ("Verarbeitung", null));
        ViewData["Width"] = "narrow";
    }
}
