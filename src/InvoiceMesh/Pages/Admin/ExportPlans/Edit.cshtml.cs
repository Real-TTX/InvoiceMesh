using System.ComponentModel.DataAnnotations;
using InvoiceMesh.Configuration;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Automation;
using InvoiceMesh.Services.Backup;
using MatUi.Razor;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Admin.ExportPlans;

/// <summary>
/// A planned export: which export, which documents, when, and where the file goes. Passwords and the value of the webhook header are kept protected.
/// Saving tries a folder and a NAS by itself, "Prüfen" also an address (which gets a small test message); "Jetzt ausführen" saves and runs the plan now (the
/// documents of the run count as delivered). The last runs stand beside the form.
/// </summary>
public sealed class EditModel(ExportPlanService plans, ExportService exports, SecretProtector secrets) : PageModelBase
{
    public sealed class InputModel
    {
        [Required(ErrorMessage = "Gib dem Plan einen Namen.")]
        [Display(Name = "Name")]
        public string Name { get; set; } = "";

        [Display(Name = "Export")]
        public long? ExportProfileId { get; set; }

        public bool IsEnabled { get; set; } = true;

        [Display(Name = "Welche Belege")]
        public ExportSelection Selection { get; set; } = ExportSelection.New;

        [Range(1, 3660, ErrorMessage = "Zwischen 1 und 3660 Tagen.")]
        [Display(Name = "Tage")]
        public int Days { get; set; } = 7;

        public bool OnlyValid { get; set; } = true;

        public bool SkipEmpty { get; set; } = true;

        public ScheduleKind Schedule { get; set; } = ScheduleKind.Daily;

        [Range(1, 168, ErrorMessage = "Zwischen 1 und 168 Stunden.")]
        public int IntervalHours { get; set; } = 6;

        public string TimeOfDay { get; set; } = "06:00";

        public DayOfWeek DayOfWeek { get; set; } = DayOfWeek.Monday;

        [Range(1, 31, ErrorMessage = "Zwischen 1 und 31.")]
        public int DayOfMonth { get; set; } = 1;

        [Display(Name = "Wohin")]
        public DeliveryKind Delivery { get; set; } = DeliveryKind.Folder;

        [Display(Name = "Ordner")]
        public string? Path { get; set; }

        [Display(Name = "Server")]
        public string? Host { get; set; }

        [Display(Name = "Freigabe")]
        public string? Share { get; set; }

        public string? Domain { get; set; }

        [Display(Name = "Benutzername")]
        public string? UserName { get; set; }

        public string? Password { get; set; }

        [Display(Name = "Adresse")]
        public string? Url { get; set; }

        [Display(Name = "Header")]
        public string? HeaderName { get; set; }

        public string? HeaderValue { get; set; }
    }

    [BindProperty(SupportsGet = true)]
    public long? Id { get; set; }

    [BindProperty]
    public InputModel Input { get; set; } = new();

    public ExportPlan? Plan { get; private set; }

    public List<ExportPlanRun> Runs { get; private set; } = [];

    public List<Choice> Profiles { get; private set; } = [];

    /// <summary>The answer of the other side: was it reached, what did it say, and was it asked while saving (then the person may save anyway).</summary>
    public (bool Ok, string Message, bool Saving)? Check { get; private set; }

    public bool HasPassword => secrets.Holds(Plan?.PasswordProtected);

    public bool HasHeaderValue => secrets.Holds(Plan?.HeaderValueProtected);

    public static List<Choice> Selections => [.. Enum.GetValues<ExportSelection>().Select(s => new Choice(s.ToString(), ExportPlanService.Of(s)))];

    public static List<Choice> Schedules => [new(nameof(ScheduleKind.Daily), "Täglich"), new(nameof(ScheduleKind.Weekly), "Wöchentlich"), new(nameof(ScheduleKind.Monthly), "Monatlich"), new(nameof(ScheduleKind.Hourly), "Alle paar Stunden")];

    public static List<Choice> Weekdays => [.. Enum.GetValues<DayOfWeek>().OrderBy(d => ((int)d + 6) % 7).Select(d => new Choice(d.ToString(), BackupSchedule.DayName(d)))];

    public static List<Choice> Deliveries => [.. Enum.GetValues<DeliveryKind>().Select(d => new Choice(d.ToString(), IndexModel.Of(d)))];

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
                Name = p.Name, ExportProfileId = p.ExportProfileId, IsEnabled = p.IsEnabled, Selection = p.Selection, Days = p.Days, OnlyValid = p.OnlyValid, SkipEmpty = p.SkipEmpty,
                Schedule = p.Schedule, IntervalHours = p.IntervalHours, TimeOfDay = p.TimeOfDay.ToString("HH\\:mm"), DayOfWeek = p.DayOfWeek, DayOfMonth = p.DayOfMonth,
                Delivery = p.Delivery, Path = p.Path, Host = p.Host, Share = p.Share, Domain = p.Domain, UserName = p.UserName, Url = p.Url, HeaderName = p.HeaderName,
            };
        }
        else
        {
            Input.ExportProfileId = (await exports.LastUsedAsync(HttpContext.RequestAborted))?.Id;
            Input.Path = "exporte";
        }

        return Page();
    }

    public async Task<IActionResult> OnPostAsync(bool force = false)
    {
        if (!await PrepareAsync())
        {
            return NotFound();
        }

        if (await SaveAsync(force) is not { } plan)
        {
            return Page();
        }

        Flash(plan.IsEnabled ? $"Gespeichert. Der nächste Lauf ist am {Fmt.Moment(plan.NextRunDate)}." : "Gespeichert. Der Plan ist ausgeschaltet.");
        return RedirectToPage("/Admin/ExportPlans/Index");
    }

    /// <summary>Tries the settings in the form without saving them.</summary>
    public async Task<IActionResult> OnPostTestAsync()
    {
        if (!await PrepareAsync())
        {
            return NotFound();
        }

        var time = Validate();
        if (ModelState.IsValid)
        {
            var (ok, message) = await plans.CheckAsync(Probe(time), HttpContext.RequestAborted);
            Check = (ok, message, false);
        }

        return Page();
    }

    /// <summary>Saves and runs the plan now: what a person sees in the form is what runs.</summary>
    public async Task<IActionResult> OnPostRunAsync()
    {
        if (!await PrepareAsync())
        {
            return NotFound();
        }

        // The run itself finds out whether the other side can be reached.
        if (await SaveAsync(force: true) is not { } plan)
        {
            return Page();
        }

        // It runs to its end when the person leaves the page: what was delivered must be written down.
        var result = await plans.RunAsync(plan, manual: true, CancellationToken.None);
        if (result.Ok)
        {
            Flash(result.Message);
        }
        else
        {
            FlashError(result.Message);
        }

        return RedirectToPage(new { id = plan.Id });
    }

    public async Task<IActionResult> OnPostDeleteAsync()
    {
        if (Id is { } id && await plans.FindAsync(id, HttpContext.RequestAborted) is { } plan)
        {
            await plans.DeleteAsync(plan, HttpContext.RequestAborted);
            Flash($"„{plan.Name}“ ist gelöscht. Die abgelieferten Dateien bleiben.");
        }

        return RedirectToPage("/Admin/ExportPlans/Index");
    }

    /// <summary>Null when the form is not right, or when the folder cannot be reached and the person has not said to save anyway.</summary>
    private async Task<ExportPlan?> SaveAsync(bool force)
    {
        var time = Validate();
        if (!ModelState.IsValid)
        {
            return null;
        }

        if (!force && Input.IsEnabled && Input.Delivery != DeliveryKind.Webhook)
        {
            var (ok, message) = await plans.CheckAsync(Probe(time), HttpContext.RequestAborted);
            if (!ok)
            {
                Check = (false, message, true);
                return null;
            }
        }

        var plan = Plan ?? new ExportPlan();
        Apply(plan, time);
        await plans.SaveAsync(plan, HttpContext.RequestAborted);
        return plan;
    }

    private ExportPlan Probe(TimeOnly time)
    {
        var probe = new ExportPlan { PasswordProtected = Plan?.PasswordProtected, HeaderValueProtected = Plan?.HeaderValueProtected };
        Apply(probe, time);
        return probe;
    }

    private TimeOnly Validate()
    {
        if (Input.ExportProfileId is null || !Profiles.Any(p => p.Value == Input.ExportProfileId.ToString()))
        {
            ModelState.AddModelError("Input.ExportProfileId", "Wähle ein Profil.");
        }

        if (!TimeOnly.TryParseExact(Input.TimeOfDay, "HH:mm", out var time) && !TimeOnly.TryParse(Input.TimeOfDay, out time))
        {
            ModelState.AddModelError("Input.TimeOfDay", "Gib die Uhrzeit so ein: 06:00.");
        }

        switch (Input.Delivery)
        {
            case DeliveryKind.Smb when string.IsNullOrWhiteSpace(Input.Host):
                ModelState.AddModelError("Input.Host", "Gib den Namen oder die Adresse des NAS ein.");
                break;
            case DeliveryKind.Smb when string.IsNullOrWhiteSpace(Input.Share):
                ModelState.AddModelError("Input.Share", "Gib den Namen der Freigabe ein.");
                break;
            case DeliveryKind.Webhook when !Uri.TryCreate(Input.Url?.Trim(), UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https"):
                ModelState.AddModelError("Input.Url", "Gib die ganze Adresse ein, zum Beispiel https://erp.example.com/rechnungen.");
                break;
        }

        if (!string.IsNullOrWhiteSpace(Input.HeaderName) && Input.HeaderName.Trim().Any(c => !(char.IsAsciiLetterOrDigit(c) || c == '-')))
        {
            ModelState.AddModelError("Input.HeaderName", "Nur Buchstaben, Ziffern und Bindestriche, zum Beispiel Authorization.");
        }

        return time;
    }

    private void Apply(ExportPlan plan, TimeOnly time)
    {
        plan.Name = Input.Name.Trim();
        plan.ExportProfileId = Input.ExportProfileId ?? 0;
        plan.IsEnabled = Input.IsEnabled;
        plan.Selection = Input.Selection;
        plan.Days = Input.Days;
        plan.OnlyValid = Input.OnlyValid;
        plan.SkipEmpty = Input.SkipEmpty;
        plan.Schedule = Input.Schedule;
        plan.IntervalHours = Input.IntervalHours;
        plan.TimeOfDay = time;
        plan.DayOfWeek = Input.DayOfWeek;
        plan.DayOfMonth = Input.DayOfMonth;
        plan.Delivery = Input.Delivery;
        plan.Path = (Input.Path ?? "").Trim();
        switch (Input.Delivery)
        {
            case DeliveryKind.Smb:
                plan.Host = Input.Host?.Trim();
                plan.Share = Input.Share?.Trim();
                plan.Domain = Input.Domain?.Trim();
                plan.UserName = Input.UserName?.Trim();
                if (!string.IsNullOrEmpty(Input.Password))
                {
                    plan.PasswordProtected = secrets.Protect(Input.Password);
                }

                break;
            case DeliveryKind.Webhook:
                plan.Url = Input.Url?.Trim();
                plan.HeaderName = string.IsNullOrWhiteSpace(Input.HeaderName) ? null : Input.HeaderName.Trim();
                if (plan.HeaderName is null)
                {
                    plan.HeaderValueProtected = null;
                }
                else if (!string.IsNullOrEmpty(Input.HeaderValue))
                {
                    plan.HeaderValueProtected = secrets.Protect(Input.HeaderValue);
                }

                break;
        }
    }

    private async Task<bool> PrepareAsync()
    {
        if (Id is { } id)
        {
            Plan = await plans.FindAsync(id, HttpContext.RequestAborted);
            if (Plan is null)
            {
                return false;
            }

            Runs = await plans.RunsAsync(id, 12, HttpContext.RequestAborted);
        }

        Profiles = [.. (await exports.ProfilesAsync(HttpContext.RequestAborted)).Select(e => new Choice(e.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), e.Name))];
        var title = Plan is null ? "Neuer Plan" : Plan.Name;
        Head(title, null, ("Exporte", "/Exports"), ("Automatisch", "/Admin/ExportPlans"), (title, null));
        ViewData["ActiveHref"] = "/Exports";
        ViewData["Width"] = Plan is null ? "narrow" : null;
        return true;
    }
}
