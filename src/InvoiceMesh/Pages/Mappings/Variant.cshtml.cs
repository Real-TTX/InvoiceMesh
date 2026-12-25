using System.ComponentModel.DataAnnotations;
using System.Globalization;
using InvoiceMesh.Core.Formats;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using MatUi.Razor;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Mappings;

/// <summary>For which documents a mapping of its own applies.</summary>
public sealed class VariantModel(DefinitionLists lists, DefinitionEditor editor, SpecificationProvider specs, ActivityLogger log) : PageModelBase
{
    public sealed class InputModel
    {
        [Required(ErrorMessage = "Bitte gib einen Namen ein."), StringLength(200)]
        public string? Name { get; set; }

        public string? Syntax { get; set; }

        [StringLength(100)]
        public string? Standard { get; set; }

        [StringLength(100)]
        public string? Profile { get; set; }

        [StringLength(50)]
        public string? FormatVersion { get; set; }

        [Range(-1000, 1000, ErrorMessage = "Eine Zahl von -1000 bis 1000.")]
        public int Priority { get; set; }

        public bool IsEnabled { get; set; } = true;
    }

    [BindProperty(SupportsGet = true)]
    public long? Id { get; set; }

    [BindProperty(SupportsGet = true, Name = "schema")]
    public long? SchemaId { get; set; }

    [BindProperty]
    public InputModel Input { get; set; } = new();

    public MappingSet? Set { get; private set; }

    public IReadOnlyList<Choice> Standards { get; private set; } = [];

    public static readonly IReadOnlyList<Choice> Syntaxes =
    [
        new(nameof(InvoiceSyntax.Ubl), "UBL"), new(nameof(InvoiceSyntax.Cii), "CII"), new(nameof(InvoiceSyntax.CiiZugferdV1), "ZUGFeRD 1.0"), new(nameof(InvoiceSyntax.None), "Text und Scans"),
    ];

    public string BackUrl => $"/Mappings?schema={SchemaId}";

    private async Task<bool> PrepareAsync()
    {
        if (Id is { } id)
        {
            Set = await lists.MappingSetAsync(id, HttpContext.RequestAborted);
            if (Set is null)
            {
                return false;
            }

            SchemaId = Set.TargetSchemaId;
        }

        if (await lists.SchemaAsync(SchemaId ?? 0, HttpContext.RequestAborted) is not { } schema)
        {
            return false;
        }

        var title = Set?.Name ?? "Eigene Quellen für ein Format";
        Head(title, null, ("Meine Felder", "/Schemas"), (schema.Name, $"/Schemas/Edit?id={schema.Id}"), ("Eigene Quellen je Format", BackUrl), (title, null));
        ViewData["ActiveHref"] = "/Schemas";
        Standards = [.. specs.Registry.All.Select(s => s.Standard).Distinct().Order(StringComparer.Ordinal).Select(s => new Choice(s, s))];
        if (Set?.Standard is { Length: > 0 } own && Standards.All(s => s.Value != own))
        {
            Standards = [.. Standards, new Choice(own, own)];
        }

        return true;
    }

    public async Task<IActionResult> OnGetAsync()
    {
        if (!await PrepareAsync())
        {
            return NotFound();
        }

        if (Set is not null)
        {
            Input = new InputModel { Name = Set.Name, Syntax = Set.Syntax, Standard = Set.Standard, Profile = Set.Profile, FormatVersion = Set.FormatVersion, Priority = Set.Priority, IsEnabled = Set.IsEnabled };
        }

        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!await PrepareAsync())
        {
            return NotFound();
        }

        if (Set is null && new[] { Input.Syntax, Input.Standard, Input.Profile, Input.FormatVersion }.All(string.IsNullOrWhiteSpace))
        {
            ModelState.AddModelError("Input.Standard", "Wähle ein Format.");
        }

        if (!ModelState.IsValid)
        {
            return Page();
        }

        var input = new VariantInput(Input.Name!, Input.Syntax, Input.Standard, Input.Profile, Input.FormatVersion, Input.Priority, Input.IsEnabled);
        try
        {
            if (Set is null)
            {
                Set = await editor.AddVariantAsync(SchemaId!.Value, input, HttpContext.RequestAborted);
                await log.LogAsync("Eigene Quellen angelegt", nameof(MappingSet), Set.Id, Set.Name);
                return Redirect(string.Create(CultureInfo.InvariantCulture, $"/Schemas/Edit?id={SchemaId}&fuer={Set.Id}"));
            }

            await editor.ChangeVariantAsync(Set.Id, input, HttpContext.RequestAborted);
        }
        catch (DefinitionException ex)
        {
            ModelState.AddModelError(string.Empty, ex.Message);
            return Page();
        }

        Flash("Gespeichert.");
        return Redirect(BackUrl);
    }

    public async Task<IActionResult> OnPostDeleteAsync()
    {
        if (!await PrepareAsync() || Set is null)
        {
            return NotFound();
        }

        try
        {
            await editor.DeleteVariantAsync(Set.Id, HttpContext.RequestAborted);
            await log.LogAsync("Eigene Quellen gelöscht", nameof(MappingSet), Set.Id, Set.Name);
            Flash($"„{Set.Name}“ ist gelöscht.");
        }
        catch (DefinitionException ex)
        {
            FlashError(ex.Message);
        }

        return Redirect(BackUrl);
    }
}
