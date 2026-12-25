using InvoiceMesh.UiKit;

namespace InvoiceMesh.Pages;

/// <summary>What this is and which build: the version leads here from the foot of the menu.</summary>
public sealed class AboutModel : PageModelBase
{
    /// <summary>The parts of others, with their licences.</summary>
    public static readonly IReadOnlyList<(string Name, string Use)> Parts =
    [
        ("Tesseract", "Texterkennung · Apache 2.0"),
        ("Poppler", "Seiten eines PDF als Bild · GPL"),
        ("PdfPig", "Text aus PDF-Dateien · Apache 2.0"),
        ("QuestPDF", "Lesbare Ansichten als PDF · Community-Lizenz"),
        ("SMBLibrary", "Dateien auf dem NAS · LGPL 3.0"),
        ("MailKit", "Postfächer · MIT"),
        ("Npgsql", "Datenbank PostgreSQL · PostgreSQL-Lizenz"),
        ("QRCoder", "QR-Code der Zwei-Faktor-Anmeldung · MIT"),
    ];

    /// <summary>What kind of build this is; null for a release.</summary>
    public string? Channel => AppVersion.Current.StartsWith("nightly", StringComparison.Ordinal) ? "Entwicklungsstand" : AppVersion.Current.StartsWith("local", StringComparison.Ordinal) ? "selbst gebaut" : null;

    public void OnGet()
    {
        Head("Über InvoiceMesh");
        ViewData["Width"] = "narrow";
    }
}
