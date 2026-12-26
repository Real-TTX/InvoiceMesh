using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using InvoiceMesh.Configuration;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Automation;
using InvoiceMesh.Storage;
using InvoiceMesh.UiKit;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace InvoiceMesh.Api;

/// <summary>
/// The API for other systems, under /api/v1, with a key instead of a sign-in ("Authorization: Bearer im_…" or "X-Api-Key"). A key may take documents in,
/// read them, or both. Taking in is the same as an upload (ZIPs unpacked, duplicates reported, processing in the background); reading gives the state, the
/// data, the report and the files of a document. Every failure is JSON with a code for the program and a message for the person. Described at
/// /api/v1/openapi.json, on the page /Admin/ApiKeys/Guide and in docs/OPERATIONS.md.
/// </summary>
public static class InvoiceApi
{
    private const string KeyItem = "im.apikey";
    private const int MaxFilesPerRequest = 100;

    /// <summary>The largest request the application takes (several files or a ZIP together).</summary>
    public const int MaxRequestMb = (int)(UploadLimits.Upload / 1024 / 1024);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static void MapInvoiceApi(this WebApplication app)
    {
        var api = app.MapGroup("/api/v1").AllowAnonymous().DisableAntiforgery();
        api.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            var key = await http.RequestServices.GetRequiredService<ApiKeyService>().ValidateAsync(ApiKeyService.Presented(http.Request), http.RequestAborted);
            if (key is null)
            {
                http.Response.Headers.WWWAuthenticate = "Bearer";
                return Error(401, ApiError.Unauthorized, "Kein gültiger API-Schlüssel. Er gehört in den Header „Authorization: Bearer im_…“ oder „X-Api-Key“.");
            }

            http.Items[KeyItem] = key;
            http.Response.Headers.CacheControl = "no-store";
            return await next(context);
        });

        // The description holds no data: a tool may read it without a key.
        app.MapGet("/api/v1/openapi.json", (PublicUrl urls) => Results.Text(ApiDescription.Json(urls.Absolute("/")), "application/json", Encoding.UTF8)).AllowAnonymous();

        api.MapPost("/invoices", ImportAsync).WithMetadata(new RequestSizeLimitAttribute(UploadLimits.Upload)).WithFormOptions(multipartBodyLengthLimit: UploadLimits.Upload);
        api.MapGet("/invoices", ListAsync);
        api.MapGet("/invoices/{id:long}", GetAsync);
        api.MapGet("/invoices/{id:long}/normalized", async (long id, HttpContext http, InvoiceService invoices)
            => await ReadAsync(http, invoices, id, ctx => ctx.NormalizedJson(), "Der Beleg hat noch keine Daten. Frage seinen Stand ab und versuche es noch einmal, wenn er verarbeitet ist."));
        api.MapGet("/invoices/{id:long}/extracted", async (long id, HttpContext http, InvoiceService invoices)
            => await ReadAsync(http, invoices, id, ctx => ctx.ExtractedJson(), "Der Beleg ist noch nicht ausgelesen."));
        api.MapGet("/invoices/{id:long}/report", async (long id, HttpContext http, InvoiceService invoices)
            => await ReadAsync(http, invoices, id, ctx => ctx.ReportJson(), "Der Beleg ist noch nicht geprüft."));
        api.MapGet("/invoices/{id:long}/original", OriginalAsync);
        api.MapGet("/invoices/{id:long}/embedded", EmbeddedAsync);
        api.MapGet("/invoices/{id:long}/xrechnung", XRechnungAsync);
        api.MapGet("/invoices/{id:long}/files/{fileId:long}", FileAsync);
        api.Map("/{**path}", (HttpContext http) => Error(404, ApiError.NotFound, $"{http.Request.Method} {http.Request.Path} gibt es nicht. Alle Adressen stehen unter /api/v1/openapi.json."));
    }

    /// <summary>
    /// Whatever fails below /api/v1 is answered here, as JSON: an exception of the application is a 500 (the caller tries again later), never a 400 (which says
    /// that the file is wrong). The page for people (/Error) has no part in it.
    /// </summary>
    public static IApplicationBuilder UseInvoiceApiErrors(this IApplicationBuilder app) => app.UseWhen(http => http.Request.Path.StartsWithSegments("/api/v1"), api => api.Use(async (http, next) =>
    {
        if (http.Features.Get<IStatusCodePagesFeature>() is { } pages)
        {
            pages.Enabled = false;
        }

        try
        {
            await next(http);
        }
        catch (Exception ex) when (!http.Response.HasStarted && !http.RequestAborted.IsCancellationRequested)
        {
            var bad = ex as BadHttpRequestException;
            if (bad is null && ex is not StorageException)
            {
                http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(InvoiceApi)).LogError(ex, "{Method} {Path} failed ({Trace}).", http.Request.Method, http.Request.Path, http.TraceIdentifier);
            }

            http.Response.Clear();
            await (bad switch
            {
                null when ex is StorageException => NoStorage(),
                null => Error(500, ApiError.Internal, $"Das hat nicht geklappt, es liegt nicht an deiner Anfrage. Versuche es später noch einmal. Im Protokoll steht der Fehler unter {http.TraceIdentifier}."),
                { StatusCode: 413 } => TooLarge(),
                _ => Error(bad.StatusCode, ApiError.BadRequest, "Die Anfrage ist unvollständig oder hat das falsche Format."),
            }).ExecuteAsync(http);
            return;
        }

        if (!http.Response.HasStarted && http.Response.StatusCode >= 400 && http.Response.ContentType is null)
        {
            var status = http.Response.StatusCode;
            await (status == 413 ? TooLarge() : status == 503 ? NoStorage() : Error(status, status == 404 ? ApiError.NotFound : ApiError.BadRequest, "Die Anfrage ist unvollständig oder hat das falsche Format.")).ExecuteAsync(http);
        }
    }));

    private static IResult TooLarge() => Error(413, ApiError.TooLarge, $"Die Anfrage ist größer als {MaxRequestMb} MB. Sende die Dateien einzeln.");

    private static IResult NoStorage() => Error(503, ApiError.StorageUnavailable, "Die Datei ist gerade nicht erreichbar, es liegt nicht an deiner Anfrage. Versuche es später noch einmal.");

    private static ApiKey Key(HttpContext http) => (ApiKey)http.Items[KeyItem]!;

    /// <summary>"error" repeats the message for programs written before there was a code.</summary>
    private static IResult Error(int status, string code, string message) => Results.Json(new { code, message, error = message }, Json, statusCode: status);

    private static IResult NoDocument() => Error(404, ApiError.NotFound, "Den Beleg gibt es nicht.");

    private static IResult? Forbidden(HttpContext http, bool import)
        => (import ? Key(http).CanImport : Key(http).CanRead) ? null : Error(403, ApiError.Forbidden, import ? "Dieser API-Schlüssel darf keine Belege einliefern." : "Dieser API-Schlüssel darf keine Belege lesen.");

    /// <summary>
    /// Takes documents in: a multipart form with one or more files (any field name), or the bytes of one file as the body with its name in
    /// "X-File-Name" or "?fileName=". Answers 202 with the new documents; 422 when none could be taken; 503 when InvoiceMesh itself takes nothing at the moment. Every answer says which
    /// files came in and which did not, and the work goes on to its end when the caller does not wait for it.
    /// </summary>
    private static async Task<IResult> ImportAsync(HttpContext http, IntakeService intake, ConfigStore config, ActivityLogger log, NavCounts counts)
    {
        if (Forbidden(http, import: true) is { } forbidden)
        {
            return forbidden;
        }

        var key = Key(http);
        var detail = $"API-Schlüssel „{key.Name}“";
        IReadOnlyList<IncomingFile> files;
        var ct = http.RequestAborted;
        if (http.Request.HasFormContentType)
        {
            IFormCollection form;
            try
            {
                form = await http.Request.ReadFormAsync(ct);
            }
            catch (InvalidDataException ex)
            {
                return ex.Message.Contains("limit", StringComparison.OrdinalIgnoreCase) ? TooLarge() : Error(400, ApiError.BadRequest, "Das Formular ist beschädigt oder unvollständig.");
            }
            catch (IOException ex) when (ex is not BadHttpRequestException)
            {
                // the body ends in the middle of the form
                return Error(400, ApiError.BadRequest, "Das Formular ist beschädigt oder unvollständig.");
            }

            if (form.Files.Count == 0)
            {
                return Error(400, ApiError.NoFile, "Das Formular enthält keine Datei.");
            }

            if (form.Files.Count > MaxFilesPerRequest)
            {
                return Error(400, ApiError.TooManyFiles, $"Eine Anfrage nimmt höchstens {MaxFilesPerRequest} Dateien. Teile sie auf oder sende ein ZIP.");
            }

            files = [.. form.Files.Select(f => new IncomingFile(f.FileName, f.OpenReadStream))];
        }
        else
        {
            var name = http.Request.Headers["X-File-Name"].FirstOrDefault() ?? http.Request.Query["fileName"].FirstOrDefault();
            if (string.IsNullOrWhiteSpace(name))
            {
                return Error(400, ApiError.NoFileName, "Der Dateiname fehlt: Header „X-File-Name“ oder „?fileName=“. Mehrere Dateien gehen als multipart/form-data.");
            }

            // What is larger than a megabyte goes to the disk, as the files of a form do.
            http.Request.EnableBuffering(1024 * 1024, UploadLimits.Upload);
            await http.Request.Body.CopyToAsync(Stream.Null, ct);
            http.Request.Body.Position = 0;
            files = [new IncomingFile(Path.GetFileName(Uri.UnescapeDataString(name)), () => http.Request.Body)];
        }

        var outcome = await intake.AddAllAsync(files, InvoiceSource.Api, detail);
        counts.Invalidate();
        if (outcome.Added.Count > 0)
        {
            await log.LogAsync("Belege über die API eingeliefert", "Invoice", outcome.Added.Count == 1 ? outcome.Added[0].Document.Id : null, $"{Ui.CountNoun(outcome.Added.Count, "Belege")}, {detail}");
        }

        var body = new
        {
            code = outcome.Fault is not null ? ApiError.StorageUnavailable : outcome.Added.Count > 0 ? null : ApiError.NothingTaken,
            message = outcome.Fault is { } fault ? $"{fault} Sende die Dateien aus „notTaken“ später noch einmal."
                : outcome.Added.Count > 0 ? null : "Keine der Dateien ließ sich aufnehmen.",
            documents = outcome.Added.Select(a => new
            {
                id = a.Document.Id,
                fileName = a.Document.FileName,
                processingStatus = a.Document.ProcessingStatus,
                duplicateOf = a.DuplicateOf?.Id,
                url = $"/api/v1/invoices/{a.Document.Id}",
            }),
            problems = outcome.Problems,
            notTaken = outcome.NotTaken,
        };
        return Results.Json(body, Json, statusCode: outcome.Fault is not null ? 503 : outcome.Added.Count > 0 ? 202 : 422);
    }

    /// <summary>The documents, newest first: since a moment of receipt, by processing state, at most 500.</summary>
    private static async Task<IResult> ListAsync(HttpContext http, ImDbContext db, string? since, string? status, string? limit)
    {
        if (Forbidden(http, import: false) is { } forbidden)
        {
            return forbidden;
        }

        var query = db.Invoice.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(since))
        {
            // A "+" of the offset arrives as a space when the caller did not encode it.
            if (!DateTimeOffset.TryParse(since.Trim().Replace(' ', '+'), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var moment))
            {
                return Error(400, ApiError.BadParameter, $"„since“ ist kein Zeitpunkt: {since}. So ist es richtig: 2026-01-31T08:00:00Z.");
            }

            var utc = moment.UtcDateTime;
            query = query.Where(i => i.ReceivedDate >= utc);
        }

        var take = 100;
        if (!string.IsNullOrWhiteSpace(limit) && (!int.TryParse(limit, NumberStyles.None, CultureInfo.InvariantCulture, out take) || take < 1))
        {
            return Error(400, ApiError.BadParameter, $"„limit“ ist keine Anzahl: {limit}. Erlaubt sind 1 bis 500.");
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            if (!Enum.TryParse<ProcessingStatus>(status, ignoreCase: true, out var wanted) || !Enum.IsDefined(wanted))
            {
                return Error(400, ApiError.BadParameter, $"Unbekannter Status „{status}“. Möglich: {string.Join(", ", Enum.GetNames<ProcessingStatus>().Select(JsonNamingPolicy.CamelCase.ConvertName))}.");
            }

            query = query.Where(i => i.ProcessingStatus == wanted);
        }

        var documents = await query.OrderByDescending(i => i.ReceivedDate).ThenByDescending(i => i.Id).Take(Math.Min(take, 500)).ToListAsync(http.RequestAborted);
        return Results.Json(new { documents = documents.Select(Summary) }, Json);
    }

    private static async Task<IResult> GetAsync(long id, HttpContext http, InvoiceService invoices)
    {
        if (Forbidden(http, import: false) is { } forbidden)
        {
            return forbidden;
        }

        var ctx = await invoices.LoadAsync(id, http.RequestAborted);
        if (ctx is null)
        {
            return NoDocument();
        }

        var d = ctx.Doc;
        var body = new
        {
            summary = Summary(d),
            format = ctx.Format,
            processingError = d.ProcessingError,
            schema = ctx.Report is { } r ? new { name = r.SchemaName, version = r.SchemaVersion, mapping = r.MappingName, mappingVersion = r.MappingVersion } : null,
            files = ctx.Files.Select(f => new
            {
                id = f.Id,
                kind = f.Kind,
                fileName = f.StoredFile?.FileName,
                current = f.RevisionId is null || f.RevisionId == d.CurrentRevisionId,
                check = f.Check,
                url = $"/api/v1/invoices/{d.Id}/files/{f.Id}",
            }),
            links = new
            {
                normalized = $"/api/v1/invoices/{d.Id}/normalized",
                extracted = $"/api/v1/invoices/{d.Id}/extracted",
                report = $"/api/v1/invoices/{d.Id}/report",
                original = $"/api/v1/invoices/{d.Id}/original",
                embedded = d.EmbeddedXmlFileId is null ? null : $"/api/v1/invoices/{d.Id}/embedded",
                xrechnung = $"/api/v1/invoices/{d.Id}/xrechnung",
            },
        };
        return Results.Json(body, Json);
    }

    private static object Summary(InvoiceDocument d) => new
    {
        id = d.Id,
        fileName = d.FileName,
        source = d.Source,
        sourceDetail = d.SourceDetail,
        receivedDate = DateTime.SpecifyKind(d.ReceivedDate, DateTimeKind.Utc),
        processingStatus = d.ProcessingStatus,
        processedDate = d.ProcessedDate is { } p ? DateTime.SpecifyKind(p, DateTimeKind.Utc) : (DateTime?)null,
        validationStatus = d.ValidationStatus,
        errors = d.ErrorCount,
        warnings = d.WarningCount,
        needsReview = d.NeedsReview,
        duplicateOf = d.DuplicateOfId,
        xrechnungReady = d.XRechnungReady,
        format = d.FormatSummary ?? d.FormatCode,
        invoiceNumber = d.InvoiceNumber,
        invoiceDate = d.InvoiceDate,
        dueDate = d.DueDate,
        seller = d.SellerName,
        buyer = d.BuyerName,
        currency = d.Currency,
        grossTotal = d.GrossTotal,
        sha256 = d.Sha256,
    };

    private static async Task<IResult> ReadAsync(HttpContext http, InvoiceService invoices, long id, Func<InvoiceContext, string?> json, string notYet)
    {
        if (Forbidden(http, import: false) is { } forbidden)
        {
            return forbidden;
        }

        var ctx = await invoices.LoadAsync(id, http.RequestAborted);
        if (ctx is null)
        {
            return NoDocument();
        }

        return json(ctx) is { } text ? Results.Text(text, "application/json", Encoding.UTF8) : Error(409, ApiError.NotReady, notYet);
    }

    private static async Task<IResult> OriginalAsync(long id, HttpContext http, ImDbContext db, FileStoreService files)
    {
        if (Forbidden(http, import: false) is { } forbidden)
        {
            return forbidden;
        }

        var doc = await db.Invoice.AsNoTracking().Include(i => i.OriginalFile).FirstOrDefaultAsync(i => i.Id == id, http.RequestAborted);
        return doc?.OriginalFile is null ? NoDocument() : await FileResults.SendAsync(http, files, doc.OriginalFile, doc.FileName, forceDownload: true);
    }

    /// <summary>The XML that was inside a hybrid PDF, as it was found.</summary>
    private static async Task<IResult> EmbeddedAsync(long id, HttpContext http, ImDbContext db, FileStoreService files)
    {
        if (Forbidden(http, import: false) is { } forbidden)
        {
            return forbidden;
        }

        var doc = await db.Invoice.AsNoTracking().Include(i => i.EmbeddedXmlFile).FirstOrDefaultAsync(i => i.Id == id, http.RequestAborted);
        return doc is null ? NoDocument()
            : doc.EmbeddedXmlFile is null ? Error(409, ApiError.NotPossible, "In diesem Beleg steckt kein XML.")
            : await FileResults.SendAsync(http, files, doc.EmbeddedXmlFile, doc.EmbeddedXmlFile.FileName, forceDownload: true);
    }

    /// <summary>The newest XRechnung of the current data (UBL or CII, whichever was made last).</summary>
    private static async Task<IResult> XRechnungAsync(long id, HttpContext http, ImDbContext db, FileStoreService files)
    {
        if (Forbidden(http, import: false) is { } forbidden)
        {
            return forbidden;
        }

        var doc = await db.Invoice.AsNoTracking().FirstOrDefaultAsync(i => i.Id == id, http.RequestAborted);
        if (doc is null)
        {
            return NoDocument();
        }

        var file = await db.GeneratedFile.AsNoTracking().Include(f => f.StoredFile)
            .Where(f => f.InvoiceId == id && (f.Kind == GeneratedKind.XRechnungUbl || f.Kind == GeneratedKind.XRechnungCii) && (f.RevisionId == null || f.RevisionId == doc.CurrentRevisionId))
            .OrderByDescending(f => f.Id).FirstOrDefaultAsync(http.RequestAborted);
        return file?.StoredFile is null
            ? doc.XRechnungReady
                ? Error(409, ApiError.NotReady, "Für die aktuellen Daten gibt es noch keine XRechnung. Erzeuge sie beim Beleg unter „Ausgaben“.")
                : Error(409, ApiError.NotPossible, "Aus diesem Beleg kann keine XRechnung werden. Unter „report“ steht, was fehlt.")
            : await FileResults.SendAsync(http, files, file.StoredFile, file.StoredFile.FileName, forceDownload: true);
    }

    private static async Task<IResult> FileAsync(long id, long fileId, HttpContext http, ImDbContext db, FileStoreService files)
    {
        if (Forbidden(http, import: false) is { } forbidden)
        {
            return forbidden;
        }

        var file = await db.GeneratedFile.AsNoTracking().Include(f => f.StoredFile).FirstOrDefaultAsync(f => f.Id == fileId && f.InvoiceId == id && db.Invoice.Any(i => i.Id == id), http.RequestAborted);
        return file?.StoredFile is null ? Error(404, ApiError.NotFound, "Die Datei gibt es nicht.") : await FileResults.SendAsync(http, files, file.StoredFile, file.StoredFile.FileName, forceDownload: true);
    }
}
