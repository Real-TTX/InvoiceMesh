using System.Globalization;
using System.Xml;
using InvoiceMesh.Core.Formats;
using InvoiceMesh.Core.Semantics;
using InvoiceMesh.Core.Xml;

namespace InvoiceMesh.Core.Extraction;

/// <summary>One recognised page: its lines, how sure the recognition was of each word (0 to 100), and how the page was straightened before (null when it lay straight).</summary>
public sealed record OcrPage(int Number, IReadOnlyList<PageLine> Lines, IReadOnlyList<double> Confidences, PageCorrection? Correction = null);

/// <summary>What text recognition made of the pages of a scan or an image.</summary>
/// <param name="PageCount">How many pages the file has.</param>
/// <param name="Unread">The pages that were to be read and were not, because the time ran out or the page could not be drawn.</param>
public sealed record OcrResult(string Engine, int PageCount, IReadOnlyList<OcrPage> Pages, IReadOnlyList<int> Unread)
{
    public double? MeanConfidence => Pages.SelectMany(p => p.Confidences).DefaultIfEmpty(double.NaN).Average() is var mean && double.IsNaN(mean) ? null : Math.Round(mean, 1);
}

/// <summary>The text recognition of the installation (Tesseract in the container). Not part of the core: it runs a program.</summary>
public interface IOcrEngine
{
    /// <summary>False when the program is not installed: scans are then reported as not readable instead of failing.</summary>
    bool IsAvailable { get; }

    /// <summary>Recognises the given pages of a PDF, or, with null, the first and last pages of whatever the file is.</summary>
    /// <exception cref="UnreadableFileException">Nothing could be read; the message says why.</exception>
    Task<OcrResult> RecognizeAsync(byte[] bytes, FileKind kind, IReadOnlyList<int>? pages, CancellationToken ct);
}

/// <summary>
/// The first step of processing a file: what is it, and what is in it. The order is fixed: structured data first (an XML file, the XML inside a hybrid PDF),
/// then the text layer of a PDF, then text recognition of a scan or an image. The file name is only used to say things in words, never to decide.
/// </summary>
public sealed class InvoiceReader(SpecificationRegistry registry, IOcrEngine? ocr = null)
{
    /// <summary>How many scanned pages are recognised, from the front and from the end: each takes some seconds, and what an invoice says stands on its first and last pages.</summary>
    public const int FirstScans = 30;

    public const int LastScans = 10;

    /// <summary>
    /// How many entries of a list are taken over (the lines of the invoice, for instance). For every one of them the data, their origin and the findings are kept: beyond this a single
    /// document takes more memory than the application has.
    /// </summary>
    public const int MaxItems = 3000;

    /// <summary>The code of the messages of the schema check, and of the one that says it passed.</summary>
    public const string Xsd = "XSD";

    public const string XsdValid = "XSD-VALID";

    /// <summary>The code of the message about an XML that is something else than an invoice.</summary>
    public const string XmlIsNoInvoice = "XML-NOT-INVOICE";

    /// <summary>Reads a file. With <paramref name="recognize"/> false a scan is not recognised, which takes minutes, but only reported (<see cref="ExtractionResult.NeedsRecognition"/>).</summary>
    public async Task<ExtractionResult> ReadAsync(byte[] bytes, string fileName, CancellationToken ct = default, bool recognize = true)
    {
        var evidence = new List<string>();
        var messages = new List<ExtractionMessage>();
        var kind = Sniff(bytes, out var mediaType, out var imageFormat);
        var format = new DetectedFormat { Kind = kind, MediaType = mediaType, ImageFormat = imageFormat, Evidence = evidence };
        evidence.Add(kind switch
        {
            FileKind.Pdf => "Der Kopf der Datei ist %PDF → PDF.",
            FileKind.Image => $"Die Datei beginnt mit der Signatur von {imageFormat} → Bild.",
            FileKind.Xml => "Die Datei beginnt mit „<“ → XML.",
            _ => "Der Inhalt passt zu keinem unterstützten Format (PDF, PNG, JPEG, TIFF, XML).",
        });

        var extension = Path.GetExtension(fileName).TrimStart('.').ToLowerInvariant();
        if (extension.Length > 0 && !ExtensionFits(kind, extension))
        {
            evidence.Add($"Hinweis: Die Endung „.{extension}“ passt nicht zum Inhalt. Entschieden hat der Inhalt.");
        }

        switch (kind)
        {
            case FileKind.Xml:
                return ReadXml(bytes, format, evidence, messages, insidePdf: false, ExtractionMethod.Xml);

            case FileKind.Pdf:
                return await ReadPdfAsync(bytes, format, evidence, messages, recognize, ct);

            case FileKind.Image:
                return recognize ? await ReadScanAsync(bytes, format, evidence, messages, null, ct) : Deferred(format);

            default:
                messages.Add(new ExtractionMessage(MessageSeverity.Error, "FORMAT-UNSUPPORTED",
                    "Dieses Dateiformat wird nicht unterstützt. Unterstützt werden PDF, PNG, JPEG, TIFF und XML (UBL, CII)."));
                return new ExtractionResult { Format = format, Method = ExtractionMethod.None, Messages = messages };
        }
    }

    public static FileKind Sniff(ReadOnlySpan<byte> b, out string mediaType, out string? imageFormat)
    {
        imageFormat = null;
        // Some programs write a few bytes before the head of a PDF (a byte order mark, a mail header); every viewer looks for it in the first 1024.
        if (b[..Math.Min(b.Length, 1024)].IndexOf("%PDF-"u8) is var head && (head == 0 || (head > 0 && !XmlNames.LooksLikeXml(b) && !IsImage(b))))
        {
            mediaType = "application/pdf";
            return FileKind.Pdf;
        }

        if (b.Length >= 8 && b[0] == 0x89 && b[1] == 'P' && b[2] == 'N' && b[3] == 'G')
        {
            mediaType = "image/png";
            imageFormat = "PNG";
            return FileKind.Image;
        }

        if (b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF)
        {
            mediaType = "image/jpeg";
            imageFormat = "JPEG";
            return FileKind.Image;
        }

        if (b.Length >= 4 && ((b[0] == 'I' && b[1] == 'I' && b[2] == 42 && b[3] == 0) || (b[0] == 'M' && b[1] == 'M' && b[2] == 0 && b[3] == 42)))
        {
            mediaType = "image/tiff";
            imageFormat = "TIFF";
            return FileKind.Image;
        }

        if (XmlNames.LooksLikeXml(b))
        {
            mediaType = "application/xml";
            return FileKind.Xml;
        }

        mediaType = "application/octet-stream";
        return FileKind.Unknown;
    }

    private static bool IsImage(ReadOnlySpan<byte> b) => b.StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G']) || b.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]) || b.StartsWith("II*\0"u8) || b.StartsWith("MM\0*"u8);

    private static bool ExtensionFits(FileKind kind, string extension) => kind switch
    {
        FileKind.Pdf => extension == "pdf",
        FileKind.Image => extension is "png" or "jpg" or "jpeg" or "tif" or "tiff",
        FileKind.Xml => extension is "xml" or "ubl" or "cii",
        _ => false,
    };

    private ExtractionResult ReadXml(byte[] bytes, DetectedFormat format, List<string> evidence, List<ExtractionMessage> messages, bool insidePdf, ExtractionMethod method, string? text = null, IReadOnlyList<TextLineBox>? layout = null)
    {
        System.Xml.Linq.XDocument xml;
        try
        {
            xml = XmlNames.Load(bytes);
        }
        catch (XmlException ex)
        {
            messages.Add(new ExtractionMessage(MessageSeverity.Error, "XML-MALFORMED", XmlNames.Explain(ex), ex.Message));
            return new ExtractionResult { Format = format, Method = ExtractionMethod.None, Messages = messages, Text = text };
        }

        var root = xml.Root!;
        var classification = XmlInvoiceReader.Classify(root);
        var described = XmlInvoiceReader.Describe(classification, registry, format, evidence, insidePdf);
        var raw = XmlInvoiceReader.Flatten(root);
        if (raw.Count >= XmlInvoiceReader.MaxRawFields)
        {
            messages.Add(new ExtractionMessage(MessageSeverity.Warning, "RAW-LIMIT", $"Das XML hat sehr viele Felder. Für eigene Felder stehen nur die ersten {XmlInvoiceReader.MaxRawFields} bereit."));
        }

        var semantic = XmlInvoiceReader.ReadSemantic(root, classification.Syntax, messages, out _);
        LimitItems(semantic, messages);
        CheckStructure(bytes, classification.Syntax, root.Name.NamespaceName, described, messages);
        switch (classification.Syntax)
        {
            case InvoiceSyntax.OtherXml:
                messages.Add(new ExtractionMessage(MessageSeverity.Error, XmlIsNoInvoice,
                    $"Diese XML-Datei („{root.Name.LocalName}“) ist keine Rechnung in UBL oder CII."));
                break;
            case InvoiceSyntax.CiiZugferdV1:
                messages.Add(new ExtractionMessage(MessageSeverity.Warning, "ZUGFERD-V1", insidePdf
                    ? "ZUGFeRD 1.0 ist veraltet. Die Angaben sind aus den Seiten des PDFs gelesen, nicht aus dem XML: prüfe sie."
                    : "ZUGFeRD 1.0 ist veraltet. Die Werte lassen sich nur als eigene Felder übernehmen."));
                break;
        }

        if (described.Note is not null)
        {
            messages.Add(new ExtractionMessage(MessageSeverity.Info, "PROFILE-NOTE", $"{described.Standard} {described.Profile}: {described.Note}."));
        }

        return new ExtractionResult
        {
            Format = described,
            Method = method,
            SourceFields = raw,
            Semantic = semantic,
            Messages = messages,
            Text = text,
            Layout = layout ?? [],
            EmbeddedXml = insidePdf ? bytes : null,
        };
    }

    /// <summary>
    /// The check of the structure against the official XML schema. A violation is an error where the specification requires that schema (EN 16931,
    /// XRechnung, Peppol on UBL 2.1 or CII D16B); for an Extended profile or another UBL version, which may go beyond it, it is a warning.
    /// </summary>
    internal static void CheckStructure(byte[] bytes, InvoiceSyntax syntax, string rootNamespace, DetectedFormat format, List<ExtractionMessage> messages)
    {
        var check = XmlSchemas.Check(bytes, syntax, rootNamespace);
        if (check is null)
        {
            return;
        }

        if (check.Total == 0)
        {
            messages.Add(new ExtractionMessage(MessageSeverity.Info, XsdValid, $"Die Struktur entspricht dem XML-Schema {check.Schema}."));
            return;
        }

        var extended = format.Profile?.Contains("Extended", StringComparison.OrdinalIgnoreCase) == true;
        var otherUbl = syntax == InvoiceSyntax.Ubl && format.SyntaxVersion is { } version && !version.Contains("2.1", StringComparison.Ordinal);
        var strict = format.Rules != RuleSets.None && !extended && !otherUbl;
        var severity = strict ? MessageSeverity.Error : MessageSeverity.Warning;
        foreach (var v in check.Violations)
        {
            messages.Add(new ExtractionMessage(severity, Xsd, $"Verstößt gegen das XML-Schema {check.Schema} (Zeile {v.Line}, Spalte {v.Column}): {v.Message}"));
        }

        if (check.Total > check.Violations.Count)
        {
            messages.Add(new ExtractionMessage(severity, Xsd, $"… und {check.Total - check.Violations.Count} weitere Verstöße gegen das XML-Schema {check.Schema}."));
        }

        if (!strict)
        {
            messages.Add(new ExtractionMessage(MessageSeverity.Info, Xsd,
                $"{format.Standard} {format.Profile} darf über das Schema {check.Schema} hinausgehen: Abweichungen sind deshalb Warnungen, keine Fehler."));
        }
    }

    /// <summary>Cuts lists that are too long. That is an error of the document, not a remark: its sums no longer fit what was taken over.</summary>
    private static void LimitItems(SemanticDocument semantic, List<ExtractionMessage> messages)
    {
        foreach (var (group, items) in semantic.Groups.Where(g => g.Value.Count > MaxItems))
        {
            var german = CultureInfo.GetCultureInfo("de-DE");
            messages.Add(new ExtractionMessage(MessageSeverity.Error, "ITEM-LIMIT",
                string.Create(german, $"Übernommen sind nur die ersten {MaxItems:N0} von {items.Count:N0} {(group == SemanticCatalog.Lines ? "Positionen" : "Einträgen")}. Die übrigen stehen nur im Original.")));
            items.RemoveRange(MaxItems, items.Count - MaxItems);
        }
    }

    private static ExtractionResult Deferred(DetectedFormat format) => new() { Format = format, Method = ExtractionMethod.None, NeedsRecognition = true };

    private async Task<ExtractionResult> ReadPdfAsync(byte[] bytes, DetectedFormat format, List<string> evidence, List<ExtractionMessage> messages, bool recognize, CancellationToken ct)
    {
        PdfContent pdf;
        try
        {
            var head = bytes.AsSpan(0, Math.Min(bytes.Length, 1024)).IndexOf("%PDF-"u8);
            if (head > 0)
            {
                bytes = bytes[head..]; // the places inside the file count from its head
            }

            pdf = PdfContent.Read(bytes);
        }
        catch (UnreadableFileException ex)
        {
            if (!ex.IsDamaged || ocr is not { IsAvailable: true })
            {
                messages.Add(new ExtractionMessage(MessageSeverity.Error, "PDF-BROKEN", ex.Message, ex.Detail));
                return new ExtractionResult { Format = format, Method = ExtractionMethod.None, Messages = messages };
            }

            // The program that draws the pages for the text recognition repairs what it can: a last try before giving up.
            return recognize ? await ReadScanAsync(bytes, format, evidence, messages, ex, ct) : Deferred(format);
        }

        format = format with { PageCount = pdf.PageCount, HasTextLayer = pdf.HasTextLayer };
        evidence.Add($"{pdf.PageCount} Seite(n), {(pdf.HasTextLayer ? "mit Textebene" : "ohne nennenswerte Textebene (Scan)")}.");

        // Structured data inside come first: the attachment with a known name, else any XML attachment that is an invoice.
        var candidates = pdf.Attachments
            .OrderBy(a => Array.FindIndex(PdfContent.InvoiceAttachmentNames, n => string.Equals(n, a.Name, StringComparison.OrdinalIgnoreCase)) is var i && i >= 0 ? i : 99)
            .Where(a => XmlNames.LooksLikeXml(a.Bytes))
            .ToList();
        if (pdf.Attachments.Count > 0)
        {
            evidence.Add($"Anhänge im PDF: {string.Join(", ", pdf.Attachments.Take(20).Select(a => a.Name))}{(pdf.Attachments.Count > 20 ? " …" : "")}.");
        }

        foreach (var (name, xmlBytes) in candidates)
        {
            InvoiceSyntax syntax;
            try
            {
                syntax = XmlInvoiceReader.Classify(XmlNames.Load(xmlBytes).Root!).Syntax;
            }
            catch (XmlException ex)
            {
                messages.Add(new ExtractionMessage(MessageSeverity.Warning, "PDF-XML-MALFORMED", $"Das XML „{name}“ im PDF ist beschädigt und wurde übergangen.", ex.Message));
                continue;
            }

            if (syntax is InvoiceSyntax.OtherXml)
            {
                continue;
            }

            evidence.Add($"Der Anhang „{name}“ ist eine strukturierte Rechnung → hybride Rechnung.");
            var hybrid = format with { IsHybrid = true, EmbeddedFileName = name };
            if (syntax is InvoiceSyntax.CiiZugferdV1)
            {
                return await ReadOldHybridAsync(bytes, pdf, xmlBytes, hybrid, evidence, messages, recognize, ct);
            }

            evidence.Add("Die Daten werden aus dem XML gelesen.");
            var result = ReadXml(xmlBytes, hybrid, evidence, messages, insidePdf: true, ExtractionMethod.EmbeddedXml, pdf.Text, pdf.Layout);
            if (pdf.Pages.Count == pdf.PageCount && !pdf.Pages.Any(p => p.IsScan))
            {
                result.Messages.AddRange(HybridCheck.Compare(result.Semantic, pdf.Text));
            }

            return result;
        }

        return await ReadPagesAsync(bytes, pdf, format, evidence, messages, recognize, ct);
    }

    /// <summary>
    /// A hybrid invoice of ZUGFeRD 1.0 (2014): its XML has another vocabulary than the one the semantic model is read from. The pages say the same, so the data come from there; the fields
    /// of the XML stay as raw data.
    /// </summary>
    private async Task<ExtractionResult> ReadOldHybridAsync(byte[] bytes, PdfContent pdf, byte[] xmlBytes, DetectedFormat format, List<string> evidence, List<ExtractionMessage> messages, bool recognize, CancellationToken ct)
    {
        var fromPages = await ReadPagesAsync(bytes, pdf, format, evidence, messages, recognize, ct);
        if (fromPages.NeedsRecognition)
        {
            return fromPages;
        }

        var fromXml = ReadXml(xmlBytes, fromPages.Format, evidence, messages, insidePdf: true, ExtractionMethod.EmbeddedXml);
        return new ExtractionResult
        {
            Format = fromXml.Format,
            Method = fromPages.Method == ExtractionMethod.None ? ExtractionMethod.EmbeddedXml : fromPages.Method,
            SourceFields = [.. fromXml.SourceFields, .. fromPages.SourceFields],
            Semantic = fromPages.Semantic,
            Text = fromPages.Text,
            Layout = fromPages.Layout,
            OcrConfidence = fromPages.OcrConfidence,
            OcrEngine = fromPages.OcrEngine,
            EmbeddedXml = xmlBytes,
            Messages = messages,
        };
    }

    /// <summary>Reads the pages of a PDF without structured data: the text where there is text, the text recognition for the pages that are pictures.</summary>
    private async Task<ExtractionResult> ReadPagesAsync(byte[] bytes, PdfContent pdf, DetectedFormat format, List<string> evidence, List<ExtractionMessage> messages, bool recognize, CancellationToken ct)
    {
        var scans = pdf.Pages.Where(p => p.IsScan).Select(p => p.Number).ToList();
        if (scans.Count > 0 && !recognize)
        {
            return Deferred(format);
        }

        var skipped = Enumerable.Range(1, pdf.PageCount).Except(pdf.Pages.Select(p => p.Number)).ToHashSet();
        OcrResult? recognized = null;
        if (scans.Count > 0)
        {
            evidence.Add(pdf.HasTextLayer
                ? $"{PageChoice.Name(scans)}: ein Bild ohne Text → Texterkennung (OCR)."
                : "Keine strukturierten Daten und kaum Text → Texterkennung (OCR).");
            var chosen = PageChoice.Of(scans, FirstScans, LastScans);
            skipped.UnionWith(scans.Except(chosen));
            var failure = ocr is { IsAvailable: true } ? null : Unavailable;
            if (failure is null)
            {
                try
                {
                    recognized = await ocr!.RecognizeAsync(bytes, FileKind.Pdf, chosen, ct);
                    skipped.UnionWith(recognized.Unread);
                }
                catch (UnreadableFileException ex)
                {
                    failure = new ExtractionMessage(MessageSeverity.Error, "OCR-FAILED", ex.Message, ex.Detail);
                }
            }

            if (failure is not null)
            {
                if (!pdf.HasTextLayer)
                {
                    messages.Add(failure);
                    return new ExtractionResult { Format = format, Method = ExtractionMethod.None, Messages = messages };
                }

                // The pages with text are worth something without the pictures between them.
                messages.Add(failure with { Severity = MessageSeverity.Warning, Text = $"{PageChoice.Name(chosen)} {(chosen.Count == 1 ? "ist ein Bild und wurde" : "sind Bilder und wurden")} nicht gelesen. {failure.Text}" });
            }
        }

        var pictures = recognized?.Pages.ToDictionary(p => p.Number) ?? [];
        var pages = pdf.Pages.Select(p => new PageText(p.Number, pictures.TryGetValue(p.Number, out var picture) ? picture.Lines : p.Lines));
        AddSkipped(messages, skipped, pdf.PageCount);
        if (pdf.HasTextLayer)
        {
            evidence.Add("Keine strukturierten Daten im PDF → die Angaben werden aus der Textebene gelesen.");
        }

        return Interpret(format, evidence, messages, pages, recognized, mostlyText: pdf.HasTextLayer);
    }

    private static readonly ExtractionMessage Unavailable =
        new(MessageSeverity.Error, "OCR-UNAVAILABLE", "Die Texterkennung ist auf diesem System nicht installiert, deshalb lassen sich Scans und Fotos nicht lesen.");

    /// <summary>Reads a file of which every page is a picture: an image, or a PDF that only the program that draws its pages can open (<paramref name="damage"/>).</summary>
    private async Task<ExtractionResult> ReadScanAsync(byte[] bytes, DetectedFormat format, List<string> evidence, List<ExtractionMessage> messages, UnreadableFileException? damage, CancellationToken ct)
    {
        if (ocr is not { IsAvailable: true })
        {
            messages.Add(Unavailable);
            return new ExtractionResult { Format = format, Method = ExtractionMethod.None, Messages = messages };
        }

        OcrResult recognized;
        try
        {
            recognized = await ocr.RecognizeAsync(bytes, format.Kind, null, ct);
        }
        catch (UnreadableFileException ex)
        {
            messages.Add(damage is null
                ? new ExtractionMessage(MessageSeverity.Error, "OCR-FAILED", ex.Message, ex.Detail)
                : new ExtractionMessage(MessageSeverity.Error, "PDF-BROKEN", damage.Message, $"{damage.Detail} / {ex.Detail ?? ex.Message}"));
            return new ExtractionResult { Format = format, Method = ExtractionMethod.None, Messages = messages };
        }

        if (damage is not null)
        {
            messages.Add(new ExtractionMessage(MessageSeverity.Warning, "PDF-DAMAGED", "Das PDF ist beschädigt und wurde wie ein Scan gelesen. Prüfe die Angaben genau.", damage.Detail));
        }

        var read = recognized.Pages.Select(p => p.Number).ToHashSet();
        AddSkipped(messages, [.. Enumerable.Range(1, recognized.PageCount).Where(n => !read.Contains(n))], recognized.PageCount);
        return Interpret(format with { PageCount = recognized.PageCount }, evidence, messages, recognized.Pages.Select(p => new PageText(p.Number, p.Lines)), recognized, mostlyText: false);
    }

    /// <summary>The id of the message that pages were not read.</summary>
    public const string PagesSkipped = "PAGES-SKIPPED";

    /// <summary>Says which pages of a document were not read: what stands there is missing in the data, and nobody else would notice.</summary>
    private static void AddSkipped(List<ExtractionMessage> messages, IReadOnlyCollection<int> skipped, int count)
    {
        if (skipped.Count > 0)
        {
            messages.Add(new ExtractionMessage(MessageSeverity.Warning, PagesSkipped,
                $"{PageChoice.Name(skipped)} von {count} {(skipped.Count == 1 ? "wurde" : "wurden")} nicht gelesen. Prüfe, ob dort Positionen oder Beträge stehen."));
        }
    }

    /// <summary>Takes the data of the invoice out of the text of the pages.</summary>
    private static ExtractionResult Interpret(DetectedFormat format, List<string> evidence, List<ExtractionMessage> messages, IEnumerable<PageText> pages, OcrResult? recognized, bool mostlyText)
    {
        var (text, layout) = PageText.Join(pages);
        var straightened = recognized?.Pages.Select(p => p.Correction).OfType<PageCorrection>().ToList() ?? [];
        if (recognized is not null)
        {
            evidence.Add($"Texterkennung mit {recognized.Engine}.");
        }

        if (straightened.Count > 0)
        {
            evidence.Add($"{PageChoice.Name([.. straightened.Select(c => c.Page)])} vor dem Lesen gerade gerichtet; das Original ist unverändert.");
            format = format with { Straightened = straightened };
        }

        var result = TextInvoiceExtractor.Extract(text, mostlyText ? null : recognized?.MeanConfidence);
        var semantic = result.Semantic;
        if (recognized is not null && !mostlyText && !semantic.Has("BT-1") && !semantic.Has("BT-2") && !semantic.Has("BT-112") && !semantic.Has("BT-115"))
        {
            // Neither a number nor a date nor a total: what was recognised is noise, and a name guessed from noise is worse than none.
            semantic = new SemanticDocument();
            messages.Add(new ExtractionMessage(MessageSeverity.Error, "OCR-UNREADABLE", "Auf dem Scan ließ sich keine Rechnung erkennen. Scanne den Beleg noch einmal oder trage die Angaben selbst ein."));
        }
        else
        {
            messages.AddRange(result.Messages);
            LimitItems(semantic, messages);
        }

        return new ExtractionResult
        {
            Format = format,
            Method = mostlyText ? ExtractionMethod.PdfText : ExtractionMethod.Ocr,
            SourceFields = result.RawFields,
            Semantic = semantic,
            Text = text,
            Layout = layout,
            OcrConfidence = recognized?.MeanConfidence,
            OcrEngine = recognized?.Engine,
            Messages = messages,
        };
    }
}
