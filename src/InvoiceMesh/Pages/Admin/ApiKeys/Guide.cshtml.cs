using InvoiceMesh.Services;

namespace InvoiceMesh.Pages.Admin.ApiKeys;

/// <summary>How the API is used, in three commands that work as they stand here (with the address of this installation). Everything else is in the OpenAPI document.</summary>
public sealed class GuideModel(PublicUrl urls) : PageModelBase
{
    public string Base { get; private set; } = "";

    public IReadOnlyList<(string Title, string Command, string Answer)> Steps { get; private set; } = [];

    public void OnGet()
    {
        Head("Anleitung zur API", null, ("Einstellungen", null), ("API", "/Admin/ApiKeys"), ("Anleitung", null));
        ViewData["ActiveHref"] = "/Admin/ApiKeys";
        ViewData["Width"] = "narrow";
        Base = urls.Absolute("/api/v1");
        const string key = "-H \"Authorization: Bearer im_...\"";
        Steps =
        [
            ("Beleg einliefern", $"curl {key} -F \"file=@rechnung.pdf\" {Base}/invoices", """{ "documents": [ { "id": 42, "fileName": "rechnung.pdf", "processingStatus": "queued" } ], "problems": [] }"""),
            ("Stand abfragen", $"curl {key} {Base}/invoices/42", """{ "summary": { "id": 42, "processingStatus": "processed", "validationStatus": "valid", "invoiceNumber": "RE-1001" } }"""),
            ("Daten abholen", $"curl {key} {Base}/invoices/42/normalized", """{ "invoice": { "number": "RE-1001", "issueDate": "2026-12-01" } }"""),
        ];
    }
}
