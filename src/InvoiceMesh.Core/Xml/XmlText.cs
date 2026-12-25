using System.Xml;

namespace InvoiceMesh.Core.Xml;

/// <summary>Text that can stand in an XML document: the text layer of a PDF or a pasted value may have control characters in it that no XML file may contain.</summary>
public static class XmlText
{
    /// <summary>The text without the characters XML does not allow; the same instance when there are none.</summary>
    public static string Clean(string text)
    {
        var i = 0;
        while (i < text.Length && IsAllowed(text, i, out var length))
        {
            i += length;
        }

        if (i >= text.Length)
        {
            return text;
        }

        var result = new System.Text.StringBuilder(text.Length);
        for (i = 0; i < text.Length;)
        {
            if (IsAllowed(text, i, out var length))
            {
                result.Append(text, i, length);
            }

            i += length;
        }

        return result.ToString();
    }

    private static bool IsAllowed(string text, int index, out int length)
    {
        length = 1;
        if (index + 1 < text.Length && char.IsSurrogatePair(text[index], text[index + 1]))
        {
            length = 2;
            return true;
        }

        return XmlConvert.IsXmlChar(text[index]);
    }
}
