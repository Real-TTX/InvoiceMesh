using System.ComponentModel.DataAnnotations;
using System.Globalization;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Backup;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;

namespace InvoiceMesh.Pages.Admin.Backup.Plans;

/// <summary>One plan. The password (optional) encrypts every backup of the plan; it is kept protected so that the plan can run by itself.</summary>
public sealed class EditModel(BackupCatalog catalog, ActivityLogger log) : BackupPage
{
    public sealed class InputModel
    {
        [Required(ErrorMessage = "Bitte gib dem Plan einen Namen.")]
        [Display(Name = "Name")]
        public string Name { get; set; } = "Jede Nacht";

        [Required(ErrorMessage = "Bitte wähle ein Ziel.")]
        [Display(Name = "Ziel")]
        public long? TargetId { get; set; }

        public BackupScope Scope { get; set; } = BackupScope.SystemAndFiles;

        public ScheduleKind Schedule { get; set; } = ScheduleKind.Daily;

        [Range(1, 168, ErrorMessage = "Bitte gib 1 bis 168 Stunden an.")]
        public int IntervalHours { get; set; } = 6;

        public string TimeOfDay { get; set; } = "02:30";

        public DayOfWeek DayOfWeek { get; set; } = DayOfWeek.Sunday;

        [Range(1, 31, ErrorMessage = "Bitte gib einen Tag von 1 bis 31 an.")]
        public int DayOfMonth { get; set; } = 1;

        [Range(0, 1000, ErrorMessage = "Bitte gib eine Zahl ab 0 ein.")]
        public int KeepLast { get; set; } = 7;

        [Range(0, 1000, ErrorMessage = "Bitte gib eine Zahl ab 0 ein.")]
        public int KeepDaily { get; set; }

        [Range(0, 1000, ErrorMessage = "Bitte gib eine Zahl ab 0 ein.")]
        public int KeepWeekly { get; set; }

        [Range(0, 1000, ErrorMessage = "Bitte gib eine Zahl ab 0 ein.")]
        public int KeepMonthly { get; set; }

        public bool Encrypt { get; set; }

        [Display(Name = "Passwort")]
        public string? Passphrase { get; set; }

        public bool IsEnabled { get; set; } = true;
    }

    [BindProperty(SupportsGet = true)]
    public long? Id { get; set; }

    [BindProperty]
    public InputModel Input { get; set; } = new();

    public BackupPlan? Plan { get; private set; }

    public List<SelectListItem> Targets { get; private set; } = [];

    public bool HasPassphrase => !string.IsNullOrEmpty(Plan?.PassphraseProtected);

    public async Task<IActionResult> OnGetAsync()
    {
        if (!await PrepareAsync())
        {
            return NotFound();
        }

        if (Plan is { } p)
        {
            Input = new InputModel
            {
                Name = p.Name, TargetId = p.TargetId, Scope = p.Scope, Schedule = p.Schedule, IntervalHours = p.IntervalHours, TimeOfDay = p.TimeOfDay.ToString("HH\\:mm", CultureInfo.InvariantCulture),
                DayOfWeek = p.DayOfWeek, DayOfMonth = p.DayOfMonth, KeepLast = p.KeepLast, KeepDaily = p.KeepDaily, KeepWeekly = p.KeepWeekly, KeepMonthly = p.KeepMonthly,
                Encrypt = HasPassphrase, IsEnabled = p.IsEnabled,
            };
        }
        else if (Targets.Count > 0)
        {
            Input.Name = await catalog.SuggestNameAsync(Input.Name, HttpContext.RequestAborted);
            Input.TargetId = long.Parse(Targets[0].Value, CultureInfo.InvariantCulture);
        }

        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!await PrepareAsync())
        {
            return NotFound();
        }

        if (Input.TargetId is { } chosen && Targets.All(t => t.Value != chosen.ToString(CultureInfo.InvariantCulture)))
        {
            ModelState.AddModelError("Input.TargetId", "Bitte wähle ein Ziel.");
        }
        else if (Input is { TargetId: { } target, Name.Length: > 0 } && await catalog.IsNameTakenAsync(Input.Name, target, Id, HttpContext.RequestAborted))
        {
            ModelState.AddModelError("Input.Name", "Diesen Namen hat schon ein anderer Plan mit diesem Ziel.");
        }

        if (!TimeOnly.TryParse(Input.TimeOfDay, CultureInfo.InvariantCulture, out var time))
        {
            ModelState.AddModelError("Input.TimeOfDay", "Bitte gib die Uhrzeit so ein: 02:30.");
        }

        if (Input.Encrypt && !HasPassphrase && string.IsNullOrEmpty(Input.Passphrase))
        {
            ModelState.AddModelError("Input.Passphrase", "Bitte vergib ein Passwort.");
        }

        if (!ModelState.IsValid)
        {
            return Page();
        }

        var plan = Plan ?? new BackupPlan();
        plan.Name = Input.Name.Trim();
        plan.TargetId = Input.TargetId!.Value;
        plan.Scope = Input.Scope;
        plan.Schedule = Input.Schedule;
        plan.IntervalHours = Input.IntervalHours;
        plan.TimeOfDay = time;
        plan.DayOfWeek = Input.DayOfWeek;
        plan.DayOfMonth = Input.DayOfMonth;
        plan.KeepLast = Input.KeepLast;
        plan.KeepDaily = Input.KeepDaily;
        plan.KeepWeekly = Input.KeepWeekly;
        plan.KeepMonthly = Input.KeepMonthly;
        plan.IsEnabled = Input.IsEnabled;
        await catalog.SavePlanAsync(plan, !Input.Encrypt ? "" : string.IsNullOrEmpty(Input.Passphrase) ? null : Input.Passphrase, HttpContext.RequestAborted);
        await log.LogAsync("Sicherungsplan gespeichert", nameof(BackupPlan), plan.Id, plan.Name);
        Flash($"Der Plan „{plan.Name}“ ist gespeichert.");
        return RedirectToPage("/Admin/Backup/Plans/Index");
    }

    /// <summary>Starts the plan now, in the background; the overview shows when it is done.</summary>
    public async Task<IActionResult> OnPostRunAsync()
    {
        if (!await PrepareAsync() || Plan is null)
        {
            return NotFound();
        }

        if (BackupService.IsBusy)
        {
            FlashError(Busy);
            return RedirectToPage(new { id = Id });
        }

        await catalog.StartAsync(Plan.Id);
        Flash("Die Sicherung läuft.");
        return RedirectToPage("/Admin/Backup/Index");
    }

    public async Task<IActionResult> OnPostDeleteAsync()
    {
        if (await PrepareAsync() && Plan is { } plan)
        {
            await catalog.DeletePlanAsync(plan, HttpContext.RequestAborted);
            await log.LogAsync("Sicherungsplan gelöscht", nameof(BackupPlan), plan.Id, plan.Name);
            Flash($"Der Plan „{plan.Name}“ ist gelöscht.");
        }

        return RedirectToPage("/Admin/Backup/Plans/Index");
    }

    private async Task<bool> PrepareAsync()
    {
        if (Id is { } id)
        {
            Plan = await catalog.GetPlanAsync(id, HttpContext.RequestAborted);
            if (Plan is null)
            {
                return false;
            }
        }

        Targets = await catalog.Targets().OrderBy(t => t.Name).Select(t => new SelectListItem(t.Name, t.Id.ToString())).ToListAsync(HttpContext.RequestAborted);
        BackupHead(Plan?.Name ?? "Neuer Plan", ("Pläne", "/Admin/Backup/Plans"), narrow: true);
        return true;
    }
}
