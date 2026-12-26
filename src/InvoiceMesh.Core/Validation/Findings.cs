namespace InvoiceMesh.Core.Validation;

public enum Severity
{
    Info,
    Warning,
    Error,
}

/// <summary>Where a check comes from: the file, its structure against the XML schema, the reading, a standard, the user's schema, the mapping, or plain common sense.</summary>
public enum CheckScope
{
    Format,
    Structure,
    Extraction,
    Content,
    En16931,
    XRechnung,
    Peppol,
    Schema,
    Mapping,
    Plausibility,
}

/// <summary>The result of the validation of an invoice, separate from the result of its processing.</summary>
public enum ValidationStatus
{
    NotValidated,
    Valid,
    Warnings,
    Invalid,
}

/// <summary>One finding: which rule, how bad, what it says, where (a business term, a target field) and the value it saw.</summary>
public sealed record Finding(string RuleId, Severity Severity, CheckScope Scope, string Message, string? Location = null, string? Value = null);

/// <summary>A group of checks that ran (or did not, and why): the "performed checks" of the report.</summary>
public sealed record CheckRun(CheckScope Scope, string Title, int RuleCount, bool Performed, string? Reason = null)
{
    /// <summary>The ids of the rules that were applied, so that nobody has to guess what a report without findings means. Null for checks without ids.</summary>
    public IReadOnlyList<string>? Rules { get; init; }
}

/// <summary>Everything the validation found, with the checks it ran.</summary>
public sealed class ValidationReport
{
    public List<Finding> Findings { get; init; } = [];

    public List<CheckRun> Checks { get; init; } = [];

    public int Errors => Findings.Count(f => f.Severity == Severity.Error);

    public int Warnings => Findings.Count(f => f.Severity == Severity.Warning);

    public int Infos => Findings.Count(f => f.Severity == Severity.Info);

    /// <summary>
    /// The verdict about the invoice. A value the user's own schema does not take is an error a person has to look at, but it makes no valid invoice invalid.
    /// </summary>
    public ValidationStatus Status => Findings.Any(f => f.Severity == Severity.Error && IsAboutInvoice(f)) ? ValidationStatus.Invalid : Errors + Warnings > 0 ? ValidationStatus.Warnings : ValidationStatus.Valid;

    /// <summary>The verdict about the invoice alone, whatever fields this installation has for it: for a recipient.</summary>
    public ValidationStatus StatusOfInvoice() => new ValidationReport { Findings = [.. Findings.Where(IsAboutInvoice)] }.Status;

    /// <summary>False for what is about the target schema and the mapping of this installation.</summary>
    public static bool IsAboutInvoice(Finding finding) => finding.Scope is not (CheckScope.Schema or CheckScope.Mapping);

    public static string ScopeLabel(CheckScope scope) => scope switch
    {
        CheckScope.Format => "Format",
        CheckScope.Structure => "Aufbau der Datei",
        CheckScope.Extraction => "Auslesen",
        CheckScope.Content => "Rechnungsinhalt",
        CheckScope.En16931 => "EN 16931",
        CheckScope.XRechnung => "XRechnung",
        CheckScope.Peppol => "Peppol BIS",
        CheckScope.Schema => "Meine Felder",
        CheckScope.Mapping => "Quellen",
        _ => "Plausibilität",
    };
}
