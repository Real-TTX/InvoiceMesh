using System.Net;
using InvoiceMesh.Configuration;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace InvoiceMesh.Tests.Integration;

/// <summary>The pages of the settings: every one opens, saves what it shows, and says what is fixed from outside.</summary>
[Collection(IntegrationCollection.Name)]
public sealed class SettingsPagesTests(AppFixture app) : IClassFixture<AppFixture>
{
    private ConfigStore Config => app.Services.GetRequiredService<ConfigStore>();

    private async Task<HttpClient> AdminAsync()
    {
        await app.EnsureAdminAsync();
        var client = app.NewClient();
        await AppFixture.LoginAsync(client, "admin@example.com", "Start12345");
        return client;
    }

    [DatabaseFact]
    public async Task Every_page_of_administration_and_account_opens()
    {
        using var client = await AdminAsync();
        foreach (var url in new[]
                 {
                     "/Admin/Processing", "/Admin/Storage", "/Admin/Security", "/Admin/Connections", "/Admin/System", "/Admin/Activity", "/Admin/Users", "/Admin/Users/Edit",
                     "/Admin/Backup", "/Admin/Backup/Download", "/Admin/Backup/Plans", "/Admin/Backup/Plans/Edit", "/Admin/Backup/Targets", "/Admin/Backup/Targets/Edit", "/Admin/Backup/Restore", "/Admin/Backup/Restore/Open",
                     "/Account/Profile", "/Account/Password", "/Account/Security", "/Account/Sessions", "/About",
                 })
        {
            var response = await client.GetAsync(url);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{url} answered {(int)response.StatusCode}");
            var html = await response.Content.ReadAsStringAsync();
            Assert.DoesNotContain(" style=\"", html);
            Assert.DoesNotContain("<im-", html);
            Assert.DoesNotContain("<select", html.Replace("<select hidden", "", StringComparison.Ordinal));
        }
    }

    [DatabaseFact]
    public async Task The_languages_are_chosen_from_a_list_and_a_second_copy_of_a_file_can_be_refused()
    {
        using var client = await AdminAsync();
        Assert.Contains("Niederländisch", await AppFixture.TextAsync(client, "/Admin/Processing"));
        var fields = new Dictionary<string, string>
        {
            ["Input.OcrLanguages"] = "deu, eng", ["Input.AutoXRechnung"] = "true", ["Input.XRechnungSyntax"] = "Auto", ["Input.AutoPdf"] = "true", ["Input.Tolerance"] = "0.01", ["Input.MaxUploadMb"] = "25",
            ["Input.TakeDuplicates"] = "false",
        };
        Assert.Equal(HttpStatusCode.Redirect, (await AppFixture.PostFormAsync(client, "/Admin/Processing", fields)).StatusCode);
        Assert.Equal("deu+eng", Config.Current.Processing.OcrLanguages);

        var (document, _) = await app.CreateDocumentAsync("Doppelt");
        var error = await Assert.ThrowsAsync<InvoiceException>(() => app.CreateDocumentAsync("Doppelt"));
        Assert.Contains($"#{document.Id}", error.Message);

        fields["Input.TakeDuplicates"] = "true";
        await AppFixture.PostFormAsync(client, "/Admin/Processing", fields);
        await app.CreateDocumentAsync("Doppelt");

        // Something that is no language is not saved.
        fields["Input.OcrLanguages"] = "deu; rm -rf";
        Assert.Contains("mindestens eine Sprache", await AppFixture.TextAsync(await AppFixture.PostFormAsync(client, "/Admin/Processing", fields)));
        Assert.Equal("deu+eng", Config.Current.Processing.OcrLanguages);
    }

    [DatabaseFact]
    public async Task The_connections_say_what_is_connected_and_with_which_place()
    {
        using var client = await AdminAsync();
        var html = await AppFixture.TextAsync(client, "/Admin/Connections");
        Assert.Contains("Nicht verbunden", html);
        Assert.Contains("MATIDENTITY_AUTHORITY", html);

        Config.Update(c => { c.Storage.Mode = StorageMode.Smb; c.Storage.Host = "nas.example.com"; c.Storage.Share = "Belege"; });
        try
        {
            Assert.Contains("nas.example.com/Belege", await AppFixture.TextAsync(client, "/Admin/Connections"));
        }
        finally
        {
            Config.Update(c => { c.Storage.Mode = StorageMode.Local; c.Storage.Host = ""; c.Storage.Share = ""; });
        }
    }

    [DatabaseFact]
    public async Task The_active_plans_can_be_run_from_the_overview()
    {
        using var client = await AdminAsync();
        await app.WithScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<Data.ImDbContext>();
            var target = new BackupTarget { Name = "Sofort", Kind = BackupTargetKind.Local, Path = "sofort" };
            db.BackupTarget.Add(target);
            await db.SaveChangesAsync();
            db.BackupPlan.Add(new BackupPlan { Name = "Von Hand gestartet", TargetId = target.Id, Scope = BackupScope.SystemOnly, NextRunDate = DateTime.UtcNow.AddDays(1) });
            await db.SaveChangesAsync();
        });
        Assert.Contains("Jetzt sichern", await AppFixture.TextAsync(client, "/Admin/Backup"));

        Assert.Equal(HttpStatusCode.Redirect, (await AppFixture.PostFormAsync(client, "/Admin/Backup", new Dictionary<string, string>(), "/Admin/Backup?handler=Run")).StatusCode);

        BackupRun? run = null;
        for (var i = 0; i < 100 && run is null; i++)
        {
            await Task.Delay(100);
            run = await app.WithScopeAsync(sp => sp.GetRequiredService<Data.ImDbContext>().BackupRun.AsNoTracking().FirstOrDefaultAsync(r => r.PlanName == "Von Hand gestartet"));
        }

        Assert.Equal(BackupRunStatus.Success, run?.Status);
        Assert.Contains("Von Hand", await AppFixture.TextAsync(client, $"/Admin/Backup/Run?id={run!.Id}"));
    }

    [DatabaseFact]
    public async Task A_nas_that_does_not_answer_is_not_saved()
    {
        using var client = await AdminAsync();
        var html = await AppFixture.TextAsync(await AppFixture.PostFormAsync(client, "/Admin/Storage",
            new Dictionary<string, string> { ["Input.Mode"] = "Smb", ["Input.Host"] = "127.0.0.1", ["Input.Share"] = "gibt-es-nicht", ["Input.Folder"] = "x" }));

        Assert.Contains("Nicht gespeichert", html);
        Assert.Equal(StorageMode.Local, Config.Current.Storage.Mode);
        Assert.Equal(HttpStatusCode.Redirect, (await AppFixture.PostFormAsync(client, "/Admin/Storage", new Dictionary<string, string> { ["Input.Mode"] = "Local" })).StatusCode);
    }

    /// <summary>A target nobody can reach is not found out at night: saving checks it, and it is kept only when the person says so.</summary>
    [DatabaseFact]
    public async Task What_shows_a_secret_is_kept_nowhere()
    {
        using var client = await AdminAsync();
        var made = await AppFixture.PostFormAsync(client, "/Admin/ApiKeys/Edit", new Dictionary<string, string> { ["Input.Name"] = "Einmal", ["Input.CanRead"] = "true" });
        using var key = await client.GetAsync(made.Headers.Location);
        Assert.Contains("id=\"new-key\"", await AppFixture.TextAsync(key));
        using var begin = await AppFixture.PostFormAsync(client, "/Account/Security", new Dictionary<string, string>(), "/Account/Security?handler=Begin");
        Assert.Contains("totp-secret", await AppFixture.TextAsync(begin));
        Assert.All([key, begin], answer => Assert.True(answer.Headers.CacheControl?.NoStore));
    }

    [DatabaseFact]
    public async Task What_does_not_fit_a_field_is_said_in_German_and_a_strange_address_is_not_there()
    {
        using var client = await AdminAsync();
        foreach (var url in new[] { "/Admin/ApiKeys/Edit?id=abc", "/Admin/Intake/Edit?id=abc", "/Admin/Users/Edit?id=1x", "/Schemas/Edit?id=abc", "/Exports/Edit?id=abc" })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(url)).StatusCode);
        }

        var page = await AppFixture.TextAsync(await AppFixture.PostFormAsync(client, "/Admin/Processing", new Dictionary<string, string> { ["Input.MaxUploadMb"] = "viel" }));
        Assert.Contains("„viel“ ist hier nicht möglich.", page);
        Assert.DoesNotContain("The value", page);
    }

    [DatabaseFact]
    public async Task A_server_nobody_knows_is_said_in_one_German_sentence()
    {
        var check = await new Storage.SmbShare(new Storage.SmbOptions("nas.gibtesnicht.invalid", "daten", "", null, null, null)).CheckAsync();
        Assert.False(check.Ok);
        Assert.Equal("Der Server „nas.gibtesnicht.invalid“ ist nicht bekannt. Prüfe den Namen.", check.Message);
    }

    [DatabaseFact]
    public async Task A_target_that_does_not_answer_is_saved_only_when_the_person_wants_it()
    {
        using var client = await AdminAsync();
        Task<BackupTarget?> SavedAsync(string name) => app.WithScopeAsync(sp => sp.GetRequiredService<Data.ImDbContext>().BackupTarget.AsNoTracking().FirstOrDefaultAsync(t => t.Name == name));
        var fields = new Dictionary<string, string> { ["Input.Kind"] = "Smb", ["Input.Name"] = "Unerreichbar", ["Input.Host"] = "127.0.0.9", ["Input.Share"] = "sicherung", ["Input.UserName"] = "nas", ["Input.Password"] = "geheim" };

        var html = await AppFixture.TextAsync(await AppFixture.PostFormAsync(client, "/Admin/Backup/Targets/Edit", fields));
        Assert.Contains("127.0.0.9", html);
        Assert.Contains("Trotzdem speichern", html);
        Assert.Null(await SavedAsync("Unerreichbar"));

        var saved = await AppFixture.PostFormAsync(client, "/Admin/Backup/Targets/Edit", new Dictionary<string, string>(fields) { ["force"] = "true" });
        Assert.Equal("/Admin/Backup/Targets", AppFixture.LocationPath(saved));
        Assert.False(string.IsNullOrEmpty((await SavedAsync("Unerreichbar"))!.PasswordProtected));

        // a folder that can be written needs no question
        saved = await AppFixture.PostFormAsync(client, "/Admin/Backup/Targets/Edit", new Dictionary<string, string> { ["Input.Kind"] = "Local", ["Input.Name"] = "Erreichbar", ["Input.Folder"] = "ziel-geprueft" });
        Assert.Equal("/Admin/Backup/Targets", AppFixture.LocationPath(saved));
    }

    /// <summary>The script of a form with a check goes to the next page itself, so that the message of the save is still there for it.</summary>
    [DatabaseFact]
    public async Task A_form_that_is_sent_in_place_learns_where_to_go_next()
    {
        using var client = await AdminAsync();
        client.DefaultRequestHeaders.Add("X-In-Place", "1");
        var saved = await AppFixture.PostFormAsync(client, "/Admin/Backup/Targets/Edit", new Dictionary<string, string> { ["Input.Kind"] = "Local", ["Input.Name"] = "An Ort und Stelle", ["Input.Folder"] = "ziel-hier" });
        Assert.Equal(HttpStatusCode.NoContent, saved.StatusCode);
        Assert.Equal("/Admin/Backup/Targets", saved.Headers.GetValues("X-Go-To").Single());
        Assert.Contains("Das Ziel „An Ort und Stelle“ ist gespeichert.", await AppFixture.TextAsync(client, "/Admin/Backup/Targets"));
    }

    [DatabaseFact]
    public async Task An_address_that_the_server_sets_is_shown_and_cannot_be_changed()
    {
        using var client = await AdminAsync();
        Environment.SetEnvironmentVariable("INVOICEMESH__Server__PublicUrl", "https://fest.example.com");
        try
        {
            var html = await AppFixture.TextAsync(client, "/Admin/Security");
            Assert.Contains("Auf dem Server festgelegt (INVOICEMESH__Server__PublicUrl).", html);
            await AppFixture.PostFormAsync(client, "/Admin/Security",
                new Dictionary<string, string> { ["Input.SessionDays"] = "30", ["Input.ShareLinkDays"] = "10", ["Input.PublicUrl"] = "https://anders.example.com" });
            Assert.Equal(30, Config.Current.Security.SessionDays);
            Assert.NotEqual("https://anders.example.com", Config.Current.Server.PublicUrl);
        }
        finally
        {
            Environment.SetEnvironmentVariable("INVOICEMESH__Server__PublicUrl", null);
        }
    }

    [DatabaseFact]
    public async Task The_system_page_says_what_is_not_in_order()
    {
        using var client = await AdminAsync();
        await app.WithScopeAsync(async sp =>
        {
            // The other tests of this class make plans as well.
            var db = sp.GetRequiredService<Data.ImDbContext>();
            await db.BackupRun.ExecuteDeleteAsync();
            await db.BackupPlan.ExecuteDeleteAsync();
        });
        var html = await AppFixture.TextAsync(client, "/Admin/System");
        Assert.Contains("Deine Belege werden noch nicht gesichert.", html);

        await app.WithScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<Data.ImDbContext>();
            var target = new BackupTarget { Name = "Ordner", Kind = BackupTargetKind.Local, Path = "ziel" };
            db.BackupTarget.Add(target);
            await db.SaveChangesAsync();
            db.BackupPlan.Add(new BackupPlan { Name = "Nachts", TargetId = target.Id });
            db.BackupRun.Add(new BackupRun { PlanName = "Nachts", TargetName = "Ordner", StartDate = DateTime.UtcNow, EndDate = DateTime.UtcNow, Status = BackupRunStatus.Failed, Message = "Kein Platz" });
            await db.SaveChangesAsync();
        });
        Assert.Contains("Die letzte ist fehlgeschlagen.", await AppFixture.TextAsync(client, "/Admin/System"));
    }

    /// <summary>The fields of a form as a browser would send them back untouched.</summary>
    private static Dictionary<string, string> PlanFields(long target, string name) => new()
    {
        ["Input.Name"] = name, ["Input.TargetId"] = target.ToString(), ["Input.Scope"] = "SystemOnly", ["Input.Schedule"] = "Daily", ["Input.IntervalHours"] = "6", ["Input.TimeOfDay"] = "02:30",
        ["Input.DayOfWeek"] = "Sunday", ["Input.DayOfMonth"] = "1", ["Input.KeepLast"] = "7", ["Input.KeepDaily"] = "0", ["Input.KeepWeekly"] = "0", ["Input.KeepMonthly"] = "0", ["Input.IsEnabled"] = "false",
    };

    [DatabaseFact]
    public async Task A_backup_plan_can_be_saved_again_and_its_name_is_its_own()
    {
        using var client = await AdminAsync();
        var (here, there) = await app.WithScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<Data.ImDbContext>();
            var a = new BackupTarget { Name = "Hier", Kind = BackupTargetKind.Local, Path = "hier" };
            var b = new BackupTarget { Name = "Dort", Kind = BackupTargetKind.Local, Path = "dort" };
            db.BackupTarget.AddRange(a, b);
            await db.SaveChangesAsync();
            return (a.Id, b.Id);
        });
        const string address = "/Admin/Backup/Plans/Edit";
        Task<List<BackupPlan>> PlansAsync() => app.WithScopeAsync(sp => sp.GetRequiredService<Data.ImDbContext>().BackupPlan.AsNoTracking().Where(p => p.TargetId == here || p.TargetId == there).OrderBy(p => p.Id).ToListAsync());

        Assert.Equal("/Admin/Backup/Plans", AppFixture.LocationPath(await AppFixture.PostFormAsync(client, address, PlanFields(here, "Woche"))));
        var id = (await PlansAsync()).Single().Id;

        // Unchanged, with another time, and with another target.
        Assert.Equal("/Admin/Backup/Plans", AppFixture.LocationPath(await AppFixture.PostFormAsync(client, $"{address}?id={id}", PlanFields(here, "Woche"))));
        Assert.Equal("/Admin/Backup/Plans", AppFixture.LocationPath(await AppFixture.PostFormAsync(client, $"{address}?id={id}", new Dictionary<string, string>(PlanFields(here, "Woche")) { ["Input.TimeOfDay"] = "04:15" })));
        Assert.Equal(new TimeOnly(4, 15), (await PlansAsync()).Single().TimeOfDay);
        Assert.Equal("/Admin/Backup/Plans", AppFixture.LocationPath(await AppFixture.PostFormAsync(client, $"{address}?id={id}", PlanFields(there, "Woche"))));
        Assert.Equal(there, (await PlansAsync()).Single().TargetId);

        // The same name at the same target, also when only the file names would be the same; at another target it is no trouble.
        Assert.Contains("Diesen Namen hat schon ein anderer Plan mit diesem Ziel.", await AppFixture.TextAsync(await AppFixture.PostFormAsync(client, address, PlanFields(there, "woche!"))));
        Assert.Equal("/Admin/Backup/Plans", AppFixture.LocationPath(await AppFixture.PostFormAsync(client, address, PlanFields(here, "Woche"))));
        Assert.Equal(2, (await PlansAsync()).Count);

        // The name a new plan is offered is free.
        Assert.Contains("value=\"Jede Nacht\"", await client.GetStringAsync(address));
        await AppFixture.PostFormAsync(client, address, PlanFields(here, "Jede Nacht"));
        Assert.Contains("value=\"Jede Nacht 2\"", await client.GetStringAsync(address));
    }

    [DatabaseFact]
    public async Task A_target_that_a_plan_uses_stays_and_says_which_plan_it_is()
    {
        using var client = await AdminAsync();
        var (target, plan) = await app.WithScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<Data.ImDbContext>();
            var t = new BackupTarget { Name = "In Benutzung", Kind = BackupTargetKind.Local, Path = "ziel" };
            db.BackupTarget.Add(t);
            await db.SaveChangesAsync();
            var p = new BackupPlan { Name = "Wichtiger Plan", TargetId = t.Id };
            db.BackupPlan.Add(p);
            await db.SaveChangesAsync();
            return (t.Id, p.Id);
        });

        var refused = await AppFixture.PostFormAsync(client, $"/Admin/Backup/Targets/Edit?id={target}", new Dictionary<string, string>(), $"/Admin/Backup/Targets/Edit?id={target}&handler=Delete");
        Assert.Contains("Wichtiger Plan", await AppFixture.TextAsync(client, refused.Headers.Location!.ToString()));

        await AppFixture.PostFormAsync(client, $"/Admin/Backup/Plans/Edit?id={plan}", new Dictionary<string, string>(), $"/Admin/Backup/Plans/Edit?id={plan}&handler=Delete");
        var gone = await AppFixture.PostFormAsync(client, $"/Admin/Backup/Targets/Edit?id={target}", new Dictionary<string, string>(), $"/Admin/Backup/Targets/Edit?id={target}&handler=Delete");
        Assert.Equal("/Admin/Backup/Targets", AppFixture.LocationPath(gone));
    }
}
