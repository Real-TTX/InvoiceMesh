using InvoiceMesh.Core.Validation;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Documents;
using InvoiceMesh.UiKit;
using MatUi.Razor;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Invoices;

/// <summary>All documents: the views (to review, not readable, done), search, filter and sort; rows can be ticked to export, confirm, read again or delete several at once.</summary>
public sealed class IndexModel(DocumentListService documents, OverviewService overview, ActivityLogger log, NavCounts counts, TimeProvider clock) : PageModelBase
{
    public const string BulkForm = "documents-bulk";

    [BindProperty(SupportsGet = true, Name = "view")]
    public string? View { get; set; }

    public SavedViewsModel Views { get; private set; } = null!;

    public ToolbarModel Toolbar { get; private set; } = null!;

    public PagerModel Pager { get; private set; } = null!;

    public TableModel Table { get; private set; } = null!;

    public List<long> PendingIds { get; private set; } = [];

    public bool IsEmpty { get; private set; }

    public async Task OnGetAsync()
    {
        Head("Belege", null, ("Belege", null));
        var ct = HttpContext.RequestAborted;
        View = View is not null && DocumentListService.Views.ContainsKey(View) ? View : null;
        var figures = await overview.FiguresAsync(ct);
        IsEmpty = figures.Documents == 0;
        Views = new SavedViewsModel { Id = "documents", Items = [.. ViewsOf(figures)] };

        var formats = await documents.FormatsAsync(ct);
        var today = Fmt.Today(clock);
        DateTime Since(int days) => Fmt.UtcFromLocal(today.AddDays(1 - days).ToDateTime(TimeOnly.MinValue));
        var spec = new ListSpec<InvoiceDocument>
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
                new FilterSpec<InvoiceDocument>("validierung", "Prüfung", [new("gueltig", "Gültig"), new("warnungen", "Mit Warnungen"), new("ungueltig", "Ungültig")], (q, v) => v switch
                {
                    "gueltig" => q.Where(i => i.ValidationStatus == ValidationStatus.Valid),
                    "warnungen" => q.Where(i => i.ValidationStatus == ValidationStatus.Warnings),
                    _ => q.Where(i => i.ValidationStatus == ValidationStatus.Invalid),
                }),
                new FilterSpec<InvoiceDocument>("format", "Format", [.. formats.Select(f => new FilterOption(f, Labels.FormatName(f)))], (q, v) => q.Where(i => i.FormatCode == v)),
                new FilterSpec<InvoiceDocument>("herkunft", "Herkunft", ListBuilder.EnumOptions<InvoiceSource>(Labels.Of), (q, v) => Enum.TryParse<InvoiceSource>(v, out var source) ? q.Where(i => i.Source == source) : q),
                new FilterSpec<InvoiceDocument>("xrechnung", "XRechnung", [new("ja", "Erzeugt"), new("bereit", "Möglich, noch nicht erzeugt"), new("nein", "Nicht möglich")],
                    (q, v) => v == "nein" ? q.Where(i => !i.XRechnungReady) : documents.WithXRechnung(q, v == "ja")),
                new FilterSpec<InvoiceDocument>("schema", "Zieldaten", [new("veraltet", "Ältere Version des Schemas")], (q, _) => documents.OnOlderSchema(q)),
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

        var result = await ListBuilder.RunAsync(documents.Documents(View), Request, spec, ct);
        Toolbar = result.Toolbar;
        Pager = result.Pager;
        PendingIds = [.. result.Items.Where(i => i.ProcessingStatus is ProcessingStatus.Queued or ProcessingStatus.Processing).Select(i => i.Id)];

        (TableColumn, Func<InvoiceDocument, Microsoft.AspNetCore.Html.IHtmlContent>)[] columns =
        [
            (new TableColumn("Verkäufer", Primary: true), i => Ui.NameWithSub(i.SellerName ?? i.FileName, $"/Invoices/Details?id={i.Id}", i.InvoiceNumber ?? (i.SellerName is null ? null : i.FileName))),
            (new TableColumn("Rechnungsdatum"), i => i.InvoiceDate is null ? Ui.None() : Ui.Text(Fmt.Date(i.InvoiceDate))),
            (new TableColumn("Betrag", Numeric: true), i => Ui.Amount(i.GrossTotal, i.Currency)),
            (new TableColumn("Status"), Labels.Pill),
            (new TableColumn("Format", HideOnPhone: true), i => Ui.Text(Labels.FormatName(i.FormatCode))),
            (new TableColumn("Eingang", HideOnPhone: true), i => Ui.Text(Fmt.Moment(i.ReceivedDate))),
        ];
        Table = new TableModel
        {
            Id = "invoice-table",
            Caption = "Belege",
            SelectForm = BulkForm,
            Columns = [.. columns.Select(c => c.Item1)],
            Rows = [.. result.Items.Select(i => new TableRow([.. columns.Select(c => c.Item2(i))], [], i.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), i.InvoiceNumber ?? i.FileName))],
            EmptyTitle = Toolbar.AnyActive ? "Nichts gefunden" : View switch { "review" => "Nichts zu prüfen", "failed" => "Alle Dateien sind lesbar", "waiting" => "Alles verarbeitet", _ => "Keine Belege" },
            EmptyText = Toolbar.AnyActive ? "Ändere die Suche oder den Filter." : "",
            EmptyIcon = Toolbar.AnyActive ? "search" : "check-circle",
        };
    }

    private IEnumerable<SavedView> ViewsOf(Figures f)
    {
        SavedView Of(string? key, string label, int count, string? tone = null) => new(key ?? "all", label, key is null ? "/Invoices" : "/Invoices?view=" + key, count, count > 0 ? tone : null, View == key, Fixed: true);
        yield return Of(null, "Alle", f.Documents);
        yield return Of("review", "Zu prüfen", f.Review, "warn");
        if (f.Failed > 0 || View == "failed")
        {
            yield return Of("failed", "Nicht lesbar", f.Failed, "error");
        }

        if (f.Waiting > 0 || View == "waiting")
        {
            yield return Of("waiting", "In Verarbeitung", f.Waiting);
        }

        yield return Of("done", "Fertig", f.Done);
    }

    // ------------------------------------------------------------------------------------------------ what is done with the ticked rows

    public IActionResult OnPostExport(long[] ids) => ids.Length == 0 ? Nothing() : Redirect("/Exports?ids=" + string.Join(",", ids));

    public Task<IActionResult> OnPostReviewedAsync(long[] ids)
        => RunAsync(ids, documents.MarkReviewedAsync, "Belege geprüft", r => $"{Ui.CountNoun(r.Done, "Belege")} als geprüft markiert.", "waren schon geprüft oder sind noch nicht gelesen");

    public Task<IActionResult> OnPostReprocessAsync(long[] ids)
        => RunAsync(ids, documents.ReprocessAsync, "Belege neu ausgelesen", r => r.Done == 1 ? "1 Beleg wird neu ausgelesen." : $"{r.Done} Belege werden neu ausgelesen.", "sind gerade in Verarbeitung");

    public Task<IActionResult> OnPostDeleteAsync(long[] ids)
        => RunAsync(ids, documents.DeleteAsync, "Belege gelöscht", r => $"{Ui.CountNoun(r.Done, "Belege")} gelöscht.", "gab es nicht mehr");

    private async Task<IActionResult> RunAsync(long[] ids, Func<IReadOnlyCollection<long>, CancellationToken, Task<BulkResult>> action, string logged, Func<BulkResult, string> done, string skipped)
    {
        if (ids.Length == 0)
        {
            return Nothing();
        }

        var result = await action(ids, HttpContext.RequestAborted);
        counts.Invalidate();
        await log.LogAsync(logged, nameof(InvoiceDocument), null, $"{result.Done} von {ids.Length}");
        Flash(done(result) + (result.Skipped > 0 ? $" {result.Skipped} {skipped}." : ""));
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
        var query = Request.Query.Where(q => q.Key != "handler").SelectMany(q => q.Value, (q, v) => $"{Uri.EscapeDataString(q.Key)}={Uri.EscapeDataString(v ?? "")}");
        return LocalRedirect("/Invoices" + (query.Any() ? "?" + string.Join("&", query) : ""));
    }
}
