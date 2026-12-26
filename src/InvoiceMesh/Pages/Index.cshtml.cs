using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Automation;
using InvoiceMesh.Services.Documents;
using InvoiceMesh.UiKit;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages;

/// <summary>The start page: put invoices in, see what is to do and why, and what came in.</summary>
public sealed class IndexModel(OverviewService overview, DocumentListService documents, AutomationStatus automation, DemoData demo, ActivityLogger log, NavCounts counts, ICurrentUser current, TimeProvider clock) : PageModelBase
{
    private const int Shown = 6;

    public Figures Figures { get; private set; } = null!;

    /// <summary>What runs by itself and does not work, for those who can set it right.</summary>
    public IReadOnlyList<SystemCheck> Faults { get; private set; } = [];

    /// <summary>What is to do, files that could not be read first.</summary>
    public IReadOnlyList<InvoiceDocument> ToDo { get; private set; } = [];

    /// <summary>Why a document of <see cref="ToDo"/> is there, in one sentence.</summary>
    public IReadOnlyDictionary<long, string> Reasons { get; private set; } = new Dictionary<long, string>();

    public IReadOnlyList<InvoiceDocument> Recent { get; private set; } = [];

    public IReadOnlyList<DayCount> Days { get; private set; } = [];

    public IReadOnlyList<long> WaitingIds { get; private set; } = [];

    /// <summary>An empty installation: only the way in is shown, and the administrator can have sample documents.</summary>
    public bool IsEmpty => Figures.Documents == 0;

    public bool CanCreateDemo { get; private set; }

    public int ToDoCount => Figures.Review + Figures.Failed;

    /// <summary>Documents that are done, and whose XRechnung cannot go back into the mailbox yet. Whoever books there does not see them.</summary>
    public int Incomplete { get; private set; }

    public DateTime Now => clock.GetUtcNow().UtcDateTime;

    public async Task OnGetAsync()
    {
        var ct = HttpContext.RequestAborted;
        Figures = await overview.FiguresAsync(ct);
        var hour = Fmt.Local(Now).Hour;
        var greeting = (hour is >= 5 and < 11 ? "Guten Morgen" : hour is >= 11 and < 18 ? "Guten Tag" : "Guten Abend") + (current.Name is { Length: > 0 } name ? ", " + name.Split(' ')[0] : "");
        Head(greeting, null, ("Start", null));
        ViewData["Title"] = greeting;
        if (current.IsAdmin)
        {
            Faults = [.. (await automation.ChecksAsync(ct)).Where(c => c.Level != CheckLevel.Ok)];
        }

        if (IsEmpty)
        {
            CanCreateDemo = current.IsAdmin && await demo.IsEmptyAsync(ct);
            return;
        }

        ToDo = await overview.ToDoAsync(Shown, ct);
        Incomplete = await overview.IncompleteForMailboxAsync(ct);
        Reasons = await documents.ReasonsAsync(ToDo, ct);
        Recent = await overview.RecentAsync(Shown, ct);
        Days = await overview.PerDayAsync(14, ct);
        WaitingIds = await overview.WaitingIdsAsync(ct);
    }

    /// <summary>Sample documents for an empty installation, to try the software out.</summary>
    public async Task<IActionResult> OnPostDemoAsync()
    {
        if (!current.IsAdmin)
        {
            return Forbid();
        }

        if (await demo.CreateAsync(HttpContext.RequestAborted))
        {
            counts.Invalidate();
            await log.LogAsync("Beispieldaten angelegt", "System");
            Flash("Die Beispielbelege werden jetzt gelesen.");
        }

        return RedirectToPage();
    }
}
