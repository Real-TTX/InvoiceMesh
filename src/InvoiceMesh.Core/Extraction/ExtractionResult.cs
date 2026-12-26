using InvoiceMesh.Core.Formats;
using InvoiceMesh.Core.Semantics;

namespace InvoiceMesh.Core.Extraction;

/// <summary>How the data of an invoice were obtained.</summary>
public enum ExtractionMethod
{
    None,

    /// <summary>A structured XML file (UBL, CII).</summary>
    Xml,

    /// <summary>The XML inside a hybrid PDF (ZUGFeRD, Factur-X).</summary>
    EmbeddedXml,

    /// <summary>The text layer of a PDF without structured data.</summary>
    PdfText,

    /// <summary>Text recognition of a scan or an image.</summary>
    Ocr,
}

public enum MessageSeverity
{
    Info,
    Warning,
    Error,
}

/// <summary>A remark of the reader: what it could not read, what it chose, what it guessed.</summary>
/// <param name="Detail">What the library or the program said (English, technical): for the history of the document, never beside the text.</param>
/// <param name="Key">The value it is about ("BT-2", "BG-25[1]/BT-131"): the message is settled as soon as a person corrects that value or deletes its line. Null for one about the whole file.</param>
public sealed record ExtractionMessage(MessageSeverity Severity, string Code, string Text, string? Detail = null, string? Key = null);

/// <summary>
/// A raw field of the source, as it is: an XML path (<c>/Invoice/cac:InvoiceLine[2]/cbc:ID</c>) or a label found in the text (<c>text:Rechnungsnummer</c>).
/// Mappings can use these besides the business terms, for what the standard does not name.
/// </summary>
public sealed record SourceField(string Path, string Value, Confidence Confidence = Confidence.High)
{
    /// <summary>The path without the indexes of repeated elements, the form a mapping refers to ("/Invoice/cac:InvoiceLine/cbc:ID").</summary>
    public string Pattern => StripIndexes(Path);

    public static string StripIndexes(string path)
    {
        if (!path.Contains('['))
        {
            return path;
        }

        var sb = new System.Text.StringBuilder(path.Length);
        var depth = 0;
        foreach (var c in path)
        {
            if (c == '[')
            {
                depth++;
            }
            else if (c == ']')
            {
                depth--;
            }
            else if (depth == 0)
            {
                sb.Append(c);
            }
        }

        return sb.ToString();
    }
}

/// <summary>
/// Where a line of <see cref="ExtractionResult.Text"/> stands in the original: its number (as the values name it, "Text Zeile 12"), the page (from 1) and the box around it
/// as shares of the page (0 to 1, from the top left), so that a page can mark the place whatever size it shows the original in.
/// </summary>
public sealed record TextLineBox(int Line, int Page, double X, double Y, double Width, double Height)
{
    /// <summary>A box in the coordinates of a page of the given size, with the shares rounded to a tenth of a per mille.</summary>
    public static TextLineBox Of(int line, int page, double left, double top, double width, double height, double pageWidth, double pageHeight)
    {
        static double Share(double value, double of) => of <= 0 ? 0 : Math.Round(Math.Clamp(value / of, 0, 1), 4);
        return new TextLineBox(line, page, Share(left, pageWidth), Share(top, pageHeight), Share(width, pageWidth), Share(height, pageHeight));
    }
}

/// <summary>Everything a reader got out of a file. The original file is never part of it: it stays as it came, elsewhere.</summary>
public sealed class ExtractionResult
{
    public required DetectedFormat Format { get; init; }

    public ExtractionMethod Method { get; init; }

    public List<SourceField> SourceFields { get; init; } = [];

    public SemanticDocument Semantic { get; init; } = new();

    /// <summary>The text of a PDF or the recognised text of a scan (null for XML).</summary>
    public string? Text { get; init; }

    /// <summary>Where the lines of <see cref="Text"/> stand on the pages (empty for XML).</summary>
    public IReadOnlyList<TextLineBox> Layout { get; init; } = [];

    /// <summary>The mean confidence of the text recognition, 0 to 100.</summary>
    public double? OcrConfidence { get; init; }

    /// <summary>The engine that recognised the text ("Tesseract 5.3, deu+eng").</summary>
    public string? OcrEngine { get; init; }

    /// <summary>The XML inside a hybrid PDF, kept so that it can be stored next to the original.</summary>
    public byte[]? EmbeddedXml { get; init; }

    public List<ExtractionMessage> Messages { get; init; } = [];

    /// <summary>Nothing was read yet: the document needs the text recognition, and the reader was asked to leave that to another (see <see cref="InvoiceReader.ReadAsync"/>).</summary>
    public bool NeedsRecognition { get; init; }

    public bool HasErrors => Messages.Any(m => m.Severity == MessageSeverity.Error);
}
