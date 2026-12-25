using System.Text.RegularExpressions;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace InvoiceMesh.Tests.Core;

/// <summary>
/// Draws an invoice of the corpus as a page like those that programs print: a proportional font, text at the left edge of its column, numbers at the right edge, a gap for an empty line.
/// Reading it back tests the way from the words of a PDF to lines and columns as well. The font comes with QuestPDF, so the page is the same on every machine.
/// </summary>
internal static partial class PaperPdf
{
    /// <summary>The width of a character of the text form on the page.</summary>
    private const float Unit = 5f;

    private const float Right = 740f;

    public static byte[] Of(string text)
    {
        QuestPDF.Settings.License = LicenseType.Community;
        return Document.Create(doc => doc.Page(page =>
        {
            page.Size(800, 842);
            page.Margin(24);
            page.DefaultTextStyle(x => x.FontSize(8.5f).FontFamily(Fonts.Lato));
            page.Content().Column(col =>
            {
                foreach (var line in text.Split('\n'))
                {
                    if (line.Trim().Length == 0)
                    {
                        col.Item().Height(10);
                        continue;
                    }

                    col.Item().Row(row => Draw(row, [.. CellRegex().Matches(line).Cast<Match>()]));
                }
            });
        })).GeneratePdf();
    }

    private static void Draw(RowDescriptor row, List<Match> cells)
    {
        var at = 0f;
        for (var i = 0; i < cells.Count; i++)
        {
            var isNumber = i > 0 && NumberRegex().IsMatch(cells[i].Value);
            var from = isNumber ? at : cells[i].Index * Unit;
            var to = isNumber ? (cells[i].Index + cells[i].Length) * Unit
                : i + 1 < cells.Count ? cells[i + 1].Index * Unit - (char.IsDigit(cells[i + 1].Value[0]) ? 0 : 2) : Right;
            if (from > at)
            {
                row.ConstantItem(from - at);
            }

            var value = cells[i].Value;
            row.ConstantItem(Math.Max(to - Math.Max(from, at), 4)).Text(t =>
            {
                if (isNumber)
                {
                    t.AlignRight();
                }

                t.Span(value);
            });
            at = Math.Max(to, at);
        }
    }

    [GeneratedRegex(@"\S+(?: \S+)*")]
    private static partial Regex CellRegex();

    [GeneratedRegex(@"^[-+]?(?:€|£|\$|EUR|Fr\.)?\s*[-−]?[\d.,' ]+[–-]?\s*(?:€|%|Kč|zł|kr|EUR)?$")]
    private static partial Regex NumberRegex();
}
