using InvoiceMesh.Services;
using InvoiceMesh.Services.Suppliers;
using InvoiceMesh.UiKit;
using MatUi.Razor;
using Microsoft.EntityFrameworkCore;

namespace InvoiceMesh.Pages.Suppliers;

/// <summary>The suppliers whose invoices lack something, with what is remembered of them. An entry comes into being by itself; here it can be looked at, changed and forgotten.</summary>
public sealed class IndexModel(SupplierService suppliers) : PageModelBase
{
    public ToolbarModel Toolbar { get; private set; } = null!;

    public PagerModel Pager { get; private set; } = null!;

    public TableModel Table { get; private set; } = null!;

    public async Task OnGetAsync()
    {
        Head("Lieferanten", "Was auf ihren Rechnungen fehlt und InvoiceMesh ergänzt.", ("Lieferanten", null));
        var spec = new ListSpec<SupplierRow>
        {
            Id = "suppliers",
            Action = "/Suppliers",
            Label = "Lieferanten",
            Noun = "Lieferanten",
            SearchPlaceholder = "Name oder Steuernummer ...",
            Search = (q, text) =>
            {
                // A number is stored without its spaces and slashes, and typed as it stands on the invoice.
                var (like, number) = (Like.Contains(text), Like.Contains(InvoiceParties.Plain(text) ?? text));
                return q.Where(s => EF.Functions.ILike(s.Name, like) || EF.Functions.ILike(s.VatId ?? "", number) || EF.Functions.ILike(s.TaxNumber ?? "", number));
            },
            Filters = [new FilterSpec<SupplierRow>("status", "Von selbst eintragen", [new("aktiv", "Aktiv"), new("aus", "Aus")], (q, v) => q.Where(s => s.FillsIn == (v != "aus")))],
            Sorts = new Dictionary<string, (string, Func<IQueryable<SupplierRow>, bool, IOrderedQueryable<SupplierRow>>)>
            {
                ["name"] = ("Name", (q, d) => d ? q.OrderByDescending(s => s.Name).ThenBy(s => s.Id) : q.OrderBy(s => s.Name).ThenBy(s => s.Id)),
                ["geaendert"] = ("Geändert", (q, d) => d ? q.OrderByDescending(s => s.UpdateDate) : q.OrderBy(s => s.UpdateDate)),
            },
            DefaultSort = "name",
        };

        var result = await ListBuilder.RunAsync(suppliers.Rows, Request, spec, HttpContext.RequestAborted);
        (Toolbar, Pager) = (result.Toolbar, result.Pager);
        Table = TableModel.Of("supplier-table", "Lieferanten", result.Items,
        [
            (new TableColumn("Name", Primary: true), s => Ui.NameWithSub(s.Name, $"/Suppliers/Edit?id={s.Id}", s.VatId ?? s.TaxNumber)),
            (new TableColumn("Angaben", Numeric: true, HideOnPhone: true), s => Ui.Text(Fmt.Integer(s.Count))),
            (new TableColumn("Geändert", HideOnPhone: true), s => Ui.Text(Fmt.Moment(s.UpdateDate))),
            (new TableColumn("Von selbst eintragen"), s => Labels.Pill(s.FillsIn ? EntryState.Active : EntryState.Off)),
        ]) with
        {
            EmptyTitle = Toolbar.Total == 0 ? "Noch nichts gemerkt" : "Nichts gefunden",
            EmptyText = Toolbar.Total == 0 ? "Ergänzt du bei einem Beleg fehlende Angaben, stehen sie hier." : "Ändere die Suche oder den Filter.",
            EmptyIcon = "store",
        };
    }
}
