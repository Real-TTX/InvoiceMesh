using System.Globalization;
using System.Text;
using InvoiceMesh.Api;
using InvoiceMesh.Configuration;
using InvoiceMesh.Core;
using InvoiceMesh.Core.Extraction;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Platform;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Auth;
using InvoiceMesh.Services.Automation;
using InvoiceMesh.Services.Backup;
using InvoiceMesh.Services.Documents;
using InvoiceMesh.Services.Processing;
using InvoiceMesh.Services.Suppliers;
using InvoiceMesh.Storage;
using InvoiceMesh.UiKit;
using MatPlatform;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Localization;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.EntityFrameworkCore;

CoreFiles.Prevent();

// The image checks itself (HEALTHCHECK in the Dockerfile): it needs no curl.
if (args.Contains("--healthcheck"))
{
    return await HealthCheck.RunAsync();
}

// The process that takes PDFs and pictures apart for the application, so that no file can end the application itself.
if (args.Contains(ReaderHost.Argument))
{
    return await ReaderHost.RunAsync();
}

// Forgotten administrator password: "dotnet InvoiceMesh.dll --reset-password name@example.com" prints a one-time link and ends.
if (args.Contains(PasswordResetCommand.Switch))
{
    return await PasswordResetCommand.RunAsync(args);
}

// QuestPDF draws the readable views and the reports; its community licence covers companies below 1 million USD of annual revenue.
QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;

var dataDir = Environment.GetEnvironmentVariable("INVOICEMESH_DATA") is { Length: > 0 } fromEnv
    ? fromEnv
    : Path.Combine(Directory.GetCurrentDirectory(), "data");
Directory.CreateDirectory(dataDir);
var config = new ConfigStore(dataDir);
Fmt.Configure(config.Current.Server.TimeZone);

var builder = WebApplication.CreateBuilder(args);

// Port 2308; ASPNETCORE_URLS still wins (tests, a reverse proxy on the same machine).
if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ASPNETCORE_URLS")))
{
    builder.WebHost.UseUrls($"http://+:{Environment.GetEnvironmentVariable("INVOICEMESH_PORT") ?? "2308"}");
}

// A form is small. Only where files come in (upload, API, restore) a request may be large, and it says so there (UploadLimits).
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = UploadLimits.Form);
builder.Services.Configure<Microsoft.AspNetCore.Http.Features.FormOptions>(o => o.MultipartBodyLengthLimit = UploadLimits.Form);

builder.Services.AddSingleton(config);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddHttpContextAccessor();
builder.Services.AddMemoryCache();

// Sessions live in the database; the keys that protect the cookie (and secrets) live in the data volume, so a restart keeps everybody signed in.
builder.Services.AddDataProtection()
    .SetApplicationName("InvoiceMesh")
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(dataDir, "keys")));

builder.Services.AddDbContextFactory<ImDbContext>(options => options
    // No automatic retries: a save that fails is shown to the person, not repeated behind their back.
    .UseNpgsql(config.ConnectionString())
    .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.CoreEventId.PossibleIncorrectRequiredNavigationWithQueryFilterInteractionWarning)));
builder.Services.AddScoped(sp => sp.GetRequiredService<IDbContextFactory<ImDbContext>>().CreateDbContext());

builder.Services.AddSingleton<ICurrentUser, CurrentUser>();
builder.Services.AddSingleton<IconSprite>();
builder.Services.AddSingleton<SecretProtector>();
builder.Services.AddSingleton<SessionCache>();
builder.Services.AddSingleton<TwoFactorTicket>();
builder.Services.AddSingleton<ActivityLogger>();
builder.Services.AddSingleton<SetupState>();
builder.Services.AddSingleton<ProcessingQueue>();
builder.Services.AddSingleton(new TesseractOcr(() => config.Current.Processing.OcrLanguages));
builder.Services.AddSingleton<SpecificationProvider>();
builder.Services.AddSingleton<DocumentReader>();
builder.Services.AddSingleton<PreviewCache>();
builder.Services.AddSingleton<InvoicePdf>();
builder.Services.AddScoped<SessionCookieEvents>();
builder.Services.AddScoped<SignInGuard>();
builder.Services.AddScoped<SignInService>();
builder.Services.AddScoped<SessionService>();
builder.Services.AddScoped<SetupService>();
builder.Services.AddScoped<ActivityService>();
builder.Services.AddScoped<BackupCatalog>();
builder.Services.AddScoped<TwoFactorService>();
builder.Services.AddScoped<UserService>();
builder.Services.AddScoped<ExternalSignInService>();
builder.Services.AddScoped<PasswordSignIn>();
builder.Services.AddSingleton<InstanceSettings>();
builder.Services.AddScoped<PublicUrl>();
builder.Services.AddScoped<OverviewService>();
builder.Services.AddScoped<FileStoreService>();
builder.Services.AddScoped<ShareService>();
builder.Services.AddScoped<DefinitionService>();
builder.Services.AddScoped<DefinitionEditor>();
builder.Services.AddScoped<DefinitionPreview>();
builder.Services.AddScoped<OutdatedDocuments>();
builder.Services.AddScoped<DefinitionLists>();
builder.Services.AddSingleton<DefinitionUpdates>();
builder.Services.AddSingleton<Completions>();
builder.Services.AddScoped<SupplierService>();
builder.Services.AddScoped<InvoiceService>();
builder.Services.AddScoped<PreviewService>();
builder.Services.AddScoped<DocumentListService>();
builder.Services.AddScoped<DocumentHistoryService>();
builder.Services.AddScoped<ExportService>();
builder.Services.AddScoped<BackupStoreFactory>();
builder.Services.AddScoped<DatabaseArchive>();
builder.Services.AddSingleton<KeyRing>();
builder.Services.AddScoped<BackupService>();
builder.Services.AddHostedService<BackupScheduler>();
builder.Services.AddScoped<FolderFactory>();
builder.Services.AddSingleton<Mailbox>();
builder.Services.AddSingleton<MailboxReader>();
builder.Services.AddScoped<MailFilingService>();
builder.Services.AddScoped<MailFilingOverview>();
builder.Services.AddScoped<IntakeService>();
builder.Services.AddScoped<ExportPlanService>();
builder.Services.AddScoped<AutomationStatus>();
builder.Services.AddScoped<ApiKeyService>();
builder.Services.AddHostedService<AutomationScheduler>();
// Planned exports deliver to webhooks: a short timeout, no cookies, redirects not followed (the address is the one the administrator gave).
builder.Services.AddHttpClient(ExportPlanService.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(60))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
builder.Services.AddHostedService<ProcessingWorker>();
builder.Services.AddHostedService<DefinitionUpdateWorker>();
builder.Services.AddHostedService<RulesUpdateWorker>();
builder.Services.AddHostedService<CompletionWorker>();
builder.Services.AddHostedService<MaintenanceService>();
builder.Services.AddScoped<SystemService>();
builder.Services.AddScoped<StorageSettings>();
builder.Services.AddScoped<SystemStatusService>();
builder.Services.AddScoped<DemoData>();
builder.Services.AddScoped<NavCounts>();
builder.Services.AddScoped<ShellFactory>();

builder.Services.AddAntiforgery(o =>
{
    o.HeaderName = "RequestVerificationToken";
    o.Cookie.SecurePolicy = SecureCookies(config);
});
builder.Services.Configure<Microsoft.AspNetCore.Mvc.CookieTempDataProviderOptions>(o => o.Cookie.SecurePolicy = SecureCookies(config));

// The Mat platform contract (MatDesign docs/PLATFORM.md, contract 2): /api, /api/health, /api/state, /api/configure, /api/actions with MAT_API_KEY or a token of
// MatIdentity, what InvoiceMesh consumes (identity.oidc, shown on Einstellungen > Verbindungen) and what it adds to a shell. InvoiceMeshPlatform describes it.
var publicUrl = MatPlatformSettings.From(builder.Configuration, InvoiceMeshPlatform.AppId).AppPublicUrl;
var platform = builder.AddMatPlatform<InvoiceMeshPlatform>(o => InvoiceMeshPlatform.Describe(o, publicUrl), o =>
{
    o.DefaultLanguage = "de";
    o.DataDirectory = dataDir;
    o.ConnectionsAccess = http => Task.FromResult(http.User.IsInRole(nameof(UserRole.Admin)));
});

builder.Services.AddAuthentication(SignInService.CookieScheme)
    .AddCookie(SignInService.CookieScheme, options =>
    {
        options.Cookie.Name = ".InvoiceMesh";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Cookie.SecurePolicy = SecureCookies(config);
        options.LoginPath = "/Account/Login";
        options.AccessDeniedPath = "/Account/AccessDenied";
        options.SlidingExpiration = false;
        options.EventsType = typeof(SessionCookieEvents);
    })
    // Sign-in through MatIdentity, only when MATIDENTITY_AUTHORITY is set (nothing changes without it); with it also the back-channel logout.
    .AddMatIdentitySignIn<InvoiceMeshIdentityUsers>(platform, o =>
    {
        o.CookieScheme = SignInService.CookieScheme;
        o.LoginPath = "/Account/Login";
        o.AccessDeniedPath = "/Account/Login?local=1&denied=1";
    });

builder.Services.AddAuthorizationBuilder()
    // Everything needs a signed-in user (administrator or user) unless a page says otherwise: a new page is closed by default.
    .SetFallbackPolicy(new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder(SignInService.CookieScheme)
        .RequireAuthenticatedUser().RequireRole(nameof(UserRole.Admin), nameof(UserRole.User)).Build())
    .AddPolicy("Admin", p => p.AddAuthenticationSchemes(SignInService.CookieScheme).RequireRole(nameof(UserRole.Admin)))
    .AddPolicy("SignedIn", p => p.AddAuthenticationSchemes(SignInService.CookieScheme).RequireAuthenticatedUser());

builder.Services.AddRazorPages(options =>
{
    options.Conventions.AuthorizeFolder("/Admin", "Admin");
    options.Conventions.AuthorizeFolder("/Account", "SignedIn");
    options.Conventions.AllowAnonymousToPage("/Account/Login");
    options.Conventions.AllowAnonymousToPage("/Account/TwoFactor");
    options.Conventions.AllowAnonymousToPage("/Account/Setup");
    options.Conventions.AllowAnonymousToPage("/Account/Reset");
    options.Conventions.AllowAnonymousToPage("/Account/AccessDenied");
    options.Conventions.AllowAnonymousToPage("/Offline");
    options.Conventions.AllowAnonymousToFolder("/Share");
})
// A non-nullable string is not "required" by itself: the pages say what is required (the star, the message, the check).
.AddMvcOptions(options =>
{
    options.SuppressImplicitRequiredAttributeForNonNullableReferenceTypes = true;
    BindingMessages.UseGerman(options.ModelBindingMessageProvider);
});

// Numbers in forms and in the query string are always written the invariant way ("12.5"); the pages show them German with Fmt.
builder.Services.Configure<RequestLocalizationOptions>(options =>
{
    options.DefaultRequestCulture = new RequestCulture(CultureInfo.InvariantCulture);
    options.SupportedCultures = [CultureInfo.InvariantCulture];
    options.SupportedUICultures = [CultureInfo.InvariantCulture];
});

builder.Services.AddTrustedProxies();
builder.Services.AddRequestLimits();

var app = builder.Build();
if (Fmt.UnknownZone is { } unknownZone)
{
    app.Logger.LogWarning("There is no time zone {Unknown}: {Zone} is used (INVOICEMESH__Server__TimeZone or TZ).", unknownZone, Fmt.Zone.Id);
}

var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Startup");

await DatabaseInitializer.InitializeAsync(app.Services, config, logger);
using (var scope = app.Services.CreateScope())
{
    await scope.ServiceProvider.GetRequiredService<DefinitionService>().EnsureDefaultsAsync();
}

app.UsePublicAddress();
app.UseRequestLocalization();
app.UseErrorAnswers(app.Environment.IsDevelopment());

// The API answers its failures itself, as JSON with a code and a message.
app.UseInvoiceApiErrors();
app.UseTextCheck();

// Signing out is a form, and after a sign-in through MatIdentity its answer goes on to MatIdentity: a browser follows that only where form-action names it.
var formTargets = platform.Authority is { } authority ? "'self' " + new Uri(authority).GetLeftPart(UriPartial.Authority) : "'self'";
app.Use(async (context, next) =>
{
    var headers = context.Response.Headers;
    headers["X-Content-Type-Options"] = "nosniff";
    headers["Referrer-Policy"] = "no-referrer";
    headers["X-Frame-Options"] = "SAMEORIGIN";
    headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
    headers["Content-Security-Policy"] =
        "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data: blob:; font-src 'self'; connect-src 'self'; manifest-src 'self'; worker-src 'self'; " +
        "frame-src 'self' blob:; object-src 'self' blob:; base-uri 'self'; form-action " + formTargets + "; frame-ancestors 'self'";
    if (context.Request.Path.StartsWithSegments("/Admin") || context.Request.Path.StartsWithSegments("/Account"))
    {
        // They show keys, codes and links that are meant to be seen once. (The same words the forms' token sets, so that it does not complain.)
        headers.CacheControl = "no-cache, no-store";
    }

    await next();
});

// The web app manifest has its own type; the service worker must never be cached by the browser, or an update would wait for days.
var contentTypes = new FileExtensionContentTypeProvider();
contentTypes.Mappings[".webmanifest"] = "application/manifest+json";
app.UseStaticFiles(new StaticFileOptions
{
    ContentTypeProvider = contentTypes,
    OnPrepareResponse = ctx =>
    {
        if (ctx.File.Name is "sw.js" or "manifest.webmanifest")
        {
            ctx.Context.Response.Headers.CacheControl = "no-cache";
        }
    },
});
app.UseRouting();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAnonymousBodyLimit();

// While there is no administrator the only page is the one that makes the first one. With MatIdentity everybody signs in there first: whoever comes back as an
// administrator is the first one, and nobody meets the setup page on the way. It stays for the others, and for a MatIdentity that does not answer.
app.Use(async (context, next) =>
{
    var path = context.Request.Path;
    if (!path.StartsWithSegments("/Account/Setup") && !path.StartsWithSegments("/health") && !path.StartsWithSegments("/api")
        && !(platform.IdentityEnabled && (path.StartsWithSegments("/Account/Login") || path.StartsWithSegments(MatIdentitySignIn.CallbackPath))) && !path.StartsWithSegments("/css")
        && !path.StartsWithSegments("/js") && !path.StartsWithSegments("/_content") && !path.StartsWithSegments("/img") && !path.StartsWithSegments("/Offline")
        && !path.Value!.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) && !path.Value.EndsWith(".webmanifest", StringComparison.OrdinalIgnoreCase)
        && path.Value != "/sw.js"
        && !await context.RequestServices.GetRequiredService<SetupState>().HasAdminAsync(context.RequestServices))
    {
        var signInFirst = platform.IdentityEnabled && context.User.Identity?.IsAuthenticated != true;
        context.Response.Redirect(!signInFirst ? "/Account/Setup"
            : HttpMethods.IsGet(context.Request.Method) ? "/Account/Login?returnUrl=" + Uri.EscapeDataString(path + context.Request.QueryString) : "/Account/Login");
        return;
    }

    await next();
});

app.UseAuthorization();
app.UseRequiredSecondFactor();

// The short form of /api/health for a monitor that only looks at the status code.
app.MapGet("/health", async (OverviewService overview, CancellationToken ct) => await overview.CanConnectAsync(ct)
    ? Results.Text("ok")
    : Results.Text("database unreachable", statusCode: StatusCodes.Status503ServiceUnavailable)).AllowAnonymous();

app.MapPost("/api/theme", async (HttpContext http, IAntiforgery antiforgery, ImDbContext db, SignInService signIn, ICurrentUser user) =>
{
    await antiforgery.ValidateRequestAsync(http);
    var theme = http.Request.Form["theme"].ToString();
    if (theme is not ("system" or "light" or "dark") || user.UserId is not { } id)
    {
        return Results.BadRequest();
    }

    var entity = await db.User.Include(u => u.Totp).FirstAsync(u => u.Id == id);
    entity.Theme = theme;
    await db.SaveChangesAsync();
    await signIn.RefreshAsync(http, entity);
    return Results.NoContent();
}).RequireAuthorization("SignedIn");

// How many of the given documents are still waiting or being processed (a list page reloads when it reaches zero).
app.MapGet("/api/invoices/status", async (string? ids, ImDbContext db) =>
{
    var list = (ids ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(s => long.TryParse(s, out var v) ? v : 0).Where(v => v > 0).Take(200).ToList();
    var pending = await db.Invoice.CountAsync(i => list.Contains(i.Id) && (i.ProcessingStatus == ProcessingStatus.Queued || i.ProcessingStatus == ProcessingStatus.Processing));
    return Results.Ok(new { pending });
});

// ------------------------------------------------------------------------------------------------ the files of a document

// The original file, exactly as it came. PDFs and images may be shown in the page (with a policy that lets nothing run); anything else is a download.
app.MapGet("/files/{id:long}/original", async (long id, HttpContext http, ImDbContext db, FileStoreService files) =>
{
    var doc = await db.Invoice.AsNoTracking().Include(i => i.OriginalFile).FirstOrDefaultAsync(i => i.Id == id);
    return doc?.OriginalFile is null ? Results.NotFound() : await FileResults.SendAsync(http, files, doc.OriginalFile, doc.FileName);
});

// A page of a document as an image (the page of the document shows them beside the values). The version is part of the address, so the browser can keep it.
app.MapGet("/files/{id:long}/page/{version}/{number:int}", async (long id, string version, int number, HttpContext http, ImDbContext db, PreviewService previews) =>
{
    if (!await db.Invoice.AnyAsync(i => i.Id == id) || previews.PageFileOf(id, version, number) is not { } page)
    {
        return Results.NotFound();
    }

    http.Response.Headers.CacheControl = "private, max-age=31536000, immutable";
    return Results.File(page.Path, page.ContentType);
});

// The XML that was inside a hybrid PDF, as it was found.
app.MapGet("/files/{id:long}/embedded", async (long id, HttpContext http, ImDbContext db, FileStoreService files) =>
{
    var doc = await db.Invoice.AsNoTracking().Include(i => i.EmbeddedXmlFile).FirstOrDefaultAsync(i => i.Id == id);
    return doc?.EmbeddedXmlFile is null ? Results.NotFound() : await FileResults.SendAsync(http, files, doc.EmbeddedXmlFile, doc.EmbeddedXmlFile.FileName, forceDownload: true);
});

// A file that is inside of an electronic invoice (a time sheet, a drawing). It comes from a stranger, so it is only ever sent as a download.
app.MapGet("/files/{id:long}/attachment/{number:int}", async (long id, int number, HttpContext http, InvoiceService invoices)
    => await invoices.AttachmentAsync(id, number, http.RequestAborted) is { } file ? Results.File(file.Bytes, "application/octet-stream", file.Name) : Results.NotFound());

// A file InvoiceMesh made (XRechnung, readable PDF).
app.MapGet("/files/generated/{fileId:long}", async (long fileId, HttpContext http, ImDbContext db, FileStoreService files) =>
{
    // The files of a deleted document are kept, but nobody gets them any more.
    var generated = await db.GeneratedFile.AsNoTracking().Include(f => f.StoredFile).FirstOrDefaultAsync(f => f.Id == fileId && db.Invoice.Any(i => i.Id == f.InvoiceId));
    return generated?.StoredFile is null ? Results.NotFound() : await FileResults.SendAsync(http, files, generated.StoredFile, generated.StoredFile.FileName);
});

// The normalized data as JSON, in the user's schema: those that count now, or those of an earlier revision.
app.MapGet("/files/{id:long}/normalized.json", async (long id, int? revision, InvoiceService invoices) =>
{
    var ctx = await invoices.LoadAsync(id, revisionNumber: revision);
    return ctx?.NormalizedJson() is { } json ? Results.File(Encoding.UTF8.GetBytes(json), "application/json", $"{InvoiceService.SafeStem(ctx.Doc)}.normalisiert.json") : Results.NotFound();
});

// The extracted data (format, semantic model as read and as corrected, raw fields) as JSON: the source side of the comparison.
app.MapGet("/files/{id:long}/extracted.json", async (long id, InvoiceService invoices) =>
{
    var ctx = await invoices.LoadAsync(id);
    return ctx?.ExtractedJson() is { } json ? Results.File(Encoding.UTF8.GetBytes(json), "application/json", $"{InvoiceService.SafeStem(ctx.Doc)}.ausgelesen.json") : Results.NotFound();
});

// The validation report as JSON or PDF. The PDF is shown in the page (the preview of the files) unless ?download asks for the file.
app.MapGet("/files/{id:long}/report.{format}", async (long id, string format, HttpContext http, InvoiceService invoices) =>
{
    var ctx = await invoices.LoadAsync(id);
    if (ctx?.ReportJson() is not { } json)
    {
        return Results.NotFound();
    }

    var stem = InvoiceService.SafeStem(ctx.Doc) + ".validierung";
    return format switch
    {
        "json" => Results.File(Encoding.UTF8.GetBytes(json), "application/json", stem + ".json"),
        "pdf" => FileResults.Pdf(http, await invoices.ValidationReportPdfAsync(ctx.Doc), stem + ".pdf"),
        _ => Results.NotFound(),
    };
});

// ------------------------------------------------------------------------------------------------ the files behind a share link

app.MapGet("/s/{token:guid}/file/{what}", async (Guid token, string what, long? fileId, HttpContext http, ShareService shares, ImDbContext db, FileStoreService files, InvoiceService invoices) =>
{
    var resolution = await shares.ResolveAsync(token, http.RequestAborted);
    if (resolution.State != ShareState.Active || resolution.Link is not { } link)
    {
        return Results.StatusCode(resolution.State == ShareState.Unknown ? 404 : 410);
    }

    if (shares.NeedsPassword(link, http))
    {
        return Results.Redirect($"/s/{token}");
    }

    http.Response.Headers["X-Robots-Tag"] = "noindex, nofollow";
    switch (what)
    {
        case "original" when link.AllowOriginal:
            var doc = await db.Invoice.AsNoTracking().Include(i => i.OriginalFile).FirstAsync(i => i.Id == link.InvoiceId);
            return await FileResults.SendAsync(http, files, doc.OriginalFile!, doc.FileName, forceDownload: true);
        case "attachment" when link.AllowOriginal && fileId is > 0 and <= int.MaxValue:
            return await invoices.AttachmentAsync(link.InvoiceId, (int)fileId.Value, http.RequestAborted) is { } attached ? Results.File(attached.Bytes, "application/octet-stream", attached.Name) : Results.NotFound();
        case "generated" when link.AllowGenerated && fileId is { } gid:
            // Only a file made from the data the page shows: one of an earlier state would contradict them.
            var generated = await GeneratedFiles.Current(db).AsNoTracking().Include(f => f.StoredFile).FirstOrDefaultAsync(f => f.Id == gid && f.InvoiceId == link.InvoiceId);
            return generated?.StoredFile is null ? Results.NotFound() : await FileResults.SendAsync(http, files, generated.StoredFile, generated.StoredFile.FileName, forceDownload: true);
        case "report" when link.AllowGenerated:
            var ctx = await invoices.LoadAsync(link.InvoiceId);
            return ctx is null ? Results.NotFound() : Results.File(await invoices.ValidationReportPdfAsync(ctx.Doc), "application/pdf", InvoiceService.SafeStem(ctx.Doc) + ".validierung.pdf");
        default:
            return Results.NotFound();
    }
}).AllowAnonymous();

// The pages of the document as pictures, for the page behind the link: those of the original only when the link shares it, the readable view always.
app.MapGet("/s/{token:guid}/page/{version}/{number:int}", async (Guid token, string version, int number, HttpContext http, ShareService shares, PreviewService previews) =>
{
    var resolution = await shares.ResolveAsync(token, http.RequestAborted);
    if (resolution.State != ShareState.Active || resolution.Link is not { } link)
    {
        return Results.StatusCode(resolution.State == ShareState.Unknown ? 404 : 410);
    }

    if (shares.NeedsPassword(link, http) || !ShareService.MayShowPage(link, version) || previews.PageFileOf(link.InvoiceId, version, number) is not { } page)
    {
        return Results.NotFound();
    }

    http.Response.Headers.CacheControl = "private, no-store";
    return Results.File(page.Path, page.ContentType);
}).AllowAnonymous();

// An address people may have kept: the profile is now chosen on the page of the exports.
app.MapGet("/Exports/Run", (long? id) => Results.LocalRedirect(id is null ? "/Exports" : $"/Exports?profile={id}")).RequireAuthorization();

app.MapInvoiceApi();
app.MapMatPlatform();
InvoiceMesh.Pages.Mappings.OldAddresses.MapOldMappingAddresses(app);
app.MapRazorPages();

await app.RunAsync();
return 0;

// The cookies are Secure on every request that came over https (UsePublicAddress says which those are); INVOICEMESH__Server__ForceSecureCookie=true makes them
// always Secure, for an installation that is never opened over http.
static CookieSecurePolicy SecureCookies(ConfigStore config) => config.Current.Server.ForceSecureCookie ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;

/// <summary>How a stored file is sent: PDFs and images may be shown inline (with a policy that lets nothing run), everything else is a download.</summary>
public static class FileResults
{
    public static async Task<IResult> SendAsync(HttpContext http, FileStoreService files, StoredFile file, string name, bool forceDownload = false)
    {
        byte[] bytes;
        try
        {
            bytes = await files.ReadAllAsync(file, http.RequestAborted);
        }
        catch (StorageException ex)
        {
            // The file is not in the store, or the NAS does not answer: the Error page says which.
            http.Items[ErrorAnswers.MessageItem] = ex.Message;
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }

        var kind = InvoiceReader.Sniff(bytes, out var mediaType, out _);
        var inline = !forceDownload && !http.Request.Query.ContainsKey("download") && kind is InvoiceMesh.Core.Formats.FileKind.Pdf or InvoiceMesh.Core.Formats.FileKind.Image && mediaType != "image/tiff";
        http.Response.Headers.CacheControl = "private, no-store";
        // A PDF viewer does not run in a sandboxed document; every other type gets the sandbox as well.
        http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; img-src 'self' data:; style-src 'unsafe-inline'; object-src 'self'" + (kind == InvoiceMesh.Core.Formats.FileKind.Pdf ? "" : "; sandbox");
        return Results.File(bytes, inline ? mediaType : kind == InvoiceMesh.Core.Formats.FileKind.Xml ? "application/xml" : "application/octet-stream", inline ? null : name);
    }

    /// <summary>A PDF InvoiceMesh made on request (the validation report): shown inline, as a file with ?download.</summary>
    public static IResult Pdf(HttpContext http, byte[] bytes, string name)
    {
        var download = http.Request.Query.ContainsKey("download");
        http.Response.Headers.CacheControl = "private, no-store";
        http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; img-src 'self' data:; style-src 'unsafe-inline'; object-src 'self'";
        return Results.File(bytes, "application/pdf", download ? name : null);
    }
}

/// <summary>The command <c>dotnet InvoiceMesh.dll --healthcheck</c>: asks the running site; exit code 0 means healthy.</summary>
public static class HealthCheck
{
    public static async Task<int> RunAsync()
    {
        var port = Environment.GetEnvironmentVariable("INVOICEMESH_PORT") ?? "2308";
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            using var response = await client.GetAsync($"http://localhost:{port}/api/health");
            return response.IsSuccessStatusCode ? 0 : 1;
        }
        catch (HttpRequestException)
        {
            return 1;
        }
        catch (TaskCanceledException)
        {
            return 1;
        }
    }
}

/// <summary>Makes the entry point visible to the tests (<c>WebApplicationFactory&lt;Program&gt;</c>).</summary>
public partial class Program;
