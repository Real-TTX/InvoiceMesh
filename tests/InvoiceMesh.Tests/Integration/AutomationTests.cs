using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services.Automation;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace InvoiceMesh.Tests.Integration;

/// <summary>The ways documents come in by themselves and go out by themselves: the API, a folder, planned exports into a folder and to a webhook.</summary>
[Collection(IntegrationCollection.Name)]
public sealed class AutomationTests : IClassFixture<AppFixture>
{
    private readonly AppFixture _app;

    public AutomationTests(AppFixture app) => _app = app;

    private static byte[] Sample(string number)
        => Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(Core.Samples.Bytes("xrechnung-ubl.xml")).Replace("RE-2026-0815", number, StringComparison.Ordinal));

    private Task<string> KeyAsync(bool canImport, bool canRead, DateTime? expires = null)
        => _app.WithScopeAsync(async sp => (await sp.GetRequiredService<ApiKeyService>().CreateAsync("Test", canImport, canRead, expires)).Plain);

    private HttpClient Api(string? key)
    {
        var client = _app.NewClient();
        if (key is not null)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        }

        return client;
    }

    private static MultipartFormDataContent Form(params (string Name, byte[] Bytes)[] files)
    {
        var form = new MultipartFormDataContent();
        foreach (var (name, bytes) in files)
        {
            form.Add(new ByteArrayContent(bytes), "file", name);
        }

        return form;
    }

    [DatabaseFact]
    public async Task The_API_takes_documents_with_a_key_that_may_and_gives_their_state_data_and_XRechnung()
    {
        await _app.EnsureAdminAsync();
        var full = await KeyAsync(true, true);
        var readOnly = await KeyAsync(false, true);
        var expired = await KeyAsync(true, true, DateTime.UtcNow.AddMinutes(-1));

        // without a key, with a key that may not, with one that expired
        Assert.Equal(HttpStatusCode.Unauthorized, (await Api(null).PostAsync("/api/v1/invoices", Form(("a.xml", Sample("RE-API-0"))))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Api("im_falsch").GetAsync("/api/v1/invoices")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Api(readOnly).PostAsync("/api/v1/invoices", Form(("a.xml", Sample("RE-API-0"))))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Api(expired).GetAsync("/api/v1/invoices")).StatusCode);

        // two files in a form, one as the body, and a ZIP with two more
        var posted = await Api(full).PostAsync("/api/v1/invoices", Form(("a.xml", Sample("RE-API-1")), ("leer.pdf", [])));
        Assert.Equal(HttpStatusCode.Accepted, posted.StatusCode);
        using var answer = JsonDocument.Parse(await posted.Content.ReadAsStringAsync());
        var id = answer.RootElement.GetProperty("documents")[0].GetProperty("id").GetInt64();
        Assert.Contains("leer", answer.RootElement.GetProperty("problems")[0].GetString(), StringComparison.Ordinal);

        using var raw = new ByteArrayContent(Sample("RE-API-2"));
        raw.Headers.ContentType = new MediaTypeHeaderValue("application/xml");
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/invoices") { Content = raw };
        request.Headers.Add("X-File-Name", "zwei.xml");
        Assert.Equal(HttpStatusCode.Accepted, (await Api(full).SendAsync(request)).StatusCode);

        var zip = Core.ArchiveTests.Zip(("drei.xml", Sample("RE-API-3")), ("vier.xml", Sample("RE-API-4")));
        var zipped = await Api(full).PostAsync("/api/v1/invoices", Form(("paket.zip", zip)));
        using var zipAnswer = JsonDocument.Parse(await zipped.Content.ReadAsStringAsync());
        Assert.Equal(2, zipAnswer.RootElement.GetProperty("documents").GetArrayLength());

        // a body without a name, and nothing that could be taken
        Assert.Equal(HttpStatusCode.BadRequest, (await Api(full).PostAsync("/api/v1/invoices", new ByteArrayContent([1, 2, 3]))).StatusCode);
        var nothing = await Api(full).PostAsync("/api/v1/invoices", Form(("leer.pdf", [])));
        Assert.Equal((HttpStatusCode)422, nothing.StatusCode);

        // the document knows where it came from; once processed, its data and XRechnung can be read (with a key that may read)
        var stored = await _app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().Invoice.AsNoTracking().Where(i => i.Source == InvoiceSource.Api).ToListAsync());
        Assert.Equal(4, stored.Count);
        Assert.Contains(stored, d => d.SourceDetail!.Contains("aus paket.zip: vier.xml", StringComparison.Ordinal));
        await _app.ProcessedAsync(id);

        var detail = await Api(readOnly).GetStringAsync($"/api/v1/invoices/{id}");
        Assert.Contains("\"source\":\"api\"", detail, StringComparison.Ordinal);
        Assert.Contains("\"processingStatus\":\"processed\"", detail, StringComparison.Ordinal);
        Assert.Contains("RE-API-1", await Api(readOnly).GetStringAsync($"/api/v1/invoices/{id}/normalized"), StringComparison.Ordinal);
        Assert.Contains("\"findings\"", await Api(readOnly).GetStringAsync($"/api/v1/invoices/{id}/report"), StringComparison.Ordinal);
        var xrechnung = await Api(readOnly).GetAsync($"/api/v1/invoices/{id}/xrechnung");
        Assert.Equal(HttpStatusCode.OK, xrechnung.StatusCode);
        Assert.Contains("RE-API-1", await xrechnung.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(Sample("RE-API-1"), await Api(readOnly).GetByteArrayAsync($"/api/v1/invoices/{id}/original"));
        Assert.Contains($"\"id\":{id}", await Api(readOnly).GetStringAsync("/api/v1/invoices?status=processed"), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, (await Api(readOnly).GetAsync("/api/v1/invoices/999999")).StatusCode);

        // an import-only key may not read
        Assert.Equal(HttpStatusCode.Forbidden, (await Api(await KeyAsync(true, false)).GetAsync($"/api/v1/invoices/{id}")).StatusCode);
    }

    [DatabaseFact]
    public async Task A_key_made_on_the_page_is_shown_once_and_works()
    {
        await _app.EnsureAdminAsync();
        using var admin = _app.NewClient();
        await AppFixture.LoginAsync(admin, "admin@example.com", "Start12345");

        var made = await AppFixture.PostFormAsync(admin, "/Admin/ApiKeys/Edit", new Dictionary<string, string>
        {
            ["Input.Name"] = "ERP", ["Input.CanImport"] = "true", ["Input.CanRead"] = "true", ["Input.IsEnabled"] = "true",
        });
        Assert.Equal(HttpStatusCode.Redirect, made.StatusCode);
        var page = await AppFixture.TextAsync(admin, made.Headers.Location!.ToString());
        var key = System.Text.RegularExpressions.Regex.Match(page, "value=\"(im_[A-Za-z0-9_-]{40,})\"").Groups[1].Value;
        Assert.NotEmpty(key);
        Assert.DoesNotContain(key, await AppFixture.TextAsync(admin, made.Headers.Location!.ToString()), StringComparison.Ordinal);

        Assert.Equal(HttpStatusCode.OK, (await Api(key).GetAsync("/api/v1/invoices")).StatusCode);
        foreach (var url in new[] { "/Admin/ApiKeys", "/Admin/Intake", "/Admin/Intake/Edit", "/Admin/ExportPlans", "/Admin/ExportPlans/Edit" })
        {
            Assert.Contains("<h1", await admin.GetStringAsync(url), StringComparison.Ordinal);
        }
    }

    [DatabaseFact]
    public async Task An_intake_source_is_checked_and_then_saved_from_the_page_it_was_checked_on()
    {
        await _app.EnsureAdminAsync();
        using var admin = _app.NewClient();
        await AppFixture.LoginAsync(admin, "admin@example.com", "Start12345");
        var fields = new Dictionary<string, string>
        {
            ["Input.Name"] = "Ablage", ["Input.IsEnabled"] = "true", ["Input.IntervalMinutes"] = "15", ["Input.Path"] = Path.Combine(Path.GetTempPath(), "im-ablage-" + Guid.NewGuid().ToString("N")[..8]), ["Input.Done"] = "move", ["Input.DoneFolder"] = "verarbeitet",
        };

        // a folder that is not there is said at once, and nothing is saved unless the person wants it
        var missing = await AppFixture.PostFormAsync(admin, "/Admin/Intake/Edit?kind=Folder", fields);
        Assert.Contains("Trotzdem speichern", await AppFixture.TextAsync(missing), StringComparison.Ordinal);
        Assert.False(await _app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().IntakeSource.AnyAsync(s => s.Name == "Ablage")));
        Assert.False(Directory.Exists(fields["Input.Path"]));
        Directory.CreateDirectory(fields["Input.Path"]);

        // "Prüfen" answers with the page; its form must post to the save handler again, not to the check
        var checkedPage = await AppFixture.PostFormAsync(admin, "/Admin/Intake/Edit?kind=Folder", fields, "/Admin/Intake/Edit?kind=Folder&handler=Test");
        var html = await AppFixture.TextAsync(checkedPage);
        Assert.Contains("Verbunden, der Ordner ist leer.", html, StringComparison.Ordinal);
        var form = System.Text.RegularExpressions.Regex.Match(html, "<form[^>]*class=\"mat-form[^>]*>").Value;
        var action = System.Text.RegularExpressions.Regex.Match(form, "action=\"([^\"]*)\"").Groups[1].Value;
        Assert.Equal("/Admin/Intake/Edit?kind=Folder", System.Net.WebUtility.HtmlDecode(action));

        var saved = await AppFixture.PostFormAsync(admin, "/Admin/Intake/Edit?kind=Folder", fields, System.Net.WebUtility.HtmlDecode(action));
        Assert.Equal("/Admin/Intake", AppFixture.LocationPath(saved));
        Assert.True(await _app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().IntakeSource.AnyAsync(s => s.Name == "Ablage")));
        // "Jetzt abholen" runs what the form shows, also what was not saved before
        var id = await _app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().IntakeSource.Where(s => s.Name == "Ablage").Select(s => s.Id).FirstAsync());
        var other = fields["Input.Path"] + "-neu";
        Directory.CreateDirectory(other);
        await File.WriteAllBytesAsync(Path.Combine(other, "jetzt.xml"), Sample("RE-JETZT-1"));
        File.SetLastWriteTimeUtc(Path.Combine(other, "jetzt.xml"), DateTime.UtcNow.AddMinutes(-1));
        Directory.Delete(fields["Input.Path"], recursive: true);
        fields["Input.Path"] = other;
        await AppFixture.PostFormAsync(admin, $"/Admin/Intake/Edit?id={id}", fields, $"/Admin/Intake/Edit?id={id}&handler=Run");
        var after = await AppFixture.TextAsync(admin, $"/Admin/Intake/Edit?id={id}");
        Assert.Contains("jetzt.xml", after, StringComparison.Ordinal);
        Assert.Contains("aufgenommen", after, StringComparison.Ordinal);
        Directory.Delete(other, recursive: true);
    }

    [DatabaseFact]
    public async Task A_folder_is_emptied_into_documents_with_ZIPs_unpacked_and_failures_kept_apart()
    {
        await _app.EnsureAdminAsync();
        var folder = Path.Combine(_app.DataDir, "eingang-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(folder);
        var old = DateTime.UtcNow.AddMinutes(-1);
        void Put(string name, byte[] bytes, DateTime? modified = null)
        {
            var path = Path.Combine(folder, name);
            File.WriteAllBytes(path, bytes);
            File.SetLastWriteTimeUtc(path, modified ?? old);
        }

        Put("scan.xml", Sample("RE-ORDNER-1"));
        Put("paket.zip", Core.ArchiveTests.Zip(("a.xml", Sample("RE-ORDNER-2")), ("b.xml", Sample("RE-ORDNER-3"))));
        Put("leer.pdf", []);
        Put("noch-im-schreiben.xml", Sample("RE-ORDNER-4"), DateTime.UtcNow);

        var source = await _app.WithScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<ImDbContext>();
            var s = db.IntakeSource.Add(new IntakeSource { Name = "Scanner", Kind = IntakeKind.Folder, Path = folder, DoneFolder = "verarbeitet", IsEnabled = false }).Entity;
            await db.SaveChangesAsync();
            return s.Id;
        });

        var outcome = await _app.WithScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<ImDbContext>();
            return await sp.GetRequiredService<IntakeService>().RunAsync(await db.IntakeSource.FirstAsync(s => s.Id == source), manual: true);
        });

        Assert.Equal(3, outcome.Added.Count);
        Assert.Single(outcome.Problems);
        Assert.Equal(["noch-im-schreiben.xml"], Directory.GetFiles(folder).Select(Path.GetFileName));
        Assert.Equal(2, Directory.GetFiles(Path.Combine(folder, "verarbeitet")).Length);
        Assert.Single(Directory.GetFiles(Path.Combine(folder, "fehler")));

        var saved = await _app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().IntakeSource.AsNoTracking().FirstAsync(s => s.Id == source));
        Assert.True(saved.LastRunOk);
        Assert.Equal(3, saved.LastCount);
        Assert.Contains("3 Belege", saved.LastStatus, StringComparison.Ordinal);

        var docs = await _app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().Invoice.AsNoTracking().Where(i => i.Source == InvoiceSource.Folder).ToListAsync());
        Assert.Equal(3, docs.Count);
        Assert.All(docs, d => Assert.StartsWith("Scanner: ", d.SourceDetail, StringComparison.Ordinal));

        // what became of each file stands beside the settings
        var items = await _app.WithScopeAsync(sp => sp.GetRequiredService<IntakeService>().ItemsAsync(source, 10));
        Assert.Equal(IntakeState.SetAside, items.Single(i => i.Name == "leer.pdf").State);
        Assert.Contains("leer", items.Single(i => i.Name == "leer.pdf").Message, StringComparison.Ordinal);
        Assert.Equal(2, items.Single(i => i.Name == "paket.zip").DocumentCount);

        // a share that cannot be reached is a failure of the run, written down, not an exception
        var broken = await _app.WithScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<ImDbContext>();
            var s = db.IntakeSource.Add(new IntakeSource { Name = "Kaputt", Kind = IntakeKind.Smb, Host = "127.0.0.1", Share = "nichts", Path = "x", IsEnabled = false, UserName = "x" }).Entity;
            await db.SaveChangesAsync();
            await sp.GetRequiredService<IntakeService>().RunAsync(s, manual: true);
            return s;
        });
        Assert.False(broken.LastRunOk);
        Assert.Contains("127.0.0.1", broken.LastStatus, StringComparison.Ordinal);
    }

    [DatabaseFact]
    public async Task A_planned_export_delivers_what_is_new_into_a_folder_and_to_a_webhook()
    {
        await _app.EnsureAdminAsync();

        // documents of other tests of this class that are still waiting would turn up as "new" in the middle of this test
        await _app.WaitForQueueAsync();

        await _app.CreateDocumentAsync("PLAN-1");
        var folder = Path.Combine(_app.DataDir, "exporte-" + Guid.NewGuid().ToString("N")[..6]);
        var profile = await _app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().ExportProfile.Where(e => e.Name == "CSV je Rechnung").Select(e => e.Id).FirstAsync());

        async Task<(ExportPlanService.RunResult Result, ExportPlan Plan)> RunAsync(ExportPlan plan)
            => await _app.WithScopeAsync(async sp =>
            {
                var db = sp.GetRequiredService<ImDbContext>();
                var tracked = plan.Id == 0 ? db.ExportPlan.Add(plan).Entity : await db.ExportPlan.FirstAsync(p => p.Id == plan.Id);
                await db.SaveChangesAsync();
                var result = await sp.GetRequiredService<ExportPlanService>().RunAsync(tracked, manual: true);
                return (result, tracked);
            });

        var (first, plan) = await RunAsync(new ExportPlan { Name = "Buchhaltung", ExportProfileId = profile, Delivery = DeliveryKind.Folder, Path = folder, Days = 1, IsEnabled = false });
        Assert.True(first.Ok, first.Message);
        Assert.True(first.Count >= 1);
        var file = Assert.Single(Directory.GetFiles(folder));
        Assert.Contains("RE-PLAN-1", await File.ReadAllTextAsync(file), StringComparison.Ordinal);

        // nothing new: no file
        var (second, _) = await RunAsync(plan);
        Assert.True(second.Ok);
        Assert.Equal(0, second.Count);
        Assert.Single(Directory.GetFiles(folder));

        // a new document is new again
        await _app.CreateDocumentAsync("PLAN-2");
        var (third, _) = await RunAsync(plan);
        Assert.Equal(1, third.Count);

        // a webhook gets the file with its name and the header of the plan
        var received = new List<(string? Authorization, string? Disposition, string Body)>();
        var hook = WebApplication.CreateSlimBuilder();
        hook.WebHost.UseUrls("http://127.0.0.1:0");
        await using var server = hook.Build();
        server.MapPost("/hook", async (HttpRequest r) =>
        {
            using var reader = new StreamReader(r.Body);
            received.Add((r.Headers.Authorization, r.Headers.ContentDisposition, await reader.ReadToEndAsync()));
            return Results.Ok();
        });
        await server.StartAsync();
        var url = server.Urls.First() + "/hook";

        var secret = await _app.WithScopeAsync(sp => Task.FromResult(sp.GetRequiredService<InvoiceMesh.Configuration.SecretProtector>().Protect("Bearer geheim")));
        var webhook = new ExportPlan
        {
            Name = "ERP", ExportProfileId = profile, Delivery = DeliveryKind.Webhook, Url = url, HeaderName = "Authorization", HeaderValueProtected = secret,
            Selection = ExportSelection.LastDays, Days = 1, IsEnabled = false,
        };
        var (pushed, _) = await RunAsync(webhook);
        Assert.True(pushed.Ok, pushed.Message);
        var (authorization, disposition, body) = Assert.Single(received);
        Assert.Equal("Bearer geheim", authorization);
        Assert.Contains(".csv", disposition, StringComparison.Ordinal);
        Assert.Contains("RE-PLAN-2", body, StringComparison.Ordinal);

        // an address that does not answer is a failed run, tried again soon
        var (failed, failedPlan) = await RunAsync(new ExportPlan { Name = "Weg", ExportProfileId = profile, Delivery = DeliveryKind.Webhook, Url = "http://127.0.0.1:1/x", Selection = ExportSelection.LastDays, Days = 1, IsEnabled = false });
        Assert.False(failed.Ok);
        Assert.Equal(1, failedPlan.FailedAttempts);
    }

    [DatabaseFact]
    public async Task A_file_that_cannot_be_read_does_not_hold_up_the_others_and_is_set_aside()
    {
        await _app.EnsureAdminAsync();
        var folder = Path.Combine(_app.DataDir, "eingang-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(folder);
        var locked = Path.Combine(folder, "a-gesperrt.xml");
        File.WriteAllBytes(locked, Sample("RE-SPERRE-1"));
        File.WriteAllBytes(Path.Combine(folder, "b-gut.xml"), Sample("RE-SPERRE-2"));
        File.SetLastWriteTimeUtc(locked, DateTime.UtcNow.AddMinutes(-2));
        File.SetLastWriteTimeUtc(Path.Combine(folder, "b-gut.xml"), DateTime.UtcNow.AddMinutes(-1));
        var id = await _app.WithScopeAsync(async sp =>
        {
            var source = new IntakeSource { Name = "Sperre", Kind = IntakeKind.Folder, Path = folder, DoneFolder = "verarbeitet", IsEnabled = false };
            await sp.GetRequiredService<IntakeService>().SaveAsync(source);
            return source.Id;
        });
        Task<IntakeOutcome> RunAsync() => _app.WithScopeAsync(async sp =>
        {
            var intake = sp.GetRequiredService<IntakeService>();
            return await intake.RunAsync((await intake.FindAsync(id))!, manual: true);
        });

        await using (new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var first = await RunAsync();
            Assert.Equal("b-gut.xml", Assert.Single(first.Added).Document.FileName);
            Assert.Contains("a-gesperrt.xml", Assert.Single(first.Problems), StringComparison.Ordinal);
            for (var attempt = 1; attempt < IntakeService.MaxAttempts; attempt++)
            {
                await RunAsync();
            }

            var item = (await _app.WithScopeAsync(sp => sp.GetRequiredService<IntakeService>().ItemsAsync(id, 10))).Single(i => i.Name == "a-gesperrt.xml");
            Assert.Equal(IntakeState.SetAside, item.State);
            Assert.Equal(IntakeService.MaxAttempts, item.Attempts);
        }

        // no more attempts: it goes to the others that failed, where a person finds it
        Assert.Empty((await RunAsync()).Added);
        Assert.Empty(Directory.GetFiles(folder));
        Assert.Single(Directory.GetFiles(Path.Combine(folder, IntakeService.FailedFolder)));

        // a damaged ZIP is named once, not twice
        var zip = Path.Combine(folder, "kaputt.zip");
        File.WriteAllBytes(zip, [0x50, 0x4B, 0x03, 0x04, 1, 2, 3]);
        File.SetLastWriteTimeUtc(zip, DateTime.UtcNow.AddMinutes(-1));
        await RunAsync();
        var damaged = (await _app.WithScopeAsync(sp => sp.GetRequiredService<IntakeService>().ItemsAsync(id, 10))).Single(i => i.Name == "kaputt.zip");
        Assert.Equal(IntakeState.SetAside, damaged.State);
        Assert.Equal("Das ZIP ist beschädigt und lässt sich nicht öffnen.", damaged.Message);
    }

    private Task<long> ProfileAsync(string name) => _app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().ExportProfile.Where(e => e.Name == name).Select(e => e.Id).FirstAsync());

    private Task<ExportPlanService.RunResult> RunPlanAsync(long id) => _app.WithScopeAsync(async sp =>
    {
        var plans = sp.GetRequiredService<ExportPlanService>();
        return await plans.RunAsync((await plans.FindAsync(id))!, manual: true);
    });

    private Task<long> SavePlanAsync(ExportPlan plan) => _app.WithScopeAsync(async sp =>
    {
        await sp.GetRequiredService<ExportPlanService>().SaveAsync(plan);
        return plan.Id;
    });

    private Task CorrectAsync(long invoice, string key, string value) => _app.WithScopeAsync(async sp =>
    {
        var invoices = sp.GetRequiredService<InvoiceMesh.Services.InvoiceService>();
        await invoices.CorrectAsync((await invoices.LoadAsync(invoice))!.Doc, CorrectionScope.Source, new Dictionary<string, string?> { [key] = value }, null, null);
    });

    [DatabaseFact]
    public async Task A_document_corrected_after_its_delivery_is_delivered_again_and_marked_as_changed()
    {
        await _app.EnsureAdminAsync();
        await _app.WaitForQueueAsync();
        var (doc, _) = await _app.CreateDocumentAsync("ERNEUT-1");
        var (other, _) = await _app.CreateDocumentAsync("ERNEUT-2");
        var folder = Path.Combine(_app.DataDir, "exporte-" + Guid.NewGuid().ToString("N")[..6]);
        var again = await SavePlanAsync(new ExportPlan { Name = "Mit Änderungen", ExportProfileId = await ProfileAsync("CSV je Rechnung"), Delivery = DeliveryKind.Folder, Path = folder, Days = 1, IsEnabled = false });
        var once = await SavePlanAsync(new ExportPlan { Name = "Nur einmal", ExportProfileId = await ProfileAsync("CSV je Rechnung"), Delivery = DeliveryKind.Folder, Path = folder + "-einmal", Days = 1, Selection = ExportSelection.OnlyNew, IsEnabled = false });
        Assert.True((await RunPlanAsync(again)).Count >= 2);
        Assert.True((await RunPlanAsync(once)).Count >= 2);
        foreach (var f in Directory.GetFiles(folder))
        {
            File.Delete(f);
        }

        await CorrectAsync(doc.Id, "BT-27", "Berichtigt GmbH");
        var second = await RunPlanAsync(again);
        Assert.True(second.Ok, second.Message);
        Assert.Equal((1, 1), (second.Count, second.Changed));
        var text = await File.ReadAllTextAsync(Assert.Single(Directory.GetFiles(folder)));
        Assert.Contains("Berichtigt GmbH", text, StringComparison.Ordinal);
        Assert.Contains("geändert", text, StringComparison.Ordinal);
        Assert.DoesNotContain("RE-ERNEUT-2", text, StringComparison.Ordinal);

        // a plan that delivers everything once does not
        Assert.Equal(0, (await RunPlanAsync(once)).Count);

        // made again without another result: nothing to deliver
        await _app.WithScopeAsync(async sp =>
        {
            var invoices = sp.GetRequiredService<InvoiceMesh.Services.InvoiceService>();
            await invoices.RenormalizeAsync((await invoices.LoadAsync(other.Id))!.Doc, null);
        });
        Assert.Equal(0, (await RunPlanAsync(again)).Count);

        // the runs are written down
        var runs = await _app.WithScopeAsync(sp => sp.GetRequiredService<ExportPlanService>().RunsAsync(again, 10));
        Assert.Equal(3, runs.Count);
        Assert.Equal(1, runs[1].ChangedCount);
    }

    [DatabaseFact]
    public async Task An_invalid_document_comes_when_it_is_valid_and_does_not_get_lost()
    {
        await _app.EnsureAdminAsync();
        await _app.WaitForQueueAsync();
        var (doc, _) = await _app.CreateDocumentAsync("SPAETER-1");
        var plan = await SavePlanAsync(new ExportPlan { Name = "Nur gültige", ExportProfileId = await ProfileAsync("CSV je Rechnung"), Delivery = DeliveryKind.Folder, Path = Path.Combine(_app.DataDir, "exporte-" + Guid.NewGuid().ToString("N")[..6]), Days = 1, OnlyValid = true, IsEnabled = false });
        await RunPlanAsync(plan);

        await CorrectAsync(doc.Id, "BT-112", "1.00");
        var broken = await RunPlanAsync(plan);
        Assert.Equal(0, broken.Count);
        Assert.Equal(1, broken.Invalid);
        Assert.Contains("wartet auf eine Korrektur", broken.Message, StringComparison.Ordinal);

        await CorrectAsync(doc.Id, "BT-112", "1243.50");
        await CorrectAsync(doc.Id, "BT-27", "Später GmbH");
        Assert.Equal(1, (await RunPlanAsync(plan)).Count);
    }

    [DatabaseFact]
    public async Task A_plan_with_an_umlaut_reaches_its_address_and_the_check_sends_what_the_delivery_sends()
    {
        await _app.EnsureAdminAsync();
        await _app.CreateDocumentAsync("UMLAUT-1");
        var headers = new List<Dictionary<string, string>>();
        var hook = WebApplication.CreateSlimBuilder();
        hook.WebHost.UseUrls("http://127.0.0.1:0");
        await using var server = hook.Build();
        server.MapPost("/hook", (HttpRequest r) =>
        {
            headers.Add(r.Headers.ToDictionary(h => h.Key, h => h.Value.ToString(), StringComparer.OrdinalIgnoreCase));
            return Results.Ok();
        });
        await server.StartAsync();

        var plan = new ExportPlan { Name = "Täglich für Köln", ExportProfileId = await ProfileAsync("JSON (vollständig)"), Delivery = DeliveryKind.Webhook, Url = server.Urls.First() + "/hook", Selection = ExportSelection.LastDays, Days = 1, IsEnabled = false };
        var check = await _app.WithScopeAsync(sp => sp.GetRequiredService<ExportPlanService>().CheckAsync(plan));
        Assert.True(check.Ok, check.Message);
        var result = await RunPlanAsync(await SavePlanAsync(plan));
        Assert.True(result.Ok, result.Message);

        Assert.Equal(2, headers.Count);
        Assert.All(headers, h => Assert.Equal("Täglich für Köln", Uri.UnescapeDataString(h["X-InvoiceMesh-Export"])));
        Assert.Equal(headers[0].Keys.Where(k => k.StartsWith("X-InvoiceMesh", StringComparison.OrdinalIgnoreCase)).Except(["X-InvoiceMesh-Test"], StringComparer.OrdinalIgnoreCase).Order(),
            headers[1].Keys.Where(k => k.StartsWith("X-InvoiceMesh", StringComparison.OrdinalIgnoreCase)).Order());
        Assert.Contains("vollst%C3%A4ndig", headers[1]["Content-Disposition"], StringComparison.OrdinalIgnoreCase);
    }

    [DatabaseFact]
    public async Task A_plan_or_a_source_that_fails_does_not_stop_the_ones_after_it()
    {
        await _app.EnsureAdminAsync();
        await _app.CreateDocumentAsync("REIHE-1");
        var folder = Path.Combine(_app.DataDir, "reihe-" + Guid.NewGuid().ToString("N")[..6]);
        var profile = await ProfileAsync("CSV je Rechnung");
        var due = DateTime.UtcNow.AddMinutes(-5);
        var (bad, good, badSource, goodSource) = await _app.WithScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<ImDbContext>();
            var first = db.ExportPlan.Add(new ExportPlan { Name = "Schlecht", ExportProfileId = profile, Delivery = DeliveryKind.Webhook, Url = "das ist keine Adresse", Selection = ExportSelection.LastDays, Days = 1, NextRunDate = due.AddMinutes(-1) }).Entity;
            var second = db.ExportPlan.Add(new ExportPlan { Name = "Gut", ExportProfileId = profile, Delivery = DeliveryKind.Folder, Path = folder, Selection = ExportSelection.LastDays, Days = 1, NextRunDate = due }).Entity;
            var third = db.IntakeSource.Add(new IntakeSource { Name = "Ohne Server", Kind = IntakeKind.Mailbox, Host = null, Port = 0, NextRunDate = due.AddMinutes(-1) }).Entity;
            Directory.CreateDirectory(folder + "-ein");
            var fourth = db.IntakeSource.Add(new IntakeSource { Name = "Gut", Kind = IntakeKind.Folder, Path = folder + "-ein", NextRunDate = due }).Entity;
            await db.SaveChangesAsync();
            return (first.Id, second.Id, third.Id, fourth.Id);
        });

        await _app.WithScopeAsync(sp => sp.GetRequiredService<ExportPlanService>().RunDueAsync());
        await _app.WithScopeAsync(sp => sp.GetRequiredService<IntakeService>().RunDueAsync());

        await _app.WithScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<ImDbContext>();
            Assert.False((await db.ExportPlan.AsNoTracking().FirstAsync(p => p.Id == bad)).LastRunOk);
            Assert.True((await db.ExportPlan.AsNoTracking().FirstAsync(p => p.Id == good)).LastRunOk);
            Assert.Single(Directory.GetFiles(folder));
            Assert.False((await db.IntakeSource.AsNoTracking().FirstAsync(p => p.Id == badSource)).LastRunOk);
            Assert.NotNull((await db.IntakeSource.AsNoTracking().FirstAsync(p => p.Id == goodSource)).LastRunDate);
            await db.ExportPlan.Where(p => p.Id == bad || p.Id == good).ExecuteDeleteAsync();
            await db.IntakeSource.Where(p => p.Id == badSource || p.Id == goodSource).ExecuteDeleteAsync();
        });
    }
}
