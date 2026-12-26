using System.Net;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace InvoiceMesh.Tests.Integration;

/// <summary>The role "Anonym": a link shows one document read only, with the files it allows, for a limited time, behind a password when it has one.</summary>
[Collection(IntegrationCollection.Name)]
public sealed class ShareTests : IClassFixture<AppFixture>
{
    private readonly AppFixture _app;

    public ShareTests(AppFixture app) => _app = app;

    private async Task<(InvoiceDocument Doc, ShareLink Link)> DocumentWithLinkAsync(string name, string? password = null, bool allowOriginal = true)
    {
        await _app.EnsureAdminAsync();
        var (doc, _) = await _app.CreateDocumentAsync(name);
        var link = await _app.WithScopeAsync(async sp =>
        {
            var tracked = await sp.GetRequiredService<ImDbContext>().Invoice.FirstAsync(i => i.Id == doc.Id);
            return await sp.GetRequiredService<ShareService>().CreateAsync(tracked, allowOriginal, true, "Rechnung " + doc.InvoiceNumber, "Hallo " + name, 7, password, null);
        });
        return (doc, link);
    }

    [DatabaseFact]
    public async Task Anybody_with_the_link_sees_the_document_and_gets_its_files()
    {
        var (doc, link) = await DocumentWithLinkAsync("Offen");
        using var visitor = _app.NewClient();

        var response = await visitor.GetAsync($"/s/{link.Token}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var text = await AppFixture.TextAsync(response);
        Assert.Contains(doc.InvoiceNumber!, text);
        Assert.Contains("Hallo Offen", text);
        Assert.Contains("Beratung", text);
        Assert.DoesNotContain("/Invoices/Details", text);

        var original = await visitor.GetAsync($"/s/{link.Token}/file/original");
        Assert.Equal(HttpStatusCode.OK, original.StatusCode);
        Assert.Contains("RE-Offen", await original.Content.ReadAsStringAsync());

        var report = await visitor.GetAsync($"/s/{link.Token}/file/report");
        Assert.Equal("application/pdf", report.Content.Headers.ContentType?.MediaType);

        // the files of the document are not open to the visitor outside the link
        Assert.Equal(HttpStatusCode.Redirect, (await visitor.GetAsync($"/files/{doc.Id}/original")).StatusCode);

        var counted = await _app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().ShareLink.AsNoTracking().FirstAsync(l => l.Id == link.Id));
        Assert.Equal(1, counted.ViewCount);
    }

    [DatabaseFact]
    public async Task A_link_without_the_original_does_not_give_it()
    {
        var (_, link) = await DocumentWithLinkAsync("OhneOriginal", allowOriginal: false);
        using var visitor = _app.NewClient();
        Assert.Equal(HttpStatusCode.NotFound, (await visitor.GetAsync($"/s/{link.Token}/file/original")).StatusCode);
        Assert.DoesNotContain("/file/original", await AppFixture.TextAsync(visitor, $"/s/{link.Token}"));
    }

    [DatabaseFact]
    public async Task A_password_is_asked_first_and_wrong_ones_are_counted()
    {
        var (_, link) = await DocumentWithLinkAsync("Geheim", "Sesam-oeffne-dich");
        using var visitor = _app.NewClient();

        var gate = await AppFixture.TextAsync(visitor, $"/s/{link.Token}");
        Assert.Contains("Passwort", gate);
        Assert.DoesNotContain("Hallo Geheim", gate);
        Assert.Equal(HttpStatusCode.Redirect, (await visitor.GetAsync($"/s/{link.Token}/file/original")).StatusCode);

        var wrong = await AppFixture.PostFormAsync(visitor, $"/s/{link.Token}", new Dictionary<string, string> { ["Password"] = "falsch" }, $"/s/{link.Token}?handler=Password");
        Assert.Contains("stimmt nicht", await AppFixture.TextAsync(wrong));

        var right = await AppFixture.PostFormAsync(visitor, $"/s/{link.Token}", new Dictionary<string, string> { ["Password"] = "Sesam-oeffne-dich" }, $"/s/{link.Token}?handler=Password");
        Assert.Equal(HttpStatusCode.Redirect, right.StatusCode);
        Assert.Contains("Hallo Geheim", await AppFixture.TextAsync(visitor, $"/s/{link.Token}"));
    }

    [DatabaseFact]
    public async Task Revoked_and_unknown_links_say_so()
    {
        var (_, link) = await DocumentWithLinkAsync("Widerrufen");
        await _app.WithScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<ImDbContext>();
            var l = await db.ShareLink.FirstAsync(x => x.Id == link.Id);
            l.RevokedDate = DateTime.UtcNow;
            await db.SaveChangesAsync();
        });

        using var visitor = _app.NewClient();
        var revoked = await visitor.GetAsync($"/s/{link.Token}");
        Assert.Equal(HttpStatusCode.Gone, revoked.StatusCode);
        Assert.Contains("widerrufen", await AppFixture.TextAsync(revoked));
        Assert.Equal(HttpStatusCode.NotFound, (await visitor.GetAsync($"/s/{Guid.NewGuid()}")).StatusCode);
    }

    [DatabaseFact]
    public async Task Whoever_hands_a_document_on_can_stop_it_again_without_an_administrator()
    {
        var (doc, link) = await DocumentWithLinkAsync("Zurueck");
        var (_, other) = await DocumentWithLinkAsync("Fremd");
        await _app.CreateUserAsync("office@example.test", "Richtig-Richtig-1", UserRole.User);
        using var client = _app.NewClient();
        await AppFixture.LoginAsync(client, "office@example.test", "Richtig-Richtig-1");
        var page = $"/Invoices/Share?id={doc.Id}";
        Assert.DoesNotContain("/Admin/Shares", (await AppFixture.TextAsync(client, page)).Split("<main")[1]);

        // Only a link of this document.
        Assert.Equal(HttpStatusCode.NotFound, (await AppFixture.PostFormAsync(client, page, new Dictionary<string, string>(), $"{page}&handler=Revoke&link={other.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await AppFixture.PostFormAsync(client, page, new Dictionary<string, string>(), $"{page}&handler=Revoke&link={link.Id}")).StatusCode);
        using var visitor = _app.NewClient();
        Assert.DoesNotContain("Hallo Zurueck", await AppFixture.TextAsync(await visitor.GetAsync($"/s/{link.Token}")));
        Assert.Contains("Hallo Fremd", await AppFixture.TextAsync(await visitor.GetAsync($"/s/{other.Token}")));
    }

    [DatabaseFact]
    public async Task Only_the_files_of_the_present_data_are_offered_and_given()
    {
        var (doc, link) = await DocumentWithLinkAsync("Stand");
        Task<long> PdfAsync() => _app.WithScopeAsync(async sp =>
        {
            var invoices = sp.GetRequiredService<InvoiceService>();
            return (await invoices.GeneratePdfAsync((await invoices.LoadAsync(doc.Id))!.Doc)).Id;
        });
        var before = await PdfAsync();
        await _app.WithScopeAsync(async sp =>
        {
            var invoices = sp.GetRequiredService<InvoiceService>();
            await invoices.CorrectAsync((await invoices.LoadAsync(doc.Id))!.Doc, CorrectionScope.Source, new Dictionary<string, string?> { ["BT-27"] = "Berichtigt GmbH" }, null, null);
        });
        var after = await PdfAsync();

        using var visitor = _app.NewClient();
        var page = await AppFixture.TextAsync(visitor, $"/s/{link.Token}");
        Assert.Contains("von Berichtigt GmbH", page, StringComparison.Ordinal);
        Assert.DoesNotContain($"fileId={before}\"", page, StringComparison.Ordinal);
        Assert.Contains($"fileId={after}\"", page, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, (await visitor.GetAsync($"/s/{link.Token}/file/generated?fileId={before}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await visitor.GetAsync($"/s/{link.Token}/file/generated?fileId={after}")).StatusCode);

        // nothing of the inside: no validation, no way into the application
        Assert.DoesNotContain("Warnungen", page, StringComparison.Ordinal);
        Assert.DoesNotContain("href=\"/Invoices", page, StringComparison.Ordinal);
    }

    [DatabaseFact]
    public async Task The_pictures_of_the_pages_follow_the_rights_the_password_and_the_end_of_the_link()
    {
        await _app.EnsureAdminAsync();
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52, 0, 0, 0, 10, 0, 0, 0, 20, 8, 2, 0, 0, 0];
        async Task<ShareLink> LinkAsync(bool original, string? password)
        {
            var (_, link) = await DocumentWithLinkAsync("Seiten-" + Guid.NewGuid().ToString("N")[..6], password, original);
            // the pages as the preview service keeps them: of the original (o...) and of the readable view (x...)
            foreach (var version in new[] { "oabc", "x1-0" })
            {
                var folder = Path.Combine(_app.DataDir, "cache", "preview", $"{link.InvoiceId}", version);
                Directory.CreateDirectory(folder);
                await File.WriteAllBytesAsync(Path.Combine(folder, "page-1.png"), png);
            }

            return link;
        }

        async Task<HttpStatusCode> PageAsync(ShareLink link, string version)
        {
            using var visitor = _app.NewClient();
            return (await visitor.GetAsync($"/s/{link.Token}/page/{version}/1")).StatusCode;
        }

        var open = await LinkAsync(original: true, null);
        Assert.Equal(HttpStatusCode.OK, await PageAsync(open, "oabc"));
        Assert.Equal(HttpStatusCode.NotFound, await PageAsync(open, "..%2f..%2fkeys"));

        var data = await LinkAsync(original: false, null);
        Assert.Equal(HttpStatusCode.NotFound, await PageAsync(data, "oabc"));
        Assert.Equal(HttpStatusCode.OK, await PageAsync(data, "x1-0"));

        Assert.Equal(HttpStatusCode.NotFound, await PageAsync(await LinkAsync(true, "Sesam-oeffne-dich"), "oabc"));

        await _app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().ShareLink.Where(l => l.Id == open.Id).ExecuteUpdateAsync(s => s.SetProperty(l => l.ExpiresDate, DateTime.UtcNow.AddMinutes(-1))));
        Assert.Equal(HttpStatusCode.Gone, await PageAsync(open, "oabc"));
    }
}
