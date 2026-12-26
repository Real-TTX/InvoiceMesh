using InvoiceMesh.Core.Validation;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Documents;
using InvoiceMesh.UiKit;
using MatUi.Razor;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace InvoiceMesh.Pages.Invoices;

/// <summary>
/// All documents: the views (to review, not readable, done, deleted), search, filter and sort; rows can be ticked to export, confirm, read again or delete several at once, those of the page or
/// all that fit the search.
/// </summary>
public sealed class IndexModel(DocumentListService documents, OverviewService overview, ActivityLogger log, NavCounts counts, TimeProvider clock) : PageModelBase
{
    public const string BulkForm = "documents-bulk";

    /// <summary>So many documents one action takes at most: it is done while the person waits, and the ids of an export stand in an address.</summary>
    public const int MaxSelected = 500;

    [BindProperty(SupportsGet = true, Name = "view")]
    public string? View { get; set; }

    public SavedViewsModel Views { get; private set; } = null!;

    public ToolbarModel Toolbar { get; private set; } = null!;

    public PagerModel Pager { get; private set; } = null!;

    public TableModel Table { get; private set; } = null!;

    public List<long> PendingIds { get; private set; } = [];

    public bool IsEmpty { get; private set; }

    public bool ShowsDeleted => View == DocumentListService.Deleted;

    /// <summary>How many documents fit the view, the search and the filters.</summary>
    public int Matching { get; private set; }

    /// <summary>What was just done to several documents, with the way back.</summary>
    public UndoNotice? Notice { get; private set; }

    /// <summary>Not the ticked rows, but every document that fits the view, the search and the filters.</summary>
    [BindProperty]
    public bool All { get; set; }

    public async Task OnGetAsync()
    {
        Head("Belege", null, ("Belege", null));
        var ct = HttpContext.RequestAborted;
        View = DocumentListService.IsView(View) ? View : null;
        Notice = UndoNotice.Take(TempData);
        var figures = await overview.FiguresAsync(ct);
        var deleted = await documents.Documents(DocumentListService.Deleted).CountAsync(ct);
        IsEmpty = figures.Documents == 0 && !ShowsDeleted;
        Views = new SavedViewsModel { Id = "documents", Items = [.. ViewsOf(figures, deleted)] };

        var result = await ListBuilder.RunAsync(documents.Documents(View), Request, await SpecAsync(ct), ct);
        Toolbar = result.Toolbar;
        Pager = result.Pager;
        Matching = result.Toolbar.Matching;
        PendingIds = [.. result.Items.Where(i => !ShowsDeleted && i.ProcessingStatus is ProcessingStatus.Queued or ProcessingStatus.Processing).Select(i => i.Id)];

        (TableColumn, Func<InvoiceDocument, Microsoft.AspNetCore.Html.IHtmlContent>)[] columns =
        [
            (new TableColumn("Verkäufer", Primary: true), i => Ui.NameWithSub(i.SellerName ?? i.FileName, $"/Invoices/{(ShowsDeleted ? "Deleted" : "Details")}?id={i.Id}", i.InvoiceNumber ?? (i.SellerName is null ? null : i.FileName))),
            (new TableColumn("Rechnungsdatum"), i => i.InvoiceDate is null ? Ui.None() : Ui.Text(Fmt.Date(i.InvoiceDate))),
            (new TableColumn("Betrag", Numeric: true), i => Ui.Amount(i.GrossTotal, i.Currency)),
            ShowsDeleted ? (new TableColumn("Gelöscht"), i => Ui.Text(Fmt.Moment(i.UpdateDate))) : (new TableColumn("Status"), Labels.Pill),
            (new TableColumn("Format", HideOnPhone: true), i => Ui.Text(Labels.FormatName(i.FormatCode))),
            (new TableColumn("Eingang", HideOnPhone: true), i => Ui.Text(Fmt.Moment(i.ReceivedDate))),
        ];
        Table = new TableModel
        {
            Id = "invoice-table",
            Caption = ShowsDeleted ? "Gelöschte Belege" : "Belege",
            SelectForm = BulkForm,
            Columns = [.. columns.Select(c => c.Item1)],
            Rows = [.. result.Items.Select(i => new TableRow([.. columns.Select(c => c.Item2(i))], [], i.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), i.InvoiceNumber ?? i.FileName))],
            EmptyTitle = Toolbar.AnyActive ? "Nichts gefunden" : View switch { "todo" or "review" => "Alles erledigt", "failed" => "Alle Dateien sind lesbar", "waiting" => "Alles verarbeitet", DocumentListService.Deleted => "Nichts gelöscht", _ => "Keine Belege" },
            EmptyText = Toolbar.AnyActive ? "Ändere die Suche oder den Filter." : "",
            EmptyIcon = Toolbar.AnyActive ? "search" : "check-circle",
        };
    }

    /// <summary>What can be searched, filtered and sorted: for the page and for an action that takes everything that fits.</summary>
    private async Task<ListSpec<InvoiceDocument>> SpecAsync(CancellationToken ct)
    {
        var formats = await documents.FormatsAsync(ct);
        var today = Fmt.Today(clock);
        DateTime Since(int days) => Fmt.UtcFromLocal(today.AddDays(1 - days).ToDateTime(TimeOnly.MinValue));
        return new ListSpec<InvoiceDocument>
        {
            Id = "invoices",
            Action = "/Invoices",
            Label = "Belege",
            Noun = "Belege",
            SearchPlaceholder = "Nummer, Name, Datei oder Betrag",
            Search = DocumentListService.Search,
            Keep = new Dictionary<string, string?> { ["view"] = View },
            Filters =
            [
                new FilterSpec<InvoiceDocument>("eingang", "Eingegangen", [new("1", "Heute"), new("7", "Letzte 7 Tage"), new("30", "Letzte 30 Tage"), new("365", "Letzte 12 Monate")], (q, v) =>
                {
                    var since = Since(int.Parse(v, System.Globalization.CultureInfo.InvariantCulture));
                    return q.Where(i => i.ReceivedDate >= since);
                }),
                new FilterSpec<InvoiceDocument>("validierung", "Prüfung", [new("gueltig", "Gültig"), new("warnungen", "Mit Hinweisen"), new("ungueltig", "Ungültig")], (q, v) => v switch
                {
                    "gueltig" => q.Where(i => i.ValidationStatus == ValidationStatus.Valid),
                    "warnungen" => q.Where(i => i.ValidationStatus == ValidationStatus.Warnings),
                    _ => q.Where(i => i.ValidationStatus == ValidationStatus.Invalid),
                }),
                new FilterSpec<InvoiceDocument>("doppelt", "Doppelt", [new("ja", "Datei gibt es schon")], (q, _) => q.Where(DocumentViews.OpenDouble)),
                new FilterSpec<InvoiceDocument>("format", "Format", [.. formats.Select(f => new FilterOption(f, Labels.FormatName(f)))], (q, v) => q.Where(i => i.FormatCode == v)),
                new FilterSpec<InvoiceDocument>("herkunft", "Herkunft", ListBuilder.EnumOptions<InvoiceSource>(Labels.Of), (q, v) => Enum.TryParse<InvoiceSource>(v, out var source) ? q.Where(i => i.Source == source) : q),
                new FilterSpec<InvoiceDocument>("xrechnung", "XRechnung", [new("ja", "Erzeugt"), new("bereit", "Möglich, noch nicht erzeugt"), new("nein", "Nicht möglich"), new("postfach", "Fehlt noch im Postfach"), new("angaben", "Angaben fehlen fürs Postfach")],
                    (q, v) => v switch { "nein" => q.Where(i => !i.XRechnungReady), "postfach" => documents.WaitingForMailbox(q), "angaben" => documents.IncompleteForMailbox(q), _ => documents.WithXRechnung(q, v == "ja") }),
            ],
            Sorts = new Dictionary<string, (string, Func<IQueryable<InvoiceDocument>, bool, IOrderedQueryable<InvoiceDocument>>)>
            {
                ["eingang"] = ("Eingang", (q, d) => d ? q.OrderByDescending(i => i.ReceivedDate).ThenByDescending(i => i.Id) : q.OrderBy(i => i.ReceivedDate).ThenBy(i => i.Id)),
                ["datum"] = ("Rechnungsdatum", (q, d) => d ? q.OrderByDescending(i => i.InvoiceDate != null).ThenByDescending(i => i.InvoiceDate) : q.OrderByDescending(i => i.InvoiceDate != null).ThenBy(i => i.InvoiceDate)),
                ["nummer"] = ("Rechnungsnummer", (q, d) => d ? q.OrderByDescending(i => i.InvoiceNumber != null).ThenByDescending(i => i.InvoiceNumber) : q.OrderByDescending(i => i.InvoiceNumber != null).ThenBy(i => i.InvoiceNumber)),
                ["lieferant"] = ("Verkäufer", (q, d) => d ? q.OrderByDescending(i => i.SellerName != null).ThenByDescending(i => i.SellerName) : q.OrderByDescending(i => i.SellerName != null).ThenBy(i => i.SellerName)),
                ["betrag"] = ("Betrag", (q, d) => d ? q.OrderByDescending(i => i.GrossTotal != null).ThenByDescending(i => i.GrossTotal) : q.OrderByDescending(i => i.GrossTotal != null).ThenBy(i => i.GrossTotal)),
            },
            DefaultSort = "eingang",
            DefaultDescending = true,
            DescendingLabel = "Absteigend (neueste, höchste zuerst)",
            AscendingLabel = "Aufsteigend (älteste, niedrigste zuerst)",
        };
    }

    private IEnumerable<SavedView> ViewsOf(Figures f, int deleted)
    {
        SavedView Of(string? key, string label, int count, string? tone = null) => new(key ?? "all", label, key is null ? "/Invoices" : "/Invoices?view=" + key, count, count > 0 ? tone : null, View == key, Fixed: true);
        yield return Of(null, "Alle", f.Documents);
        yield return Of("todo", "Zu erledigen", f.Review + f.Failed, "warn");
        if (View == "review")
        {
            yield return Of("review", "Zu prüfen", f.Review, "warn");
        }

        if (f.Failed > 0 || View == "failed")
        {
            yield return Of("failed", "Nicht lesbar", f.Failed, "error");
        }

        if (f.Waiting > 0 || View == "waiting")
        {
            yield return Of("waiting", "In Verarbeitung", f.Waiting);
        }

        yield return Of("done", "Fertig", f.Done);
        if (deleted > 0 || ShowsDeleted)
        {
            yield return Of(DocumentListService.Deleted, "Gelöscht", deleted);
        }
    }

    // ------------------------------------------------------------------------------------------------ what is done with the ticked rows

    public async Task<IActionResult> OnPostExportAsync(long[] ids)
        => await ChosenAsync(ids, HttpContext.RequestAborted) is { Count: > 0 } chosen ? Redirect("/Exports?ids=" + string.Join(",", chosen)) : Nothing();

    public Task<IActionResult> OnPostReviewedAsync(long[] ids)
        => RunAsync(ids, documents.MarkReviewedAsync, "Belege bestätigt", r => $"{Ui.CountNoun(r.Done, "Belege")} bestätigt.", "nicht: schon bestätigt, noch nicht gelesen oder mit Fehlern", ("Zurücknehmen", "TakeBack"));

    public Task<IActionResult> OnPostTakeBackAsync(string? ids)
        => RunAsync([.. IdList.Parse(ids)], documents.TakeBackAsync, "Bestätigung zurückgenommen", r => r.Done == 1 ? "1 Beleg ist nicht mehr bestätigt." : $"{r.Done} Belege sind nicht mehr bestätigt.", "waren es schon nicht mehr");

    public Task<IActionResult> OnPostReprocessAsync(long[] ids)
        => RunAsync(ids, documents.ReprocessAsync, "Belege neu ausgelesen", r => r.Done == 1 ? "1 Beleg wird neu ausgelesen." : $"{r.Done} Belege werden neu ausgelesen.", "sind gerade in Verarbeitung");

    public Task<IActionResult> OnPostDeleteAsync(long[] ids)
        => RunAsync(ids, documents.DeleteAsync, "Belege gelöscht", r => r.Done == 1 ? "1 Beleg ist gelöscht." : $"{r.Done} Belege sind gelöscht.", "gab es nicht mehr", ("Wiederherstellen", "Undelete"));

    /// <summary>Brings the ticked documents of the view "Gelöscht" back.</summary>
    public Task<IActionResult> OnPostRestoreAsync(long[] ids)
        => RunAsync(ids, documents.RestoreAsync, "Belege wiederhergestellt", r => r.Done == 1 ? "1 Beleg ist wieder da." : $"{r.Done} Belege sind wieder da.", "waren schon wieder da");

    /// <summary>The way back in the message after deleting: the documents are listed in the address.</summary>
    public Task<IActionResult> OnPostUndeleteAsync(string? ids) => OnPostRestoreAsync([.. IdList.Parse(ids)]);

    /// <summary>The ticked documents, or all that fit the view, the search and the filters of the page (the first ones of its order, when they are too many).</summary>
    private async Task<IReadOnlyList<long>> ChosenAsync(long[] ids, CancellationToken ct)
    {
        View = DocumentListService.IsView(View) ? View : null;
        return All ? await ListBuilder.FirstAsync(documents.Documents(View), Request, await SpecAsync(ct), i => i.Id, MaxSelected, ct) : ids;
    }

    /// <param name="undo">The button that takes it back, and its handler.</param>
    private async Task<IActionResult> RunAsync(long[] ids, Func<IReadOnlyCollection<long>, CancellationToken, Task<BulkResult>> action, string logged, Func<BulkResult, string> done, string skipped,
        (string Button, string Handler)? undo = null)
    {
        var chosen = await ChosenAsync(ids, HttpContext.RequestAborted);
        if (chosen.Count == 0)
        {
            return Nothing();
        }

        var result = await action(chosen, HttpContext.RequestAborted);
        counts.Invalidate();
        await log.LogAsync(logged, nameof(InvoiceDocument), null, $"{result.Done} von {chosen.Count}");
        var text = done(result) + (result.Skipped > 0 ? $" {result.Skipped} {skipped}." : "");
        if (undo is { } way && result.Ids.Count > 0)
        {
            new UndoNotice(text, way.Button, $"/Invoices?handler={way.Handler}&ids={string.Join(",", result.Ids)}").Offer(TempData);
        }
        else
        {
            Flash(text);
        }

        return Back();
    }

    private IActionResult Nothing()
    {
        FlashError("Wähle zuerst Belege aus.");
        return Back();
    }

    /// <summary>Back to the same view, search and page.</summary>
    private IActionResult Back()
    {
        var query = Request.Query.Where(q => q.Key is not ("handler" or "ids")).SelectMany(q => q.Value, (q, v) => $"{Uri.EscapeDataString(q.Key)}={Uri.EscapeDataString(v ?? "")}");
        return LocalRedirect("/Invoices" + (query.Any() ? "?" + string.Join("&", query) : ""));
    }
}
