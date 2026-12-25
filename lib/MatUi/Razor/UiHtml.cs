// MatUi's Razor helpers (MatUi.Razor): the markup of the toolkit for the .NET apps, drawn on the server. Generic: no app, no host in it.
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Html;

namespace MatUi.Razor;

/// <summary>Small helpers for the markup of the toolkit: icons (MatUi's sprite, inlined by the host's layout), initials, numbers.</summary>
public static partial class UiHtml
{
    [GeneratedRegex("^[a-z0-9-]+$")]
    private static partial Regex NameRegex();

    /// <summary>An icon of MatUi's sprite (the page carries the sprite inline: <c>#mat-i-&lt;name&gt;</c>); a name that is no icon name is refused.</summary>
    public static IHtmlContent Icon(string name, string? extraClass = null)
    {
        if (!NameRegex().IsMatch(name))
        {
            throw new ArgumentException($"'{name}' is not an icon name.", nameof(name));
        }

        var cls = string.IsNullOrEmpty(extraClass) ? "mat-icon" : $"mat-icon {extraClass}";
        return new HtmlString($"<svg class=\"{cls}\" aria-hidden=\"true\" focusable=\"false\"><use href=\"#mat-i-{name}\"></use></svg>");
    }

    /// <summary>
    /// A text of <see cref="UiTexts"/> as markup in a page, with its placeholders filled in: the text itself escaped as a literal of the page would be (only
    /// <c>&amp; &lt; &gt; "</c>, so umlauts stay letters), the arguments encoded as Razor encodes an expression (<c>@Model.Label</c>).
    /// </summary>
    public static IHtmlContent Text(string key, params object?[] args)
    {
        var template = UiTexts.Get(key).Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
        if (args.Length == 0)
        {
            return new HtmlString(template);
        }

        var encoder = System.Text.Encodings.Web.HtmlEncoder.Default;
        var encoded = args.Select(a => (object)encoder.Encode(Convert.ToString(a, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty)).ToArray();
        return new HtmlString(string.Format(System.Globalization.CultureInfo.InvariantCulture, template, encoded));
    }

    public static string Initials(string name)
    {
        var letters = string.Concat(name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(p => char.ToUpperInvariant(p[0])));
        return letters.Length == 0 ? "?" : letters;
    }

    /// <summary>A size in bytes as people read it in the language of the texts (1,4 MB; 1.4 MB; 512 B; – for none), the number and the unit held together by a no-break space.</summary>
    public static string Bytes(long? bytes)
    {
        if (bytes is null)
        {
            return "–";
        }

        const char space = '\u00A0';
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        var point = UiTexts.Get("Number.Decimal");
        string Format(double value, string unit) => value.ToString(value < 10 ? "0.0" : "0", culture).Replace(".", point) + space + unit;
        return bytes.Value switch
        {
            < 1024 => $"{bytes.Value}{space}B",
            < 1024 * 1024 => Format(bytes.Value / 1024d, "KB"),
            < 1024L * 1024 * 1024 => Format(bytes.Value / 1024d / 1024d, "MB"),
            _ => Format(bytes.Value / 1024d / 1024d / 1024d, "GB"),
        };
    }

    /// <summary>A number with the thousands separator of the language of the texts (12.345; 12,345).</summary>
    public static string Number(long value)
    {
        var text = value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var group = UiTexts.Get("Number.Group");
        var sb = new StringBuilder();
        for (var i = 0; i < text.Length; i++)
        {
            if (i > 0 && (text.Length - i) % 3 == 0 && text[i - 1] != '-')
            {
                sb.Append(group);
            }

            sb.Append(text[i]);
        }

        return sb.ToString();
    }
}
