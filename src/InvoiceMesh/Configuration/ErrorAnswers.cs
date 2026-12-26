using InvoiceMesh.Storage;
using Microsoft.AspNetCore.Diagnostics;
using Npgsql;

namespace InvoiceMesh.Configuration;

/// <summary>
/// How an error is answered. A person gets the page /Error in words. A program that asks /api gets JSON and the true status code: an internal error is a 500, never
/// a 400, or an ERP system takes it for a fault of its own file and does not try again.
/// </summary>
public static class ErrorAnswers
{
    /// <summary>What went wrong in one sentence, for the page /Error: set in <c>HttpContext.Items</c> by whoever answers with an error status.</summary>
    public const string MessageItem = "im.error";

    public static void UseErrorAnswers(this IApplicationBuilder app, bool isDevelopment)
    {
        app.UseWhen(http => IsApi(http.Request.Path), api => api.UseExceptionHandler(errors => errors.Run(async http =>
        {
            var storage = http.Features.Get<IExceptionHandlerFeature>()?.Error is StorageException;
            http.Response.StatusCode = storage ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status500InternalServerError;
            await http.Response.WriteAsJsonAsync(new { error = storage ? "Der Speicher ist gerade nicht erreichbar. Versuche es später noch einmal." : "Interner Fehler. Er ist protokolliert; versuche es später noch einmal." });
        })));
        app.UseWhen(http => !IsApi(http.Request.Path), pages =>
        {
            if (!isDevelopment)
            {
                pages.UseExceptionHandler("/Error");
            }

            // A page that is not there (or not for you) is an empty 404/403 for the pipeline; the Error page says it in words.
            pages.UseStatusCodePagesWithReExecute("/Error", "?code={0}");
        });
    }

    /// <summary>
    /// A character no text can hold (0x00) reaches the database only when somebody puts it into a request on purpose. That is a wrong request (400) and no error of the
    /// application. Stands inside of the error answers, which say it in words or in JSON.
    /// </summary>
    public static void UseTextCheck(this IApplicationBuilder app) => app.Use(async (http, next) =>
    {
        try
        {
            await next(http);
        }
        catch (Exception ex) when (!http.Response.HasStarted && (ex as PostgresException ?? ex.InnerException as PostgresException)?.SqlState is PostgresErrorCodes.CharacterNotInRepertoire or PostgresErrorCodes.UntranslatableCharacter)
        {
            http.Response.Clear();
            http.Response.StatusCode = StatusCodes.Status400BadRequest;
        }
    });

    private static bool IsApi(PathString path) => path.StartsWithSegments("/api") || path.StartsWithSegments("/signout-backchannel");
}
