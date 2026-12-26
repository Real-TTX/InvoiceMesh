using System.Net;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Automation;
using InvoiceMesh.Services.Processing;
using InvoiceMesh.Storage;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace InvoiceMesh.Tests.Integration;

/// <summary>What the application believes about a request, how it answers errors, and whether its health check is honest.</summary>
[Collection(IntegrationCollection.Name)]
public sealed class RequestSecurityTests : IClassFixture<AppFixture>
{
    private readonly AppFixture _app;

    public RequestSecurityTests(AppFixture app) => _app = app;

    private HttpClient ClientFor(string address) => _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, BaseAddress = new Uri(address) });

    [DatabaseFact]
    public async Task Over_a_public_https_address_every_cookie_is_secure_and_the_browser_stays_on_https()
    {
        await _app.EnsureAdminAsync();
        var instance = _app.Services.GetRequiredService<InstanceSettings>();
        Assert.True(instance.SetPublicUrl("https://invoices.example.test"));
        try
        {
            // The proxy forgot to say that it speaks https: the address of the installation is enough.
            using var visitor = ClientFor("http://invoices.example.test");
            var page = await visitor.GetAsync("/Account/Login");
            Assert.Equal("max-age=31536000", page.Headers.GetValues("Strict-Transport-Security").Single());
            Assert.All(page.Headers.GetValues("Set-Cookie"), cookie => Assert.Contains("; secure", cookie));

            // Over the address in the LAN it is http and stays usable.
            using var lan = ClientFor("http://10.1.2.3:2308");
            var local = await lan.GetAsync("/Account/Login");
            Assert.False(local.Headers.Contains("Strict-Transport-Security"));
            Assert.All(local.Headers.GetValues("Set-Cookie"), cookie => Assert.DoesNotContain("; secure", cookie));
        }
        finally
        {
            instance.SetPublicUrl("");
        }
    }

    [DatabaseFact]
    public async Task A_foreign_host_name_never_gets_into_a_redirect()
    {
        await _app.EnsureAdminAsync();
        using var client = _app.NewClient();
        var request = new HttpRequestMessage(HttpMethod.Get, "/Invoices?x=1");
        request.Headers.Add("X-Forwarded-Host", "evil.example");
        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/Account/Login?ReturnUrl=%2FInvoices%3Fx%3D1", response.Headers.Location!.OriginalString);
    }

    [DatabaseFact]
    public async Task Health_is_bad_while_the_database_is_away()
    {
        await _app.EnsureAdminAsync();
        using var client = _app.NewClient();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);

        await ServerAsync($"ALTER DATABASE \"{_app.DatabaseName}\" ALLOW_CONNECTIONS false");
        try
        {
            await ServerAsync($"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '{_app.DatabaseName}'");
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/health")).StatusCode);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/api/health")).StatusCode);
        }
        finally
        {
            await ServerAsync($"ALTER DATABASE \"{_app.DatabaseName}\" ALLOW_CONNECTIONS true");
        }

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
    }

    [DatabaseFact]
    public async Task A_document_waits_for_a_database_that_is_away_and_goes_on_by_itself()
    {
        await _app.EnsureAdminAsync();
        var id = (await _app.CreateDocumentAsync("CUT")).Document.Id;
        await _app.WaitForQueueAsync();

        // Waiting in the table; into the queue it gets while the database is away.
        await _app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().Invoice.Where(i => i.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.ProcessingStatus, ProcessingStatus.Queued).SetProperty(i => i.InvoiceNumber, (string?)null)));

        await ServerAsync($"ALTER DATABASE \"{_app.DatabaseName}\" ALLOW_CONNECTIONS false");
        try
        {
            await ServerAsync($"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '{_app.DatabaseName}'");
            _app.Services.GetRequiredService<ProcessingQueue>().Enqueue(id);
            await Task.Delay(1500);
        }
        finally
        {
            await ServerAsync($"ALTER DATABASE \"{_app.DatabaseName}\" ALLOW_CONNECTIONS true");
        }

        for (var i = 0; ; i++)
        {
            var doc = await _app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().Invoice.AsNoTracking().FirstAsync(d => d.Id == id));
            if (doc.ProcessingStatus == ProcessingStatus.Processed)
            {
                Assert.Equal("RE-CUT", doc.InvoiceNumber);
                Assert.Equal(0, doc.ProcessingAttempts);
                break;
            }

            Assert.True(i < 100, $"{doc.ProcessingStatus} {doc.ProcessingError}");
            await Task.Delay(200);
        }
    }

    [DatabaseFact]
    public async Task The_api_answers_an_error_of_its_own_as_json_with_the_true_status()
    {
        await _app.EnsureAdminAsync();
        var key = await _app.WithScopeAsync(async sp => (await sp.GetRequiredService<ApiKeyService>().CreateAsync("Test", canImport: true, canRead: true, null)).Plain);
        using var client = _app.NewClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", key);

        // The folder of the files is a file: nothing can be stored.
        var folder = Path.Combine(_app.DataDir, "files");
        var aside = folder + "-aside";
        if (Directory.Exists(folder)) { Directory.Move(folder, aside); }
        await File.WriteAllTextAsync(folder, "");
        try
        {
            var response = await client.PostAsync("/api/v1/invoices?fileName=neu.xml", new ByteArrayContent(Core.Samples.Bytes("xrechnung-ubl.xml")));
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
            Assert.Contains("\"storage_unavailable\"", await response.Content.ReadAsStringAsync());
        }
        finally
        {
            File.Delete(folder);
            if (Directory.Exists(aside)) { Directory.Move(aside, folder); }
        }

        // An error nobody expected: a table is missing.
        await _app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().Database.ExecuteSqlRawAsync("ALTER TABLE \"Invoice\" RENAME TO \"InvoiceAway\""));
        try
        {
            var response = await client.GetAsync("/api/v1/invoices");
            Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
            Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
            Assert.Contains("\"error\"", await response.Content.ReadAsStringAsync());
        }
        finally
        {
            await _app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().Database.ExecuteSqlRawAsync("ALTER TABLE \"InvoiceAway\" RENAME TO \"Invoice\""));
        }
    }

    [DatabaseFact]
    public async Task A_character_no_text_can_hold_is_a_wrong_request_and_no_error_of_the_application()
    {
        await _app.EnsureAdminAsync();
        using var client = _app.NewClient();
        await AppFixture.LoginAsync(client, "admin@example.com", "Start12345");
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/Invoices?q=%00")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/Invoices?q=%27%25_")).StatusCode);
    }

    [DatabaseFact]
    public async Task A_missing_original_is_a_sentence_and_not_an_error_page_of_the_server()
    {
        await _app.EnsureAdminAsync();
        await _app.CreateUserAsync("reader@example.test", "Richtig-Richtig-1", UserRole.User);
        var (document, original) = await _app.CreateDocumentAsync("missing-original");
        await _app.WithScopeAsync(async sp => await sp.GetRequiredService<FileStoreService>().DeleteAsync(original));
        using var client = _app.NewClient();
        await AppFixture.LoginAsync(client, "reader@example.test", "Richtig-Richtig-1");

        var response = await client.GetAsync($"/files/{document.Id}/original");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains("Gerade nicht erreichbar", await AppFixture.TextAsync(response));

        // The page of the original says it in its place, with what is known of the file.
        var page = await client.GetAsync($"/Invoices/Original?id={document.Id}");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains("Die Datei fehlt im Speicher.", await AppFixture.TextAsync(page));
    }

    private static async Task ServerAsync(string sql)
    {
        var b = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable(AppFixture.Variable)) { Database = "postgres", Pooling = false };
        await using var connection = new NpgsqlConnection(b.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }
}
