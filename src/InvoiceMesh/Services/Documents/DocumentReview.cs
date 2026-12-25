using System.Globalization;
using System.Text.RegularExpressions;
using InvoiceMesh.Core.Extraction;
using InvoiceMesh.Core.Semantics;
using InvoiceMesh.Core.Validation;
using InvoiceMesh.Data.Entities;

namespace InvoiceMesh.Services.Documents;

/// <summary>How far a value can be trusted, for the page: read for certain, read from text, guessed, set by a person, or not there.</summary>
public enum ValueState
{
    Sure,

    /// <summary>Read from the text of a PDF or a scan, with its label right before it.</summary>
    Read,

    /// <summary>Guessed from its place or its shape: a person has to look.</summary>
    Unsure,

    /// <summary>A person changed it.</summary>
    Corrected,

    /// <summary>A person looked at it and it was right.</summary>
    Confirmed,

    Missing,
}

/// <summary>One value on the page of a document.</summary>
/// <param name="Marks">Where it stands in the original (empty: not known).</param>
/// <param name="Before">What was read before a person corrected it.</param>
public sealed record ReviewValue(string Key, string Id, string Label, string? Value, string Text, ValueState State, string? Source, string? Before, long? CorrectionId, IReadOnlyList<TextLineBox> Marks);

public sealed record ReviewSection(string Title, string Icon, IReadOnlyList<ReviewValue> Values)
{
    /// <summary>The values a person should compare with the original; one click says that all of them are right.</summary>
    public IReadOnlyList<string> Unsure => [.. Values.Where(v => v.State == ValueState.Unsure).Select(v => v.Key)];
}

/// <summary>A line, a row of the VAT, an allowance or a charge: one row on the page, with a page of its own to change it.</summary>
/// <param name="HasFile">True for an attachment whose file is inside of the invoice: it can be loaded.</param>
public sealed record ReviewItem(string Group, int Number, string Title, string Detail, string Amount, ValueState State, IReadOnlyList<TextLineBox> Marks, bool HasFile = false);

/// <param name="AddLabel">What the button for a new one says; null when a person cannot add one here (an attachment is a file, not a text).</param>
/// <param name="IsCommon">True for what many invoices have: the button for the first one is always there.</param>
public sealed record ReviewItems(string Group, string Title, string Icon, string? AddLabel, bool IsCommon, IReadOnlyList<ReviewItem> Items, IReadOnlyList<string> Unsure);

/// <summary>Something a person has to look at: a finding of the validation in plain words.</summary>
/// <param name="Key">The value it is about; null when it is about the document or the schema.</param>
/// <param name="Href">The page to go to when it is about no single value.</param>
public sealed record ReviewTask(Severity Severity, string Title, string Text, string? Key, string? Href, string RuleId);

/// <summary>What the page of a document shows of its data: what is to do, the values by section, the items. Built from the document as it is after the corrections; reads nothing itself.</summary>
public sealed partial class DocumentReview
{
    [GeneratedRegex(@"Zeile (\d+)")]
    private static partial Regex LineNumber();

    private readonly InvoiceContext _ctx;
    private readonly IReadOnlyList<PreviewLine> _lines;
    private readonly Dictionary<string, InvoiceCorrection> _corrections;

    public DocumentReview(InvoiceContext ctx, IReadOnlyList<PreviewLine> lines)
    {
        _ctx = ctx;
        _lines = lines;
        _corrections = ctx.ActiveCorrections(CorrectionScope.Source).ToDictionary(c => c.Key, StringComparer.OrdinalIgnoreCase);
        Sections = [.. Order.Select(o => new ReviewSection(o.Title, o.Icon, [.. SemanticCatalog.FieldsOf(null).Where(f => SectionOf(f) == o.Title && IsShown(f.Id)).Select(f => Value(f.Id))])).Where(s => s.Values.Count > 0)];
        Technical = [.. SemanticCatalog.FieldsOf(null).Where(f => SectionOf(f).Length == 0 && Doc.Has(f.Id)).Select(f => Value(f.Id))];
        Groups = [.. GroupTexts.Select(g => new ReviewItems(g.Id, g.Title, g.Icon, g.Add, g.IsCommon, ItemsOf(g.Id), UnsureOf(g.Id)))];
        UnsureCount = Sections.Sum(s => s.Unsure.Count) + Groups.Sum(g => g.Unsure.Count);
        ReadCount = Doc.Uncertain().Count(v => v.Value.Confidence == Confidence.Medium);
        Tasks = BuildTasks();
    }

    private static readonly (string Title, string Icon)[] Order =
        [("Rechnung", "file-text"), ("Verkäufer", "store"), ("Steuervertreter", "briefcase"), ("Käufer", "user"), ("Beträge", "calculator"), ("Zahlung", "currency"), ("Zahlungsempfänger", "user-circle"), ("Lieferung", "route"),
            ("Referenzen", "link")];

    private static readonly (string Id, string Title, string Icon, string? Add, bool IsCommon)[] GroupTexts =
    [
        (SemanticCatalog.Lines, "Positionen", "list", "Position hinzufügen", true),
        (SemanticCatalog.VatBreakdown, "Umsatzsteuer", "percent", "Steuersatz hinzufügen", true),
        (SemanticCatalog.Allowances, "Nachlässe", "minus", "Nachlass hinzufügen", true),
        (SemanticCatalog.Charges, "Zuschläge", "plus", "Zuschlag hinzufügen", true),
        (SemanticCatalog.Attachments, "Anhänge", "paperclip", null, false),
        (SemanticCatalog.FurtherAccounts, "Weitere Bankverbindungen", "dollar", "Bankverbindung hinzufügen", false),
        (SemanticCatalog.FurtherInvoices, "Weitere vorausgegangene Rechnungen", "file", "Rechnung hinzufügen", false),
        (SemanticCatalog.FurtherSellerIds, "Weitere Kennungen des Verkäufers", "tag", null, false),
        (SemanticCatalog.ThirdPartyPayments, "Zahlungen für Dritte", "users", null, false),
    ];

    /// <summary>What an invoice has to say: shown even when it is not there, so that the gap is seen where it belongs.</summary>
    private static readonly HashSet<string> Expected = ["BT-1", "BT-2", "BT-27", "BT-44", "BT-5", "BT-109", "BT-110", "BT-112"];

    /// <summary>Terms for the program that reads the invoice, not for a person: what it is, and from which list an identifier comes.</summary>
    private static bool IsForMachines(string id) => id is "BT-23" or "BT-24" || id.EndsWith("-scheme", StringComparison.Ordinal);

    private SemanticDocument Doc => _ctx.Corrected;

    public IReadOnlyList<ReviewSection> Sections { get; }

    public IReadOnlyList<ReviewValue> Technical { get; }

    public IReadOnlyList<ReviewItems> Groups { get; }

    /// <summary>What is to do, errors first.</summary>
    public IReadOnlyList<ReviewTask> Tasks { get; }

    /// <summary>How many values were guessed from their place or shape and nobody has looked at yet.</summary>
    public int UnsureCount { get; }

    /// <summary>How many values were read from text with their label: probably right, worth a comparison with the original.</summary>
    public int ReadCount { get; }

    /// <summary>The terms the invoice does not have, for "Angabe ergänzen".</summary>
    public IEnumerable<SemanticField> MissingFields => SemanticCatalog.FieldsOf(null).Where(f => !IsShown(f.Id) && !Doc.Has(f.Id));

    private static string SectionOf(SemanticField f) => IsForMachines(f.Id) ? "" : f.Section == "Summen" ? "Beträge" : f.Section;

    private bool IsShown(string id) => Doc.Has(id) || Expected.Contains(id) || _corrections.ContainsKey(id);

    /// <summary>The value under a key, whether it is there or not.</summary>
    public ReviewValue Value(string key)
    {
        var id = key[(key.LastIndexOf('/') + 1)..];
        var current = Doc.Lookup(key);
        var correction = _corrections.GetValueOrDefault(key);
        var read = _ctx.Extracted.Lookup(key);
        var state = current is null ? ValueState.Missing
            : correction is not null ? string.Equals(correction.Value, read?.Value, StringComparison.Ordinal) ? ValueState.Confirmed : ValueState.Corrected
            : current.Confidence switch { Confidence.High => ValueState.Sure, Confidence.Medium => ValueState.Read, _ => _ctx.Doc.ReviewedDate is null ? ValueState.Unsure : ValueState.Read };
        var before = state == ValueState.Corrected || (correction is not null && current is null) ? ValueText.Of(id, read?.Value, Currency) : null;
        return new ReviewValue(key, id, ValueText.ShortLabel(id), current?.Value, ValueText.Of(id, current?.Value, Currency), state, read?.Source, before, correction?.Id, Locate(id, read ?? current));
    }

    private string? Currency => Doc.Get("BT-5");

    private List<string> UnsureOf(string group)
        => [.. Doc.Items(group).SelectMany((item, i) => item.All($"{group}[{i + 1}]")).Select(v => v.Key).Where(k => Value(k).State == ValueState.Unsure)];

    private List<ReviewItem> ItemsOf(string group)
    {
        var items = Doc.Items(group);
        var result = new List<ReviewItem>();
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (!item.All("").Any())
            {
                continue; // every value of it was taken away by a person
            }

            string Text(string id) => ValueText.Of(id, item.Get(id), Currency);
            var (title, detail, amount) = group switch
            {
                SemanticCatalog.Lines => (item.Get("BT-153") ?? item.Get("BT-154") ?? "Ohne Bezeichnung",
                    string.Join(" · ", new[] { Times(item), item.Get("BT-152") is not null ? Text("BT-152") + " USt" : "", Extras(item) }.Where(t => t.Length > 0)), Text("BT-131")),
                SemanticCatalog.VatBreakdown => (item.Get("BT-119") is not null ? Text("BT-119") : CodeNames.Of("BT-118", item.Get("BT-118")) ?? item.Get("BT-118") ?? "Steuer",
                    item.Get("BT-116") is not null ? "auf " + Text("BT-116") : "", Text("BT-117")),
                SemanticCatalog.Allowances => (item.Get("BT-97") ?? "Nachlass", item.Get("BT-94") is not null ? Text("BT-94") : "", Text("BT-92")),
                SemanticCatalog.Charges => (item.Get("BT-104") ?? "Zuschlag", item.Get("BT-101") is not null ? Text("BT-101") : "", Text("BT-99")),
                SemanticCatalog.Attachments => (item.Get("BT-123") ?? item.Get("BT-125") ?? item.Get("BT-122") ?? "Anhang",
                    string.Join(" · ", new[] { item.Get("BT-123") is null ? null : item.Get("BT-125") ?? item.Get("BT-122"), item.Get("BT-124") }.Where(t => t is not null)), SizeOf(item)),
                SemanticCatalog.FurtherAccounts => (item.Get("BT-84") is not null ? Text("BT-84") : item.Get("BT-87") ?? Text("BT-81"),
                    string.Join(" · ", new[] { item.Get("BT-85") ?? item.Get("BT-88"), item.Get("BT-86") }.Where(t => t is not null)), ""),
                SemanticCatalog.FurtherInvoices => (item.Get("BT-25") ?? "Ohne Nummer", item.Get("BT-26") is not null ? "vom " + Text("BT-26") : "", ""),
                SemanticCatalog.FurtherSellerIds => (item.Get("BT-29") ?? "Ohne Kennung", "", ""),
                _ => (item.Get("BT-DEX-003") ?? item.Get("BT-DEX-001") ?? "Zahlung", item.Get("BT-DEX-003") is null ? "" : item.Get("BT-DEX-001") ?? "", Text("BT-DEX-002")),
            };
            var states = item.All($"{group}[{i + 1}]").Select(v => Value(v.Key)).ToList();
            var state = states.Any(s => s.State == ValueState.Unsure) ? ValueState.Unsure : states.Any(s => s.State == ValueState.Read) ? ValueState.Read
                : states.Any(s => s.State == ValueState.Corrected) ? ValueState.Corrected : ValueState.Sure;
            result.Add(new ReviewItem(group, i + 1, title, detail, amount, state, [.. states.SelectMany(s => s.Marks).DistinctBy(m => m.Line).Take(3)], item.Get(SemanticCatalog.AttachmentSize) is not null));
        }

        return result;

        // What explains a net amount that is not quantity times price, and what stands below the line.
        string Extras(SemanticItem item)
        {
            string Amounts(string nested, string bt, string one, string many)
                => item.Items(nested) is { Count: > 0 } list ? $"{(list.Count == 1 ? one : many)} {ValueText.Of(bt, SemanticDocument.Format(list.Sum(x => x.Decimal(bt) ?? 0)), Currency)}" : "";
            var below = item.Items(SemanticCatalog.SubLines).Count;
            return string.Join(" · ", new[]
            {
                Amounts(SemanticCatalog.LineAllowances, "BT-136", "Nachlass", "Nachlässe"), Amounts(SemanticCatalog.LineCharges, "BT-141", "Zuschlag", "Zuschläge"),
                below == 0 ? "" : below == 1 ? "1 Unterposition" : $"{below} Unterpositionen",
            }.Where(t => t.Length > 0));
        }

        static string SizeOf(SemanticItem item) => long.TryParse(item.Get(SemanticCatalog.AttachmentSize), NumberStyles.None, CultureInfo.InvariantCulture, out var size) ? Fmt.FileSize(size) : "";

        string Times(SemanticItem item)
        {
            var quantity = item.Get("BT-129") is null ? "" : $"{ValueText.Of("BT-129", item.Get("BT-129"), null)} {CodeNames.Unit(item.Get("BT-130"))}".Trim();
            var price = ValueText.Of("BT-146", item.Get("BT-146"), Currency);
            return quantity.Length > 0 && price.Length > 0 ? $"{quantity} × {price}" : quantity + price;
        }
    }

    /// <summary>The page where a finding can be put right: the value, the line, or the field of the target schema; null when it is about the file as a whole.</summary>
    public static string? LinkOf(long documentId, Finding f)
    {
        if (f.Location is null)
        {
            return null;
        }

        if (f.Scope is CheckScope.Schema or CheckScope.Mapping)
        {
            return $"/Invoices/Data?id={documentId}&feld={Uri.EscapeDataString(f.Location)}";
        }

        return SemanticDocument.TryParseItemKey(f.Location, out var group, out var index, out _) ? $"/Invoices/Item?id={documentId}&group={group}&n={index + 1}"
            : f.Location.StartsWith("BG-", StringComparison.Ordinal) ? GroupTexts.Any(g => g.Id == f.Location) ? $"/Invoices/Item?id={documentId}&group={f.Location}" : null
            : SemanticCatalog.Field(f.Location) is { Group: null } ? $"/Invoices/Details?id={documentId}&wert={Uri.EscapeDataString(f.Location)}" : null;
    }

    /// <summary>Findings the page already says in another way: every guessed value has its mark, and the line above them says how many there are.</summary>
    private static readonly HashSet<string> SaidElsewhere = ["PLAUS-UNSURE", "TEXT-LINES"];

    private List<ReviewTask> BuildTasks()
    {
        var tasks = new List<ReviewTask>();
        foreach (var f in (_ctx.ValidationReport?.Findings ?? []).Where(f => f.Severity != Severity.Info && !SaidElsewhere.Contains(f.RuleId)).OrderByDescending(f => f.Severity))
        {
            var isSource = f.Location?.StartsWith('B') == true && f.Scope is not (CheckScope.Schema or CheckScope.Mapping) && IsKnown(f.Location);
            var isItem = isSource && SemanticDocument.TryParseItemKey(f.Location!, out _, out _, out _);
            var isGroup = isSource && !isItem && f.Location!.StartsWith("BG-", StringComparison.Ordinal);
            var title = !isSource ? ValidationReport.ScopeLabel(f.Scope) : isGroup ? GroupTexts.FirstOrDefault(g => g.Id == f.Location).Title ?? SemanticCatalog.Group(f.Location!)?.Label ?? "Rechnung"
                : SemanticCatalog.LabelOfKey(f.Location!).Replace(" (Code)", "", StringComparison.Ordinal);
            var href = isSource && !isGroup ? null : LinkOf(_ctx.Doc.Id, f) ?? $"/Invoices/Validation?id={_ctx.Doc.Id}";
            var text = FindingText.Plain(f);
            if (text.StartsWith(title + ": ", StringComparison.OrdinalIgnoreCase))
            {
                text = text[(title.Length + 2)..]; // the title says it already
            }

            tasks.Add(new ReviewTask(f.Severity, title, text, isSource && !isGroup ? f.Location : null, href, f.RuleId));
        }

        // Two rules may say the same about a value ("the country is missing", once for the standard and once for the profile): a person reads it once.
        return [.. tasks.DistinctBy(t => (t.Title, t.Text))];
    }

    /// <summary>Whether the page can show the value a finding is about.</summary>
    private static bool IsKnown(string location)
        => SemanticDocument.TryParseItemKey(location, out var group, out _, out _) ? GroupTexts.Any(g => g.Id == group) : location.StartsWith("BG-", StringComparison.Ordinal) || SemanticCatalog.Field(location) is { Group: null };

    // ------------------------------------------------------------------------------------------------ where a value stands

    /// <summary>
    /// The lines of the original a value was read from. Values read from text name their line; for structured data the line is looked for that shows the value (a date and an amount in
    /// the usual ways of writing them). What is not found stays without a mark.
    /// </summary>
    private IReadOnlyList<TextLineBox> Locate(string id, SemanticValue? value)
    {
        if (value is null || _lines.Count == 0)
        {
            return [];
        }

        var numbers = value.Source is null ? [] : LineNumber().Matches(value.Source).Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).ToHashSet();
        if (numbers.Count > 0)
        {
            return [.. _lines.Where(l => numbers.Contains(l.Box.Line)).Select(l => l.Box)];
        }

        var forms = Forms(id, value.Value);
        var hits = _lines.Where(l => forms.Any(f => Contains(l.Text, f))).ToList();
        var hit = SemanticCatalog.Field(id)?.Section == "Summen" ? hits.LastOrDefault() : hits.FirstOrDefault();
        return hit is null ? [] : [hit.Box];
    }

    private static List<string> Forms(string id, string value)
    {
        var type = SemanticCatalog.Field(id)?.Type ?? SemanticType.Text;
        if (type == SemanticType.Date && SemanticDocument.ParseDate(value) is { } d)
        {
            return [d.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture), d.ToString("d.M.yyyy", CultureInfo.InvariantCulture), value, d.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture), d.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture),
                d.ToString("d. MMMM yyyy", Fmt.Culture), d.ToString("MMMM d, yyyy", CultureInfo.InvariantCulture)];
        }

        if (type is SemanticType.Amount or SemanticType.UnitPrice && SemanticDocument.ParseDecimal(value) is { } n)
        {
            return [n.ToString("#,##0.00##", Fmt.Culture), n.ToString("0.00##", Fmt.Culture), n.ToString("#,##0.00##", CultureInfo.InvariantCulture), n.ToString("0.00##", CultureInfo.InvariantCulture)];
        }

        // A code, a percentage or a quantity is too short to be found by its text.
        return type is SemanticType.Text or SemanticType.Identifier && value.Length >= 3 ? [value, ValueText.Of(id, value, null)] : [];
    }

    /// <summary>Whether the text shows the value as a word of its own: "1.234,50" is not in "11.234,50".</summary>
    private static bool Contains(string text, string form)
    {
        for (var at = text.IndexOf(form, StringComparison.OrdinalIgnoreCase); at >= 0; at = text.IndexOf(form, at + 1, StringComparison.OrdinalIgnoreCase))
        {
            var end = at + form.Length;
            if ((at == 0 || !char.IsLetterOrDigit(text[at - 1]) && !(char.IsDigit(form[0]) && text[at - 1] is '.' or ',')) && (end == text.Length || !char.IsLetterOrDigit(text[end])))
            {
                return true;
            }
        }

        return false;
    }
}
