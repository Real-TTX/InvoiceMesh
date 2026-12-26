using InvoiceMesh.Core.Validation;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Documents;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages.Invoices;

/// <summary>The validation of a document: what was found in plain words, each row leading to the value it is about; whether an XRechnung is possible; which checks ran.</summary>
public sealed class ValidationModel(InvoiceService invoices) : InvoicePage(invoices)
{
    /// <param name="Href">Where the value can be changed; null when a finding is about the file as a whole.</param>
    public sealed record Row(Severity Severity, string Title, string Text, string? Href);

    protected override string TabKey => "validation";

    public IReadOnlyList<Row> Findings { get; private set; } = [];

    /// <summary>What does not fit the user's own fields: it says nothing about the invoice.</summary>
    public IReadOnlyList<Row> Own { get; private set; } = [];

    /// <summary>What an XRechnung could not carry, per syntax.</summary>
    public IReadOnlyList<Row> Lost { get; private set; } = [];

    /// <summary>Every rule that is broken, with its name and its exact text.</summary>
    public IReadOnlyList<Finding> Rules { get; private set; } = [];

    /// <summary>Values read with doubt: one row for all of them.</summary>
    public int UnsureCount { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        if (!await LoadAsync())
        {
            return NotFound();
        }

        var all = Ctx.ValidationReport?.Findings ?? [];
        var rows = DocumentFindings.ToDo(Ctx, all, Sources).ToLookup(ValidationReport.IsAboutInvoice, f => new Row(f.Severity, DocumentFindings.TitleOf(f), DocumentFindings.TextOf(f), DocumentFindings.LinkOf(Id, f, Ctx.Corrected)));
        Findings = [.. rows[true]];
        Own = [.. rows[false]];
        Lost = [.. Ctx.XRechnungLosses.Select(f => new Row(f.Severity, "Nicht vollständig", f.Message, null))];
        Rules = [.. all.Concat(Ctx.XRechnungProblems).DistinctBy(f => (f.RuleId, f.Location, f.Message))];
        // the same number as on the page of the document: values with their label beside them are not among them
        UnsureCount = new DocumentReview(Ctx, []).UnsureCount;
        return Page();
    }
}
