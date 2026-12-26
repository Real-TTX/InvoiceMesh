using InvoiceMesh.Core.Output;
using InvoiceMesh.Core.Semantics;
using InvoiceMesh.Core.Validation;

namespace InvoiceMesh.Tests.Core;

/// <summary>What an XRechnung of an ordinary invoice still needs, asked for at once and with what follows from the invoice as proposals.</summary>
public class XRechnungGapsTests
{
    private static readonly DateOnly Today = new(2026, 10, 5);

    /// <summary>What the reader finds on an ordinary PDF: two lines, one rate, the totals; nothing about categories and units.</summary>
    private static SemanticDocument Invoice(params (string Key, string? Value)[] changes)
    {
        var doc = new SemanticDocument();
        foreach (var (key, value) in new (string, string?)[]
        {
            ("BT-1", "RE-1"), ("BT-2", "2026-10-01"), ("BT-3", "380"), ("BT-5", "EUR"), ("BT-9", "2026-10-31"),
            ("BT-27", "Muster GmbH"), ("BT-31", "DE123456789"), ("BT-35", "Hauptstraße 1"), ("BT-37", "Berlin"), ("BT-38", "10115"), ("BT-41", "Anna Müller"), ("BT-42", "030 123456"), ("BT-43", "rechnung@example.com"),
            ("BT-44", "Kunde AG"), ("BT-50", "Weg 2"), ("BT-52", "Köln"), ("BT-53", "50667"), ("BT-84", "DE75512108001245126199"),
            ("BG-25[1]/BT-126", "1"), ("BG-25[1]/BT-153", "Beratung"), ("BG-25[1]/BT-129", "2"), ("BG-25[1]/BT-146", "50"), ("BG-25[1]/BT-131", "100"),
            ("BG-25[2]/BT-126", "2"), ("BG-25[2]/BT-153", "Anfahrt"), ("BG-25[2]/BT-129", "1"), ("BG-25[2]/BT-146", "30"), ("BG-25[2]/BT-131", "30"),
            ("BT-109", "130"), ("BT-110", "24.70"), ("BT-112", "154.70"),
        }.Concat(changes))
        {
            doc.Put(key, value, Confidence.Medium, null);
        }

        return doc;
    }

    private static IReadOnlyList<Finding> Problems(SemanticDocument doc)
    {
        var effective = doc.WithoutEmptyItems(out var places);
        return [.. SemanticValidator.InPlace(XRechnungMaker.Make(new XRechnungSource(effective), null, Today).Problems, places)];
    }

    private static SemanticDocument With(SemanticDocument doc, IEnumerable<KeyValuePair<string, string?>> values)
    {
        var result = doc.Clone();
        foreach (var (key, value) in values)
        {
            result.Put(key, value, Confidence.High, null);
        }

        return result;
    }

    private static Task<XRechnungGaps> GapsOf(SemanticDocument doc) => XRechnungGaps.OfAsync(doc, Problems(doc), more => Task.FromResult(Problems(With(doc, more))));

    /// <summary>The document with every proposal, and with what the test answers.</summary>
    private static SemanticDocument Answered(SemanticDocument doc, XRechnungGaps gaps, params (string Id, string Value)[] answers)
        => With(doc, gaps.Values.SelectMany(g => g.Keys.Select(k => KeyValuePair.Create(k, answers.FirstOrDefault(a => a.Id == g.Id).Value ?? g.Proposal ?? g.Current))).Where(v => v.Value is not null));

    [Fact]
    public async Task One_form_is_enough_for_an_ordinary_invoice()
    {
        var doc = Invoice();
        var gaps = await GapsOf(doc);

        // What nobody but a person knows is asked once, the unit for both lines together.
        Assert.Equal(["BT-10", "BT-49", "BT-55", "BT-130"], gaps.Values.Where(g => g is { Proposal: null, IsConditional: false }).Select(g => g.Id));
        Assert.Equal(["BG-25[1]/BT-130", "BG-25[2]/BT-130"], gaps.Values.Single(g => g.Id == "BT-130").Keys);
        Assert.Empty(gaps.Others);

        // Everything else follows from the invoice and says from what.
        var proposals = gaps.Values.Where(g => g.Proposal is not null).ToDictionary(g => g.Id, g => (g.Proposal, g.Reason, g.Keys.Count));
        Assert.Equal(("S", "steuerpflichtig mit 19 %", 2), proposals["BT-151"]);
        Assert.Equal(("19", "der einzige Steuersatz der Rechnung", 2), proposals["BT-152"]);
        Assert.Equal(("130", "der Gesamtbetrag ohne USt", 1), proposals["BT-116"]);
        Assert.Equal("24.7", proposals["BT-117"].Proposal);
        Assert.Equal("130", proposals["BT-106"].Proposal);
        Assert.Equal("154.7", proposals["BT-115"].Proposal);
        Assert.Equal("58", proposals["BT-81"].Proposal);
        Assert.Equal("DE", proposals["BT-40"].Proposal);
        Assert.Equal("rechnung@example.com", proposals["BT-34"].Proposal);
        Assert.DoesNotContain(gaps.Values, g => g.Id == "BT-34-scheme"); // that it is an e-mail address can be seen

        // The kind of the address of the buyer belongs to the answer that is still missing: it is asked in the same form, and an e-mail address does without it.
        Assert.Contains(gaps.Values, g => g is { Id: "BT-49-scheme", IsConditional: true });

        Assert.Empty(Problems(Answered(doc, gaps, ("BT-10", "04011000-12345-34"), ("BT-49", "kunde@example.com"), ("BT-130", "C62"), ("BT-55", "DE"))));
    }

    [Fact]
    public async Task The_contact_person_is_asked_for_with_everything_that_belongs_to_it()
    {
        var gaps = await GapsOf(Invoice(("BT-41", null), ("BT-42", null), ("BT-43", null)));
        Assert.Equal(["BT-41", "BT-42", "BT-43"], gaps.Values.Where(g => g.Id is "BT-41" or "BT-42" or "BT-43" && !g.IsConditional).Select(g => g.Id));
    }

    [Fact]
    public async Task Nothing_is_asked_twice_and_nothing_is_said_about_a_value_that_is_only_missing()
    {
        var gaps = await GapsOf(Invoice(("BG-25[1]/BT-146", null), ("BG-25[2]/BT-146", null), ("BG-25[2]/BT-129", null)));

        Assert.Equal(gaps.Values.SelectMany(g => g.Keys).Count(), gaps.Values.SelectMany(g => g.Keys).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.DoesNotContain(gaps.Values, g => g.Current is null && g.Rule?.Message.Contains("negativ", StringComparison.Ordinal) == true);
        Assert.Equal(("50", "Nettobetrag durch Menge"), gaps.Values.Where(g => g.Keys[0] == "BG-25[1]/BT-146").Select(g => (g.Proposal, g.Reason)).Single());
        Assert.Null(gaps.Values.Single(g => g.Keys[0] == "BG-25[2]/BT-146").Proposal); // without the quantity nobody can say
    }

    [Fact]
    public async Task With_two_rates_every_rate_gets_its_tax_row()
    {
        var doc = Invoice(("BG-25[1]/BT-152", "19"), ("BG-25[2]/BT-152", "7"), ("BT-110", "21.10"), ("BT-112", "151.10"));
        var gaps = await GapsOf(doc);

        string? Of(string key) => gaps.Values.Single(g => g.Keys.Contains(key)).Proposal;
        Assert.Equal(("19", "100", "19"), (Of("BG-23[1]/BT-119"), Of("BG-23[1]/BT-116"), Of("BG-23[1]/BT-117")));
        Assert.Equal(("7", "30", "2.1"), (Of("BG-23[2]/BT-119"), Of("BG-23[2]/BT-116"), Of("BG-23[2]/BT-117")));
        Assert.Empty(Problems(Answered(doc, gaps, ("BT-10", "x"), ("BT-49", "k@example.com"), ("BT-49-scheme", "EM"), ("BT-130", "C62"), ("BT-55", "DE"))));
    }

    [Fact]
    public async Task A_tax_row_that_was_emptied_is_asked_for_in_its_place()
    {
        // Else the next one would be another value, one nobody has emptied yet.
        var gaps = await GapsOf(Invoice(("BG-23[1]/BT-119", null), ("BG-23[1]/BT-116", null)));
        Assert.Equal(["BG-23[1]/BT-116", "BG-23[1]/BT-117", "BG-23[1]/BT-118", "BG-23[1]/BT-119"], gaps.Values.SelectMany(g => g.Keys).Where(k => k.StartsWith("BG-23", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task What_the_invoice_does_not_say_is_not_proposed()
    {
        // No tax at all: which category that is, only the person knows. And without a VAT number nobody knows the country.
        var gaps = await GapsOf(Invoice(("BT-31", null), ("BT-32", "12/345/67890"), ("BT-110", null), ("BT-112", null), ("BT-84", null), ("BT-43", null)));

        foreach (var id in new[] { "BT-151", "BT-118", "BT-40", "BT-81", "BT-34", "BT-112" })
        {
            Assert.All(gaps.Values.Where(g => g.Id == id), g => Assert.Null(g.Proposal));
            Assert.Contains(gaps.Values, g => g.Id == id);
        }

        Assert.Contains(gaps.Values, g => g.Id == "BT-31");
        Assert.Contains(gaps.Values, g => g.Id == "BT-30"); // one of the two is enough
    }

    [Fact]
    public async Task A_value_that_is_there_and_wrong_is_asked_with_what_it_says_now()
    {
        var gaps = await GapsOf(Invoice(("BT-112", "160.00")));

        var wrong = Assert.Single(gaps.Values, g => g.Current is not null);
        Assert.Equal(("BT-112", "160.00", null), (wrong.Id, wrong.Current, wrong.Proposal));
    }

    [Fact]
    public async Task What_is_known_from_earlier_invoices_is_proposed_before_what_follows_from_this_one()
    {
        var doc = Invoice();
        var known = new Dictionary<string, KnownValue> { ["BT-34"] = new("0088-1", "wie zuletzt"), ["BT-34-scheme"] = new("0088", "wie zuletzt"), ["BT-151"] = new("E", "wie zuletzt"), ["BT-99"] = new("5", "wie zuletzt") };
        Task<XRechnungGaps> KnowingAsync() => XRechnungGaps.OfAsync(doc, Problems(doc), more => Task.FromResult(Problems(With(doc, more))), key => known.GetValueOrDefault(key[(key.LastIndexOf('/') + 1)..]));

        var gaps = await KnowingAsync();
        Assert.Equal(("0088-1", "wie zuletzt"), gaps.Values.Where(g => g.Id == "BT-34").Select(g => (g.Proposal, g.Reason)).Single());
        Assert.Equal("0088", gaps.Values.Single(g => g.Id == "BT-34-scheme").Proposal); // it is only asked for once the address is there
        Assert.All(gaps.Values.Where(g => g.Id == "BT-151"), g => Assert.Equal("S", g.Proposal)); // the rate of the line says more than another invoice
        Assert.DoesNotContain(gaps.Values, g => g.Id == "BT-99");
        Assert.False(gaps.IsAnswered);

        foreach (var (id, value) in new[] { ("BT-10", "K-1"), ("BT-49", "b@example.com"), ("BT-49-scheme", "EM"), ("BT-55", "DE"), ("BT-40", "DE"), ("BT-130", "C62") })
        {
            known[id] = new(value, "wie zuletzt");
        }

        gaps = await KnowingAsync();
        Assert.True(gaps.IsAnswered);
        Assert.Empty(Problems(Answered(doc, gaps)));
    }

    [Fact]
    public async Task A_price_without_an_end_is_not_proposed()
    {
        var gaps = await GapsOf(Invoice(("BG-25[1]/BT-129", "3"), ("BG-25[1]/BT-146", null)));

        Assert.Null(gaps.Values.Single(g => g.Keys[0] == "BG-25[1]/BT-146").Proposal);
    }

    [Fact]
    public async Task An_invoice_without_lines_says_that_and_not_what_a_line_would_need()
    {
        var gaps = await GapsOf(Invoice([.. new[] { "BT-126", "BT-153", "BT-129", "BT-146", "BT-131" }.SelectMany(t => new[] { ($"BG-25[1]/{t}", (string?)null), ($"BG-25[2]/{t}", null) })]));

        Assert.Contains(gaps.Others, f => f.Location == "BG-25");
        Assert.DoesNotContain(gaps.Values, g => g.Keys[0].StartsWith("BG-25", StringComparison.Ordinal));
    }
}
