using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using InvoiceMesh.Configuration;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Platform;
using MatPlatform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace InvoiceMesh.Tests.Integration;

/// <summary>The description of InvoiceMesh for the platform (contract 2): valid against the icons of the toolkit, and every tile, field and button exists.</summary>
public sealed class PlatformDescriptionTests
{
    [Theory]
    [InlineData("de")]
    [InlineData("en")]
    public void The_description_is_valid_with_the_icons_of_the_toolkit(string language)
    {
        var sprite = MatPlatformValidator.ReadSprite(Path.Combine(Root(), "lib", "MatUi", "wwwroot", "img", "matui-icons.svg"));
        Assert.Empty(MatPlatformValidator.Validate(MatPlatformBuilder.Build(o => InvoiceMeshPlatform.Describe(o, null), language), sprite));
        Assert.Empty(MatPlatformValidator.Validate(MatPlatformBuilder.Build(o => InvoiceMeshPlatform.Describe(o, "https://invoices.example.com"), language), sprite));
    }

    [Fact]
    public void The_address_is_fixed_while_the_platform_sets_it()
    {
        Assert.Null(Field(null).Fixed);
        Assert.True(Field("https://invoices.example.com").Fixed);
        Assert.Contains("MAT_PUBLIC_URL", Field("https://invoices.example.com").Hint);

        static MatField Field(string? url) => MatPlatformBuilder.Build(o => InvoiceMeshPlatform.Describe(o, url), "de").Configure.Single(f => f.Key == "publicUrl");
    }

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "InvoiceMesh.slnx")))
        {
            dir = dir.Parent;
        }

        return dir!.FullName;
    }
}

/// <summary>The platform talks to a running InvoiceMesh: values, settings, buttons and the health of what it needs.</summary>
[Collection(IntegrationCollection.Name)]
public sealed class PlatformTests : IClassFixture<AppFixture>
{
    private const string Key = "test-api-key-0123456789";

    private readonly AppFixture _app;

    public PlatformTests(AppFixture app)
    {
        _app = app;

        // The key is read once, while the application of this class starts; the other classes run without one.
        Environment.SetEnvironmentVariable("MAT_API_KEY", Key);
        _ = _app.Services;
        Environment.SetEnvironmentVariable("MAT_API_KEY", null);
    }

    private HttpClient Api()
    {
        var client = _app.NewClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", Key);
        return client;
    }

    [DatabaseFact]
    public async Task Every_tile_has_a_value_and_the_list_shows_what_is_to_review()
    {
        await _app.EnsureAdminAsync();
        await _app.CreateDocumentAsync("Plattform");
        using var api = Api();

        var definition = await api.GetFromJsonAsync<JsonElement>("/api");
        var state = (await api.GetFromJsonAsync<JsonElement>("/api/state")).GetProperty("values");
        foreach (var tile in definition.GetProperty("state").EnumerateArray())
        {
            Assert.True(state.TryGetProperty(tile.GetProperty("key").GetString()!, out _), "no value for the tile " + tile.GetProperty("key").GetString());
        }

        Assert.True(state.GetProperty("storage").GetProperty("value").GetInt64() > 0);
        Assert.Equal(JsonValueKind.String, state.GetProperty("lastReceipt").GetProperty("value").ValueKind);
        Assert.NotEmpty(state.GetProperty("backup").GetProperty("text").GetString()!);
        Assert.Equal(HttpStatusCode.OK, (await api.GetAsync("/api/widgets/review")).StatusCode);
    }

    [DatabaseFact]
    public async Task The_settings_can_be_read_and_changed_and_nonsense_is_refused()
    {
        await _app.EnsureAdminAsync();
        using var api = Api();
        var config = _app.Services.GetRequiredService<ConfigStore>();

        var saved = await api.PutAsJsonAsync("/api/configure", new { values = new { maxUploadMb = 40, ocrLanguages = "deu+eng", autoPdf = false, xRechnungSyntax = "Cii", sessionDays = 7 } });
        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync());
        var p = config.Current.Processing;
        Assert.Equal((40, "deu+eng", false, XRechnungSyntaxChoice.Cii, 7), (p.MaxUploadMb, p.OcrLanguages, p.AutoPdf, p.XRechnungSyntax, config.Current.Security.SessionDays));

        Assert.False((await api.PutAsJsonAsync("/api/configure", new { values = new { maxUploadMb = 5000 } })).IsSuccessStatusCode);
        Assert.False((await api.PutAsJsonAsync("/api/configure", new { values = new { ocrLanguages = "Deutsch; rm" } })).IsSuccessStatusCode);
        Assert.Equal((40, "deu+eng"), (config.Current.Processing.MaxUploadMb, config.Current.Processing.OcrLanguages));
    }

    [DatabaseFact]
    public async Task The_buttons_start_the_intakes_and_the_backups_or_say_that_there_is_none()
    {
        await _app.EnsureAdminAsync();
        using var api = Api();
        Assert.Equal(HttpStatusCode.Conflict, (await api.PostAsync("/api/actions/runBackup", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await api.PostAsync("/api/actions/runIntake", null)).StatusCode);

        await _app.WithScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<ImDbContext>();
            var target = new BackupTarget { Name = "Ordner", Kind = BackupTargetKind.Local, Path = "ziel" };
            db.BackupTarget.Add(target);
            await db.SaveChangesAsync();
            db.BackupPlan.Add(new BackupPlan { Name = "Nachts", TargetId = target.Id, NextRunDate = DateTime.UtcNow.AddDays(1) });
            await db.SaveChangesAsync();
        });
        Assert.Equal(HttpStatusCode.OK, (await api.PostAsync("/api/actions/runBackup", null)).StatusCode);

        // Either the plan is due now, or the worker took it up already: then there is a run, or it is just being made.
        var due = false;
        for (var i = 0; i < 50 && !due; i++)
        {
            var soon = DateTime.UtcNow.AddMinutes(1);
            due = await _app.WithScopeAsync(async sp =>
            {
                var db = sp.GetRequiredService<ImDbContext>();
                return await db.BackupPlan.AllAsync(b => b.NextRunDate <= soon) || await db.BackupRun.AnyAsync();
            });
            await Task.Delay(100);
        }

        Assert.True(due);
        Assert.Equal(HttpStatusCode.OK, (await api.PostAsync("/api/actions/maintain", null)).StatusCode);
    }

    [DatabaseFact]
    public async Task The_health_check_names_a_storage_that_cannot_be_written()
    {
        await _app.EnsureAdminAsync();
        using var api = Api();
        Assert.Equal("ok", await CheckAsync("storage"));

        // A file where the folder should be: nothing can be stored.
        var cache = _app.Services.GetRequiredService<Microsoft.Extensions.Caching.Memory.IMemoryCache>();
        var files = Path.Combine(_app.DataDir, "files");
        var aside = files + "-weg";
        Directory.CreateDirectory(files);
        Directory.Move(files, aside);
        await File.WriteAllTextAsync(files, "kein Ordner");
        cache.Remove(Services.SystemStatusService.StorageKey);
        try
        {
            Assert.Equal("degraded", await CheckAsync("storage"));
            Assert.DoesNotContain(_app.DataDir, (await api.GetStringAsync("/api/health")).Replace("\\\\", "\\", StringComparison.Ordinal)); // everybody can ask this
        }
        finally
        {
            File.Delete(files);
            Directory.Move(aside, files);
            cache.Remove(Services.SystemStatusService.StorageKey);
        }

        async Task<string?> CheckAsync(string name)
        {
            var health = await api.GetFromJsonAsync<JsonElement>("/api/health");
            return health.GetProperty("checks").EnumerateArray().Single(c => c.GetProperty("name").GetString() == name).GetProperty("status").GetString();
        }
    }
}
