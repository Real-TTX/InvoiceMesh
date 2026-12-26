namespace InvoiceMesh.Core.Mapping;

/// <summary>What a rule of a mapping does, in the words of the pages: "Rechnungsnummer, sonst Bestellnummer".</summary>
public static class RuleText
{
    public static string OperatorLabel(ConditionOperator op) => op switch
    {
        ConditionOperator.Equals => "ist",
        ConditionOperator.NotEquals => "ist nicht",
        ConditionOperator.Contains => "enthält",
        ConditionOperator.StartsWith => "beginnt mit",
        ConditionOperator.Matches => "passt zum Muster",
        ConditionOperator.IsEmpty => "ist leer",
        _ => "ist nicht leer",
    };

    /// <summary>Whether an operator compares with a value ("ist leer" does not).</summary>
    public static bool NeedsValue(ConditionOperator op) => op is not (ConditionOperator.IsEmpty or ConditionOperator.IsNotEmpty);

    /// <summary>"Format ist „UBL“".</summary>
    public static string Of(RuleCondition condition)
        => $"{SourceName.Of(condition.Source)} {OperatorLabel(condition.Operator)}{(NeedsValue(condition.Operator) ? $" „{SourceName.ValueOf(condition.Source, condition.Value ?? "")}“" : "")}";

    /// <summary>The sources of a rule: "Rechnungsnummer, sonst Bestellnummer", "Name + Straße", "Fester Wert „EUR“".</summary>
    public static string Sources(MappingRule rule)
    {
        var names = rule.Sources.Select(SourceName.Of).ToList();
        if (names.Count == 0)
        {
            return rule.DefaultValue is { Length: > 0 } only ? $"Fester Wert „{only}“" : "";
        }

        return string.Join(rule.Combine == CombineMode.Concat ? " + " : ", sonst ", names) + (rule.DefaultValue is { Length: > 0 } standard ? $", sonst „{standard}“" : "");
    }

    /// <summary>A rule in one line: where the value comes from and how it is changed; the condition first.</summary>
    public static string Of(MappingRule rule)
        => (rule.Condition is { } condition ? $"Wenn {Of(condition)}: " : "") + Sources(rule) + (rule.Transforms.Count == 0 ? "" : $" ({string.Join(", ", rule.Transforms.Select(Transforms.Describe))})");

    /// <summary>All rules of a field in one line; empty when it has none.</summary>
    public static string Of(IEnumerable<MappingRule> rules) => string.Join("; ", rules.Select(Of));
}
