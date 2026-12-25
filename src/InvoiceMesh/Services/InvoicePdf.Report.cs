using System.Globalization;
using InvoiceMesh.Core.Validation;
using InvoiceMesh.UiKit;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;

namespace InvoiceMesh.Services;

/// <summary>The validation report: for whoever has to know exactly, so it names the rules.</summary>
public sealed partial class InvoicePdf
{
    public byte[] ValidationReport(InvoiceContext c)
    {
        var report = c.ValidationReport ?? new ValidationReport();
        var lost = c.XRechnungLosses.ToList();
        var missing = c.XRechnungProblems.ToList();
        var about = report.Findings.OrderByDescending(f => f.Severity).ToLookup(Core.Validation.ValidationReport.IsAboutInvoice);
        return Document.Create(doc => doc.Page(page =>
        {
            Setup(page);
            page.Header().Column(head =>
            {
                head.Item().Text("Prüfbericht").FontSize(18).SemiBold().FontColor(Accent);
                head.Item().Text($"{c.Doc.DisplayName} · {c.Doc.FileName}").FontColor(Muted);
                head.Item().PaddingTop(4).LineHorizontal(0.75f).LineColor(Line);
            });

            page.Content().PaddingTop(10).Column(col =>
            {
                col.Item().Row(row =>
                {
                    row.Spacing(16);
                    row.RelativeItem(3).Column(facts =>
                    {
                        Fact(facts, "Ergebnis", InvoiceService.ValidationLabel(report.Status));
                        Fact(facts, "Format", c.Format?.Summary);
                        Fact(facts, "Verarbeitung", Labels.Of(c.Doc.ProcessingStatus));
                        Fact(facts, "Geprüft am", c.Validation is null ? null : Fmt.Moment(c.Validation.CreateDate));
                    });
                    row.RelativeItem(2).Column(facts =>
                    {
                        Fact(facts, "Fehler", about[true].Count(f => f.Severity == Severity.Error).ToString(CultureInfo.InvariantCulture));
                        Fact(facts, "Warnungen", about[true].Count(f => f.Severity == Severity.Warning).ToString(CultureInfo.InvariantCulture));
                        Fact(facts, "Hinweise", report.Infos.ToString(CultureInfo.InvariantCulture));
                        Fact(facts, "XRechnung möglich", c.Validation?.XRechnungReady == true ? "ja" : "nein");
                    });
                });

                Heading(col, "Was geprüft wurde");
                foreach (var check in report.Checks)
                {
                    col.Item().PaddingTop(2).Row(row =>
                    {
                        row.ConstantItem(56, Unit.Millimetre).Text(Core.Validation.ValidationReport.ScopeLabel(check.Scope));
                        row.RelativeItem().Text(t =>
                        {
                            t.Span(check.Performed ? check.Title : "Nicht geprüft: " + check.Reason).FontColor(check.Performed ? Ink : Muted);
                            t.Span(check.Performed ? $" ({Ui.CountNoun(check.RuleCount, check.Scope == CheckScope.Structure ? "Schemas" : "Regeln")})" : "").FontColor(Muted);
                        });
                    });
                }

                Heading(col, "Befunde");
                Findings(col, [.. about[true]], "Keine Befunde.");
                if (about[false].Any())
                {
                    Heading(col, "Zieldaten");
                    Findings(col, [.. about[false]], "");
                }

                if (missing.Count > 0)
                {
                    Heading(col, "Was für eine XRechnung fehlt");
                    Findings(col, missing, "");
                }

                if (lost.Count > 0)
                {
                    Heading(col, "Was nicht in eine XRechnung passt");
                    Findings(col, lost, "");
                }

                if (report.Checks.Any(k => k.Performed && k.Rules is { Count: > 0 }))
                {
                    Heading(col, "Die Regeln im Einzelnen");
                    foreach (var check in report.Checks.Where(k => k.Performed && k.Rules is { Count: > 0 }))
                    {
                        col.Item().PaddingTop(3).Text(t =>
                        {
                            t.DefaultTextStyle(s => s.FontSize(8).FontColor(Muted));
                            t.Span(Core.Validation.ValidationReport.ScopeLabel(check.Scope) + ": ").SemiBold();
                            t.Span(RuleRanges.Text(check.Rules!));
                        });
                    }
                }

                col.Item().PaddingTop(12).Text("E-Rechnungen prüft InvoiceMesh mit dem XML-Schema und den veröffentlichten Regeln von EN 16931 und XRechnung. Das Prüfprotokoll des Validators der KoSIT ersetzt dieser Bericht nicht.")
                    .FontSize(8).FontColor(Muted);
            });

            Footer(page);
        })).WithMetadata(new DocumentMetadata { Title = $"Prüfbericht {c.Doc.DisplayName}", Creator = "InvoiceMesh", Producer = "InvoiceMesh" }).GeneratePdf();
    }

    private static void Heading(ColumnDescriptor col, string text) => col.Item().PaddingTop(12).EnsureSpace(40).Text(text).SemiBold().FontSize(11);

    private static void Findings(ColumnDescriptor col, IReadOnlyList<Finding> findings, string none)
    {
        if (findings.Count == 0)
        {
            col.Item().PaddingTop(2).Text(none).FontColor(Muted);
        }

        foreach (var f in findings)
        {
            col.Item().PaddingTop(3).Row(row =>
            {
                row.ConstantItem(18, Unit.Millimetre).Text(f.Severity switch { Severity.Error => "Fehler", Severity.Warning => "Warnung", _ => "Hinweis" })
                    .FontColor(f.Severity switch { Severity.Error => "#b3261e", Severity.Warning => "#8a5300", _ => Muted }).SemiBold();
                row.ConstantItem(38, Unit.Millimetre).PaddingRight(4).Text(f.RuleId).FontSize(8).FontColor(Muted);
                row.RelativeItem().Text(f.Message);
            });
        }
    }
}
