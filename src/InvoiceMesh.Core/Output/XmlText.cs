using System.Text;
using System.Xml;

namespace InvoiceMesh.Core.Output;

/// <summary>Text that came from outside (a PDF, a mail, a file name) and goes into a file or a column.</summary>
public static class XmlText
{
    /// <summary>
    /// The text without the characters XML does not know (a vertical tab or a form feed out of a PDF, half a surrogate pair): one of them in one document would
    /// otherwise break the file of all documents.
    /// </summary>
    public static string Clean(string text)
    {
        StringBuilder? sb = null;
        for (var i = 0; i < text.Length; i++)
        {
            var pair = char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]);
            if (pair || XmlConvert.IsXmlChar(text[i]))
            {
                sb?.Append(text, i, pair ? 2 : 1);
            }
            else
            {
                sb ??= new StringBuilder(text, 0, i, text.Length);
            }

            i += pair ? 1 : 0;
        }

        return sb?.ToString() ?? text;
    }
}
