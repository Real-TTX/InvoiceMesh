using System.ComponentModel.DataAnnotations;
using System.Globalization;
using InvoiceMesh.Core.Output;
using InvoiceMesh.Core.Schemas;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using MatUi.Razor;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Exports;

/// <summary>A profile: which fields the file holds, in which order, and how it is written. The start of the file with the newest documents stands beside the form and follows every change.</summary>
public sealed class EditModel(ExportService exports, DefinitionService definitions) : PageModelBase
{
    public sealed class InputModel
    {
        [Required(ErrorMessage = "Gib dem Profil einen Namen."), StringLength(200)]
        public string Name { get; set; } = "";

        [StringLength(2000)]
        public string? Description { get; set; }

        public long TargetSchemaId { get; set; }

        public ExportFormat Format { get; set; } = ExportFormat.Csv;

        /// <summary>The ticked fields in the order of the list.</summary>
        public List<string> Columns { get; set; } = [];

        /// <summary>"invoice", or the key of the list whose entries are the rows.</summary>
        public string Rows { get; set; } = OneRow;

        /// <summary>A word, never the sign itself: a tabulator does not survive a form.</summary>
        public string Delimiter { get; set; } = "semicolon";

        public string Decimals { get; set; } = "comma";

        public CsvDates Dates { get; set; } = CsvDates.German;

        public CsvEncoding Encoding { get; set; } = CsvEncoding.Utf8Bom;

        public bool Labels { get; set; } = true;

        public bool ExcelSafe { get; set; } = true;

        [Required(ErrorMessage = XmlNameMessage), RegularExpression(XmlName, ErrorMessage = XmlNameMessage)]
        public string XmlRoot { get; set; } = "Invoices";

        [Required(ErrorMessage = XmlNameMessage), RegularExpression(XmlName, ErrorMessage = XmlNameMessage)]
        public string XmlInvoice { get; set; } = "Invoice";

        [Required(ErrorMessage = XmlNameMessage), RegularExpression(XmlName, ErrorMessage = XmlNameMessage)]
        public string XmlItem { get; set; } = "Item";

        public bool JsonIndented { get; set; } = true;
    }

    private const string OneRow = "invoice";

    private const string NoField = "Wähle mindestens ein Feld.";

    private const string XmlName = "^[A-Za-z_][A-Za-z0-9_.-]*$";

    private const string XmlNameMessage = "Buchstaben, Ziffern und _ . -, vorn ein Buchstabe.";

    private static readonly Dictionary<string, string> Signs = new(StringComparer.Ordinal) { ["semicolon"] = ";", ["comma"] = ",", ["tab"] = "\t", ["pipe"] = "|" };

    [BindProperty(SupportsGet = true)]
    public long? Id { get; set; }

    [BindProperty]
    public InputModel Input { get; set; } = new();

    public ExportProfile? Profile { get; private set; }

    public List<Choice> Schemas { get; private set; } = [];

    public List<Choice> RowChoices { get; private set; } = [];

    public IReadOnlyList<ExportColumn> Columns { get; private set; } = [];

    /// <summary>The lists whose ticked fields are not in the file, because a table has the rows of one list at most.</summary>
    public IReadOnlyList<string> LeftOut { get; private set; } = [];

    public ExportPreview? Preview { get; private set; }

    public string? Problem { get; private set; }

    /// <summary>The planned exports that use this profile.</summary>
    public List<string> Plans { get; private set; } = [];

    public static List<Choice> Formats => [new(nameof(ExportFormat.Csv), "CSV (Tabelle, Excel)"), new(nameof(ExportFormat.Json), "JSON"), new(nameof(ExportFormat.Xml), "XML")];

    public static List<Choice> Delimiters => [new("semicolon", "Semikolon"), new("comma", "Komma"), new("tab", "Tabulator"), new("pipe", "Senkrechter Strich")];

    public static List<Choice> DecimalChoices => [new("comma", "1234,50"), new("point", "1234.50")];

    public static List<Choice> DateChoices => [new(nameof(CsvDates.German), "31.12.2026"), new(nameof(CsvDates.Iso), "2026-12-31")];

    public static List<Choice> Encodings => [new(nameof(CsvEncoding.Utf8Bom), "UTF-8 (Excel)"), new(nameof(CsvEncoding.Utf8), "UTF-8 ohne Kennung"), new(nameof(CsvEncoding.Windows1252), "Windows-1252 (ältere Programme)")];

    public async Task<IActionResult> OnGetAsync()
    {
        if (!await FindAsync())
        {
            return NotFound();
        }

        ExportOptions options;
        if (Profile is null)
        {
            Input.TargetSchemaId = (await definitions.DefaultSchemaAsync(HttpContext.RequestAborted)).Id;
            options = Options(null);
        }
        else
        {
            options = ExportService.Options(Profile);
            Input = new InputModel
            {
                Name = Profile.Name, Description = Profile.Description, TargetSchemaId = Profile.TargetSchemaId, Format = options.Format,
                Rows = options.CsvLayout == CsvLayout.ItemPerRow && options.RowGroup is { Length: > 0 } group ? group : OneRow,
                Delimiter = Signs.FirstOrDefault(s => s.Value == options.CsvDelimiter).Key ?? "semicolon", Decimals = options.CsvDecimalSeparator == "." ? "point" : "comma",
                Dates = options.CsvDates, Encoding = options.CsvEncoding, Labels = options.CsvLabels, ExcelSafe = options.CsvExcelSafe,
                XmlRoot = options.XmlRoot, XmlInvoice = options.XmlInvoice, XmlItem = options.XmlItem, JsonIndented = options.JsonIndented,
            };
        }

        await LoadAsync(options);
        return Page();
    }

    /// <summary>The page with the choice of the form, not saved: for the preview, and for the fields of another schema.</summary>
    public async Task<IActionResult> OnPostPreviewAsync()
    {
        if (!await FindAsync())
        {
            return NotFound();
        }

        var schema = await exports.SchemaAsync(Input.TargetSchemaId, HttpContext.RequestAborted);
        var problem = Input.Columns.Count == 0 ? NoField : Input.Format == ExportFormat.Xml && !ModelState.IsValid ? "Die Namen für XML stimmen noch nicht." : null;
        ModelState.Clear();
        await LoadAsync(Options(schema), problem);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!await FindAsync())
        {
            return NotFound();
        }

        if (Input.Format != ExportFormat.Xml)
        {
            // Names for XML count only when the file is one; the fields are not even shown.
            foreach (var name in new[] { nameof(Input.XmlRoot), nameof(Input.XmlInvoice), nameof(Input.XmlItem) })
            {
                ModelState.Remove("Input." + name);
            }

            var names = new InputModel();
            (Input.XmlRoot, Input.XmlInvoice, Input.XmlItem) = (names.XmlRoot, names.XmlInvoice, names.XmlItem);
        }

        var schema = await exports.SchemaAsync(Input.TargetSchemaId, HttpContext.RequestAborted);
        if (schema is null)
        {
            ModelState.AddModelError("Input.TargetSchemaId", "Diese Felder sind noch nicht freigegeben. Wähle andere.");
        }
        else if (!Input.Columns.Exists(c => schema.Find(c) is not null))
        {
            ModelState.AddModelError("Input.Columns", NoField);
        }

        if (!ModelState.IsValid)
        {
            await LoadAsync(Options(schema));
            return Page();
        }

        var saved = await exports.SaveAsync(Id, Input.Name, Input.Description, Input.TargetSchemaId, Options(schema), HttpContext.RequestAborted);
        Flash("Gespeichert.");
        return RedirectToPage("/Exports/Index", new { profile = saved.Id });
    }

    public async Task<IActionResult> OnPostDeleteAsync()
    {
        if (!await FindAsync())
        {
            return NotFound();
        }

        if (Profile is { } profile)
        {
            if (!await exports.DeleteAsync(profile.Id, HttpContext.RequestAborted))
            {
                FlashError($"„{profile.Name}“ wird noch von „{string.Join("“, „", Plans)}“ benutzt. Wähle dort zuerst ein anderes Profil.");
                return RedirectToPage(new { id = Id });
            }

            Flash($"„{profile.Name}“ ist gelöscht.");
        }

        return RedirectToPage("/Exports/Profiles");
    }

    private async Task<bool> FindAsync()
    {
        if (Id is not { } id)
        {
            return true;
        }

        Profile = await exports.FindAsync(id, HttpContext.RequestAborted);
        Plans = Profile is null ? [] : await exports.PlansOfAsync(id, HttpContext.RequestAborted);
        return Profile is not null;
    }

    private ExportOptions Options(SchemaDefinition? schema) => new()
    {
        Format = Input.Format,
        Columns = schema is null ? [] : ExportColumns.From(schema, Input.Columns),
        CsvDelimiter = Signs.GetValueOrDefault(Input.Delimiter, ";"),
        CsvDecimalSeparator = Input.Decimals == "point" ? "." : ",",
        CsvDates = Input.Dates,
        CsvEncoding = Input.Encoding,
        CsvLabels = Input.Labels,
        CsvExcelSafe = Input.ExcelSafe,
        CsvLayout = Input.Rows == OneRow ? CsvLayout.InvoicePerRow : CsvLayout.ItemPerRow,
        RowGroup = Input.Rows == OneRow ? null : Input.Rows,
        XmlRoot = Input.XmlRoot,
        XmlInvoice = Input.XmlInvoice,
        XmlItem = Input.XmlItem,
        JsonIndented = Input.JsonIndented,
    };

    private async Task LoadAsync(ExportOptions options, string? problem = null)
    {
        var ct = HttpContext.RequestAborted;
        Schemas = [.. (await definitions.SchemasAsync(ct)).Select(s => new Choice(s.Id.ToString(CultureInfo.InvariantCulture), s.Name))];
        if (await exports.SchemaAsync(Input.TargetSchemaId, ct) is { } schema)
        {
            Columns = ExportColumns.Of(schema, options);
            LeftOut = ExportColumns.LeftOut(schema, options);
            RowChoices = [new(OneRow, "Eine je Beleg"), .. schema.Groups.Where(g => g.Repeating).Select(g => new Choice(g.Key, $"Eine je Eintrag in „{g.Label}“"))];
        }

        Problem = problem;
        if (problem is null)
        {
            try
            {
                Preview = await exports.PreviewAsync(Input.TargetSchemaId, options, await exports.NewestAsync(10, ct), ct);
            }
            catch (DefinitionException ex)
            {
                Problem = ex.Message;
            }
        }

        var title = Profile?.Name ?? "Neues Profil";
        Head(title, null, ("Exporte", "/Exports"), ("Profile", "/Exports/Profiles"), (title, null));
        ViewData["ActiveHref"] = "/Exports";
    }
}
