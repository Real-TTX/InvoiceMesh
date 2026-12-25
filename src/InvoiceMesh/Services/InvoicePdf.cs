using System.Globalization;
using InvoiceMesh.Core.Semantics;
using InvoiceMesh.Core.Validation;
using InvoiceMesh.Services.Documents;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace InvoiceMesh.Services;

/// <summary>
/// The PDFs InvoiceMesh draws itself (QuestPDF): the readable view of a document that has no PDF of its own (XML, an image), drawn from the semantic model
/// after the corrections, and the validation report. Both say plainly that they are made by InvoiceMesh and are not the original.
/// The view shows every value of the model a person can use; the ids of schemes and formats stay in the data.
/// </summary>
public sealed partial class InvoicePdf
{
    private const string Ink = "#1b2a3d";
    private const string Muted = "#5b6b7f";
    private const string Line = "#d9e2ec";
    private const string Soft = "#eef5fc";
    private const string Accent = "#1a73c8";

    /// <summary>Lato comes with QuestPDF, DejaVu has the other letters of Europe, Hebrew and Arabic, Micro Hei the Chinese, Japanese and Korean ones. A font that is not installed is passed over.</summary>
    private static readonly string[] Fonts = ["Lato", "DejaVu Sans", "WenQuanYi Micro Hei"];

    private static readonly string[] SellerAddress = ["BT-35", "BT-36", "BT-162", "BT-38", "BT-37", "BT-39", "BT-40"];
    private static readonly string[] BuyerAddress = ["BT-50", "BT-51", "BT-163", "BT-53", "BT-52", "BT-54", "BT-55"];
    private static readonly string[] AgentAddress = ["BT-64", "BT-65", "BT-164", "BT-67", "BT-66", "BT-68", "BT-69"];
    private static readonly string[] DeliveryAddress = ["BT-75", "BT-76", "BT-165", "BT-78", "BT-77", "BT-79", "BT-80"];

    /// <summary>What stands beside the buyer, in the order a person looks for it.</summary>
    private static readonly (string Id, string Label)[] References =
    [
        ("BT-10", "Käuferreferenz"), ("BT-13", "Bestellnummer"), ("BT-14", "Auftragsnummer"), ("BT-11", "Projekt"), ("BT-12", "Vertrag"), ("BT-17", "Vergabe oder Los"), ("BT-16", "Lieferschein"),
        ("BT-15", "Wareneingang"), ("BT-18", "Abgerechnetes Objekt"), ("BT-19", "Buchungsreferenz"),
    ];

    public byte[] Invoice(InvoiceContext c)
    {
        var d = c.Effective;
        var currency = d.Get("BT-5");
        var title = $"{TypeLabel(d.Get("BT-3"))} {d.Get("BT-1") ?? "ohne Nummer"}";
        var seller = d.Get("BT-27") ?? d.Get("BT-28") ?? "Verkäufer unbekannt";

        return Document.Create(doc => doc.Page(page =>
        {
            Setup(page);
            page.Header().Column(head =>
            {
                head.Item().ShowOnce().Element(e => FirstHead(e, d, seller));
                head.Item().SkipOnce().Row(row =>
                {
                    row.RelativeItem().Text(seller).FontSize(8.5f).FontColor(Muted);
                    row.RelativeItem().AlignRight().Text(title).FontSize(8.5f).FontColor(Muted);
                });
                head.Item().PaddingTop(4).LineHorizontal(0.75f).LineColor(Line);
            });

            page.Content().PaddingTop(10).Column(col =>
            {
                col.Item().Element(e => BuyerAndFacts(e, d, currency));
                Parties(col, d);
                col.Item().PaddingTop(12).Element(e => LineTable(e, d, currency));
                col.Item().PaddingTop(8).Element(e => Totals(e, d, currency));
                Payment(col, d, currency);
                Section(col, "Bemerkung", box => Paragraph(box, Show("BT-22", d.Get("BT-22"), currency)), d.Get("BT-22") is not null);
                Attachments(col, d);
                SellerDetails(col, d);
                col.Item().PaddingTop(14).Element(e => Hint(e, c, d));
            });

            Footer(page);
        })).WithMetadata(new DocumentMetadata { Title = title, Author = seller, Creator = "InvoiceMesh", Producer = "InvoiceMesh" }).GeneratePdf();
    }

    // -------------------------------------------------------------------------------------------------------- parts of the view

    private static void FirstHead(IContainer container, SemanticDocument d, string seller) => container.Row(row =>
    {
        row.RelativeItem().Column(col =>
        {
            col.Item().Text(seller).FontSize(14).SemiBold();
            if (d.Get("BT-28") is { } trading && trading != seller)
            {
                col.Item().Text(trading);
            }

            if (Address(d, SellerAddress) is { Count: > 0 } address)
            {
                col.Item().Text(string.Join(" · ", address)).FontSize(8.5f).FontColor(Muted);
            }

            Small(col, Joined(Labelled("USt-IdNr.", d.Get("BT-31")), Labelled("Steuernummer", d.Get("BT-32"))));
            Small(col, Joined(d.Get("BT-41"), Labelled("Tel.", d.Get("BT-42")), d.Get("BT-43")));
        });
        row.ConstantItem(72, Unit.Millimetre).Column(col =>
        {
            col.Item().AlignRight().Text(TypeLabel(d.Get("BT-3"))).FontSize(18).SemiBold().FontColor(Accent);
            col.Item().AlignRight().Text(d.Get("BT-1") ?? "ohne Nummer").FontSize(11);
        });
    });

    private static void BuyerAndFacts(IContainer container, SemanticDocument d, string? currency) => container.Row(row =>
    {
        row.Spacing(16);
        row.RelativeItem().Element(e => Party(e, "Rechnung an", d.Get("BT-44") ?? d.Get("BT-45") ?? "–", d.Get("BT-45"), Address(d, BuyerAddress),
        [
            Labelled("USt-IdNr.", d.Get("BT-48")), Labelled("Registernummer", d.Get("BT-47")), Labelled("Kennung", d.Get("BT-46")),
            Joined(d.Get("BT-56"), Labelled("Tel.", d.Get("BT-57")), d.Get("BT-58")), Labelled("Elektronische Adresse", d.Get("BT-49")),
        ]));
        row.RelativeItem().Column(facts =>
        {
            foreach (var id in new[] { "BT-2", "BT-9", "BT-72" })
            {
                Fact(facts, ValueText.ShortLabel(id), Show(id, d.Get(id), currency));
            }

            Fact(facts, "Leistungszeitraum", Period(d.Get("BT-73"), d.Get("BT-74")));
            Fact(facts, "Steuerdatum", Show("BT-7", d.Get("BT-7"), currency));
            Fact(facts, "USt entsteht mit", CodeNames.Of("BT-8", d.Get("BT-8")) ?? d.Get("BT-8"));
            foreach (var (id, label) in References)
            {
                Fact(facts, label, d.Get(id));
            }

            Fact(facts, "Frühere Rechnung", string.Join("\n", d.Items(SemanticCatalog.FurtherInvoices).Select(i => (Number: i.Get("BT-25"), Date: i.Get("BT-26"))).Prepend((Number: d.Get("BT-25"), Date: d.Get("BT-26")))
                .Where(i => i.Number is not null || i.Date is not null).Select(i => i.Date is null ? i.Number : $"{i.Number} vom {Show("BT-26", i.Date, null)}".Trim())));
        });
    });

    /// <summary>Who else has a part in the invoice: where it was delivered to, who gets the money, who owes the VAT for the seller.</summary>
    private static void Parties(ColumnDescriptor col, SemanticDocument d)
    {
        var parties = new List<Action<IContainer>>();
        var delivery = Address(d, DeliveryAddress);
        if (d.Get("BT-70") is not null || d.Get("BT-71") is not null || delivery.Count > 0)
        {
            parties.Add(e => Party(e, "Geliefert an", d.Get("BT-70"), null, delivery, [Labelled("Kennung", d.Get("BT-71"))]));
        }

        if (d.Get("BT-59") is not null)
        {
            parties.Add(e => Party(e, "Zahlung an", d.Get("BT-59"), null, [], [Labelled("Kennung", d.Get("BT-60")), Labelled("Registernummer", d.Get("BT-61"))]));
        }

        if (d.Get("BT-62") is not null || d.Get("BT-63") is not null)
        {
            parties.Add(e => Party(e, "Steuervertreter des Verkäufers", d.Get("BT-62"), null, Address(d, AgentAddress), [Labelled("USt-IdNr.", d.Get("BT-63"))]));
        }

        if (parties.Count == 0)
        {
            return;
        }

        col.Item().PaddingTop(10).Row(row =>
        {
            row.Spacing(16);
            foreach (var party in parties)
            {
                row.RelativeItem().Element(party);
            }
        });
    }

    private static void Party(IContainer container, string title, string? name, string? trading, IReadOnlyList<string> address, IEnumerable<string?> more) => container.Column(col =>
    {
        col.Item().Text(title).FontSize(8).FontColor(Muted);
        if (name is not null)
        {
            col.Item().Text(name).SemiBold();
        }

        if (trading is not null && trading != name)
        {
            col.Item().Text(trading);
        }

        foreach (var line in address)
        {
            col.Item().Text(line);
        }

        foreach (var line in more)
        {
            Small(col, line);
        }
    });

    /// <summary>The widths of number, name, quantity, price, VAT rate and net amount, for the head of the table and its rows.</summary>
    private static readonly float[] Widths = [1.1f, 6, 1.8f, 2, 1.1f, 2];

    private static void LineTable(IContainer container, SemanticDocument d, string? currency) => container.Table(table =>
    {
        table.ColumnsDefinition(cols => cols.RelativeColumn());
        table.Header(h => h.Cell().Background(Soft).PaddingVertical(4).PaddingHorizontal(3).Row(row =>
        {
            row.Spacing(6);
            var heads = new[] { "Pos.", "Bezeichnung", "Menge", "Einzelpreis", "USt", "Netto" };
            for (var i = 0; i < heads.Length; i++)
            {
                (i > 1 ? row.RelativeItem(Widths[i]).AlignRight() : row.RelativeItem(Widths[i])).Text(heads[i]).SemiBold().FontSize(8.5f);
            }
        }));

        var lines = d.Items(SemanticCatalog.Lines);
        if (lines.Count == 0)
        {
            table.Cell().Padding(6).Text("Keine Positionen erkannt.").FontColor(Muted).Italic();
        }

        for (var i = 0; i < lines.Count; i++)
        {
            LineRows(table, lines[i], (i + 1).ToString(CultureInfo.InvariantCulture), currency, 0);
        }
    });

    /// <summary>
    /// A line and, one step to the right, the lines below it (the Extension of XRechnung breaks a line down that way). Each is one cell, so that a page ends
    /// between two lines and not inside of one; only a line longer than a page is cut.
    /// </summary>
    private static void LineRows(TableDescriptor table, SemanticItem line, string number, string? currency, int depth)
    {
        string Of(string id) => Show(id, line.Get(id), currency);
        var ink = depth == 0 ? Ink : Muted;
        table.Cell().PreventPageBreak().BorderBottom(0.5f).BorderColor(Line).PaddingVertical(4).PaddingHorizontal(3).Column(cell =>
        {
            cell.Item().Row(row =>
            {
                row.Spacing(6);
                row.RelativeItem(Widths[0]).Text(line.Get("BT-126") ?? number).FontColor(ink);
                row.RelativeItem(Widths[1]).PaddingLeft(depth * 10).Text(line.Get("BT-153") ?? "–").FontColor(ink);
                row.RelativeItem(Widths[2]).AlignRight().Text($"{Of("BT-129")} {CodeNames.Unit(line.Get("BT-130"))}".Trim()).FontColor(ink);
                row.RelativeItem(Widths[3]).Column(price =>
                {
                    price.Item().AlignRight().Text(Of("BT-146")).FontColor(ink);
                    if (line.Decimal("BT-149") is { } basis and not 1)
                    {
                        price.Item().AlignRight().Text($"je {ValueText.Number(basis)} {CodeNames.Unit(line.Get("BT-150") ?? line.Get("BT-130"))}".Trim()).FontSize(8).FontColor(Muted);
                    }

                    if (line.Decimal("BT-147") is { } discount and not 0)
                    {
                        var gross = line.Get("BT-148") ?? SemanticDocument.Format((line.Decimal("BT-146") ?? 0) + discount);
                        price.Item().AlignRight().Text("statt " + Show("BT-148", gross, currency)).FontSize(8).FontColor(Muted);
                    }
                });
                row.RelativeItem(Widths[4]).AlignRight().Text(Of("BT-152")).FontColor(ink);
                row.RelativeItem(Widths[5]).AlignRight().Text(Of("BT-131")).FontColor(ink);
            });

            // The details have the width of the other columns, so that a line stays low.
            var details = LineDetails(line, currency).ToList();
            if (details.Count > 0)
            {
                cell.Item().Row(row =>
                {
                    row.Spacing(6);
                    row.RelativeItem(Widths[0]);
                    row.RelativeItem(Widths[1..].Sum()).PaddingLeft(depth * 10).Column(col =>
                    {
                        foreach (var text in details)
                        {
                            col.Item().Text(text).FontSize(8).FontColor(Muted);
                        }
                    });
                });
            }
        });

        var below = line.Items(SemanticCatalog.SubLines);
        for (var i = 0; i < below.Count; i++)
        {
            LineRows(table, below[i], $"{number}.{i + 1}", currency, depth + 1);
        }
    }

    /// <summary>What stands below the name of a line, one text per row.</summary>
    private static IEnumerable<string> LineDetails(SemanticItem line, string? currency)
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
            .. line.Items(SemanticCatalog.Attributes).Select(a => Joined2(a.Get("BT-160"), a.Get("BT-161"))),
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
    private static string Allowance(string kind, SemanticItem a, string basis, string percent, string reason, string code, string? currency)
    {
        var why = a.Get(reason) ?? CodeNames.Of(code, a.Get(code)) ?? a.Get(code);
        var rate = a.Get(percent) is null ? null : Show(percent, a.Get(percent), currency);
        var from = a.Get(basis) is null ? null : Show(basis, a.Get(basis), currency);
        var how = rate is null && from is null ? "" : rate is null ? $" (von {from})" : from is null ? $" ({rate})" : $" ({rate} von {from})";
        return $"{kind}{(why is null ? "" : " " + why)}{how}";
    }

    private static void Totals(IContainer container, SemanticDocument d, string? currency)
    {
        string Money(string id) => Show(id, d.Get(id), currency);
        container.AlignRight().Width(112, Unit.Millimetre).Column(totals =>
        {
            Total(totals, "Summe der Positionen", Money("BT-106"));

            // Each allowance with its reason; the sum of them only when there is more than one, or when nothing else says it.
            var allowances = d.Items(SemanticCatalog.Allowances);
            foreach (var a in allowances)
            {
                Total(totals, Allowance("Nachlass", a, "BT-93", "BT-94", "BT-97", "BT-98", currency), "− " + Show("BT-92", a.Get("BT-92"), currency), isSub: allowances.Count > 1);
            }

            if (d.Decimal("BT-107") is { } off && (allowances.Count > 1 || allowances.Count == 0 && off != 0))
            {
                Total(totals, "Summe der Nachlässe", "− " + Money("BT-107"));
            }

            var charges = d.Items(SemanticCatalog.Charges);
            foreach (var a in charges)
            {
                Total(totals, Allowance("Zuschlag", a, "BT-100", "BT-101", "BT-104", "BT-105", currency), Show("BT-99", a.Get("BT-99"), currency), isSub: charges.Count > 1);
            }

            if (d.Decimal("BT-108") is { } on && (charges.Count > 1 || charges.Count == 0 && on != 0))
            {
                Total(totals, "Summe der Zuschläge", Money("BT-108"));
            }

            Total(totals, "Netto", Money("BT-109"), isStrong: true);
            foreach (var v in d.Items(SemanticCatalog.VatBreakdown))
            {
                var category = v.Get("BT-118");
                var rate = category is null or "S" || v.Decimal("BT-119") is > 0 ? $"USt {Show("BT-119", v.Get("BT-119"), currency)}" : $"USt: {CodeNames.Of("BT-118", category) ?? category}";
                Total(totals, $"{rate} auf {Show("BT-116", v.Get("BT-116"), currency)}", Show("BT-117", v.Get("BT-117"), currency));
                if ((v.Get("BT-120") ?? v.Get("BT-121")) is { } reason)
                {
                    totals.Item().PaddingBottom(2).Text(reason).FontSize(8).FontColor(Muted);
                }
            }

            if (d.Get("BT-110") is not null && d.Items(SemanticCatalog.VatBreakdown).Count != 1)
            {
                Total(totals, "Summe Umsatzsteuer", Money("BT-110"));
            }

            Total(totals, "Brutto", Money("BT-112"), isStrong: true);
            Total(totals, "Bereits gezahlt", d.Decimal("BT-113") is null or 0 ? "" : "− " + Money("BT-113"));
            Total(totals, "Rundung", d.Decimal("BT-114") is null or 0 ? "" : Money("BT-114"));
            foreach (var p in d.Items(SemanticCatalog.ThirdPartyPayments))
            {
                Total(totals, Joined2(p.Get("BT-DEX-001"), p.Get("BT-DEX-003")) ?? "Zahlung für Dritte", Show("BT-DEX-002", p.Get("BT-DEX-002"), currency));
            }

            totals.Item().PaddingTop(2).BorderTop(0.75f).BorderColor(Accent);
            Total(totals, "Zahlbetrag", Money("BT-115"), isStrong: true);
            if (d.Get("BT-111") is not null)
            {
                Total(totals, "Umsatzsteuer in " + (d.Get("BT-6") ?? "der Steuerwährung"), Show("BT-111", d.Get("BT-111"), d.Get("BT-6")));
            }
            else if (d.Get("BT-6") is { } vatCurrency && vatCurrency != currency)
            {
                Total(totals, "Währung der Umsatzsteuer", vatCurrency);
            }
        });
    }

    private static void Payment(ColumnDescriptor col, SemanticDocument d, string? currency)
    {
        string[] ids = ["BT-20", "BT-81", "BT-82", "BT-83", "BT-84", "BT-85", "BT-86", "BT-87", "BT-88", "BT-89", "BT-90", "BT-91"];
        var accounts = d.Items(SemanticCatalog.FurtherAccounts);
        Section(col, "Zahlung", box =>
        {
            Fact(box, "Bedingungen", Show("BT-20", d.Get("BT-20"), currency));
            Fact(box, "Zahlungsart", Joined2(CodeNames.Of("BT-81", d.Get("BT-81")) ?? d.Get("BT-81"), d.Get("BT-82")));
            Fact(box, "Verwendungszweck", d.Get("BT-83"));
            Fact(box, accounts.Count > 0 ? "Konto 1" : "Konto", Account(d.Get));
            for (var i = 0; i < accounts.Count; i++)
            {
                var item = accounts[i];
                var way = item.Get("BT-81") is { } means && means != d.Get("BT-81") ? CodeNames.Of("BT-81", means) ?? means : null;
                Fact(box, $"Konto {i + 2}", Joined(way, Account(item.Get)));
            }

            Fact(box, "Mandatsreferenz", d.Get("BT-89"));
            Fact(box, "Gläubiger-ID", d.Get("BT-90"));
            Fact(box, "Belastetes Konto", Show("BT-91", d.Get("BT-91"), currency));
        }, ids.Any(id => d.Get(id) is not null) || accounts.Count > 0);
    }

    /// <summary>"DE02 1203 0000 0000 2020 51 · BIC BYLADEM1001 · Nordlicht IT GmbH", or the card.</summary>
    private static string? Account(Func<string, string?> get)
        => Joined(get("BT-84") is { } iban ? Show("BT-84", iban, null) : null, Labelled("BIC", get("BT-86"), ""), get("BT-85"), Labelled("Karte", get("BT-87"), ""), get("BT-88"));

    private static void Attachments(ColumnDescriptor col, SemanticDocument d)
    {
        var attachments = d.Items(SemanticCatalog.Attachments);
        Section(col, "Anhänge", box =>
        {
            foreach (var a in attachments)
            {
                var size = long.TryParse(a.Get(SemanticCatalog.AttachmentSize), NumberStyles.None, CultureInfo.InvariantCulture, out var bytes) ? Fmt.FileSize(bytes) : null;
                var texts = new[] { a.Get("BT-123"), a.Get("BT-125"), a.Get("BT-122"), size, a.Get("BT-124") }.Where(v => v is not null).Distinct().ToList();
                box.Item().Text(texts.FirstOrDefault() ?? "Anhang");
                Small(box, Joined(texts.Skip(1)));
            }

            if (attachments.Any(a => a.Get(SemanticCatalog.AttachmentSize) is not null))
            {
                box.Item().Text("Die Dateien stecken in der Originaldatei.").FontSize(8).FontColor(Muted);
            }
        }, attachments.Count > 0);
    }

    private static void SellerDetails(ColumnDescriptor col, SemanticDocument d)
    {
        var ids = d.Items(SemanticCatalog.FurtherSellerIds).Select(i => i.Get("BT-29")).Prepend(d.Get("BT-29")).Where(v => v is not null).ToList();
        Section(col, "Angaben des Verkäufers", box =>
        {
            Fact(box, "Rechtliches", d.Get("BT-33"));
            Fact(box, "Registernummer", d.Get("BT-30"));
            Fact(box, "Kennung", string.Join(", ", ids));
            Fact(box, "Elektronische Adresse", d.Get("BT-34"));
        }, ids.Count > 0 || d.Get("BT-33") is not null || d.Get("BT-30") is not null || d.Get("BT-34") is not null);
    }

    private static void Hint(IContainer container, InvoiceContext c, SemanticDocument d) => container.Text(text =>
    {
        text.DefaultTextStyle(s => s.FontSize(8).FontColor(Muted));
        text.Span($"Diese Ansicht hat InvoiceMesh aus „{c.Doc.FileName}“ erzeugt. Sie ist nicht das Original.");
        var uncertain = d.Uncertain().Count();
        if (uncertain > 0)
        {
            text.Span(uncertain == 1 ? " 1 Wert ist unsicher gelesen." : $" {uncertain} Werte sind unsicher gelesen.");
        }

        if (c.Validation is { } v)
        {
            text.Span($" Prüfung: {InvoiceService.ValidationLabel(v.Status)}.");
        }
    });

    // ------------------------------------------------------------------------------------------------------------ helpers

    private static void Setup(PageDescriptor page)
    {
        page.Size(PageSizes.A4);
        page.Margin(18, Unit.Millimetre);
        page.PageColor(Colors.White);
        page.DefaultTextStyle(x => x.FontFamily(Fonts).FontSize(9.5f).FontColor(Ink).LineHeight(1.3f));
    }

    private static void Footer(PageDescriptor page)
        => page.Footer().PaddingTop(6).AlignCenter().Text(t =>
        {
            t.DefaultTextStyle(s => s.FontSize(7.5f).FontColor(Muted));
            t.Span("Erzeugt von InvoiceMesh · Seite ");
            t.CurrentPageNumber();
            t.Span(" von ");
            t.TotalPages();
        });

    /// <summary>A titled box; it is not there when it would be empty.</summary>
    private static void Section(ColumnDescriptor col, string title, Action<ColumnDescriptor> content, bool isShown)
    {
        if (isShown)
        {
            col.Item().PaddingTop(12).BorderLeft(2).BorderColor(Accent).PaddingLeft(8).Column(box =>
            {
                box.Item().EnsureSpace(30).Text(title).SemiBold();
                content(box);
            });
        }
    }

    private static void Paragraph(ColumnDescriptor col, string text) => col.Item().Text(text);

    private static void Small(ColumnDescriptor col, string? text)
    {
        if (!string.IsNullOrWhiteSpace(text))
        {
            col.Item().Text(text).FontSize(8.5f).FontColor(Muted);
        }
    }

    private static void Fact(ColumnDescriptor col, string label, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        col.Item().Row(row =>
        {
            row.ConstantItem(36, Unit.Millimetre).Text(label).FontColor(Muted).FontSize(8.5f);
            row.RelativeItem().Text(value);
        });
    }

    /// <summary>A row of the totals; without an amount there is none.</summary>
    private static void Total(ColumnDescriptor col, string label, string value, bool isStrong = false, bool isSub = false)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        col.Item().PaddingVertical(1).Row(row =>
        {
            var l = row.RelativeItem().Text(label);
            var v = row.ConstantItem(32, Unit.Millimetre).AlignRight().Text(value);
            if (isStrong)
            {
                l.SemiBold();
                v.SemiBold();
            }
            else if (isSub)
            {
                l.FontColor(Muted);
                v.FontColor(Muted);
            }
        });
    }

    /// <summary>The lines of an address; the terms come as street, two additions, postcode, town, region, country.</summary>
    private static List<string> Address(SemanticDocument d, string[] ids)
    {
        string? V(int i) => d.Get(ids[i]);
        return
        [
            .. new[] { V(0), V(1), V(2), string.Join('\u00a0', new[] { V(3), V(4) }.Where(s => s is not null)), V(5), CodeNames.Of(ids[6], V(6)) ?? V(6) }
                .Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!),
        ];
    }

    /// <summary>A value for reading; the spaces in an amount do not break, so that its sign stays with it.</summary>
    private static string Show(string id, string? value, string? currency)
    {
        var text = ValueText.Of(id, value, currency);
        return SemanticCatalog.Field(id)?.Type is SemanticType.Amount or SemanticType.UnitPrice or SemanticType.Quantity or SemanticType.Percent ? text.Replace(' ', '\u00a0') : text;
    }

    private static string? Labelled(string label, string? value, string sign = ":") => string.IsNullOrWhiteSpace(value) ? null : $"{label}{sign} {value}";

    private static string? Joined(params IEnumerable<string?> parts) => string.Join(" · ", parts.Where(p => !string.IsNullOrWhiteSpace(p))) is { Length: > 0 } text ? text : null;

    /// <summary>"Farbe: Blau", or the one of the two that is there.</summary>
    private static string? Joined2(string? name, string? value) => name is null || value is null || name == value ? name ?? value : $"{name}: {value}";

    private static string? Period(string? from, string? to)
        => (from, to) switch
        {
            (null, null) => null,
            (_, null) => "ab " + Show("BT-73", from, null),
            (null, _) => "bis " + Show("BT-74", to, null),
            _ => $"{Show("BT-73", from, null)} – {Show("BT-74", to, null)}",
        };

    public static string TypeLabel(string? code) => code switch
    {
        "381" => "Gutschrift",
        "384" => "Korrekturrechnung",
        "326" => "Teilrechnung",
        "875" or "876" or "877" => "Abschlagsrechnung",
        "389" => "Eigenrechnung",
        _ => "Rechnung",
    };
}
