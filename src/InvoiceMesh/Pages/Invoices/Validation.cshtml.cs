using InvoiceMesh.Core.Semantics;
using InvoiceMesh.Core.Validation;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Documents;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Invoices;

/// <summary>The validation of a document: what was found in plain words, each row leading to the value it is about; what an XRechnung still needs; which checks ran.</summary>
public sealed class ValidationModel(InvoiceService invoices) : InvoicePage(invoices)
{
    /// <param name="Href">Where the value can be changed; null when a finding is about the file as a whole.</param>
    /// <param name="HasRule">False when there is no rule to look up.</param>
    public sealed record Row(Finding Finding, string Title, string Text, string? Href, bool HasRule = true);

    protected override string TabKey => "validation";

    public IReadOnlyList<Row> Findings { get; private set; } = [];

    /// <summary>What does not fit the target schema or the mapping: it says nothing about the invoice.</summary>
    public IReadOnlyList<Row> Target { get; private set; } = [];

    /// <summary>What an XRechnung could not carry, per syntax.</summary>
    public IReadOnlyList<Row> Lost { get; private set; } = [];

    /// <summary>What an XRechnung needs beyond the errors that are listed already.</summary>
    public IReadOnlyList<Row> Missing { get; private set; } = [];

    /// <summary>Values read with doubt: one row for all of them.</summary>
    public int UnsureCount { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        if (!await LoadAsync())
        {
            return NotFound();
        }

        var all = Ctx.ValidationReport?.Findings ?? [];
        var rows = all.Where(f => f.RuleId is not ("PLAUS-UNSURE" or "TEXT-LINES")).OrderByDescending(f => f.Severity).ThenBy(f => f.Scope).ToLookup(ValidationReport.IsAboutInvoice, ToRow);
        Findings = [.. rows[true]];
        Target = [.. rows[false]];
        Lost = [.. Ctx.XRechnungLosses.Select(f => new Row(f, "Nicht vollständig", f.Message, null, HasRule: false))];
        Missing = [.. Ctx.XRechnungProblems.Where(m => !all.Any(f => f.Severity == Severity.Error && f.RuleId == m.RuleId && f.Location == m.Location)).Select(ToRow)];
        // the same number as on the page of the document: values with their label beside them are not among them
        UnsureCount = new DocumentReview(Ctx, []).UnsureCount;
        return Page();
    }

    private Row ToRow(Finding f)
    {
        var title = f.Scope is CheckScope.Schema or CheckScope.Mapping || f.Location?.StartsWith('B') != true ? ValidationReport.ScopeLabel(f.Scope) : SemanticCatalog.LabelOfKey(f.Location).Replace(" (Code)", "", StringComparison.Ordinal);
        var text = FindingText.Plain(f);
        return new Row(f, title, text.StartsWith(title + ": ", StringComparison.OrdinalIgnoreCase) ? text[(title.Length + 2)..] : text, DocumentReview.LinkOf(Id, f));
    }
}
