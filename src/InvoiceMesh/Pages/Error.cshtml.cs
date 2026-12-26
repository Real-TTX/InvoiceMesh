using InvoiceMesh.Configuration;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace InvoiceMesh.Pages;

/// <summary>
/// Every error in words. The page is shown in place of the one that failed, with the method of that request, so a failed post must not fail here once more for
/// want of a token.
/// </summary>
[AllowAnonymous]
[IgnoreAntiforgeryToken]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ErrorModel : PageModelBase
{
    public string Heading { get; private set; } = "";

    public string Text { get; private set; } = "";

    public void OnGet() => Fill();

    public void OnPost() => Fill();

    private void Fill()
    {
        var code = int.TryParse(Request.Query["code"], out var parsed) ? parsed : StatusCodes.Status500InternalServerError;
        (Heading, Text) = code switch
        {
            StatusCodes.Status404NotFound => ("Das gibt es nicht", "Der Eintrag ist gelöscht, oder die Adresse stimmt nicht."),
            StatusCodes.Status403Forbidden => ("Kein Zugriff", "Diese Seite ist nur für Administratoren."),
            StatusCodes.Status400BadRequest => HttpMethods.IsGet(Request.Method) ? ("Die Adresse stimmt nicht", "Öffne die Seite über das Menü.") : ("Die Seite war zu lange offen", "Öffne sie neu und versuche es noch einmal."),
            StatusCodes.Status413PayloadTooLarge => ("Die Datei ist zu groß", "Verkleinere sie und versuche es noch einmal."),
            StatusCodes.Status429TooManyRequests => ("Zu viele Versuche", "Warte eine Minute und versuche es noch einmal."),
            StatusCodes.Status503ServiceUnavailable => ("Gerade nicht erreichbar", HttpContext.Items[ErrorAnswers.MessageItem] as string ?? "Versuche es in ein paar Minuten noch einmal."),
            _ => ("Das hat nicht geklappt", "Der Fehler ist protokolliert. Versuche es noch einmal."),
        };
        ViewData["Title"] = Heading;
    }
}
