using System.ComponentModel.DataAnnotations;
using System.Text;
using InvoiceMesh.Core;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.UiKit;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Schemas;

/// <summary>What concerns the whole list of fields: its name, whether new documents get it, the file to keep or to pass on, sources of its own per format, and its end.</summary>
public sealed class SettingsModel(DefinitionEditor editor, DefinitionPreview preview, ActivityLogger log, NavCounts counts) : SchemaPage(editor, preview)
{
    public sealed class InputModel
    {
        [Required(ErrorMessage = "Bitte gib einen Namen ein."), StringLength(200)]
        public string? Name { get; set; }

        [StringLength(1000)]
        public string? Description { get; set; }

        public bool IsDefault { get; set; }
    }

    [BindProperty]
    public InputModel Input { get; set; } = new();

    protected override string TabKey => "settings";

    public async Task<IActionResult> OnGetAsync()
    {
        if (!await LoadAsync())
        {
            return NotFound();
        }

        Input = new InputModel { Name = Work.Schema.Name, Description = Work.Schema.Description, IsDefault = Work.Schema.IsDefault };
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!await LoadAsync())
        {
            return NotFound();
        }

        if (ModelState.IsValid)
        {
            var error = await TryAsync(async () =>
            {
                if (Input.IsDefault && !Work.Schema.IsDefault)
                {
                    await Editor.MakeDefaultAsync(Id, Aborted);
                }

                await Editor.DescribeAsync(Id, Input.Name!, Input.Description, Aborted);
            });
            if (error is null)
            {
                Flash("Gespeichert.");
                return Redirect($"/Schemas/Settings?id={Id}");
            }

            ModelState.AddModelError("Input.IsDefault", error);
        }

        return Page();
    }

    /// <summary>The fields with their sources as a file: to keep, or for another installation.</summary>
    public async Task<IActionResult> OnGetExportAsync()
    {
        if (!await LoadAsync())
        {
            return NotFound();
        }

        var name = string.Concat(Work.Schema.Name.Select(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_' ? c : '-')).Trim();
        return File(Encoding.UTF8.GetBytes(CoreJson.Serialize(DefinitionEditor.FileOf(Work), indented: true)), "application/json", $"{(name.Length == 0 ? "Felder" : name)}.json");
    }

    public async Task<IActionResult> OnPostImportAsync(IFormFile? file)
    {
        if (!await LoadAsync())
        {
            return NotFound();
        }

        if (file is null || file.Length == 0)
        {
            FlashError("Wähle zuerst eine Datei.");
            return Redirect($"/Schemas/Settings?id={Id}");
        }

        if (await TryAsync(async () => await Editor.ImportAsync(Id, await NewModel.ReadAsync(file, Aborted), Aborted)) is { } error)
        {
            FlashError(error);
            return Redirect($"/Schemas/Settings?id={Id}");
        }

        await log.LogAsync("Felder aus Datei", nameof(TargetSchema), Id, file.FileName);
        counts.Invalidate();
        Flash("Die Felder aus der Datei sind jetzt dein Entwurf.");
        return Redirect(EditUrl);
    }

    public async Task<IActionResult> OnPostDeleteAsync()
    {
        if (!await LoadAsync())
        {
            return NotFound();
        }

        if (await TryAsync(() => Editor.DeleteAsync(Id, Aborted)) is { } error)
        {
            FlashError(error);
            return Redirect($"/Schemas/Settings?id={Id}");
        }

        await log.LogAsync("Felder gelöscht", nameof(TargetSchema), Id, Work.Schema.Name);
        counts.Invalidate();
        Flash($"„{Work.Schema.Name}“ ist gelöscht.");
        return Redirect("/Schemas");
    }
}
