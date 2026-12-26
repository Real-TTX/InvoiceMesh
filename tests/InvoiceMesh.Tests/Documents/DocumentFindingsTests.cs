using InvoiceMesh.Core.Semantics;
using InvoiceMesh.Core.Validation;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Documents;

namespace InvoiceMesh.Tests.Documents;

/// <summary>The findings as a person works through them: once each, in an order that helps, with the page where they can be put right.</summary>
public class DocumentFindingsTests
{
    private static SemanticDocument Document(params (string Key, string? Value)[] values)
    {
        var doc = new SemanticDocument();
        foreach (var (key, value) in values)
        {
            doc.Put(key, value, Confidence.High, null);
        }

        return doc;
    }

    private static Finding Error(string rule, string message, string? location, CheckScope scope = CheckScope.En16931) => new(rule, Severity.Error, scope, message, location);

    private static IReadOnlyList<Finding> ToDo(SemanticDocument doc, params Finding[] findings) => DocumentFindings.ToDo(new InvoiceContext { Doc = new InvoiceDocument { Id = 7 }, Corrected = doc }, findings);

    [Theory]
    [InlineData("BT-10", CheckScope.XRechnung, "/Invoices/Details?id=7&wert=BT-10")]
    [InlineData("BG-25[2]/BT-131", CheckScope.En16931, "/Invoices/Item?id=7&group=BG-25&n=2")]
    [InlineData("BG-25[2]/BG-27[1]/BT-139", CheckScope.En16931, "/Invoices/Item?id=7&group=BG-25&n=2")]
    [InlineData("invoice.number", CheckScope.Schema, "/Invoices/Data?id=7&feld=invoice.number")]
    [InlineData("/Invoice/cbc:ID", CheckScope.Structure, null)]
    [InlineData(null, CheckScope.Structure, null)]
    public void A_finding_leads_to_the_page_where_it_can_be_put_right(string? location, CheckScope scope, string? href)
        => Assert.Equal(href, DocumentFindings.LinkOf(7, new Finding("X", Severity.Error, scope, "Text.", location), new SemanticDocument()));

    [Fact]
    public void One_about_a_whole_list_leads_to_its_row_and_only_without_one_to_a_new_one()
    {
        var finding = Error("BR-S-01", "Die Steueraufschlüsselung passt nicht.", "BG-23");

        Assert.Equal("/Invoices/Item?id=7&group=BG-23", DocumentFindings.LinkOf(7, finding, Document(("BT-1", "1"))));
        Assert.Equal("/Invoices/Item?id=7&group=BG-23&n=1", DocumentFindings.LinkOf(7, finding, Document(("BG-23[1]/BT-116", "100"))));
        Assert.Equal("/Invoices/Details?id=7#g-BG-23", DocumentFindings.LinkOf(7, finding, Document(("BG-23[1]/BT-116", "100"), ("BG-23[2]/BT-116", "50"))));

        // A deleted row is no row.
        Assert.Equal("/Invoices/Item?id=7&group=BG-23&n=2", DocumentFindings.LinkOf(7, finding, Document(("BG-23[1]/BT-116", "100"), ("BG-23[1]/BT-116", null), ("BG-23[2]/BT-116", "50"))));
        Assert.Equal("Umsatzsteuer", DocumentFindings.TitleOf(finding));
        Assert.Equal("Positionen", DocumentFindings.TitleOf(Error("PLAUS-SUM", "x", "BG-25")));
    }

    [Fact]
    public void A_missing_value_is_said_once_and_as_missing()
    {
        var rows = ToDo(Document(("BG-25[1]/BT-153", "Beratung")),
            Error("BR-27", "Position 1: Der Nettopreis (BT-146) darf nicht negativ sein.", "BG-25[1]/BT-146"), Error("BR-26", "Position 1: Der Nettopreis (BT-146) fehlt.", "BG-25[1]/BT-146"),
            Error("BR-CO-04", "Position 1: Die Steuerkategorie (BT-151) fehlt.", "BG-25[1]/BT-151"), Error("UBL-SR-48", "Position 1: Eine Position braucht genau eine Steuerkategorie (BT-151).", "BG-25[1]/BT-151"),
            Error("BR-12", "Die Summe der Positionen (BT-106) fehlt.", "BT-106"), Error("BR-CO-10", "Die Summe der Positionen (BT-106) stimmt nicht mit den Positionen überein.", "BT-106"));

        Assert.Equal(["Der Nettopreis fehlt.", "Die Steuerkategorie fehlt.", "Die Summe der Positionen fehlt."], rows.Select(r => FindingText.Plain(r)["".Length..]).Select(t => t[(t.IndexOf(": ", StringComparison.Ordinal) is var at and >= 0 ? at + 2 : 0)..]).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Two_things_that_are_wrong_with_a_value_that_is_there_stay_two()
        => Assert.Equal(2, ToDo(Document(("BT-84", "123")), Error("BR-DE-19", "Keine gültige IBAN.", "BT-84"), Error("CII-SR-470", "Nur eine Nummer.", "BT-84")).Count);

    [Fact]
    public void Amounts_come_in_the_order_they_are_calculated_in()
    {
        var rows = ToDo(Document(("BT-109", "1"), ("BT-110", "1"), ("BT-112", "1"), ("BT-115", "1"), ("BG-25[1]/BT-131", "1")),
            Error("A", "a", "BT-115"), Error("B", "b", "BT-112"), Error("C", "c", "BT-110"), Error("D", "d", "BG-25[1]/BT-131"), Error("E", "e", "BT-109"));

        Assert.Equal(["BG-25[1]/BT-131", "BT-109", "BT-110", "BT-112", "BT-115"], rows.Select(r => r.Location));
    }
}
