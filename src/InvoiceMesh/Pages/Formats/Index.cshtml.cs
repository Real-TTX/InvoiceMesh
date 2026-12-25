using InvoiceMesh.Configuration;
using InvoiceMesh.Core.Formats;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Processing;
using InvoiceMesh.UiKit;
using MatUi.Razor;
using Microsoft.AspNetCore.Html;

namespace InvoiceMesh.Pages.Formats;

/// <summary>What InvoiceMesh reads: the kinds of files and the formats it recognises, with those an administrator added.</summary>
public sealed class IndexModel(SpecificationProvider specs, ConfigStore config, TesseractOcr ocr, DefinitionLists lists, ICurrentUser user) : PageModelBase
{
    public IReadOnlyList<Specification> All { get; private set; } = [];

    public TableModel Table { get; private set; } = null!;

    public bool OcrAvailable => ocr.IsAvailable;

    public bool IsAdmin => user.IsAdmin;

    public async Task OnGetAsync()
    {
        Head("Formate", "Welche Rechnungen InvoiceMesh lesen kann.", ("Formate", null));
        All = specs.Registry.All;
        var seen = await lists.FormatCountsAsync(HttpContext.RequestAborted);
        var own = config.Current.Formats.Custom.Select((c, i) => (Spec: c.ToSpecification(), Index: i)).ToList();
        int Count(IEnumerable<Specification> specs) => specs.Select(s => (s.Standard, s.Profile, s.Version)).Distinct().Sum(key => seen.GetValueOrDefault(key));

        // The own ones first, each for itself because each can be changed; of the known ones a row per standard, not one per identifier.
        List<Row> rows =
        [
            .. own.Select(o => new Row(o.Spec.Standard, o.Spec.Profile, o.Spec.Version, Rules(o.Spec.Rules), Count([o.Spec]), o.Index)),
            .. All.Where(s => s.IsBuiltIn).GroupBy(s => s.Standard).Select(g => new Row(g.Key, string.Join(", ", g.Select(s => s.Profile).Where(p => p != g.Key).Distinct()), string.Join(", ", g.Select(s => s.Version).Distinct()), Rules(g), Count(g), -1)),
        ];
        List<(TableColumn, Func<Row, IHtmlContent>)> columns =
        [
            (new TableColumn("Format"), r => Ui.NameWithSub(r.Standard, EditUrl(r.Own), r.Profiles)),
            (new TableColumn("Version"), r => Ui.Text(r.Versions)),
            (new TableColumn("Geprüft nach", HideOnPhone: true), r => Ui.Text(r.Rules)),
            (new TableColumn("Belege", Numeric: true), r => Ui.Text(Fmt.Integer(r.Count))),
        ];
        if (own.Count > 0)
        {
            columns.Insert(1, (new TableColumn("Herkunft"), r => r.Own < 0 ? Ui.Text("InvoiceMesh") : Ui.Pill("Eigenes", "info")));
        }

        Table = TableModel.Of("format-table", "Formate", rows, columns, r => EditUrl(r.Own) is { } url ? [new RowAction("edit", "Bearbeiten", url)] : []);
    }

    /// <summary>A line of the list; <paramref name="Own"/> is the place of an own format in the settings, -1 for what InvoiceMesh knows by itself.</summary>
    private sealed record Row(string Standard, string Profiles, string Versions, string Rules, int Count, int Own);

    /// <summary>What a standard is checked against: some of its profiles are no full invoice, those are checked against less.</summary>
    private static string Rules(IEnumerable<Specification> specs)
    {
        var all = specs.Select(s => s.Rules).Distinct().ToList();
        return Rules(all.MaxBy(r => (int)r)) + (all.Count > 1 ? " (je nach Profil)" : "");
    }

    private string? EditUrl(int own) => own < 0 || !IsAdmin ? null : $"/Admin/Formats/Edit?index={own}";

    public static string Rules(RuleSets r) => r == RuleSets.None ? "Rechnen und Pflichtangaben"
        : string.Join(", ", new[] { r.HasFlag(RuleSets.En16931) ? "EN 16931" : null, r.HasFlag(RuleSets.XRechnung) ? "XRechnung" : null, r.HasFlag(RuleSets.Peppol) ? "Peppol" : null }.Where(s => s is not null));

    public static string Syntaxes(IReadOnlyList<InvoiceSyntax> s) => s.Count == 0 ? "UBL, CII" : string.Join(", ", s.Select(x => x switch { InvoiceSyntax.Ubl => "UBL", InvoiceSyntax.Cii => "CII", InvoiceSyntax.CiiZugferdV1 => "CII (D13B)", _ => x.ToString() }));
}
