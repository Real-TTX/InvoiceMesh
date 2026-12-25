using InvoiceMesh.Core.Semantics;

namespace InvoiceMesh.Services.Documents;

/// <summary>The sentences about an invoice that a reader gets, the same ones in the readable PDF and on the shared page.</summary>
public static class InvoiceWords
{
    /// <summary>What stands below the name of a line, one text per row.</summary>
    public static IEnumerable<string> LineDetails(SemanticItem line, string? currency)
    {
        if (line.Get("BT-154") is { } description)
        {
            yield return description;
        }

        if (line.Get("BT-127") is { } note)
        {
            yield return note;
        }

        var facts = Joined(
        [
            Labelled("Art.-Nr.", line.Get("BT-155")), Labelled("Ihre Art.-Nr.", line.Get("BT-156")), Labelled("Artikelkennung", line.Get("BT-157")), Labelled("Bestellposition", line.Get("BT-132")),
            Labelled("Zeitraum", Period(line.Get("BT-134"), line.Get("BT-135"))), Labelled("Ursprung", CodeNames.Of("BT-159", line.Get("BT-159")) ?? line.Get("BT-159")),
            Labelled("Objekt", line.Get("BT-128")), Labelled("Buchungsreferenz", line.Get("BT-133")),
            line.Get("BT-151") is { } category and not "S" ? CodeNames.Of("BT-151", category) ?? category : null,
            .. line.Items(SemanticCatalog.Attributes).Select(a => NamedValue(a.Get("BT-160"), a.Get("BT-161"))),
            Labelled("Klassifizierung", string.Join(", ", line.Items(SemanticCatalog.Classifications).Select(a => a.Get("BT-158")).Where(v => v is not null))),
        ]);
        if (facts is not null)
        {
            yield return facts;
        }

        // The net amount of the line has them in it already; that is what "darin" says.
        foreach (var a in line.Items(SemanticCatalog.LineAllowances))
        {
            yield return "darin " + Allowance("Nachlass", a, "BT-137", "BT-138", "BT-139", "BT-140", currency) + ": − " + Show("BT-136", a.Get("BT-136"), currency);
        }

        foreach (var a in line.Items(SemanticCatalog.LineCharges))
        {
            yield return "darin " + Allowance("Zuschlag", a, "BT-142", "BT-143", "BT-144", "BT-145", currency) + ": " + Show("BT-141", a.Get("BT-141"), currency);
        }
    }

    /// <summary>"Nachlass Treuerabatt (10 % von 200,00 €)".</summary>
    public static string Allowance(string kind, SemanticItem a, string basis, string percent, string reason, string code, string? currency)
    {
        var why = a.Get(reason) ?? CodeNames.Of(code, a.Get(code)) ?? a.Get(code);
        var rate = a.Get(percent) is null ? null : Show(percent, a.Get(percent), currency);
        var from = a.Get(basis) is null ? null : Show(basis, a.Get(basis), currency);
        var how = rate is null && from is null ? "" : rate is null ? $" (von {from})" : from is null ? $" ({rate})" : $" ({rate} von {from})";
        return $"{kind}{(why is null ? "" : " " + why)}{how}";
    }

    /// <summary>A value for reading; the spaces in an amount do not break, so that its sign stays with it.</summary>
    public static string Show(string id, string? value, string? currency)
    {
        var text = ValueText.Of(id, value, currency);
        return SemanticCatalog.Field(id)?.Type is SemanticType.Amount or SemanticType.UnitPrice or SemanticType.Quantity or SemanticType.Percent ? text.Replace(' ', '\u00a0') : text;
    }

    public static string? Labelled(string label, string? value, string sign = ":") => string.IsNullOrWhiteSpace(value) ? null : $"{label}{sign} {value}";

    public static string? Joined(params IEnumerable<string?> parts) => string.Join(" · ", parts.Where(p => !string.IsNullOrWhiteSpace(p))) is { Length: > 0 } text ? text : null;

    /// <summary>"Farbe: Blau", or the one of the two that is there.</summary>
    public static string? NamedValue(string? name, string? value) => name is null || value is null || name == value ? name ?? value : $"{name}: {value}";

    public static string? Period(string? from, string? to)
        => (from, to) switch
        {
            (null, null) => null,
            (_, null) => "ab " + Show("BT-73", from, null),
            (null, _) => "bis " + Show("BT-74", to, null),
            _ => $"{Show("BT-73", from, null)} – {Show("BT-74", to, null)}",
        };
}
