using System.Globalization;
using System.Text;

namespace InvoiceMesh.Tests.Core;

/// <summary>Writes small PDF files by hand: pages of text, pages that are pictures, and the loops and nests that no program would write.</summary>
internal static class TestPdf
{
    /// <summary>An invoice in a few lines, enough to be found by its text.</summary>
    public static readonly string[] Invoice =
    [
        "Birkental Elektro GmbH", "Rechnung", "Rechnungsnummer: RE-2026-0777", "Rechnungsdatum: 12.11.2026", "Pos Bezeichnung Menge Einzelpreis Gesamt", "1 Steckdose 2 10,00 20,00",
        "Nettobetrag 20,00", "zzgl. 19 % MwSt. 3,80", "Gesamtbetrag 23,80 EUR",
    ];

    /// <summary>A page that is nothing but a picture.</summary>
    public static readonly string[] Picture = [];

    /// <summary>A document of these pages. <paramref name="more"/> are further objects; the first of them has the number <see cref="FirstOf"/>.</summary>
    public static byte[] Document(IReadOnlyList<string[]> pages, string catalog = "", params (string Dictionary, byte[]? Stream)[] more)
    {
        List<(string, byte[]?)> objects =
        [
            ($"<</Type/Catalog/Pages 2 0 R{catalog}>>", null),
            ($"<</Type/Pages/Count {pages.Count}/Kids[{string.Join(' ', pages.Select((_, i) => $"{5 + (i * 2)} 0 R"))}]>>", null),
            ("<</Type/Font/Subtype/Type1/BaseFont/Helvetica/Encoding/WinAnsiEncoding>>", null),
            ("/Type/XObject/Subtype/Image/Width 8/Height 8/ColorSpace/DeviceGray/BitsPerComponent 8", Enumerable.Repeat((byte)200, 64).ToArray()),
        ];
        for (var i = 0; i < pages.Count; i++)
        {
            objects.Add(($"<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]/Resources<</Font<</F 3 0 R>>/XObject<</I 4 0 R>>>>/Contents {6 + (i * 2)} 0 R>>", null));
            objects.Add(("", Content(pages[i])));
        }

        return Build("", [.. objects, .. more]);
    }

    /// <summary>The number of the first further object of a document with so many pages.</summary>
    public static int FirstOf(int pages) => 5 + (pages * 2);

    /// <summary>The drawing of a page: its lines from the top down, or the picture over the whole page.</summary>
    public static byte[] Content(string[] lines) => Encoding.Latin1.GetBytes(lines.Length == 0
        ? "q 595 0 0 842 0 0 cm /I Do Q"
        : string.Concat(lines.Select((l, i) => string.Create(CultureInfo.InvariantCulture, $"BT /F 10 Tf 40 {800 - (i * 14)} Td ({l.Replace("(", "\\(", StringComparison.Ordinal).Replace(")", "\\)", StringComparison.Ordinal)}) Tj ET\n"))));

    /// <summary>A PDF of these objects, numbered from 1. One with a stream gives only the inside of its dictionary.</summary>
    public static byte[] Build(string trailer, params (string Dictionary, byte[]? Stream)[] objects)
    {
        using var file = new MemoryStream();
        void Write(string text) => file.Write(Encoding.Latin1.GetBytes(text));
        Write("%PDF-1.4\n");
        var places = new List<long>();
        foreach (var (dictionary, stream) in objects)
        {
            places.Add(file.Position);
            Write($"{places.Count} 0 obj\n");
            if (stream is null)
            {
                Write(dictionary);
            }
            else
            {
                Write($"<<{dictionary}/Length {stream.Length}>>\nstream\n");
                file.Write(stream);
                Write("\nendstream");
            }

            Write("\nendobj\n");
        }

        var table = file.Position;
        Write($"xref\n0 {places.Count + 1}\n0000000000 65535 f \n{string.Concat(places.Select(p => $"{p:D10} 00000 n \n"))}trailer\n<</Size {places.Count + 1}/Root 1 0 R{trailer}>>\nstartxref\n{table}\n%%EOF\n");
        return file.ToArray();
    }

    /// <summary>A PDF with an XML attached under the name the standard gives it.</summary>
    public static byte[] Hybrid(byte[] xml, string[] page, string name = "factur-x.xml")
        => Document([page], $"/Names<</EmbeddedFiles<</Names[({name}) {FirstOf(1)} 0 R]>>>>", ($"<</Type/Filespec/F({name})/EF<</F {FirstOf(1) + 1} 0 R>>>>", null), ("/Type/EmbeddedFile", xml));
}
