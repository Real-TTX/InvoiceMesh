using System.Globalization;
using MatUi.Razor;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Razor.TagHelpers;

namespace InvoiceMesh.Controls;

/// <summary>
/// The fields of a form, bound to the model (<c>for="Input.Name"</c>): name, value and the star come from the model. The markup is the toolkit's
/// (<see cref="FieldTagHelper"/>, <c>mat-field</c>), never written here a second time. A field can depend on another (<c>show-if</c> names the other field,
/// <c>show-value</c> the values that make it appear): it is shown only when it is needed.
/// </summary>
public abstract class BoundFieldTagHelper : TagHelper
{
    [HtmlAttributeNotBound, ViewContext]
    public ViewContext ViewContext { get; set; } = null!;

    [HtmlAttributeName("for")]
    public ModelExpression? For { get; set; }

    /// <summary>The name of the field when there is no model expression.</summary>
    public string? Name { get; set; }

    /// <summary>The value when there is no model expression.</summary>
    public object? Value { get; set; }

    public string? Label { get; set; }

    public string? Hint { get; set; }

    public string? Id { get; set; }

    /// <summary>The label gets the star and the control the required attribute. Defaults to the [Required] of the model.</summary>
    public bool? Required { get; set; }

    /// <summary>The label says "(optional)": for a field most people leave empty.</summary>
    public bool Optional { get; set; }

    /// <summary>The field spans the whole width of the form grid.</summary>
    public bool Full { get; set; }

    public string? ShowIf { get; set; }

    public string? ShowValue { get; set; }

    public bool Disabled { get; set; }

    public string? Placeholder { get; set; }

    /// <summary>The message the toolkit shows when a required field is empty.</summary>
    public string? MsgRequired { get; set; }

    protected string FieldName => For?.Name ?? Name ?? throw new InvalidOperationException("A field needs for or name.");

    // A value type is always "required" to the binder; the star means that a person has to enter something, so it comes from [Required] only.
    protected bool IsRequired => Required ?? For?.Metadata.IsRequired == true && !For.Metadata.ModelType.IsValueType;

    /// <summary>A value as an input shows it: invariant, so that a number input and a date input can read it.</summary>
    public static string Format(object? model) => model switch
    {
        null => string.Empty,
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        TimeOnly t => t.ToString("HH:mm", CultureInfo.InvariantCulture),
        DateTime dt => dt.ToString("yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture),
        decimal m => m.ToString("0.############", CultureInfo.InvariantCulture),
        double db => db.ToString("0.############", CultureInfo.InvariantCulture),
        float f => f.ToString("0.############", CultureInfo.InvariantCulture),
        bool b => b ? "true" : "false",
        IFormattable fmt => fmt.ToString(null, CultureInfo.InvariantCulture),
        _ => model.ToString() ?? string.Empty,
    };

    /// <summary>What this kind of field adds: its kind and options.</summary>
    protected abstract void Fill(FieldTagHelper field);

    /// <summary>The options of a choice; the description of an option is the name of the group of its <see cref="SelectListItem"/>.</summary>
    protected static IEnumerable<Choice> Choices(IEnumerable<SelectListItem> items)
        => items.Select(i => new Choice(i.Value ?? string.Empty, i.Text, string.IsNullOrEmpty(i.Group?.Name) ? null : i.Group.Name));

    public override void Process(TagHelperContext context, TagHelperOutput output)
    {
        var field = new FieldTagHelper
        {
            ViewContext = ViewContext,
            Name = FieldName,
            Id = Id ?? TagBuilder.CreateSanitizedId(FieldName, "_"),
            Label = Label ?? For?.Metadata.DisplayName ?? For?.Metadata.PropertyName ?? FieldName,
            Value = Format(For is null ? Value : For.Model),
            Required = IsRequired,
            Optional = Optional,
            Hint = string.IsNullOrWhiteSpace(Hint) ? null : Hint,
            Full = Full,
            Disabled = Disabled,
            ShowIf = ShowIf,
            ShowValue = ShowValue,
            Placeholder = string.IsNullOrEmpty(Placeholder) ? null : Placeholder,
            MsgRequired = MsgRequired,
        };
        Fill(field);
        output.Attributes.Clear();
        field.Process(context, output);
    }
}

/// <summary>A one-line field: text, e-mail, password, number, tel, url; <c>date</c> and <c>time</c> are the toolkit's pickers.</summary>
[HtmlTargetElement("im-input")]
public sealed class InputTagHelper : BoundFieldTagHelper
{
    public string Type { get; set; } = "text";

    /// <summary>For a date: the user can empty it.</summary>
    public bool Clearable { get; set; }

    public string? Min { get; set; }

    public string? Max { get; set; }

    public string? Step { get; set; }

    public string? Pattern { get; set; }

    public string? Autocomplete { get; set; }

    public string? Inputmode { get; set; }

    public int? Maxlength { get; set; }

    public bool Autofocus { get; set; }

    public bool Mono { get; set; }

    protected override void Fill(FieldTagHelper field)
    {
        field.Kind = Type switch { "date" => "date-picker", "time" => "time-picker", _ => Type };
        field.Clearable = Clearable || (Type == "date" && !IsRequired);
        field.Min = Min;
        field.Max = Max;
        field.Step = Step ?? (Type == "number" ? "any" : null);
        field.Pattern = string.IsNullOrEmpty(Pattern) ? null : Pattern;
        field.Autocomplete = Autocomplete ?? (Type == "password" ? "current-password" : null);
        field.InputMode = Inputmode;
        field.MaxLength = Maxlength;
        field.Autofocus = Autofocus;
        field.Mono = Mono;
    }
}

/// <summary>A choice of one from a list. A long list (<c>search</c>) has a search; up to five choices are better as <c>im-radios</c>.</summary>
[HtmlTargetElement("im-select")]
public sealed class SelectTagHelper : BoundFieldTagHelper
{
    public IEnumerable<SelectListItem> Items { get; set; } = [];

    /// <summary>The text of an empty first option; without it the field has no empty choice.</summary>
    public string? Empty { get; set; }

    public bool Search { get; set; }

    protected override void Fill(FieldTagHelper field)
    {
        field.Kind = Search ? "picker" : "select";
        var options = Choices(Items);
        field.Options = [.. Empty is null ? options : options.Prepend(new Choice(string.Empty, Empty))];
        if (string.IsNullOrEmpty(field.Value as string) && Items.FirstOrDefault(i => i.Selected) is { } selected)
        {
            field.Value = selected.Value;
        }
    }
}

[HtmlTargetElement("im-textarea")]
public sealed class TextareaTagHelper : BoundFieldTagHelper
{
    public int Rows { get; set; } = 4;

    public bool Mono { get; set; }

    public int? Maxlength { get; set; }

    protected override void Fill(FieldTagHelper field)
    {
        field.Kind = "textarea";
        field.Rows = Rows;
        field.Mono = Mono;
        field.MaxLength = Maxlength;
    }
}

/// <summary>A switch: it applies a setting that is saved with the form. Posts true or false.</summary>
[HtmlTargetElement("im-switch")]
public sealed class SwitchTagHelper : BoundFieldTagHelper
{
    protected override void Fill(FieldTagHelper field)
    {
        field.Kind = "switch";
        field.Required = false;
    }
}

/// <summary>A choice of up to five options as radio buttons in a row.</summary>
[HtmlTargetElement("im-radios")]
public sealed class RadiosTagHelper : BoundFieldTagHelper
{
    public IEnumerable<SelectListItem> Items { get; set; } = [];

    protected override void Fill(FieldTagHelper field)
    {
        field.Kind = "radios";
        field.Options = [.. Choices(Items)];
    }

    /// <summary>The radios of MatUi 0.20.0 do not span the grid by themselves; the wrapper does it for them.</summary>
    public override void Process(TagHelperContext context, TagHelperOutput output)
    {
        base.Process(context, output);
        if (Full)
        {
            output.PreElement.SetHtmlContent("<div class=\"mat-field--full\">");
            output.PostElement.SetHtmlContent("</div>");
        }
    }
}

/// <summary>
/// A choice from a long list, with a search; one value or several (<c>multiple</c>). It posts the keys of the options, several joined by a comma and a space
/// (read them with <see cref="Services.IdList.Parse"/>).
/// </summary>
[HtmlTargetElement("im-picker")]
public sealed class PickerTagHelper : BoundFieldTagHelper
{
    public IEnumerable<SelectListItem> Items { get; set; } = [];

    public bool Multiple { get; set; }

    protected override void Fill(FieldTagHelper field)
    {
        field.Kind = "picker";
        field.Multiple = Multiple;
        field.Clearable = !IsRequired;
        field.Options = [.. Choices(Items)];
    }
}

/// <summary>Select options from an enum, with German labels.</summary>
public static class Options
{
    public static List<SelectListItem> Of<TEnum>(Func<TEnum, string> label, IEnumerable<TEnum>? only = null) where TEnum : struct, Enum
        => [.. (only ?? Enum.GetValues<TEnum>()).Select(v => new SelectListItem(label(v), v.ToString()))];
}
