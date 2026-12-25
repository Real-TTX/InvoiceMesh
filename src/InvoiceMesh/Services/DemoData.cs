using System.Text;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using Microsoft.EntityFrameworkCore;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace InvoiceMesh.Services;

/// <summary>
/// Sample documents for trying InvoiceMesh out, into an empty installation only: an XRechnung in UBL, a ZUGFeRD / Factur-X PDF with its XML inside, a
/// Peppol credit note, a PDF with text only, a scan (an image, read by text recognition), an XRechnung whose sums do not add up, and a file that is no
/// invoice. They go through the same processing as an upload.
/// </summary>
public sealed class DemoData(ImDbContext db, InvoiceService invoices)
{
    public async Task<bool> IsEmptyAsync(CancellationToken ct = default) => !await db.Invoice.IgnoreQueryFilters().AnyAsync(ct);

    public async Task<bool> CreateAsync(CancellationToken ct = default)
    {
        if (!await IsEmptyAsync(ct))
        {
            return false;
        }

        var ubl = Resource("xrechnung-ubl.xml");
        var cii = Resource("facturx-en16931.xml");
        var credit = Resource("peppol-creditnote.xml");
        var paperDe = Encoding.UTF8.GetString(Resource("paper-de.txt"));
        var paperEn = Encoding.UTF8.GetString(Resource("paper-en.txt"));

        await invoices.AddAsync(ubl, "RE-2026-0815.xml", InvoiceSource.Demo, ct: ct);
        await invoices.AddAsync(Hybrid(cii), "facture_FA-2026-117.pdf", InvoiceSource.Demo, ct: ct);
        await invoices.AddAsync(credit, "CN-9001.xml", InvoiceSource.Demo, ct: ct);
        await invoices.AddAsync(TextPdf(paperDe), "Rechnung_2026-10477.pdf", InvoiceSource.Demo, ct: ct);
        await invoices.AddAsync(Scan(paperEn), "scan_brightside.png", InvoiceSource.Demo, ct: ct);

        // An XRechnung whose total is wrong: the validation must find it.
        var wrong = Encoding.UTF8.GetString(ubl).Replace("RE-2026-0815", "RE-2026-0816", StringComparison.Ordinal)
            .Replace("<cbc:TaxInclusiveAmount currencyID=\"EUR\">1243.50</cbc:TaxInclusiveAmount>", "<cbc:TaxInclusiveAmount currencyID=\"EUR\">1234.50</cbc:TaxInclusiveAmount>", StringComparison.Ordinal);
        await invoices.AddAsync(Encoding.UTF8.GetBytes(wrong), "RE-2026-0816.xml", InvoiceSource.Demo, ct: ct);

        // Not an invoice at all: the processing must say so in words.
        await invoices.AddAsync([0x50, 0x4B, 0x03, 0x04, 0x14, 0x00, 0x00, 0x00, 0x08, 0x00], "Notizen.docx", InvoiceSource.Demo, ct: ct);
        return true;
    }

    private static byte[] Resource(string name)
    {
        using var stream = typeof(DemoData).Assembly.GetManifestResourceStream("Demo." + name) ?? throw new InvalidOperationException($"The sample {name} is missing.");
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    /// <summary>A page of plain text, as a PDF with a text layer (like an invoice printed from a word processor).</summary>
    public static byte[] TextPdf(string text) => TextDocument(text).GeneratePdf();

    /// <summary>The same page as an image of 200 dpi: what a scanner gives.</summary>
    public static byte[] Scan(string text) => TextDocument(text).GenerateImages(new ImageGenerationSettings { RasterDpi = 200, ImageFormat = ImageFormat.Png }).First();

    private static Document TextDocument(string text) => Document.Create(doc => doc.Page(page =>
    {
        page.Size(PageSizes.A4);
        page.Margin(16, Unit.Millimetre);
        page.PageColor(Colors.White);
        page.DefaultTextStyle(x => x.FontSize(9.5f).FontFamily("DejaVu Sans Mono", Fonts.Courier).FontColor(Colors.Black));
        page.Content().Column(col =>
        {
            foreach (var line in text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
            {
                col.Item().Text(line.Length == 0 ? " " : line);
            }
        });
    }));

    /// <summary>A French invoice as a readable PDF, with the same invoice as CII inside (<c>factur-x.xml</c>), the way ZUGFeRD and Factur-X carry it. The page shows what the sample XML says.</summary>
    private static byte[] Hybrid(byte[] xml)
    {
        var pdf = Document.Create(doc => doc.Page(page =>
        {
            page.Size(PageSizes.A4);
            page.Margin(20, Unit.Millimetre);
            page.DefaultTextStyle(x => x.FontSize(10));
            page.Content().Column(col =>
            {
                col.Item().Text("Torréfaction Lumière SARL").FontSize(18).SemiBold().FontColor("#7a4a21");
                col.Item().Text("12 rue de la République · 69002 Lyon · France").FontColor(Colors.Grey.Darken1);
                col.Item().Text("SIRET 35362521900015 · N° TVA FR32123456789").FontColor(Colors.Grey.Darken1);
                col.Item().PaddingTop(28).Row(row =>
                {
                    row.RelativeItem().Column(c =>
                    {
                        c.Item().Text("Facturé à").FontSize(8).FontColor(Colors.Grey.Darken1);
                        c.Item().Text("Kaffeehaus Becker GmbH").SemiBold();
                        c.Item().Text("Hohe Straße 5");
                        c.Item().Text("50667 Köln, Allemagne");
                        c.Item().Text("N° TVA DE987654321");
                    });
                    row.ConstantItem(200).Column(c =>
                    {
                        c.Item().Text("Facture FA-2026-117").FontSize(14).SemiBold();
                        c.Item().Text("Date : 05/10/2026");
                        c.Item().Text("Échéance : 04/11/2026");
                        c.Item().Text("Livraison : 03/10/2026");
                        c.Item().Text("Bon de commande : BC-2026-55");
                    });
                });
                col.Item().PaddingTop(28).Table(table =>
                {
                    table.ColumnsDefinition(c =>
                    {
                        c.RelativeColumn();
                        c.ConstantColumn(60);
                        c.ConstantColumn(80);
                        c.ConstantColumn(60);
                        c.ConstantColumn(90);
                    });
                    Row(true, "Désignation", "Quantité", "Prix unitaire", "TVA", "Montant HT");
                    Row(false, "Café en grains 500 g (CAF-500)", "20", "8,50 €", "5,5 %", "170,00 €");
                    Row(false, "Moulin à café", "1", "45,00 €", "20 %", "45,00 €");

                    void Row(bool isHead, params string[] cells)
                    {
                        foreach (var (cell, i) in cells.Select((c, i) => (c, i)))
                        {
                            var box = table.Cell().BorderBottom(isHead ? 1 : 0.5f).BorderColor(isHead ? "#7a4a21" : Colors.Grey.Lighten2).PaddingVertical(5);
                            var text = (i == 0 ? box : box.AlignRight()).Text(cell);
                            if (isHead)
                            {
                                text.SemiBold();
                            }
                        }
                    }
                });
                col.Item().PaddingTop(12).AlignRight().Width(220).Column(c =>
                {
                    Sum("Total HT", "215,00 €");
                    Sum("TVA 5,5 % sur 170,00 €", "9,35 €");
                    Sum("TVA 20 % sur 45,00 €", "9,00 €");
                    Sum("Total TTC", "233,35 €", isTotal: true);

                    void Sum(string label, string amount, bool isTotal = false) => c.Item().PaddingTop(isTotal ? 6 : 2).Row(row =>
                    {
                        var left = row.RelativeItem().Text(label);
                        var right = row.ConstantItem(80).AlignRight().Text(amount);
                        if (isTotal)
                        {
                            left.SemiBold();
                            right.SemiBold();
                        }
                    });
                });
                col.Item().PaddingTop(28).Text("Paiement à 30 jours. IBAN FR76 3000 6000 0112 3456 7890 189");
                col.Item().PaddingTop(4).Text("Livraison selon bon de commande.");
            });
        })).GeneratePdf();

        var folder = Path.Combine(Path.GetTempPath(), "im-demo-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var source = Path.Combine(folder, "in.pdf");
            var xmlPath = Path.Combine(folder, "factur-x.xml");
            var target = Path.Combine(folder, "out.pdf");
            File.WriteAllBytes(source, pdf);
            File.WriteAllBytes(xmlPath, xml);
            DocumentOperation.LoadFile(source)
                .AddAttachment(new DocumentOperation.DocumentAttachment
                {
                    Key = "factur-x.xml",
                    FilePath = xmlPath,
                    AttachmentName = "factur-x.xml",
                    MimeType = "text/xml",
                    Description = "Factur-X Invoice",
                    Relationship = DocumentOperation.DocumentAttachmentRelationship.Alternative,
                })
                .Save(target);
            return File.ReadAllBytes(target);
        }
        finally
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (IOException)
            {
                // a temp folder that stays is no harm
            }
        }
    }
}
