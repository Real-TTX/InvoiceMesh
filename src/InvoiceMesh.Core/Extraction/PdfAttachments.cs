using System.IO.Compression;
using InvoiceMesh.Core.Xml;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Tokens;

namespace InvoiceMesh.Core.Extraction;

/// <summary>A file inside a PDF. The bytes are only there when it is XML: anything else (terms, a picture) is only named.</summary>
public sealed record PdfAttachment(string Name, byte[] Bytes);

/// <summary>
/// Finds the files inside a PDF: those in the tree of the embedded files and those the catalog names as associated files (<c>/AF</c>). PdfPig has a method for it, but it follows a tree that
/// points at itself until the stack is full, which ends the process, and it unpacks everything at once. Here every node is visited once, and a file is unpacked up to a limit.
/// </summary>
internal static class PdfAttachments
{
    /// <summary>An invoice as XML is at most a few megabytes, with documents inside it more; what is larger is named and not unpacked.</summary>
    public const int MaxBytes = 30 * 1024 * 1024;

    private const int MaxFiles = 200;
    private const int MaxNodes = 2000;

    public static List<PdfAttachment> Read(PdfDocument pdf)
    {
        var found = new List<PdfAttachment>();
        var seen = new HashSet<IndirectReference>();
        var catalog = pdf.Structure.Catalog.CatalogDictionary;
        if (Dictionary(pdf, catalog, "Names") is { } names && names.Data.TryGetValue("EmbeddedFiles", out var root))
        {
            ReadTree(pdf, root, seen, found);
        }

        if (catalog.Data.TryGetValue("AF", out var associated) && Resolve(pdf, associated) is ArrayToken files)
        {
            foreach (var file in files.Data.Take(MaxFiles))
            {
                Add(pdf, null, file, seen, found);
            }
        }

        return found;
    }

    private static void ReadTree(PdfDocument pdf, IToken root, HashSet<IndirectReference> seen, List<PdfAttachment> found)
    {
        var waiting = new Queue<IToken>([root]);
        for (var nodes = 0; waiting.Count > 0 && nodes < MaxNodes; nodes++)
        {
            var token = waiting.Dequeue();
            if (token is IndirectReferenceToken { Data: var reference } && !seen.Add(reference))
            {
                continue;
            }

            if (Resolve(pdf, token) is not DictionaryToken node)
            {
                continue;
            }

            if (node.Data.TryGetValue("Names", out var list) && Resolve(pdf, list) is ArrayToken pairs)
            {
                for (var i = 0; i + 1 < pairs.Data.Count; i += 2)
                {
                    Add(pdf, Text(Resolve(pdf, pairs.Data[i])), pairs.Data[i + 1], seen, found);
                }
            }

            if (node.Data.TryGetValue("Kids", out var kids) && Resolve(pdf, kids) is ArrayToken children)
            {
                foreach (var child in children.Data.Take(MaxNodes))
                {
                    waiting.Enqueue(child);
                }
            }
        }
    }

    /// <summary>A file by its specification: its name (<c>/UF</c>, <c>/F</c>, or the one it is listed under) and, for XML, its content.</summary>
    private static void Add(PdfDocument pdf, string? listed, IToken token, HashSet<IndirectReference> seen, List<PdfAttachment> found)
    {
        if (found.Count >= MaxFiles || (token is IndirectReferenceToken { Data: var reference } && !seen.Add(reference)) || Resolve(pdf, token) is not DictionaryToken specification)
        {
            return;
        }

        string? Named(string key) => specification.Data.TryGetValue(key, out var value) ? Text(Resolve(pdf, value)) : null;
        var name = PageText.Clean(Named("UF") ?? Named("F") ?? listed ?? "Anhang").Trim();
        var content = Dictionary(pdf, specification, "EF") is { } streams && (streams.Data.TryGetValue("UF", out var stream) || streams.Data.TryGetValue("F", out stream)) && Resolve(pdf, stream) is StreamToken data
            ? Unpack(pdf, data)
            : [];
        found.Add(new PdfAttachment(name.Length == 0 ? "Anhang" : name, content));
    }

    /// <summary>The bytes of an embedded file when it is XML and within the limit; empty otherwise. The packed size says nothing: it is unpacked step by step and given up at the limit.</summary>
    private static byte[] Unpack(PdfDocument pdf, StreamToken stream)
    {
        var filters = stream.StreamDictionary.Data.TryGetValue("Filter", out var filter) ? Resolve(pdf, filter) : null;
        var single = filters is ArrayToken { Data.Count: 1 } one ? Resolve(pdf, one.Data[0]) : filters;
        try
        {
            if (filters is null or ArrayToken { Data.Count: 0 })
            {
                return Checked(stream.Data.ToArray());
            }

            if (single is NameToken { Data: "FlateDecode" or "Fl" } && !stream.StreamDictionary.Data.ContainsKey("DecodeParms"))
            {
                using var source = new ZLibStream(new MemoryStream(stream.Data.ToArray()), CompressionMode.Decompress);
                using var target = new MemoryStream();
                var buffer = new byte[64 * 1024];
                int read;
                while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
                {
                    target.Write(buffer, 0, read);
                    if (target.Length > MaxBytes || (target.Length == read && !XmlNames.LooksLikeXml(buffer.AsSpan(0, read))))
                    {
                        return [];
                    }
                }

                return Checked(target.ToArray());
            }
        }
        catch (InvalidDataException)
        {
            // Not packed the way it says: PdfPig is more patient.
        }

        return stream.Data.Length > 1024 * 1024 ? [] : Checked(stream.Decode(pdf.Structure.FilterProvider, pdf.Structure.TokenScanner).ToArray());
    }

    private static byte[] Checked(byte[] bytes) => bytes.Length <= MaxBytes && XmlNames.LooksLikeXml(bytes) ? bytes : [];

    private static DictionaryToken? Dictionary(PdfDocument pdf, DictionaryToken parent, string key)
        => parent.Data.TryGetValue(key, out var token) ? Resolve(pdf, token) as DictionaryToken : null;

    /// <summary>What a reference points at (a reference to a reference is followed a few steps, not for ever).</summary>
    private static IToken? Resolve(PdfDocument pdf, IToken? token)
    {
        for (var i = 0; i < 5 && token is IndirectReferenceToken reference; i++)
        {
            token = pdf.Structure.GetObject(reference.Data)?.Data;
        }

        return token is IndirectReferenceToken ? null : token;
    }

    private static string? Text(IToken? token) => token switch
    {
        StringToken s => s.Data,
        HexToken h => h.Data,
        _ => null,
    };
}
