using System.Globalization;
using InvoiceMesh.Core.Extraction;
using InvoiceMesh.Core.Mapping;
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

    /// <summary>The invoice does not say it: InvoiceMesh filled it in from earlier ones.</summary>
    FilledIn,

    Missing,
}

/// <summary>One value on the page of a document.</summary>
/// <param name="Source">Where it was read; for a value that was filled in, where it comes from, as a part of a sentence.</param>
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
/// <param name="Key">The value it is about; null when it is about the document, a whole list or a field of the user.</param>
/// <param name="Href">The page where it can be put right.</param>
public sealed record ReviewTask(Severity Severity, string Title, string Text, string? Key, string? Href, string RuleId);

/// <summary>What the page of a document shows of its data: what is to do, the values by section, the items. Built from the document as it is after the corrections; reads nothing itself.</summary>
public sealed class DocumentReview
{
    private readonly InvoiceContext _ctx;
    private readonly ValuePlaces _places;
    private readonly FieldSources? _sources;
    private readonly Dictionary<string, InvoiceCorrection> _corrections;

    /// <param name="lines">The text of the pages that stand beside the values; without it nothing is marked.</param>
    /// <param name="isRendered">The pages are the readable view of an XML invoice and show what counts now, not what was read.</param>
    /// <param name="sources">With them a field of the user that needs a value leads to the value of the document it shows.</param>
    /// <param name="only">Only this group is wanted: the page of one of its rows needs neither the values of the document nor the other lists.</param>
    public DocumentReview(InvoiceContext ctx, IReadOnlyList<PreviewLine> lines, bool isRendered = false, FieldSources? sources = null, string? only = null)
    {
        _ctx = ctx;
        _places = new ValuePlaces(lines, isRendered ? ctx.Corrected : null);
        _sources = sources;
        _corrections = ctx.ActiveCorrections(CorrectionScope.Source).ToDictionary(c => c.Key, StringComparer.OrdinalIgnoreCase);
        if (only is not null)
        {
            Groups = [.. GroupTexts.Where(g => string.Equals(g.Id, only, StringComparison.OrdinalIgnoreCase)).Select(g => new ReviewItems(g.Id, g.Title, g.Icon, g.Add, g.IsCommon, [], UnsureOf(g.Id)))];
            Sections = [];
            Technical = [];
            Tasks = [];
            return;
        }

        Sections = [.. Order.Select(o => new ReviewSection(o.Title, o.Icon, [.. SemanticCatalog.FieldsOf(null).Where(f => SectionOf(f) == o.Title && IsShown(f.Id)).Select(f => Value(f.Id))])).Where(s => s.Values.Count > 0)];
        Technical = [.. SemanticCatalog.FieldsOf(null).Where(f => SectionOf(f).Length == 0 && Doc.Has(f.Id)).Select(f => Value(f.Id))];
        Groups = [.. GroupTexts.Select(g => new ReviewItems(g.Id, g.Title, g.Icon, g.Add, g.IsCommon, ItemsOf(g.Id), UnsureOf(g.Id)))];
        FilledCount = _corrections.Values.Count(c => c.FilledFor is not null);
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

    /// <summary>How many values the invoice does not say were filled in.</summary>
    public int FilledCount { get; }

    /// <summary>How many values were read from text with their label: probably right, worth a comparison with the original.</summary>
    public int ReadCount { get; }

    /// <summary>The terms the invoice does not have, for "Angabe ergänzen".</summary>
    public IEnumerable<SemanticField> MissingFields => SemanticCatalog.FieldsOf(null).Where(f => !IsShown(f.Id) && !Doc.Has(f.Id));

    private static string SectionOf(SemanticField f) => IsForMachines(f.Id) ? "" : f.Section;

    /// <summary>Whether the rows of a group have a list on the page, and a page of their own.</summary>
    public static bool HasGroup(string group) => GroupTexts.Any(g => string.Equals(g.Id, group, StringComparison.OrdinalIgnoreCase));

    /// <summary>"Positionen" for BG-25, "Umsatzsteuer" for BG-23; what is no list of the page is called as in the standard.</summary>
    public static string? TitleOfGroup(string group)
        => GroupTexts.FirstOrDefault(g => string.Equals(g.Id, group, StringComparison.OrdinalIgnoreCase)).Title ?? SemanticCatalog.Group(group)?.Label;

    private bool IsShown(string id) => Doc.Has(id) || Expected.Contains(id) || _corrections.ContainsKey(id);

    /// <summary>What is said at the field of a value that was filled in; null for every other one.</summary>
    public string? HintOf(string key) => Value(key) is { State: ValueState.FilledIn } value ? $"Ergänzt, {value.Source}." : null;

    /// <summary>The value under a key, whether it is there or not.</summary>
    public ReviewValue Value(string key)
    {
        var id = key[(key.LastIndexOf('/') + 1)..];
        var current = Doc.Lookup(key);
        var correction = _corrections.GetValueOrDefault(key);
        var read = _ctx.Extracted.Lookup(key);
        var state = StateOf(key, current);
        var before = state == ValueState.Corrected || (correction is not null && current is null) ? ValueText.Of(id, read?.Value, Currency) : null;
        return new ReviewValue(key, id, ValueText.ShortLabel(id), current?.Value, ValueText.Of(id, current?.Value, Currency), state, state == ValueState.FilledIn ? correction!.Reason?.TrimEnd('.') : read?.Source, before, correction?.Id, _places.Of(key, read, current));
    }

    private ValueState StateOf(string key, SemanticValue? current)
        => current is null ? ValueState.Missing
            : _corrections.TryGetValue(key, out var correction)
                ? correction.FilledFor is not null ? ValueState.FilledIn : string.Equals(correction.Value, _ctx.Extracted.Lookup(key)?.Value, StringComparison.Ordinal) ? ValueState.Confirmed : ValueState.Corrected
            : current.Confidence switch { Confidence.High => ValueState.Sure, Confidence.Medium => ValueState.Read, _ => _ctx.Doc.ReviewedDate is null ? ValueState.Unsure : ValueState.Read };

    private string? Currency => Doc.Get("BT-5");

    private List<string> UnsureOf(string group)
        => [.. Doc.Items(group).SelectMany((item, i) => item.All($"{group}[{i + 1}]")).Where(v => StateOf(v.Key, v.Value) == ValueState.Unsure).Select(v => v.Key)];

    /// <summary>Where the values of a row stand: up to three lines are enough to find it.</summary>
    public IReadOnlyList<TextLineBox> MarksOf(string group, int number)
        => Doc.Items(group) is var items && number >= 1 && number <= items.Count
            ? [.. items[number - 1].All($"{group}[{number}]").SelectMany(v => _places.Of(v.Key, _ctx.Extracted.Lookup(v.Key), v.Value)).DistinctBy(m => m.Line).Take(3)] : [];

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
            var states = item.All($"{group}[{i + 1}]").Select(v => StateOf(v.Key, v.Value)).ToHashSet();
            ValueState[] first = [ValueState.Unsure, ValueState.FilledIn, ValueState.Read, ValueState.Corrected];
            var state = first.Where(states.Contains).Append(ValueState.Sure).First();
            result.Add(new ReviewItem(group, i + 1, title, detail, amount, state, MarksOf(group, i + 1), item.Get(SemanticCatalog.AttachmentSize) is not null));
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

    private List<ReviewTask> BuildTasks()
        => [.. DocumentFindings.ToDo(_ctx, (_ctx.ValidationReport?.Findings ?? []).Where(f => f.Severity != Severity.Info), _sources).Select(f => new ReviewTask(f.Severity, DocumentFindings.TitleOf(f), DocumentFindings.TextOf(f),
            f.Scope is not (CheckScope.Schema or CheckScope.Mapping) && f.Location is { } key && DocumentFindings.IsValue(key) ? key : null,
            DocumentFindings.LinkOf(_ctx.Doc.Id, f, Doc) ?? $"/Invoices/Validation?id={_ctx.Doc.Id}", f.RuleId))];
}
