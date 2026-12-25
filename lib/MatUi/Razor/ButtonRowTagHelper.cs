// MatUi's Razor helpers (MatUi.Razor): the markup of the toolkit for the .NET apps, drawn on the server. Generic: no app, no host in it.
using System.Net;
using System.Text;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Razor.TagHelpers;

namespace MatUi.Razor;

/// <summary>
/// The one code base of the buttons under a create or edit page, in one row, from positive to negative: <c>Speichern</c>, <c>Zurück</c>, a gap,
/// <c>Löschen</c> (MatDesign FORM-01, LIST-08): <c>&lt;mat-buttons save="Speichern" back="/Items" delete-handler="Delete" delete-confirm="..." /&gt;</c>.
/// A button without its attribute is left out. Other buttons of the row (Kopieren ...) are the content of the element: they stand between Back and the gap.
/// Delete is a submit button of the same form that skips the validation and asks first; its address keeps the query of the page (the id of the item).
/// </summary>
[HtmlTargetElement("mat-buttons")]
public sealed class ButtonRowTagHelper : TagHelper
{
    [HtmlAttributeName("save")] public string? Save { get; set; }

    [HtmlAttributeName("save-icon")] public string SaveIcon { get; set; } = "save";

    [HtmlAttributeName("back")] public string? Back { get; set; }

    /// <summary>The name of the back button (default: the toolkit's text, Zurück / Back).</summary>
    [HtmlAttributeName("back-label")] public string BackLabel { get => _backLabel ?? UiTexts.Get("Buttons.Back"); set => _backLabel = value; }

    [HtmlAttributeName("delete-handler")] public string? DeleteHandler { get; set; }

    /// <summary>The name of the delete button (default: Löschen / Delete).</summary>
    [HtmlAttributeName("delete-label")] public string DeleteLabel { get => _deleteLabel ?? UiTexts.Get("Buttons.Delete"); set => _deleteLabel = value; }

    [HtmlAttributeName("delete-confirm")] public string? DeleteConfirm { get; set; }

    private string? _backLabel;
    private string? _deleteLabel;

    [ViewContext]
    [HtmlAttributeNotBound]
    public ViewContext ViewContext { get; set; } = null!;

    private static string E(string? text) => WebUtility.HtmlEncode(text ?? string.Empty);

    /// <summary>The address of a handler of this page with the query the page has (without a handler of its own).</summary>
    public static string HandlerUrl(HttpRequest request, string handler)
    {
        var pairs = request.Query
            .Where(q => !string.Equals(q.Key, "handler", StringComparison.OrdinalIgnoreCase))
            .SelectMany(q => q.Value.Select(v => $"{Uri.EscapeDataString(q.Key)}={Uri.EscapeDataString(v ?? string.Empty)}"))
            .Append($"handler={Uri.EscapeDataString(handler)}");
        return request.Path + "?" + string.Join('&', pairs);
    }

    public override async Task ProcessAsync(TagHelperContext context, TagHelperOutput output)
    {
        var extra = (await output.GetChildContentAsync()).GetContent();
        output.TagName = null;
        var sb = new StringBuilder("<div class=\"mat-btn-row mat-btn-row--form\">");
        if (Save is not null)
        {
            sb.Append($"<button type=\"submit\" class=\"mat-btn mat-btn--primary\">{UiHtml.Icon(SaveIcon)}<span>{E(Save)}</span></button>");
        }

        if (Back is not null)
        {
            sb.Append($"<a class=\"mat-btn mat-btn--secondary mat-btn--collapse\" href=\"{E(Back)}\" aria-label=\"{E(BackLabel)}\" data-tip=\"{E(BackLabel)}\">{UiHtml.Icon("back")}<span>{E(BackLabel)}</span></a>");
        }

        sb.Append(extra);
        if (!string.IsNullOrEmpty(DeleteHandler))
        {
            var action = HandlerUrl(ViewContext.HttpContext.Request, DeleteHandler);
            sb.Append("<span class=\"mat-btn-row__spacer\"></span>");
            sb.Append($"<button type=\"submit\" class=\"mat-btn mat-btn--danger mat-btn--collapse\" formnovalidate formaction=\"{E(action)}\" aria-label=\"{E(DeleteLabel)}\" data-tip=\"{E(DeleteLabel)}\" data-confirm=\"{E(DeleteConfirm ?? UiTexts.Get("Buttons.DeleteConfirm"))}\" data-confirm-ok=\"{E(DeleteLabel)}\" data-confirm-danger>{UiHtml.Icon("trash")}<span>{E(DeleteLabel)}</span></button>");
        }

        sb.Append("</div>");
        output.Content.SetHtmlContent(sb.ToString());
    }
}
