// MatUi's Razor helpers (MatUi.Razor): the markup of the toolkit for the .NET apps, drawn on the server. Generic: no app, no host in it.
using Microsoft.AspNetCore.Razor.TagHelpers;

namespace MatUi.Razor;

/// <summary>
/// A tab bar whose tabs are pages of one item (the tabs of an item's area, not a switch inside one page):
/// <c>&lt;mat-tabs label="Konto"&gt;&lt;mat-tab href="/Account" active&gt;Allgemein&lt;/mat-tab&gt;&lt;/mat-tabs&gt;</c>. A <c>nav</c> named by its label;
/// several tab bars can stand on one page.
/// </summary>
[HtmlTargetElement("mat-tabs")]
public sealed class TabsTagHelper : TagHelper
{
    /// <summary>The name screen readers read for the bar ("Bereiche" when none is given).</summary>
    [HtmlAttributeName("label")] public string Label { get => _label ?? UiTexts.Get("Tabs.Label"); set => _label = value; }

    private string? _label;

    public override void Process(TagHelperContext context, TagHelperOutput output)
    {
        output.TagName = "nav";
        output.Attributes.SetAttribute("class", "mat-tabs");
        output.Attributes.SetAttribute("aria-label", Label);
    }
}

/// <summary>A tab of a <c>&lt;mat-tabs&gt;</c>: a link; the current page's tab is <c>active</c> (<c>is-active</c>, <c>aria-current="page"</c>), with an icon of the sprite before its text if wanted.</summary>
[HtmlTargetElement("mat-tab", ParentTag = "mat-tabs")]
public sealed class TabTagHelper : TagHelper
{
    [HtmlAttributeName("href")] public string Href { get; set; } = "#";

    [HtmlAttributeName("active")] public bool Active { get; set; }

    /// <summary>An icon of MatUi's sprite before the text (<see cref="UiHtml.Icon"/>).</summary>
    [HtmlAttributeName("icon")] public string? Icon { get; set; }

    public override void Process(TagHelperContext context, TagHelperOutput output)
    {
        output.TagName = "a";
        output.Attributes.SetAttribute("class", Active ? "mat-tab is-active" : "mat-tab");
        output.Attributes.SetAttribute("href", Href);
        if (Active)
        {
            output.Attributes.SetAttribute("aria-current", "page");
        }

        if (Icon is not null)
        {
            output.PreContent.SetHtmlContent(UiHtml.Icon(Icon));
        }
    }
}
