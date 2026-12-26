using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Automation;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace InvoiceMesh.Tests.Integration;

/// <summary>
/// What comes in and goes out by itself when something goes wrong: no document gets lost, none comes twice, and the person who can set it right learns of it.
/// </summary>
[Collection(IntegrationCollection.Name)]
public sealed class ExchangeSafetyTests(AppFixture app) : IClassFixture<AppFixture>
{
    private const string Away = "Der Speicher von InvoiceMesh ist nicht erreichbar.";

    private static byte[] Sample(string number)
        => Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(Core.Samples.Bytes("xrechnung-ubl.xml")).Replace("RE-2026-0815", number, StringComparison.Ordinal));

    private string NewFolder(string name)
    {
        var folder = Path.Combine(app.DataDir, $"{name}-{Guid.NewGuid().ToString("N")[..6]}");
        Directory.CreateDirectory(folder);
        return folder;
    }

    private static void Put(string folder, string name, byte[] bytes)
    {
        var path = Path.Combine(folder, name);
        File.WriteAllBytes(path, bytes);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-1));
    }

    // ------------------------------------------------------------------------------------------------ a storage that takes nothing

    private string Files => Path.Combine(app.DataDir, "files");

    /// <summary>
    /// A file stands where the folder of the documents should be: nothing can be stored. First everything that waits is processed: the worker writes into the folder as well and would make it
    /// again at once.
    /// </summary>
    private async Task BreakStorageAsync()
    {
        await app.WaitForQueueAsync();
        Directory.CreateDirectory(Files);
        Directory.Move(Files, Files + "-weg");
        File.WriteAllText(Files, "kein Ordner");
    }

    private void BreakStorage() => Task.Run(BreakStorageAsync).Wait();

    private void RepairStorage()
    {
        if (Directory.Exists(Files + "-weg"))
        {
            File.Delete(Files);
            Directory.Move(Files + "-weg", Files);
        }
    }

    // ------------------------------------------------------------------------------------------------ intakes and plans

    private Task<long> SaveSourceAsync(IntakeSource source) => app.WithScopeAsync(async sp =>
    {
        await sp.GetRequiredService<IntakeService>().SaveAsync(source);
        return source.Id;
    });

    private Task<IntakeOutcome> FetchAsync(long source) => app.WithScopeAsync(async sp =>
    {
        var intake = sp.GetRequiredService<IntakeService>();
        return await intake.RunAsync((await intake.FindAsync(source))!, manual: true);
    });

    private Task<IntakeSource> SourceAsync(long id) => app.WithScopeAsync(async sp => (await sp.GetRequiredService<IntakeService>().FindAsync(id))!);

    private Task<List<IntakeItem>> ItemsAsync(long source) => app.WithScopeAsync(sp => sp.GetRequiredService<IntakeService>().ItemsAsync(source, 20));

    private Task<long> ProfileAsync(string name = "CSV je Rechnung") => app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().ExportProfile.Where(e => e.Name == name).Select(e => e.Id).FirstAsync());

    private Task<long> SavePlanAsync(ExportPlan plan) => app.WithScopeAsync(async sp =>
    {
        await sp.GetRequiredService<ExportPlanService>().SaveAsync(plan);
        return plan.Id;
    });

    private Task<ExportPlanService.RunResult> RunPlanAsync(long id) => app.WithScopeAsync(async sp =>
    {
        var plans = sp.GetRequiredService<ExportPlanService>();
        return await plans.RunAsync((await plans.FindAsync(id))!, manual: true);
    });

    private Task CorrectAsync(long invoice, string key, string value) => app.WithScopeAsync(async sp =>
    {
        var invoices = sp.GetRequiredService<InvoiceService>();
        await invoices.CorrectAsync((await invoices.LoadAsync(invoice))!.Doc, CorrectionScope.Source, new Dictionary<string, string?> { [key] = value }, null, null);
    });

    private async Task<HttpClient> AdminAsync()
    {
        await app.EnsureAdminAsync();
        var admin = app.NewClient();
        await AppFixture.LoginAsync(admin, "admin@example.com", "Start12345");
        return admin;
    }

    /// <summary>An address that takes exports, and what it got: the headers of each request.</summary>
    private static async Task<(WebApplication Server, string Url, List<Dictionary<string, string>> Received)> HookAsync(Func<Task>? before = null)
    {
        var received = new List<Dictionary<string, string>>();
        var hook = WebApplication.CreateSlimBuilder();
        hook.WebHost.UseUrls("http://127.0.0.1:0");
        var server = hook.Build();
        server.MapPost("/hook", async (HttpRequest r) =>
        {
            received.Add(r.Headers.ToDictionary(h => h.Key, h => h.Value.ToString(), StringComparer.OrdinalIgnoreCase));
            await (before?.Invoke() ?? Task.CompletedTask);
            return Results.Ok();
        });
        await server.StartAsync();
        return (server, server.Urls.First() + "/hook", received);
    }

    // ------------------------------------------------------------------------------------------------ OPS-02: no file is replaced

    [Fact]
    public async Task A_file_in_a_folder_is_never_replaced_and_the_new_one_says_what_it_is_called()
    {
        var path = Path.Combine(Path.GetTempPath(), "im-frei-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var folder = new LocalFolder(path, own: true);
            Assert.Equal("export.csv", await folder.WriteAsync("export.csv", "eins"u8.ToArray()));
            Assert.Equal("export-2.csv", await folder.WriteAsync("export.csv", "zwei"u8.ToArray()));
            Assert.Equal("export-3.csv", await folder.WriteAsync("export.csv", "drei"u8.ToArray()));
            Assert.Equal(["export-2.csv", "export-3.csv", "export.csv"], Directory.GetFiles(path).Select(Path.GetFileName).Order(StringComparer.Ordinal));
            Assert.Equal("eins", await File.ReadAllTextAsync(Path.Combine(path, "export.csv")));
            Assert.Equal("drei", await File.ReadAllTextAsync(Path.Combine(path, "export-3.csv")));
        }
        finally
        {
            Directory.Delete(path, recursive: true);
        }
    }

    [DatabaseFact]
    public async Task Two_plans_with_the_same_profile_and_folder_leave_two_files_and_each_run_knows_its_own()
    {
        await app.EnsureAdminAsync();
        await app.WaitForQueueAsync();
        await app.CreateDocumentAsync("ZWEI-1");
        var folder = NewFolder("exporte");
        var profile = await ProfileAsync();
        var names = new List<string>();
        for (var i = 0; i < 4; i++)
        {
            var plan = await SavePlanAsync(new ExportPlan { Name = "Um sechs " + i, ExportProfileId = profile, Path = folder, Selection = ExportSelection.LastDays, Days = 1, IsEnabled = false });
            Assert.True((await RunPlanAsync(plan)).Ok);
            names.Add((await app.WithScopeAsync(sp => sp.GetRequiredService<ExportPlanService>().RunsAsync(plan, 1)))[0].FileName!);
        }

        Assert.Equal(4, names.Distinct().Count());
        Assert.Equal(names.Order(), Directory.GetFiles(folder).Select(f => Path.GetFileName(f)).Order());
    }

    // ------------------------------------------------------------------------------------------------ OPS-03 and OPS-10: a fault of the installation

    [DatabaseFact]
    public async Task A_storage_that_is_away_ends_the_run_and_the_files_stay_where_they_are()
    {
        await app.EnsureAdminAsync();
        var folder = NewFolder("eingang");
        Put(folder, "a.xml", Sample("RE-STOERUNG-1"));
        Put(folder, "b.xml", Sample("RE-STOERUNG-2"));
        var source = await SaveSourceAsync(new IntakeSource { Name = "Störung", Path = folder, IsEnabled = false });
        await BreakStorageAsync();
        try
        {
            for (var run = 0; run <= IntakeService.MaxAttempts; run++)
            {
                var outcome = await FetchAsync(source);
                Assert.Empty(outcome.Added);
                Assert.Equal(Away, outcome.Fault);
            }
        }
        finally
        {
            RepairStorage();
        }

        // as often as it was tried: nothing was moved, nothing was counted, and the run says in one sentence whose fault it is
        Assert.Equal(["a.xml", "b.xml"], Directory.GetFiles(folder).Select(Path.GetFileName).Order());
        Assert.Empty(Directory.GetDirectories(folder));
        var state = await SourceAsync(source);
        Assert.Equal((false, Away), (state.LastRunOk, state.LastStatus));
        var item = Assert.Single(await ItemsAsync(source)); // the second file was not even tried
        Assert.Equal((IntakeState.Retry, 0, Away), (item.State, item.Attempts, item.Message));

        var after = await FetchAsync(source);
        Assert.Equal(2, after.Added.Count);
        Assert.Empty(Directory.GetFiles(folder));
        Assert.True((await SourceAsync(source)).LastRunOk);
        Assert.All(await ItemsAsync(source), i => Assert.Equal(IntakeState.Taken, i.State));
    }

    [DatabaseFact]
    public async Task What_was_taken_of_a_ZIP_before_the_storage_failed_does_not_come_twice()
    {
        await app.EnsureAdminAsync();
        var folder = NewFolder("eingang");
        var zip = Core.ArchiveTests.Zip(("a.xml", Sample("RE-HALB-1")), ("kopie-von-a.xml", Sample("RE-HALB-1")), ("b.xml", Sample("RE-HALB-2")), ("c.xml", Sample("RE-HALB-3")));
        Put(folder, "paket.zip", zip);
        var id = await SaveSourceAsync(new IntakeSource { Name = "Halb", Path = folder, IsEnabled = false });
        var file = new FileInfo(Path.Combine(folder, "paket.zip"));
        var key = FormattableString.Invariant($"{file.Length}|{file.LastWriteTimeUtc.Ticks}|paket.zip");

        // The first run gets as far as two of the four, then the storage is gone. The run is the one of the service, only cut off in the middle.
        var source = await SourceAsync(id);
        var cut = await app.WithScopeAsync(async sp =>
        {
            try
            {
                return await sp.GetRequiredService<IntakeService>().TakeAsync(source, key, "paket.zip", null, async (intake, into) =>
                {
                    var detail = $"Halb: {folder} · aus paket.zip: ";
                    await intake.AddAsync(into, "a.xml", Sample("RE-HALB-1"), InvoiceSource.Folder, detail + "a.xml");
                    await intake.AddAsync(into, "kopie-von-a.xml", Sample("RE-HALB-1"), InvoiceSource.Folder, detail + "kopie-von-a.xml");
                    await BreakStorageAsync();
                    await intake.AddAsync(into, "b.xml", Sample("RE-HALB-2"), InvoiceSource.Folder, detail + "b.xml");
                    await intake.AddAsync(into, "c.xml", Sample("RE-HALB-3"), InvoiceSource.Folder, detail + "c.xml");
                }, CancellationToken.None);
            }
            finally
            {
                RepairStorage();
            }
        });
        Assert.Equal((2, Away), (cut.Outcome.Added.Count, cut.Outcome.Fault));
        Assert.Equal(["b.xml", "c.xml"], cut.Outcome.NotTaken);
        Assert.Equal(IntakeState.Retry, cut.State);

        var second = await FetchAsync(id);
        Assert.Equal(["b.xml", "c.xml"], second.Added.Select(a => a.Document.FileName).Order());
        Assert.Equal(0, second.Duplicates);
        var item = Assert.Single(await ItemsAsync(id));
        Assert.Equal((IntakeState.Taken, 4, 0), (item.State, item.DocumentCount, item.Attempts));
        Assert.Equal(4, await app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().Invoice.CountAsync(i => i.SourceDetail!.StartsWith("Halb: "))));

        // the same ZIP put there again later is a new one: all of it comes in, as doubles
        Put(folder, "paket.zip", zip);
        Assert.Equal((4, 4), await FetchAsync(id) is var again ? (again.Added.Count, again.Duplicates) : default);
    }

    [DatabaseFact]
    public async Task A_folder_that_is_gone_is_no_failure_of_its_files()
    {
        await app.EnsureAdminAsync();
        var folder = NewFolder("eingang");
        Put(folder, "a.xml", Sample("RE-WEG-1"));
        var id = await SaveSourceAsync(new IntakeSource { Name = "Weg", Path = folder, IsEnabled = false });
        var source = await SourceAsync(id);
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => app.WithScopeAsync(sp => sp.GetRequiredService<IntakeService>().TakeAsync(source, "a", "a.xml", null,
            (_, _) => throw new IOException("read"), CancellationToken.None, stillThere: () => throw new DirectoryNotFoundException())));
        Assert.Equal((IntakeState.Retry, 0), Assert.Single(await ItemsAsync(id)) is var item ? (item.State, item.Attempts) : default);
    }

    [DatabaseFact]
    public async Task A_request_with_several_files_says_which_were_taken_when_the_storage_fails_in_the_middle()
    {
        await app.EnsureAdminAsync();
        IncomingFile[] files =
        [
            new("eins.xml", () => new MemoryStream(Sample("RE-MITTE-1"))),
            new("leer.xml", () => new MemoryStream()),
            new("paket.zip", () =>
            {
                BreakStorage();
                return new MemoryStream(Core.ArchiveTests.Zip(("zwei.xml", Sample("RE-MITTE-2")), ("drei.xml", Sample("RE-MITTE-3"))));
            }),
            new("vier.xml", () => new MemoryStream(Sample("RE-MITTE-4"))),
        ];
        try
        {
            var outcome = await app.WithScopeAsync(sp => sp.GetRequiredService<IntakeService>().AddAllAsync(files, InvoiceSource.Api, null));
            Assert.Equal("eins.xml", Assert.Single(outcome.Added).Document.FileName);
            Assert.Contains("leer.xml", Assert.Single(outcome.Problems), StringComparison.Ordinal);
            Assert.Equal(["paket.zip: zwei.xml", "paket.zip: drei.xml", "vier.xml"], outcome.NotTaken);
            Assert.Equal(Away, outcome.Fault);
        }
        finally
        {
            RepairStorage();
        }
    }

    [DatabaseFact]
    public async Task The_API_and_the_upload_page_name_the_files_that_did_not_come_in()
    {
        using var admin = await AdminAsync();
        var key = await app.WithScopeAsync(async sp => (await sp.GetRequiredService<ApiKeyService>().CreateAsync("Störung", true, true, null)).Plain);
        using var api = app.NewClient();
        api.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        using var form = new MultipartFormDataContent
        {
            { new ByteArrayContent(Sample("RE-WEG-1")), "file", "eins.xml" },
            { new ByteArrayContent(Sample("RE-WEG-2")), "file", "zwei.xml" },
        };
        using var page = new MultipartFormDataContent
        {
            { new StringContent(await AppFixture.TokenAsync(admin, "/Invoices/Upload")), "__RequestVerificationToken" },
            { new ByteArrayContent(Sample("RE-WEG-3")), "Files", "drei.xml" },
            { new ByteArrayContent(Sample("RE-WEG-4")), "Files", "vier.xml" },
        };
        await BreakStorageAsync();
        try
        {
            var answer = await api.PostAsync("/api/v1/invoices", form);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, answer.StatusCode);
            using var json = JsonDocument.Parse(await answer.Content.ReadAsStringAsync());
            Assert.Equal("storage_unavailable", json.RootElement.GetProperty("code").GetString());
            Assert.StartsWith(Away, json.RootElement.GetProperty("message").GetString(), StringComparison.Ordinal);
            Assert.Equal(0, json.RootElement.GetProperty("documents").GetArrayLength());
            Assert.Equal(["eins.xml", "zwei.xml"], json.RootElement.GetProperty("notTaken").EnumerateArray().Select(n => n.GetString()));

            var uploaded = await admin.PostAsync("/Invoices/Upload", page);
            Assert.Equal(HttpStatusCode.OK, uploaded.StatusCode);
            var text = await AppFixture.TextAsync(uploaded);
            Assert.Contains("Nichts aufgenommen.", text, StringComparison.Ordinal);
            Assert.Contains(Away, text, StringComparison.Ordinal);
            Assert.Contains("drei.xml", text, StringComparison.Ordinal);
            Assert.Contains("vier.xml", text, StringComparison.Ordinal);
        }
        finally
        {
            RepairStorage();
        }

        Assert.False(await app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().Invoice.AnyAsync(i => i.FileName == "eins.xml" && i.SourceDetail!.Contains("Störung"))));
    }

    [DatabaseFact]
    public async Task The_upload_page_keeps_the_name_of_a_file_that_was_refused_beside_those_that_came_in()
    {
        using var admin = await AdminAsync();
        using var form = new MultipartFormDataContent
        {
            { new StringContent(await AppFixture.TokenAsync(admin, "/Invoices/Upload")), "__RequestVerificationToken" },
            { new ByteArrayContent(Sample("RE-NEBEN-1")), "Files", "gut.xml" },
            { new ByteArrayContent([]), "Files", "leer.pdf" },
        };
        var text = await AppFixture.TextAsync(await admin.PostAsync("/Invoices/Upload", form));
        Assert.Contains("1 Beleg aufgenommen, 1 nicht.", text, StringComparison.Ordinal);
        Assert.Contains("„leer.pdf“ ist leer.", text, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------------ OPS-06: what was delivered is written down

    [DatabaseFact]
    public async Task Leaving_the_page_does_not_end_a_run_and_nothing_is_delivered_twice()
    {
        using var admin = await AdminAsync();
        await app.WaitForQueueAsync();
        await app.CreateDocumentAsync("VERLASSEN-1");
        var arrived = new TaskCompletionSource();
        var (server, url, received) = await HookAsync(async () =>
        {
            arrived.TrySetResult();
            await Task.Delay(1500);
        });
        await using (server)
        {
            var profile = await ProfileAsync();
            var plan = await SavePlanAsync(new ExportPlan { Name = "Langsam", ExportProfileId = profile, Delivery = DeliveryKind.Webhook, Url = url, Days = 1, IsEnabled = false });
            var fields = new Dictionary<string, string>
            {
                ["Input.Name"] = "Langsam", ["Input.ExportProfileId"] = profile.ToString(System.Globalization.CultureInfo.InvariantCulture), ["Input.IsEnabled"] = "false", ["Input.Selection"] = "New", ["Input.Days"] = "1",
                ["Input.OnlyValid"] = "true", ["Input.SkipEmpty"] = "true", ["Input.Schedule"] = "Daily", ["Input.IntervalHours"] = "6", ["Input.TimeOfDay"] = "06:00", ["Input.DayOfWeek"] = "Monday", ["Input.DayOfMonth"] = "1",
                ["Input.Delivery"] = "Webhook", ["Input.Url"] = url,
            };
            fields["__RequestVerificationToken"] = await AppFixture.TokenAsync(admin, $"/Admin/ExportPlans/Edit?id={plan}");
            using var leave = new CancellationTokenSource();
            var request = admin.PostAsync($"/Admin/ExportPlans/Edit?id={plan}&handler=Run", new FormUrlEncodedContent(fields), leave.Token);
            await arrived.Task.WaitAsync(TimeSpan.FromSeconds(20));
            await leave.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);

            var deadline = DateTime.UtcNow.AddSeconds(15);
            List<ExportPlanRun> runs;
            while ((runs = await app.WithScopeAsync(sp => sp.GetRequiredService<ExportPlanService>().RunsAsync(plan, 5))).Count == 0 && DateTime.UtcNow < deadline)
            {
                await Task.Delay(100);
            }

            Assert.True(Assert.Single(runs).Ok, runs[0].Message);
            Assert.Equal(0, (await RunPlanAsync(plan)).Count);
            Assert.Single(received);
        }
    }

    [DatabaseFact]
    public async Task The_recipient_recognises_a_delivery_that_comes_a_second_time()
    {
        await app.EnsureAdminAsync();
        await app.WaitForQueueAsync();
        var (doc, _) = await app.CreateDocumentAsync("NUMMER-1");
        var (server, url, received) = await HookAsync();
        await using (server)
        {
            var plan = await SavePlanAsync(new ExportPlan { Name = "Mit Nummer", ExportProfileId = await ProfileAsync(), Delivery = DeliveryKind.Webhook, Url = url, Days = 1, IsEnabled = false });
            await RunPlanAsync(plan);

            // InvoiceMesh ended before it could write down what it had delivered
            await app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().ExportDelivery.Where(d => d.ExportPlanId == plan).ExecuteDeleteAsync());
            await RunPlanAsync(plan);
            await CorrectAsync(doc.Id, "BT-27", "Andere GmbH");
            await RunPlanAsync(plan);

            var numbers = received.Select(r => r["X-InvoiceMesh-Delivery"]).ToList();
            Assert.Equal(3, numbers.Count);
            Assert.Equal(numbers[0], numbers[1]);
            Assert.NotEqual(numbers[1], numbers[2]);
        }
    }

    // ------------------------------------------------------------------------------------------------ OPS-07: a stored password that cannot be read any more

    [DatabaseFact]
    public async Task A_stored_value_that_cannot_be_read_any_more_stops_the_run_before_anything_is_sent()
    {
        using var admin = await AdminAsync();
        await app.CreateDocumentAsync("SCHLUESSEL-1");
        var (server, url, received) = await HookAsync();
        await using (server)
        {
            const string Lost = "das-ist-kein-geschuetzter-Wert";
            var profile = await ProfileAsync();
            var webhook = await SavePlanAsync(new ExportPlan { Name = "ERP", ExportProfileId = profile, Delivery = DeliveryKind.Webhook, Url = url, HeaderName = "Authorization", HeaderValueProtected = Lost, Selection = ExportSelection.LastDays, Days = 1, IsEnabled = false });
            var run = await RunPlanAsync(webhook);
            Assert.Equal((false, "Der Wert des Headers ist nicht mehr lesbar. Gib ihn im Plan neu ein."), (run.Ok, run.Message));
            Assert.Empty(received);
            Assert.DoesNotContain("unverändert", await AppFixture.TextAsync(admin, $"/Admin/ExportPlans/Edit?id={webhook}"), StringComparison.Ordinal);

            var nas = await RunPlanAsync(await SavePlanAsync(new ExportPlan { Name = "NAS", ExportProfileId = profile, Delivery = DeliveryKind.Smb, Host = "127.0.0.1", Share = "x", UserName = "x", PasswordProtected = Lost, Selection = ExportSelection.LastDays, Days = 1, IsEnabled = false }));
            Assert.Equal((false, "Das Passwort für das NAS ist nicht mehr lesbar. Gib es im Plan neu ein."), (nas.Ok, nas.Message));

            var mailbox = await SaveSourceAsync(new IntakeSource { Name = "Post", Kind = IntakeKind.Mailbox, Host = "127.0.0.1", UserName = "x", PasswordProtected = Lost, IsEnabled = false });
            await FetchAsync(mailbox);
            Assert.Equal("Das Passwort des Postfachs ist nicht mehr lesbar. Gib es im Eingang neu ein.", (await SourceAsync(mailbox)).LastStatus);

            var share = await SaveSourceAsync(new IntakeSource { Name = "Scans", Kind = IntakeKind.Smb, Host = "127.0.0.1", Share = "x", UserName = "x", PasswordProtected = Lost, IsEnabled = false });
            await FetchAsync(share);
            Assert.Equal("Das Passwort für das NAS ist nicht mehr lesbar. Gib es im Eingang neu ein.", (await SourceAsync(share)).LastStatus);
        }
    }

    // ------------------------------------------------------------------------------------------------ OPS-08: somebody learns of it

    [DatabaseFact]
    public async Task What_was_set_aside_and_what_failed_is_said_in_the_lists_on_the_start_page_and_by_the_health_check()
    {
        using var admin = await AdminAsync();
        var folder = NewFolder("eingang");
        Put(folder, "leer-aside.pdf", []);
        var scanner = await SaveSourceAsync(new IntakeSource { Name = "Scanner im Büro", Path = folder });
        await FetchAsync(scanner);
        await FetchAsync(scanner); // the next run finds nothing new, and the file is still set aside

        Assert.Contains("1 beiseitegelegt", await AppFixture.TextAsync(admin, "/Admin/Intake"), StringComparison.Ordinal);
        Assert.Contains("Scanner im Büro", await AppFixture.TextAsync(admin, "/Admin/Intake?status=beiseite"), StringComparison.Ordinal);
        const string Aside = "1 Datei oder E-Mail ist beiseitegelegt.";
        Assert.Contains(Aside, await AppFixture.TextAsync(admin, "/"), StringComparison.Ordinal);
        Assert.Contains(Aside, await AppFixture.TextAsync(admin, "/Admin/System"), StringComparison.Ordinal);
        Assert.Equal("ok", (await HealthAsync("intake")).Status); // it works, a person has something to do

        // a person who cannot change it is not told
        await app.CreateUserAsync("mensch@example.com", "Start12345", UserRole.User);
        using var person = app.NewClient();
        await AppFixture.LoginAsync(person, "mensch@example.com", "Start12345");
        Assert.DoesNotContain(Aside, await AppFixture.TextAsync(person, "/"), StringComparison.Ordinal);

        // "Erledigt" is said of what stood on the page
        var page = await AppFixture.TextAsync(admin, $"/Admin/Intake/Edit?id={scanner}");
        Assert.Contains("1 Datei liegt im Unterordner „fehler“.", page, StringComparison.Ordinal);
        var shown = System.Text.RegularExpressions.Regex.Match(page, "name=\"shownAt\" value=\"(\\d+)\"").Groups[1].Value;
        Put(folder, "noch-leerer.pdf", []);
        await FetchAsync(scanner);
        await AppFixture.PostFormAsync(admin, $"/Admin/Intake/Edit?id={scanner}", new Dictionary<string, string> { ["shownAt"] = shown }, $"/Admin/Intake/Edit?id={scanner}&handler=Noted");
        Assert.Equal(["leer-aside.pdf"], (await ItemsAsync(scanner)).Where(i => i.NotedDate is not null).Select(i => i.Name));
        await app.WithScopeAsync(sp => sp.GetRequiredService<AutomationStatus>().NoteAsync(scanner, DateTime.UtcNow, DateTime.UtcNow));
        Assert.DoesNotContain("beiseitegelegt.", await AppFixture.TextAsync(admin, "/"), StringComparison.Ordinal);

        // an intake and a planned export that failed: named with a link inside, without a name outside
        var mailbox = await SaveSourceAsync(new IntakeSource { Name = "Geheimes Postfach", Kind = IntakeKind.Mailbox, Host = "geheimer-server.invalid", UserName = "x", PasswordProtected = "kaputt" });
        await FetchAsync(mailbox);
        var plan = await SavePlanAsync(new ExportPlan { Name = "Geheimer Export", ExportProfileId = await ProfileAsync(), Delivery = DeliveryKind.Webhook, Url = "http://127.0.0.1:1/geheim", Selection = ExportSelection.LastDays, Days = 1, SkipEmpty = false });
        await RunPlanAsync(plan);
        try
        {
            foreach (var url in new[] { "/", "/Admin/System" })
            {
                var html = await AppFixture.TextAsync(admin, url);
                Assert.Contains("„Geheimes Postfach“: Das Passwort des Postfachs ist nicht mehr lesbar.", html, StringComparison.Ordinal);
                Assert.Contains($"/Admin/Intake/Edit?id={mailbox}", html, StringComparison.Ordinal);
                Assert.Contains("„Geheimer Export“: ", html, StringComparison.Ordinal);
                Assert.Contains($"/Admin/ExportPlans/Edit?id={plan}", html, StringComparison.Ordinal);
            }

            var (intake, exports) = (await HealthAsync("intake"), await HealthAsync("exports"));
            Assert.Equal(("degraded", "degraded"), (intake.Status, exports.Status));
            Assert.DoesNotContain("eheim", intake.All, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("127.0.0.1", intake.All, StringComparison.Ordinal);
        }
        finally
        {
            await app.WithScopeAsync(async sp =>
            {
                var db = sp.GetRequiredService<ImDbContext>();
                await db.ExportPlan.Where(p => p.Id == plan).ExecuteDeleteAsync();
                await db.IntakeSource.Where(s => s.Id == mailbox || s.Id == scanner).ExecuteDeleteAsync();
            });
        }

        Assert.Equal("ok", (await HealthAsync("exports")).Status);

        async Task<(string? Status, string All)> HealthAsync(string name)
        {
            using var anybody = app.NewClient();
            var all = await (await anybody.GetAsync("/api/health")).Content.ReadAsStringAsync();
            using var json = JsonDocument.Parse(all);
            return (json.RootElement.GetProperty("checks").EnumerateArray().Single(c => c.GetProperty("name").GetString() == name).GetProperty("status").GetString(), System.Text.RegularExpressions.Regex.Unescape(all));
        }
    }

    // ------------------------------------------------------------------------------------------------ OPS-09: the same file twice

    [DatabaseFact]
    public async Task A_planned_export_leaves_a_double_out_until_a_person_confirms_it()
    {
        await app.EnsureAdminAsync();
        await app.WaitForQueueAsync();
        var folder = NewFolder("exporte");
        var plan = await SavePlanAsync(new ExportPlan { Name = "Ohne doppelte", ExportProfileId = await ProfileAsync(), Path = folder, Days = 1, IsEnabled = false });
        await RunPlanAsync(plan);

        async Task<InvoiceDocument> AddAsync(string name)
        {
            var id = await app.WithScopeAsync(async sp => (await sp.GetRequiredService<InvoiceService>().AddAsync(Sample("RE-DOPPELT-EX"), name)).Document.Id);
            return (await app.ProcessedAsync(id)).Document;
        }

        var first = await AddAsync("erste.xml");
        var second = await AddAsync("zweite.xml");
        var third = await AddAsync("dritte.xml");
        Assert.Equal((null, first.Id, first.Id), (first.DuplicateOfId, second.DuplicateOfId, third.DuplicateOfId));

        var run = await RunPlanAsync(plan);
        Assert.Equal(1, run.Count);
        Assert.Contains("2 doppelte Belege ausgelassen.", run.Message, StringComparison.Ordinal);

        await app.WithScopeAsync(async sp =>
        {
            var invoices = sp.GetRequiredService<InvoiceService>();
            await invoices.MarkReviewedAsync((await invoices.LoadAsync(second.Id))!.Doc);
        });
        var next = await RunPlanAsync(plan);
        Assert.Equal(1, next.Count);
        Assert.Contains("1 doppelter Beleg ausgelassen.", next.Message, StringComparison.Ordinal);

        // the API names the first one with every document
        var key = await app.WithScopeAsync(async sp => (await sp.GetRequiredService<ApiKeyService>().CreateAsync("Doppelt", false, true, null)).Plain);
        using var api = app.NewClient();
        api.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        Assert.Contains($"\"duplicateOf\":{first.Id}", await api.GetStringAsync($"/api/v1/invoices/{third.Id}"), StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------------------------------------ OPS-13: deliveries of the version before

    [DatabaseFact]
    public async Task A_delivery_without_a_hash_is_compared_with_the_data_that_were_delivered()
    {
        await app.EnsureAdminAsync();
        await app.WaitForQueueAsync();
        var (same, _) = await app.CreateDocumentAsync("ALT-1");
        var (other, _) = await app.CreateDocumentAsync("ALT-2");
        var plan = await SavePlanAsync(new ExportPlan { Name = "Von früher", ExportProfileId = await ProfileAsync(), Path = NewFolder("exporte"), Days = 1, IsEnabled = false });
        await RunPlanAsync(plan);
        await app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().ExportDelivery.Where(d => d.ExportPlanId == plan).ExecuteUpdateAsync(s => s.SetProperty(d => d.DataHash, (string?)null)));

        // one is made again with the same result, one is really different
        await app.WithScopeAsync(async sp =>
        {
            var invoices = sp.GetRequiredService<InvoiceService>();
            await invoices.RenormalizeAsync((await invoices.LoadAsync(same.Id))!.Doc, null);
        });
        await CorrectAsync(other.Id, "BT-27", "Umgezogen GmbH");
        var run = await RunPlanAsync(plan);
        Assert.Equal((1, 1), (run.Count, run.Changed));

        await app.WithScopeAsync(async sp =>
        {
            var deliveries = await sp.GetRequiredService<ImDbContext>().ExportDelivery.AsNoTracking().Where(d => d.ExportPlanId == plan && (d.InvoiceId == same.Id || d.InvoiceId == other.Id)).ToListAsync();
            Assert.All(deliveries, d => Assert.NotNull(d.DataHash));
        });
        Assert.Equal(0, (await RunPlanAsync(plan)).Count);
    }

    // ------------------------------------------------------------------------------------------------ MISSED-ui-5: what a manual export left out

    [DatabaseFact]
    public async Task A_document_left_out_of_a_download_as_invalid_is_new_until_a_download_takes_it()
    {
        await app.EnsureAdminAsync();
        await app.WaitForQueueAsync();
        var (good, _) = await app.CreateDocumentAsync("OFFEN-1");
        var (bad, _) = await app.CreateDocumentAsync("OFFEN-2");
        await CorrectAsync(bad.Id, "BT-112", "1.00");
        var id = await ProfileAsync("JSON (vollständig)");

        Task<T> WithAsync<T>(Func<ExportService, ExportProfile, Task<T>> action) => app.WithScopeAsync(async sp =>
        {
            var exports = sp.GetRequiredService<ExportService>();
            return await action(exports, (await exports.FindAsync(id))!);
        });
        Task<List<long>> NewAsync(bool onlyValid) => WithAsync((e, p) => e.SelectAsync(new ExportChoice(ExportScope.New, [], OnlyValid: onlyValid), p));
        Task<ExportService.ExportResult> DownloadAsync(ExportChoice choice) => WithAsync((e, p) => e.DownloadAsync(p, choice));

        await DownloadAsync(new ExportChoice(ExportScope.All, []));
        Assert.DoesNotContain(good.Id, await NewAsync(onlyValid: false));
        Assert.DoesNotContain(bad.Id, await NewAsync(onlyValid: true));
        Assert.Contains(bad.Id, await NewAsync(onlyValid: false));

        // the next download of what is new leaves it out again: it is still owed
        var (later, _) = await app.CreateDocumentAsync("OFFEN-3");
        Assert.Contains(later.Id, await NewAsync(onlyValid: true));
        await DownloadAsync(new ExportChoice(ExportScope.New, []));
        Assert.Contains(bad.Id, await NewAsync(onlyValid: false));
        Assert.DoesNotContain(later.Id, await NewAsync(onlyValid: false));

        // ticked in the list and downloaded: now the profile has it
        await DownloadAsync(new ExportChoice(ExportScope.Selected, [bad.Id]));
        Assert.DoesNotContain(bad.Id, await NewAsync(onlyValid: false));
    }
}
