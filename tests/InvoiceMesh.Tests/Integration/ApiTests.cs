using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Automation;
using InvoiceMesh.Storage;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace InvoiceMesh.Tests.Integration;

/// <summary>What a program gets from the API when something is wrong: always JSON with a code and a message, and a 500 only when it is not its fault.</summary>
[Collection(IntegrationCollection.Name)]
public sealed class ApiTests : IClassFixture<AppFixture>
{
    private readonly AppFixture _app;

    public ApiTests(AppFixture app) => _app = app;

    private async Task<HttpClient> ClientAsync(bool canImport = true, bool canRead = true)
    {
        await _app.EnsureAdminAsync();
        var key = await _app.WithScopeAsync(async sp => (await sp.GetRequiredService<ApiKeyService>().CreateAsync("Test", canImport, canRead, null)).Plain);
        var client = _app.NewClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        return client;
    }

    private static async Task<(HttpStatusCode Status, string? Code, string? Message)> FailureAsync(HttpResponseMessage response)
    {
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var message = json.RootElement.GetProperty("message").GetString();
        Assert.False(string.IsNullOrWhiteSpace(message));
        return (response.StatusCode, json.RootElement.GetProperty("code").GetString(), message);
    }

    [DatabaseFact]
    public async Task Every_failure_has_a_code_and_a_message()
    {
        using var client = await ClientAsync();
        using var stranger = _app.NewClient();
        using var importer = await ClientAsync(canRead: false);

        Assert.Equal((HttpStatusCode.Unauthorized, "unauthorized"), Two(await FailureAsync(await stranger.GetAsync("/api/v1/invoices"))));
        Assert.Equal((HttpStatusCode.Forbidden, "forbidden"), Two(await FailureAsync(await importer.GetAsync("/api/v1/invoices"))));
        Assert.Equal((HttpStatusCode.NotFound, "not_found"), Two(await FailureAsync(await client.GetAsync("/api/v1/invoices/999999"))));
        Assert.Equal((HttpStatusCode.NotFound, "not_found"), Two(await FailureAsync(await client.GetAsync("/api/v1/gibt/es/nicht"))));
        Assert.Equal((HttpStatusCode.BadRequest, "bad_parameter"), Two(await FailureAsync(await client.GetAsync("/api/v1/invoices?limit=viele"))));
        Assert.Equal((HttpStatusCode.BadRequest, "bad_parameter"), Two(await FailureAsync(await client.GetAsync("/api/v1/invoices?since=gestern"))));
        Assert.Equal((HttpStatusCode.BadRequest, "bad_parameter"), Two(await FailureAsync(await client.GetAsync("/api/v1/invoices?status=fertig"))));
        Assert.Equal((HttpStatusCode.BadRequest, "no_file_name"), Two(await FailureAsync(await client.PostAsync("/api/v1/invoices", new ByteArrayContent([1, 2])))));

        // a form that is cut off in the middle is the fault of the caller
        var form = new ByteArrayContent("--x\r\nContent-Disposition: form-data; name=\"file\"; filename=\"a.xml\"\r\n\r\n<a"u8.ToArray());
        form.Headers.ContentType = MediaTypeHeaderValue.Parse("multipart/form-data; boundary=x");
        Assert.Equal(HttpStatusCode.BadRequest, (await FailureAsync(await client.PostAsync("/api/v1/invoices", form))).Status);

        static (HttpStatusCode, string?) Two((HttpStatusCode Status, string? Code, string? Message) f) => (f.Status, f.Code);
    }

    [DatabaseFact]
    public async Task An_error_of_the_application_is_a_500_in_JSON_and_a_file_that_is_not_in_the_store_a_503()
    {
        using var client = await ClientAsync();
        var (doc, original) = await _app.CreateDocumentAsync("API-500");
        await _app.WithScopeAsync(async sp => await sp.GetRequiredService<FileStoreService>().DeleteAsync(await sp.GetRequiredService<ImDbContext>().StoredFile.FirstAsync(f => f.Id == original.Id)));

        var (status, code, message) = await FailureAsync(await client.GetAsync($"/api/v1/invoices/{doc.Id}/original"));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
        Assert.Equal("storage_unavailable", code);
        Assert.Contains("liegt nicht an deiner Anfrage", message, StringComparison.Ordinal);

        await _app.WithScopeAsync(async sp => await sp.GetRequiredService<ImDbContext>().InvoiceExtraction.Where(e => e.InvoiceId == doc.Id).ExecuteUpdateAsync(s => s.SetProperty(e => e.SemanticJson, "5")));
        (status, code, message) = await FailureAsync(await client.GetAsync($"/api/v1/invoices/{doc.Id}/extracted"));
        Assert.Equal(HttpStatusCode.InternalServerError, status);
        Assert.Equal("internal_error", code);
        Assert.Contains("liegt nicht an deiner Anfrage", message, StringComparison.Ordinal);

        // a failed import is posted: the error page used to refuse it for the missing form token
        using var visitor = _app.NewClient();
        Assert.NotEqual(HttpStatusCode.BadRequest, (await visitor.PostAsync("/Error", new ByteArrayContent([1]))).StatusCode);
    }

    [DatabaseFact]
    public async Task The_files_of_a_deleted_document_are_gone_everywhere()
    {
        using var client = await ClientAsync();
        var (doc, _) = await _app.CreateDocumentAsync("API-WEG");
        var file = await _app.WithScopeAsync(async sp =>
        {
            var invoices = sp.GetRequiredService<InvoiceService>();
            var tracked = (await invoices.LoadAsync(doc.Id))!.Doc;
            return (await invoices.GeneratePdfAsync(tracked)).Id;
        });
        using var admin = _app.NewClient();
        await AppFixture.LoginAsync(admin, "admin@example.com", "Start12345");
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/files/generated/{file}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/v1/invoices/{doc.Id}/files/{file}")).StatusCode);

        await _app.WithScopeAsync(async sp =>
        {
            var invoices = sp.GetRequiredService<InvoiceService>();
            await invoices.DeleteAsync((await invoices.LoadAsync(doc.Id))!.Doc);
        });
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/files/generated/{file}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/v1/invoices/{doc.Id}/files/{file}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/v1/invoices/{doc.Id}/original")).StatusCode);
    }

    [DatabaseFact]
    public async Task The_description_names_every_address_of_the_API()
    {
        await _app.EnsureAdminAsync();
        using var client = _app.NewClient();
        using var json = JsonDocument.Parse(await client.GetStringAsync("/api/v1/openapi.json"));
        Assert.StartsWith("3.", json.RootElement.GetProperty("openapi").GetString(), StringComparison.Ordinal);
        var described = json.RootElement.GetProperty("paths").EnumerateObject()
            .SelectMany(p => p.Value.EnumerateObject().Where(m => m.Name is "get" or "post" or "put" or "delete").Select(m => $"{m.Name.ToUpperInvariant()} /{p.Name.TrimStart('/')}")).Order().ToList();

        var served = _app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Select(e => (Path: "/" + Regex.Replace(e.RoutePattern.RawText!.TrimStart('/'), @"\{(\w+):\w+\}", "{$1}"), Methods: e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? []))
            .Where(e => e.Path.StartsWith("/api/v1/", StringComparison.Ordinal) && !e.Path.Contains("**", StringComparison.Ordinal) && !e.Path.EndsWith("openapi.json", StringComparison.Ordinal))
            .SelectMany(e => e.Methods.Select(m => $"{m} {e.Path}")).Order().ToList();

        Assert.NotEmpty(served);
        Assert.Equal(served, described.Select(d => d.Contains("/api/v1", StringComparison.Ordinal) ? d : d.Replace(" /", " /api/v1/", StringComparison.Ordinal)));
    }
}
