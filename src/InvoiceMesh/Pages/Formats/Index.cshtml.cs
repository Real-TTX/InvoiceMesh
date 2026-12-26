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
    /// <summary>Every format by name, the plain identifier of EN 16931 twice: alone, and as a profile of ZUGFeRD / Factur-X.</summary>
    public IReadOnlyList<Specification> All { get; private set; } = [];

    public TableModel Table { get; private set; } = null!;

    public bool OcrAvailable => ocr.IsAvailable;

    public bool IsAdmin => user.IsAdmin;

    public async Task OnGetAsync()
    {
        Head("Formate", "Welche Rechnungen InvoiceMesh lesen kann.", ("Formate", null));
        var hybrid = SpecificationRegistry.HybridEn16931;
        All = [.. specs.Registry.All.SelectMany(s => s == specs.Registry.All.First(f => f.IsBuiltIn && f.Standard == hybrid.Standard) ? new[] { hybrid, s } : [s])];
        var seen = await lists.FormatCountsAsync(HttpContext.RequestAborted);
        var own = config.Current.Formats.Custom.Select(c => c.ToSpecification()).ToList();

        // A document counts once, by what is stored with it: for an own format with exactly this name, otherwise for its standard.
        var counted = new HashSet<(string, string, string)>();
        int CountOwn(Specification s) => counted.Add((s.Standard, s.Profile, s.Version)) ? seen.GetValueOrDefault((s.Standard, s.Profile, s.Version)) : 0;
        int CountOf(string standard) => seen.Where(s => s.Key.Standard == standard && !counted.Contains(s.Key)).Sum(s => s.Value);

        // The own ones first, each for itself because each can be changed; of the known ones a row per standard, not one per identifier.
        List<Row> rows =
        [
            .. own.Select(o => new Row(o.Standard, o.Profile, o.Version, Rules(o.Rules), CountOwn(o), o.Identifier)),
            .. All.Where(s => s.IsBuiltIn).GroupBy(s => s.Standard).Select(g => new Row(g.Key, string.Join(", ", g.Select(s => s.Profile).Where(p => p != g.Key).Distinct()), string.Join(", ", g.Select(s => s.Version).Distinct()), Rules(g), CountOf(g.Key), null)),
        ];
        List<(TableColumn, Func<Row, IHtmlContent>)> columns =
        [
            (new TableColumn("Format", Primary: true), r => Ui.NameWithSub(r.Standard, EditUrl(r.Own), r.Profiles)),
            (new TableColumn("Version"), r => Ui.Text(r.Versions)),
            (new TableColumn("Geprüft nach", HideOnPhone: true), r => Ui.Text(r.Rules)),
            (new TableColumn("Belege", Numeric: true), r => Ui.Text(Fmt.Integer(r.Count))),
        ];
        if (own.Count > 0)
        {
            columns.Insert(1, (new TableColumn("Herkunft"), r => r.Own is null ? Ui.Text("InvoiceMesh") : Ui.Pill("Eigenes", "info")));
        }

        Table = TableModel.Of("format-table", "Formate", rows, columns);
    }

    /// <summary>A line of the list; <paramref name="Own"/> is the identifier of an own format, null for what InvoiceMesh knows by itself.</summary>
    private sealed record Row(string Standard, string Profiles, string Versions, string Rules, int Count, string? Own);

    /// <summary>What a standard is checked against: some of its profiles are no full invoice, those are checked against less.</summary>
    private static string Rules(IEnumerable<Specification> specs)
    {
        var all = specs.Select(s => s.Rules).Distinct().ToList();
        return Rules(all.MaxBy(r => (int)r)) + (all.Count > 1 ? " (je nach Profil)" : "");
    }

    private string? EditUrl(string? own) => own is null || !IsAdmin ? null : $"/Admin/Formats/Edit?id={Uri.EscapeDataString(own)}";

    public static string Rules(RuleSets r) => r == RuleSets.None ? "Rechnen und Pflichtangaben"
        : string.Join(", ", new[] { r.HasFlag(RuleSets.En16931) ? "EN 16931" : null, r.HasFlag(RuleSets.XRechnung) ? "XRechnung" : null, r.HasFlag(RuleSets.Peppol) ? "Peppol" : null }.Where(s => s is not null));

    public static string Syntaxes(IReadOnlyList<InvoiceSyntax> s) => s.Count == 0 ? "UBL, CII" : string.Join(", ", s.Select(x => x switch { InvoiceSyntax.Ubl => "UBL", InvoiceSyntax.Cii => "CII", InvoiceSyntax.CiiZugferdV1 => "CII (D13B)", _ => x.ToString() }));
}
