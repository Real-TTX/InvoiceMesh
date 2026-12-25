using System.ComponentModel.DataAnnotations;
using System.Globalization;
using InvoiceMesh.Core.Mapping;
using InvoiceMesh.Core.Schemas;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.UiKit;
using MatUi.Razor;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Schemas;

/// <summary>A new list of fields: the usual ones of an invoice, an empty one, a copy, or one from a file.</summary>
public sealed class NewModel(DefinitionEditor editor, DefinitionService definitions, ActivityLogger log, NavCounts counts) : PageModelBase
{
    /// <summary>A file with fields is small; anything bigger is something else.</summary>
    internal const long MaxFileSize = 5 * 1024 * 1024;

    public sealed class InputModel
    {
        [Required(ErrorMessage = "Bitte gib einen Namen ein."), StringLength(200)]
        public string? Name { get; set; }

        /// <summary>"ueblich", "leer", "kopie" or "datei".</summary>
        public string Start { get; set; } = "ueblich";

        public long? CopyOf { get; set; }
    }

    [BindProperty]
    public InputModel Input { get; set; } = new();

    [BindProperty]
    public IFormFile? Upload { get; set; }

    public IReadOnlyList<Choice> Existing { get; private set; } = [];

    public async Task OnGetAsync()
    {
        await PrepareAsync();
        Input.CopyOf = long.TryParse(Existing.FirstOrDefault()?.Value, CultureInfo.InvariantCulture, out var first) ? first : null;
    }

    private async Task PrepareAsync()
    {
        Head("Neue Feldliste", null, ("Meine Felder", "/Schemas"), ("Neue Feldliste", null));
        ViewData["ActiveHref"] = "/Schemas";
        Existing = [.. (await definitions.SchemasAsync(HttpContext.RequestAborted)).Select(s => new Choice(s.Id.ToString(CultureInfo.InvariantCulture), s.Name))];
    }

    public async Task<IActionResult> OnPostAsync()
    {
        await PrepareAsync();
        SchemaFile? file = null;
        if (Input.Start == "datei")
        {
            if (Upload is null || Upload.Length == 0)
            {
                ModelState.AddModelError("Upload", "Wähle eine Datei.");
            }
            else
            {
                try
                {
                    file = await ReadAsync(Upload, HttpContext.RequestAborted);

                    // The name may stand in the file already.
                    if (string.IsNullOrWhiteSpace(Input.Name) && !string.IsNullOrWhiteSpace(file.Name))
                    {
                        Input.Name = file.Name;
                        ModelState.Remove("Input.Name");
                    }

                    if (file.Schema is null)
                    {
                        ModelState.AddModelError("Upload", "In der Datei stehen nur Quellen, keine Felder.");
                    }
                }
                catch (DefinitionException ex)
                {
                    ModelState.AddModelError("Upload", ex.Message.Replace(" Der Entwurf ist unverändert.", "", StringComparison.Ordinal));
                }
            }
        }
        else if (Input.Start == "kopie" && Input.CopyOf is null)
        {
            ModelState.AddModelError("Input.CopyOf", "Wähle die Felder, die du kopieren willst.");
        }

        if (!ModelState.IsValid)
        {
            return Page();
        }

        TargetSchema schema;
        try
        {
            schema = Input.Start switch
            {
                "kopie" => await editor.CopyAsync(Input.CopyOf!.Value, Input.Name!, HttpContext.RequestAborted),
                "datei" => await editor.CreateAsync(Input.Name!, file!.Description, file.Schema!, file.Mapping ?? new MappingDefinition(), HttpContext.RequestAborted),
                "leer" => await editor.CreateAsync(Input.Name!, null, new SchemaDefinition(), new MappingDefinition(), HttpContext.RequestAborted),
                _ => await editor.CreateAsync(Input.Name!, null, Defaults.Schema(), Defaults.Mapping(), HttpContext.RequestAborted),
            };
        }
        catch (DefinitionException ex)
        {
            ModelState.AddModelError(string.Empty, ex.Message);
            return Page();
        }

        await log.LogAsync("Felder angelegt", nameof(TargetSchema), schema.Id, schema.Name);
        counts.Invalidate();
        return Redirect(Input.Start == "leer" ? $"/Schemas/Add?id={schema.Id}" : $"/Schemas/Edit?id={schema.Id}");
    }

    /// <summary>The fields in a file somebody chose; a file that is none gives a sentence and no error page.</summary>
    internal static async Task<SchemaFile> ReadAsync(IFormFile file, CancellationToken ct)
    {
        if (file.Length > MaxFileSize)
        {
            throw new DefinitionException("Das ist keine Datei mit Feldern von InvoiceMesh. Der Entwurf ist unverändert.");
        }

        using var reader = new StreamReader(file.OpenReadStream());
        return SchemaFile.Read(await reader.ReadToEndAsync(ct));
    }
}
