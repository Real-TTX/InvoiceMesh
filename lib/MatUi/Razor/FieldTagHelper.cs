// MatUi's Razor helpers (MatUi.Razor): the markup of the toolkit for the .NET apps, drawn on the server. Generic: no app, no host in it.
using System.Globalization;
using System.Net;
using System.Text;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Razor.TagHelpers;

namespace MatUi.Razor;

/// <summary>One choice of a select, a picker, the suggestions of a tags field or a group of radios; <paramref name="Colour"/> (#rrggbb) draws a dot of the colour a user chose (COLOR-10).</summary>
public sealed record Choice(string Value, string Label, string? Hint = null, string? Colour = null)
{
    /// <summary>
    /// The constructor of 0.16 and 0.17 (before <see cref="Colour"/>): libraries compiled against them call exactly this signature, so it stays
    /// (a new optional parameter changes the binary signature of a record's constructor; without it they fail with a MissingMethodException).
    /// </summary>
    public Choice(string Value, string Label, string? Hint)
        : this(Value, Label, Hint, null)
    {
    }

    /// <summary>The deconstruction of 0.16 and 0.17 (before <see cref="Colour"/>), for the same reason.</summary>
    public void Deconstruct(out string Value, out string Label, out string? Hint)
    {
        Value = this.Value;
        Label = this.Label;
        Hint = this.Hint;
    }
}

/// <summary>
/// The one code base of a form field (label above, hint below, the error at the field): <c>&lt;mat-field name="Text" label="Text" required /&gt;</c>.
/// Kinds: text, password, number, url, search, email, tel, date, time (the browser's fields), textarea, select (the toolkit's select picker), picker (the select
/// picker with a search; <c>multiple</c>, <c>select-all</c>, <c>clearable</c>, <c>create-url</c>, <c>suggest-url</c>), tags (a field of chips, the options are the
/// suggestions; <c>max</c>, <c>strict</c>), colour (swatches and the free choice; <c>swatches</c>), date-picker and time-picker (the toolkit's pickers, FORM-15;
/// <c>min</c>, <c>max</c>, <c>step</c>), radios (up to five exclusive choices), switch, check, file, otp (a code of <c>length</c> digits, FORM-19).
/// <c>picker="…"</c> passes further options of a toolkit picker as data attributes (<c>picker="sep=; max-length=20"</c>). The texts are <see cref="UiTexts"/>'.
/// The message of the server (<c>ModelState</c>) is shown at the field; the id of a field is its name (or <c>id</c>, when two forms of a page have a field
/// of the same name), so the summary at the top of a form can link to it. A field can depend on another (<c>show-if="#Kind" show-value="Text"</c>).
/// </summary>
[HtmlTargetElement("mat-field", TagStructure = TagStructure.WithoutEndTag)]
public sealed partial class FieldTagHelper : TagHelper
{
    [HtmlAttributeName("name")] public string Name { get; set; } = string.Empty;

    [HtmlAttributeName("id")] public string? Id { get; set; }

    [HtmlAttributeName("label")] public string? Label { get; set; }

    [HtmlAttributeName("kind")] public string Kind { get; set; } = "text";

    [HtmlAttributeName("value")] public object? Value { get; set; }

    [HtmlAttributeName("required")] public bool Required { get; set; }

    [HtmlAttributeName("optional")] public bool Optional { get; set; }

    [HtmlAttributeName("hint")] public string? Hint { get; set; }

    [HtmlAttributeName("placeholder")] public string? Placeholder { get; set; }

    [HtmlAttributeName("autocomplete")] public string? Autocomplete { get; set; }

    [HtmlAttributeName("inputmode")] public string? InputMode { get; set; }

    [HtmlAttributeName("maxlength")] public int? MaxLength { get; set; }

    [HtmlAttributeName("minlength")] public int? MinLength { get; set; }

    [HtmlAttributeName("rows")] public int Rows { get; set; } = 4;

    [HtmlAttributeName("accept")] public string? Accept { get; set; }

    [HtmlAttributeName("max-size")] public string? MaxSize { get; set; }

    [HtmlAttributeName("options")] public IEnumerable<Choice>? Options { get; set; }

    /// <summary>The lowest value: an input's <c>min</c>, a date picker's <c>data-min</c> (a date, today, +3d).</summary>
    [HtmlAttributeName("min")] public string? Min { get; set; }

    /// <summary>The highest value (<c>max</c> / <c>data-max</c>; of a tags field: the most tags).</summary>
    [HtmlAttributeName("max")] public string? Max { get; set; }

    /// <summary>An input's <c>step</c>, a time picker's minutes between times.</summary>
    [HtmlAttributeName("step")] public string? Step { get; set; }

    [HtmlAttributeName("pattern")] public string? Pattern { get; set; }

    /// <summary>A picker that takes several choices (posted joined by a comma).</summary>
    [HtmlAttributeName("multiple")] public bool Multiple { get; set; }

    /// <summary>A first row "Alle auswählen" in a picker with <see cref="Multiple"/>.</summary>
    [HtmlAttributeName("select-all")] public bool SelectAll { get; set; }

    /// <summary>A button that clears the value of a picker (an optional date picker has it without asking).</summary>
    [HtmlAttributeName("clearable")] public bool Clearable { get; set; }

    /// <summary>A picker that creates what is missing (POST name=, FORM-16).</summary>
    [HtmlAttributeName("create-url")] public string? CreateUrl { get; set; }

    /// <summary>A picker or a tags field that asks for suggestions (GET).</summary>
    [HtmlAttributeName("suggest-url")] public string? SuggestUrl { get; set; }

    /// <summary>Only the options can be chosen as tags.</summary>
    [HtmlAttributeName("strict")] public bool Strict { get; set; }

    /// <summary>The swatches of a colour field: <c>#b4235f:Beere,#0f766e:Petrol</c>.</summary>
    [HtmlAttributeName("swatches")] public string? Swatches { get; set; }

    /// <summary>The digits of a code (otp), 3 to 12, default 6.</summary>
    [HtmlAttributeName("length")] public int Length { get; set; } = 6;

    /// <summary>More options of a toolkit picker, as data attributes: <c>picker="sep=; max-length=20 duplicates"</c>.</summary>
    [HtmlAttributeName("picker")] public string? PickerOptions { get; set; }

    [HtmlAttributeName("full")] public bool Full { get; set; }

    [HtmlAttributeName("disabled")] public bool Disabled { get; set; }

    [HtmlAttributeName("autofocus")] public bool Autofocus { get; set; }

    [HtmlAttributeName("mono")] public bool Mono { get; set; }

    [HtmlAttributeName("show-if")] public string? ShowIf { get; set; }

    [HtmlAttributeName("show-value")] public string? ShowValue { get; set; }

    [HtmlAttributeName("msg-required")] public string? MsgRequired { get; set; }

    [ViewContext]
    [HtmlAttributeNotBound]
    public ViewContext ViewContext { get; set; } = null!;

    private static string E(string? text) => WebUtility.HtmlEncode(text ?? string.Empty);

    public override void Process(TagHelperContext context, TagHelperOutput output)
    {
        output.TagName = null;
        var id = Id ?? Name.Replace('.', '_');
        var value = Convert.ToString(Value, CultureInfo.InvariantCulture) ?? string.Empty;
        ViewContext.ViewData.ModelState.TryGetValue(Name, out var state);
        var error = state?.Errors.FirstOrDefault()?.ErrorMessage;
        if (state?.AttemptedValue is { } attempted && Kind is not ("password" or "file" or "otp"))
        {
            value = attempted;
        }

        if (Kind == "radios")
        {
            output.Content.SetHtmlContent(Radios(id, value, error));
            return;
        }

        var sb = new StringBuilder();
        var cls = "mat-field" + (Full ? " mat-field--full" : string.Empty) + (error is null ? string.Empty : " is-invalid");
        sb.Append($"<div class=\"{cls}\"").Append(ShowIfAttributes()).Append('>');

        var describedBy = new List<string>();
        if (Hint is not null)
        {
            describedBy.Add(id + "-hint");
        }

        describedBy.Add(id + "-error");
        var common = new StringBuilder();
        if (Required)
        {
            common.Append(" required");
            common.Append($" data-msg-required=\"{E(MsgRequired ?? UiTexts.Get("Field.Required"))}\"");
        }

        if (Disabled)
        {
            common.Append(" disabled");
        }

        if (Autofocus)
        {
            common.Append(" autofocus");
        }

        if (error is not null)
        {
            common.Append(" aria-invalid=\"true\"");
        }

        common.Append($" aria-describedby=\"{string.Join(' ', describedBy)}\"");

        switch (Kind)
        {
            case "switch":
                var on = value.StartsWith("true", StringComparison.OrdinalIgnoreCase) || value == "on";
                sb.Append($"<label class=\"mat-switch\"><input type=\"checkbox\" id=\"{id}\" name=\"{E(Name)}\" value=\"true\"{(on ? " checked" : string.Empty)}{(Disabled ? " disabled" : string.Empty)} /><span class=\"mat-switch__track\"></span><span>{E(Label)}</span></label>");
                sb.Append($"<input type=\"hidden\" name=\"{E(Name)}\" value=\"false\" />");
                break;
            case "check":
                var ticked = value.StartsWith("true", StringComparison.OrdinalIgnoreCase) || value == "on";
                sb.Append($"<label class=\"mat-check\"><input type=\"checkbox\" id=\"{id}\" name=\"{E(Name)}\" value=\"true\"{(ticked ? " checked" : string.Empty)}{(Disabled ? " disabled" : string.Empty)} /><span class=\"mat-check__text\">{E(Label)}</span></label>");
                sb.Append($"<input type=\"hidden\" name=\"{E(Name)}\" value=\"false\" />");
                break;
            default:
                if (Label is not null)
                {
                    sb.Append($"<label class=\"mat-label\" for=\"{id}\">{E(Label)}");
                    if (Required)
                    {
                        sb.Append(" <span class=\"mat-req\" aria-hidden=\"true\">*</span>");
                    }
                    else if (Optional)
                    {
                        sb.Append($" <span class=\"mat-opt\">{E(UiTexts.Get("Field.Optional"))}</span>");
                    }

                    sb.Append("</label>");
                }

                AppendControl(sb, id, value, common.ToString());
                break;
        }

        if (Hint is not null)
        {
            sb.Append($"<span class=\"mat-hint\" id=\"{id}-hint\">{E(Hint)}</span>");
        }

        sb.Append($"<span class=\"mat-error\" id=\"{id}-error\" aria-live=\"polite\">{E(error)}</span>");
        sb.Append("</div>");
        output.Content.SetHtmlContent(sb.ToString());
    }

    private string ShowIfAttributes()
    {
        if (ShowIf is null)
        {
            return string.Empty;
        }

        return $" data-show-if=\"{E(ShowIf)}\"" + (ShowValue is null ? string.Empty : $" data-show-value=\"{E(ShowValue)}\"");
    }

    private void AppendControl(StringBuilder sb, string id, string value, string common)
    {
        var name = E(Name);
        string Attr(string key, string? v) => v is null ? string.Empty : $" {key}=\"{E(v)}\"";
        var limits = Attr("maxlength", MaxLength?.ToString(CultureInfo.InvariantCulture)) + Attr("minlength", MinLength?.ToString(CultureInfo.InvariantCulture))
                     + Attr("min", Min) + Attr("max", Max) + Attr("step", Step) + Attr("pattern", Pattern)
                     + Attr("placeholder", Placeholder) + Attr("autocomplete", Autocomplete) + Attr("inputmode", InputMode);

        switch (Kind)
        {
            case "textarea":
                sb.Append($"<textarea class=\"mat-textarea{(Mono ? " mat-mono" : string.Empty)}\" id=\"{id}\" name=\"{name}\" rows=\"{Rows}\"{limits}{common}>{E(value)}</textarea>");
                break;
            case "select":
            case "picker":
            case "tags":
            case "colour":
                var placeholder = Placeholder ?? (Kind is "select" or "picker" ? Options?.FirstOrDefault(o => o.Value.Length == 0)?.Label : null);
                var kind = Kind is "select" or "picker" ? "select" : Kind;
                sb.Append($"<div class=\"mat-picker\" data-picker=\"{kind}\"{Attr("data-placeholder", placeholder)}{PickerAttributes(Attr)}>");
                sb.Append($"<input class=\"mat-picker__input\" id=\"{id}\" name=\"{name}\" value=\"{E(value)}\"{common} />");
                if (Kind is "select" or "picker" || Options is not null)
                {
                    sb.Append("<div class=\"mat-picker__options\" hidden>");
                    foreach (var o in Options ?? [])
                    {
                        sb.Append($"<button type=\"button\" class=\"mat-picker__option\" data-value=\"{E(o.Value)}\"{(IsColour(o.Colour) ? $" data-colour=\"{o.Colour}\"" : string.Empty)}><span class=\"mat-picker__text\"><span class=\"mat-picker__name\">{E(o.Label)}</span>");
                        if (o.Hint is not null)
                        {
                            sb.Append($"<span class=\"mat-picker__desc\">{E(o.Hint)}</span>");
                        }

                        sb.Append("</span></button>");
                    }

                    sb.Append("</div>");
                }

                sb.Append("</div>");
                break;
            case "date-picker":
            case "time-picker":
                // the toolkit's pickers post 2026-10-10 and 09:30, whatever the language of the page
                sb.Append($"<div class=\"mat-picker\" data-picker=\"{Kind[..4]}\"{(Optional || Clearable ? " data-clearable" : string.Empty)}{Attr("data-placeholder", Placeholder)}");
                sb.Append($"{Attr("data-min", Min)}{Attr("data-max", Max)}{Attr("data-step", Step)}{Extra(Attr)}>");
                sb.Append($"<input class=\"mat-picker__input\" id=\"{id}\" name=\"{name}\" value=\"{E(value)}\"{common} /></div>");
                break;
            case "otp":
                var digits = Math.Clamp(Length, 3, 12).ToString(CultureInfo.InvariantCulture);
                sb.Append($"<div class=\"mat-otp\" data-otp data-length=\"{digits}\" data-chars=\"digits\"{Extra(Attr)}>");
                sb.Append($"<input class=\"mat-otp__input\" id=\"{id}\" name=\"{name}\" inputmode=\"numeric\" autocomplete=\"one-time-code\" pattern=\"[0-9]{{{digits}}}\"");
                sb.Append($" data-msg-pattern=\"{E(UiTexts.Format("Field.CodeDigits", digits))}\"{common} /></div>");
                break;
            case "file":
                sb.Append($"<div class=\"mat-upload\" data-upload data-paste{Attr("data-max-size", MaxSize)}>");
                sb.Append($"<input class=\"mat-upload__input\" type=\"file\" id=\"{id}\" name=\"{name}\"{Attr("accept", Accept)}{common} /></div>");
                break;
            default:
                var type = Kind is "password" or "number" or "url" or "search" or "email" or "tel" or "date" or "time" ? Kind : "text";
                sb.Append($"<input class=\"mat-input{(Mono ? " mat-mono" : string.Empty)}\" type=\"{type}\" id=\"{id}\" name=\"{name}\" value=\"{E(type == "password" ? string.Empty : value)}\"{limits}{common} />");
                break;
        }
    }

    /// <summary>The options of a select, picker, tags or colour field as data attributes of its wrapper (none set: nothing, so a select draws what it always drew).</summary>
    private string PickerAttributes(Func<string, string?, string> attr)
    {
        var sb = new StringBuilder();
        if (Kind == "picker")
        {
            sb.Append(" data-search");
        }

        if (Multiple)
        {
            sb.Append(" data-multiple");
        }

        if (SelectAll)
        {
            sb.Append(" data-select-all");
        }

        if (Clearable)
        {
            sb.Append(" data-clearable");
        }

        if (Strict)
        {
            sb.Append(" data-strict");
        }

        sb.Append(attr("data-create-url", CreateUrl)).Append(attr("data-suggest-url", SuggestUrl)).Append(attr("data-swatches", Swatches));
        if (Kind == "tags")
        {
            sb.Append(attr("data-max", Max));
        }

        return sb.Append(Extra(attr)).ToString();
    }

    /// <summary>The free options of <c>picker="…"</c>: a word is a flag, <c>name=value</c> a value; only names of letters, digits and hyphens.</summary>
    private string Extra(Func<string, string?, string> attr)
    {
        var sb = new StringBuilder();
        foreach (var option in (PickerOptions ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = option.IndexOf('=');
            var key = eq < 0 ? option : option[..eq];
            if (!OptionName().IsMatch(key))
            {
                continue;
            }

            sb.Append(eq < 0 ? $" data-{key}" : attr("data-" + key, option[(eq + 1)..]));
        }

        return sb.ToString();
    }

    /// <summary>A colour a user chose: #rgb or #rrggbb (what the script takes, COLOR-10).</summary>
    internal static bool IsColour(string? value) => value is not null && ColourValue().IsMatch(value);

    [System.Text.RegularExpressions.GeneratedRegex("^[a-z][a-z0-9-]*$")]
    private static partial System.Text.RegularExpressions.Regex OptionName();

    [System.Text.RegularExpressions.GeneratedRegex("^#([0-9a-fA-F]{3}|[0-9a-fA-F]{6})$")]
    private static partial System.Text.RegularExpressions.Regex ColourValue();

    /// <summary>Up to five exclusive choices: a fieldset with a legend and a radio per choice, as the toolkit draws them.</summary>
    private string Radios(string id, string value, string? error)
    {
        var sb = new StringBuilder();
        sb.Append($"<fieldset class=\"mat-field mat-fieldset{(error is null ? string.Empty : " is-invalid")}\" id=\"{id}\"").Append(ShowIfAttributes());
        sb.Append($"><legend class=\"mat-legend\">{E(Label)}</legend><div class=\"mat-checks mat-checks--inline\">");
        var i = 0;
        foreach (var o in Options ?? [])
        {
            var checkedAttr = o.Value == value ? " checked" : string.Empty;
            sb.Append($"<label class=\"mat-check\"><input type=\"radio\" id=\"{id}-{i++}\" name=\"{E(Name)}\" value=\"{E(o.Value)}\"{checkedAttr}{(Disabled ? " disabled" : string.Empty)} />");
            sb.Append($"<span class=\"mat-check__text\">{E(o.Label)}{(o.Hint is null ? string.Empty : $"<small class=\"mat-muted\">{E(o.Hint)}</small>")}</span></label>");
        }

        sb.Append("</div>");
        if (Hint is not null)
        {
            sb.Append($"<span class=\"mat-hint\" id=\"{id}-hint\">{E(Hint)}</span>");
        }

        sb.Append($"<span class=\"mat-error\" id=\"{id}-error\" aria-live=\"polite\">{E(error)}</span></fieldset>");
        return sb.ToString();
    }
}
