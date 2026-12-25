using System.ComponentModel.DataAnnotations;
using System.Globalization;
using InvoiceMesh.Core.Mapping;
using InvoiceMesh.Core.Schemas;
using InvoiceMesh.UiKit;
using MatUi.Razor;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace InvoiceMesh.Pages.Schemas;

/// <summary>A change of a value as the form holds it. A blank is a value here ("teile am Leerzeichen"), so nothing turns it into "nothing".</summary>
public sealed class StepInput
{
    public string Op { get; set; } = "";

    [DisplayFormat(ConvertEmptyStringToNull = false)]
    public string? Arg { get; set; }

    [DisplayFormat(ConvertEmptyStringToNull = false)]
    public string? Arg2 { get; set; }
}

/// <summary>Where a value comes from, as the form holds it: the sources in their order, how several become one value, and what is done with it.</summary>
public sealed class RuleInput
{
    public List<string> Sources { get; set; } = [];

    /// <summary>The source chosen just now; it joins the list with the next answer.</summary>
    public string? NewSource { get; set; }

    public CombineMode Combine { get; set; } = CombineMode.First;

    [DisplayFormat(ConvertEmptyStringToNull = false)]
    public string? Separator { get; set; } = " ";

    /// <summary>Whether sources that disagree are reported. A second source is a stand-in for the first, so nobody has to hear that it says something else unless they ask for it.</summary>
    public bool ReportDifferences { get; set; }

    public List<StepInput> Steps { get; set; } = [];

    public string? NewStep { get; set; }

    /// <summary>The value when no source has one.</summary>
    public string? Fixed { get; set; }

    public static RuleInput Of(MappingRule? rule, string? standard) => rule is null ? new() { Fixed = standard } : new()
    {
        Sources = [.. rule.Sources],
        Combine = rule.Combine,
        Separator = rule.Separator,
        ReportDifferences = rule.Sources.Count > 1 && !rule.IgnoreDifferences,
        Fixed = rule.DefaultValue is { Length: > 0 } own ? own : standard,
        Steps = [.. rule.Transforms.Select(t => new StepInput { Op = t.Op, Arg = Shown(Transforms.Info(t.Op)?.Arg, t.Arg), Arg2 = Shown(Transforms.Info(t.Op)?.Arg2, t.Arg2) })],
    };

    /// <summary>The rule the form describes, on top of the one there was (its note stays).</summary>
    public MappingRule ToRule(string target, MappingRule? before) => new()
    {
        Target = target,
        Sources = [.. Sources.Where(s => !string.IsNullOrWhiteSpace(s))],
        Combine = Sources.Count > 1 ? Combine : CombineMode.First,
        Separator = Separator ?? "",
        IgnoreDifferences = Sources.Count > 1 && !ReportDifferences,
        Transforms = [.. Steps.Where(s => Transforms.Info(s.Op) is not null).Select(s => new TransformStep { Op = s.Op, Arg = Kept(Transforms.Info(s.Op)!.Arg, s.Arg), Arg2 = Kept(Transforms.Info(s.Op)!.Arg2, s.Arg2) })],
        DefaultValue = null,
        Condition = before?.Condition,
        Note = before?.Note,
    };

    // People count characters from one, the engine from zero.
    private static string? Shown(TransformArg? arg, string? value) => arg?.Kind == ArgKind.Place && int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) ? (n + 1).ToString(CultureInfo.InvariantCulture) : value;

    private static string? Kept(TransformArg? arg, string? value)
        => arg is null || string.IsNullOrEmpty(value) ? null : arg.Kind == ArgKind.Place && int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) ? Math.Max(0, n - 1).ToString(CultureInfo.InvariantCulture) : value;

    /// <summary>One step of the person who edits: a source or a change comes, goes or moves. "quelle", "quelle-:2", "aenderung", "aenderung-:0".</summary>
    public void Apply(string? step)
    {
        var parts = (step ?? "").Split(':');
        var at = parts.Length > 1 && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : -1;
        if (parts[0] == "quelle-" && at >= 0 && at < Sources.Count)
        {
            Sources.RemoveAt(at);
        }
        else if (parts[0] == "aenderung-" && at >= 0 && at < Steps.Count)
        {
            Steps.RemoveAt(at);
        }

        if (!string.IsNullOrWhiteSpace(NewSource) && !Sources.Contains(NewSource, StringComparer.OrdinalIgnoreCase))
        {
            Sources.Add(NewSource);
        }

        if (!string.IsNullOrWhiteSpace(NewStep) && Transforms.Info(NewStep) is not null)
        {
            Steps.Add(new StepInput { Op = NewStep });
        }

        (NewSource, NewStep) = (null, null);
    }

    /// <summary>What is wrong with the changes, written at their fields.</summary>
    public void Check(ModelStateDictionary state)
    {
        for (var i = 0; i < Steps.Count; i++)
        {
            var info = Transforms.Info(Steps[i].Op);
            if (info is null)
            {
                continue;
            }

            var step = new TransformStep { Op = Steps[i].Op, Arg = Kept(info.Arg, Steps[i].Arg), Arg2 = Kept(info.Arg2, Steps[i].Arg2) };
            if (Transforms.Problem(step) is { } problem)
            {
                state.AddModelError($"Rule.Steps[{i}].Arg", char.ToUpper(problem[0], Services.Fmt.Culture) + problem[1..]);
            }
        }
    }
}

/// <summary>What the partial of a rule draws: the form, the sources to choose from, and what each chosen one has in the sample document.</summary>
public sealed record RuleView(RuleInput Input, IReadOnlyList<SourceOption> Options, FieldType? Type, Func<string, string?> ValueOf)
{
    public static readonly IReadOnlyList<Choice> Parts = [new("0", "Erster"), new("1", "Zweiter"), new("2", "Dritter"), new("3", "Vierter"), new("-1", "Letzter"), new("-2", "Vorletzter")];

    public static readonly IReadOnlyList<Choice> Decimals = [new("", "Automatisch"), new(",", "Komma (1.250,00)"), new(".", "Punkt (1,250.00)")];

    public static readonly IReadOnlyList<Choice> Orders = [new("", "Automatisch"), new(Transforms.DayFirst, "Tag zuerst (31/12/2026)"), new(Transforms.MonthFirst, "Monat zuerst (12/31/2026)")];

    public static readonly IReadOnlyList<Choice> StepChoices = [.. Transforms.All.Select(t => new Choice(t.Op, t.Label, t.Description))];

    /// <summary>The sources as choices: the name, and beside it what the sample document has there. The unit of a value is not known here, so it stands as it was read.</summary>
    public IReadOnlyList<Choice> SourceChoices => [.. Options.Where(o => !Input.Sources.Contains(o.Reference, StringComparer.OrdinalIgnoreCase)).DistinctBy(o => o.Reference, StringComparer.OrdinalIgnoreCase)
        .Select(o => new Choice(o.Reference, o.Label, SchemaUi.SourceText(o.Reference, o.Sample) ?? o.Section))];
}
