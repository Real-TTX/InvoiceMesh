using System.ComponentModel.DataAnnotations;
using System.Globalization;
using InvoiceMesh.Configuration;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Automation;
using InvoiceMesh.UiKit;
using MatUi.Razor;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Admin.Intake;

/// <summary>
/// An intake source: a folder, the NAS or a mailbox, how often it is looked at and what happens to what was taken. A new one starts with its kind, then only
/// the fields of that kind are shown. Saving tries the settings by itself. Passwords are kept protected. What came in last stands beside the form.
/// </summary>
public sealed class EditModel(IntakeService intake, AutomationStatus automation, MailboxReader mailboxes, MailFilingOverview filings, SecretProtector secrets, NavCounts counts, TimeProvider clock) : PageModelBase
{
    public sealed class InputModel
    {
        [StringLength(200)]
        public string? Name { get; set; }

        public bool IsEnabled { get; set; } = true;

        [Range(1, 1440, ErrorMessage = "Zwischen 1 und 1440 Minuten.")]
        public int IntervalMinutes { get; set; } = 15;

        public string? Path { get; set; }

        /// <summary>move: into <see cref="DoneFolder"/>; otherwise a file is deleted and a mail stays where it is, marked as read.</summary>
        public string Done { get; set; } = Move;

        public string? DoneFolder { get; set; }

        public string? Host { get; set; }

        [Range(1, 65535, ErrorMessage = "Zwischen 1 und 65535.")]
        public int Port { get; set; } = 993;

        public MailSecurity Security { get; set; } = MailSecurity.Tls;

        public string? Share { get; set; }

        public string? Domain { get; set; }

        /// <summary>The address of the mailbox: what most providers want as the user name.</summary>
        public string? Address { get; set; }

        public string? UserName { get; set; }

        public string? Password { get; set; }

        /// <summary>Empty: the inbox.</summary>
        public string? MailFolder { get; set; }

        /// <summary>Every finished XRechnung goes back into the mailbox, into <see cref="FileFolder"/>.</summary>
        public bool Files { get; set; }

        [StringLength(200)]
        public string? FileFolder { get; set; }
    }

    private const string Move = "move";

    /// <summary>The folder that is proposed for the finished XRechnungen; the second one when the mails that were taken in already go into the first.</summary>
    private static readonly string[] FileFolders = ["Processed", "XRechnungen"];

    [BindProperty(SupportsGet = true)]
    public long? Id { get; set; }

    [BindProperty(SupportsGet = true)]
    public IntakeKind? Kind { get; set; }

    [BindProperty]
    public InputModel Input { get; set; } = new();

    public IntakeSource? Source { get; private set; }

    public List<IntakeItem> Items { get; private set; } = [];

    /// <summary>What was put back into the mailbox and what waits; null when nothing is and nothing was.</summary>
    public FilingOverview? Filing { get; private set; }

    /// <summary>Asked before the intake is taken away: with what does not come any more then.</summary>
    public string DeleteQuestion => $"„{Source?.Name}“ trennen? Die Belege bleiben." + (Source?.FileFolder is null || Filing is not { Waiting: > 0 } filing ? ""
        : $" {Ui.Plural(filing.Waiting, "XRechnung kommt", "XRechnungen kommen")} dann nicht mehr ins Postfach.");

    /// <summary>How many mails or files were set aside and still wait for a person.</summary>
    public int Aside { get; private set; }

    /// <summary>When the page was made: "Erledigt" is said of what stands on it, not of what was set aside meanwhile.</summary>
    public long ShownAt { get; } = clock.GetUtcNow().UtcTicks;

    /// <summary>The answer of the other side: was it reached, what did it say, and was it asked while saving (then the person may save anyway).</summary>
    public (bool Ok, string Message, bool Saving)? Check { get; private set; }

    /// <summary>What the provider of the mailbox wants besides the address and the password.</summary>
    public string? MailNote => Kind == IntakeKind.Mailbox && MailProviders.Of(Input.Address) is { } provider && (Source is null || !provider.Possible) ? provider.Hint : null;

    /// <summary>The server is not known by the address: its fields are open.</summary>
    public bool ShowServer { get; private set; }

    public bool HasPassword => secrets.Holds(Source?.PasswordProtected);

    public List<Choice> Intervals
    {
        get
        {
            int[] usual = [5, 15, 30, 60, 240, 1440];
            return [.. usual.Append(Input.IntervalMinutes).Distinct().Order().Select(m => new Choice(m.ToString(CultureInfo.InvariantCulture), IntakeService.Describe(m)))];
        }
    }

    public List<Choice> DoneChoices => Kind == IntakeKind.Mailbox
        ? [new("keep", "Als gelesen markieren"), new(Move, "In einen Ordner verschieben")]
        : [new(Move, "In einen Unterordner verschieben"), new("delete", "Löschen")];

    public static List<Choice> Securities => [new(nameof(MailSecurity.Tls), "TLS"), new(nameof(MailSecurity.StartTls), "STARTTLS"), new(nameof(MailSecurity.None), "Keine")];

    public async Task<IActionResult> OnGetAsync()
    {
        if (!await PrepareAsync())
        {
            return NotFound();
        }

        if (Source is { } s)
        {
            var address = s.UserName?.Contains('@', StringComparison.Ordinal) == true;
            Input = new InputModel
            {
                Name = s.Name, IsEnabled = s.IsEnabled, IntervalMinutes = s.IntervalMinutes, Path = s.Path, DoneFolder = s.DoneFolder, Host = s.Host, Port = s.Port, Security = s.Security,
                Done = string.IsNullOrEmpty(s.DoneFolder) ? "keep" : Move, Share = s.Share, Domain = s.Domain, MailFolder = s.MailFolder == Mailbox.Inbox ? null : s.MailFolder,
                Address = s.Kind == IntakeKind.Mailbox && address ? s.UserName : null, UserName = s.Kind == IntakeKind.Mailbox && address ? null : s.UserName,
                Files = s.FileFolder is not null, FileFolder = s.FileFolder ?? FileFolders.FirstOrDefault(f => !Mailbox.AreSame(f, s.DoneFolder ?? "") && !Mailbox.AreSame(f, s.MailFolder)),
            };
            if (s.Kind != IntakeKind.Mailbox && Input.Done != Move)
            {
                Input.Done = "delete";
            }
        }
        else if (Kind is { } kind)
        {
            Input.Path = kind == IntakeKind.Folder ? "eingang" : null;
            Input.Done = kind == IntakeKind.Mailbox ? "keep" : Move;
            Input.DoneFolder = kind == IntakeKind.Mailbox ? null : "verarbeitet";
            Input.FileFolder = FileFolders[0];
        }

        return Page();
    }

    /// <summary>The server of the mailbox with this address, for the form (exchange.js). 204 when it cannot be found.</summary>
    public async Task<IActionResult> OnGetMailSettingsAsync(string? address)
    {
        var found = await mailboxes.FindAsync(address ?? "", HttpContext.RequestAborted);
        return new JsonResult(found is null ? null : new { host = found.Host, port = found.Port, security = found.Security.ToString(), note = found.Hint });
    }

    public async Task<IActionResult> OnPostAsync(bool force = false)
    {
        if (!await PrepareAsync() || Kind is null)
        {
            return NotFound();
        }

        await ValidateAsync();
        if (!ModelState.IsValid)
        {
            return Page();
        }

        var said = "";
        var files = Kind == IntakeKind.Mailbox && Input.Files;
        if (!force && (Input.IsEnabled || files))
        {
            var (ok, message) = await intake.CheckAsync(Probe(), HttpContext.RequestAborted);
            if (!ok)
            {
                Check = (false, message, true);
                return Page();
            }

            said = " " + message;
        }

        var source = Source ?? new IntakeSource();
        var left = source.FileFolder is null || files ? 0 : await filings.WaitingAsync(source.Id, HttpContext.RequestAborted);
        Apply(source);
        await intake.SaveAsync(source, HttpContext.RequestAborted);
        said += left == 0 ? "" : $" {Ui.Plural(left, "XRechnung kommt", "XRechnungen kommen")} nicht mehr ins Postfach.";
        Flash(source.IsEnabled ? $"Gespeichert.{said}" : files ? "Gespeichert. Abgeholt wird nichts mehr, fertige XRechnungen kommen weiter ins Postfach." : $"Gespeichert. Der Eingang ist ausgeschaltet.{said}");
        return RedirectToPage("/Admin/Intake/Index");
    }

    /// <summary>Tries the settings in the form without saving them.</summary>
    public async Task<IActionResult> OnPostTestAsync()
    {
        if (!await PrepareAsync() || Kind is null)
        {
            return NotFound();
        }

        await ValidateAsync();
        if (ModelState.IsValid)
        {
            var (ok, message) = await intake.CheckAsync(Probe(), HttpContext.RequestAborted);
            Check = (ok, message, false);
        }

        return Page();
    }

    /// <summary>Saves and takes in what is there now: what a person sees in the form is what runs.</summary>
    public async Task<IActionResult> OnPostRunAsync()
    {
        if (!await PrepareAsync() || Source is not { } source)
        {
            return NotFound();
        }

        await ValidateAsync();
        if (!ModelState.IsValid)
        {
            return Page();
        }

        // The run itself finds out whether the other side can be reached.
        Apply(source);
        await intake.SaveAsync(source, HttpContext.RequestAborted);

        // It runs to its end when the person leaves the page.
        var outcome = await intake.RunAsync(source, manual: true, CancellationToken.None);
        counts.Invalidate();
        if (source.LastRunOk && outcome.Problems.Count == 0)
        {
            Flash(source.LastStatus ?? "Abgeholt.");
        }
        else
        {
            FlashError(source.LastRunOk ? IntakeService.Summary(outcome) : source.LastStatus ?? "");
        }

        return RedirectToPage(new { id = source.Id });
    }

    /// <summary>The person has dealt with what was set aside.</summary>
    public async Task<IActionResult> OnPostNotedAsync(long shownAt)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        if (Id is { } id && shownAt > 0 && shownAt <= now.Ticks)
        {
            await automation.NoteAsync(id, new DateTime(shownAt, DateTimeKind.Utc), now, HttpContext.RequestAborted);
        }

        return RedirectToPage(new { id = Id });
    }

    public async Task<IActionResult> OnPostDeleteAsync()
    {
        if (Id is { } id && await intake.FindAsync(id, HttpContext.RequestAborted) is { } source)
        {
            await intake.DeleteAsync(source, HttpContext.RequestAborted);
            Flash($"„{source.Name}“ ist getrennt. Die Belege bleiben.");
        }

        return RedirectToPage("/Admin/Intake/Index");
    }

    private async Task ValidateAsync()
    {
        void Missing(string field, string? value, string message)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                ModelState.AddModelError("Input." + field, message);
            }
        }

        if (Kind == IntakeKind.Smb)
        {
            Missing(nameof(Input.Host), Input.Host, "Gib den Namen oder die Adresse des NAS ein.");
            Missing(nameof(Input.Share), Input.Share, "Gib den Namen der Freigabe ein.");
        }
        else if (Kind == IntakeKind.Mailbox)
        {
            if (string.IsNullOrWhiteSpace(Input.Address) && string.IsNullOrWhiteSpace(Input.UserName))
            {
                Missing(nameof(Input.Address), null, "Gib die Adresse des Postfachs ein.");
                return;
            }

            if (string.IsNullOrWhiteSpace(Input.Host) && await mailboxes.FindAsync(Input.Address ?? "", HttpContext.RequestAborted) is { } found)
            {
                (Input.Host, Input.Port, Input.Security) = (found.Host, found.Port, found.Security);
                foreach (var field in new[] { nameof(Input.Host), nameof(Input.Port), nameof(Input.Security) })
                {
                    ModelState.Remove("Input." + field);
                }
            }

            ShowServer = string.IsNullOrWhiteSpace(Input.Host);
            Missing(nameof(Input.Host), Input.Host, "Trage den IMAP-Server ein. Dein Anbieter nennt ihn dir.");
            if (!HasPassword)
            {
                Missing(nameof(Input.Password), Input.Password, "Gib das Passwort ein.");
            }

            if (Input.Files)
            {
                Missing(nameof(Input.FileFolder), Input.FileFolder, "Gib den Namen des Ordners ein.");
                var folder = Input.FileFolder ?? "";
                if (Mailbox.AreSame(folder, string.IsNullOrWhiteSpace(Input.MailFolder) ? Mailbox.Inbox : Input.MailFolder))
                {
                    ModelState.AddModelError("Input.FileFolder", Mailbox.IsReadFrom);
                }
                else if (folder.Trim().Length > 0 && Input.Done == Move && Mailbox.AreSame(folder, Input.DoneFolder ?? ""))
                {
                    ModelState.AddModelError("Input.FileFolder", Mailbox.IsForDone);
                }
            }
        }

        if (Input.Done == Move)
        {
            Missing(nameof(Input.DoneFolder), Input.DoneFolder, "Gib den Namen des Ordners ein.");
            if (Kind != IntakeKind.Mailbox && Input.DoneFolder?.Trim() is { Length: > 0 } folder && (folder.IndexOfAny(['/', '\\']) >= 0 || folder is "." or ".." || folder.Equals(IntakeService.FailedFolder, StringComparison.OrdinalIgnoreCase)))
            {
                ModelState.AddModelError("Input.DoneFolder", $"Nur der Name eines Unterordners, nicht „{IntakeService.FailedFolder}“.");
            }
        }
    }

    private IntakeSource Probe()
    {
        var probe = new IntakeSource { PasswordProtected = Source?.PasswordProtected };
        Apply(probe);
        return probe;
    }

    private void Apply(IntakeSource source)
    {
        source.Kind = Kind!.Value;
        source.IsEnabled = Input.IsEnabled;
        source.IntervalMinutes = Input.IntervalMinutes;
        source.DoneFolder = Input.Done == Move ? Input.DoneFolder?.Trim() : null;
        source.Path = (Input.Path ?? "").Trim();
        if (source.Kind != IntakeKind.Folder)
        {
            source.Host = Input.Host?.Trim();
            source.UserName = source.Kind == IntakeKind.Mailbox && string.IsNullOrWhiteSpace(Input.UserName) ? Input.Address?.Trim() : Input.UserName?.Trim();
            if (!string.IsNullOrEmpty(Input.Password))
            {
                source.PasswordProtected = secrets.Protect(Input.Password);
            }
        }

        if (source.Kind == IntakeKind.Smb)
        {
            source.Share = Input.Share?.Trim();
            source.Domain = Input.Domain?.Trim();
        }
        else if (source.Kind == IntakeKind.Mailbox)
        {
            source.Port = Input.Port;
            source.Security = Input.Security;
            source.FileFolder = Input.Files ? Input.FileFolder?.Trim() : null;
            source.MailFolder = string.IsNullOrWhiteSpace(Input.MailFolder) ? Mailbox.Inbox : Input.MailFolder.Trim();
        }

        source.Name = !string.IsNullOrWhiteSpace(Input.Name) ? Input.Name.Trim() : source.Kind switch
        {
            IntakeKind.Mailbox => source.UserName ?? "E-Mail",
            IntakeKind.Smb => $"{source.Share} auf {source.Host}",
            _ => source.Path.Length == 0 ? "eingang" : source.Path,
        };
    }

    private async Task<bool> PrepareAsync()
    {
        if (Id is { } id)
        {
            Source = await intake.FindAsync(id, HttpContext.RequestAborted);
            if (Source is null)
            {
                return false;
            }

            Kind = Source.Kind;
            Items = await intake.ItemsAsync(id, 20, HttpContext.RequestAborted);
            Aside = (await automation.SetAsideAsync(HttpContext.RequestAborted)).GetValueOrDefault(id);
            if (Kind == IntakeKind.Mailbox)
            {
                var filing = await filings.OfAsync(id, HttpContext.RequestAborted);
                Filing = Source.FileFolder is not null || filing.Filed.Count > 0 ? filing : null;
            }
        }

        var title = Source?.Name ?? (Kind is { } kind ? $"Neuer Eingang: {IndexModel.Of(kind)}" : "Neuer Eingang");
        Head(title, null, ("Einstellungen", null), ("Eingänge", "/Admin/Intake"), (title, null));
        ViewData["ActiveHref"] = "/Admin/Intake";
        ViewData["Width"] = Source is null ? "narrow" : null;
        return true;
    }

    /// <summary>The state of an item as an icon with its tone, for the list beside the form.</summary>
    public static (string Icon, string Tone, string Text) Of(IntakeItem item) => item.State switch
    {
        IntakeState.Taken => ("check-circle", "ok", item.DocumentCount == 1 ? "aufgenommen" : $"{item.DocumentCount} Belege"),
        IntakeState.Duplicate => ("copy", "info", "gab es schon"),
        IntakeState.Nothing => ("minus", "info", "kein Anhang"),
        IntakeState.Retry => ("refresh", "warn", "wird noch einmal versucht"),
        _ => ("x-circle", "error", "beiseitegelegt"),
    };
}
