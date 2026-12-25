// MatUi's Razor helpers (MatUi.Razor): the markup of the toolkit for the .NET apps, drawn on the server. Generic: no app, no host in it.
namespace MatUi.Razor;

/// <summary>
/// The addresses of the toolkit's files in an app that takes the NuGet package MatUi (static web assets under <c>/_content/MatUi/</c>), so the app links
/// the package's own files instead of a copy: the CSS parts in the order of the bundle (the same order as <c>matui.css</c> joins them), then the helpers'
/// <c>matui-razor.css</c>; the script, the boot script (in the head, before the CSS) and the icon sprite (carried inline by the page).
/// </summary>
public static class UiAssets
{
    /// <summary>The folder of the package's files in an app.</summary>
    public const string Root = "/_content/MatUi/";

    /// <summary>The parts of <c>matui.css</c>, in the order of the bundle (later parts override earlier ones).</summary>
    public static readonly IReadOnlyList<string> CssParts =
    [
        "matui.tokens.css", "matui.base.css", "matui.shell.css", "matui.controls.css", "matui.forms.css", "matui.pickers.css", "matui.lists.css", "matui.dialogs.css", "matui.layout.css", "matui.apps.css",
    ];

    /// <summary>Every stylesheet an app links, in this order: the parts of the toolkit, then the Razor helpers' own styles.</summary>
    public static readonly IReadOnlyList<string> Stylesheets = [.. CssParts.Select(p => Root + "css/" + p), Root + "css/matui-razor.css"];

    /// <summary>The script of the toolkit (at the end of the body).</summary>
    public const string Script = Root + "js/matui.js";

    /// <summary>The boot script (in the head, before the stylesheets: the theme, the scheme and the look before the first paint).</summary>
    public const string BootScript = Root + "js/matui.boot.js";

    /// <summary>The icon sprite (<c>#mat-i-&lt;name&gt;</c>), as a path inside the app's web root (to read it and carry it inline).</summary>
    public const string Sprite = "_content/MatUi/img/matui-icons.svg";
}
