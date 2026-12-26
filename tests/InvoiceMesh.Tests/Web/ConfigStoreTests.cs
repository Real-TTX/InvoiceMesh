using InvoiceMesh.Configuration;

namespace InvoiceMesh.Tests.Web;

public sealed class ConfigStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "im-config-" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    [Fact]
    public void An_unknown_time_zone_is_named_and_the_usual_one_stays()
    {
        var before = Services.Fmt.Zone.Id;
        try
        {
            Services.Fmt.Configure("Europe/Berln");
            Assert.Equal("Europe/Berln", Services.Fmt.UnknownZone);
            Assert.Equal("Europe/Berlin", Services.Fmt.Zone.Id);
        }
        finally
        {
            Services.Fmt.Configure(before);
        }

        Assert.Null(Services.Fmt.UnknownZone);
    }

    [Fact]
    public void The_public_address_is_still_there_after_a_restart()
    {
        new ConfigStore(_dir).Update(c =>
        {
            c.Server.PublicUrl = "https://invoices.example.test";
            c.Security.RequireTotpForAdmins = true;
        });

        var restarted = new ConfigStore(_dir).Current;
        Assert.Equal("https://invoices.example.test", restarted.Server.PublicUrl);
        Assert.True(restarted.Security.RequireTotpForAdmins);
    }

    [Fact]
    public void The_password_of_the_database_is_never_written_to_the_file()
    {
        var store = new ConfigStore(_dir);
        store.Current.Database.Password = "from-the-environment";
        store.Update(c => c.Security.SessionDays = 7);

        Assert.DoesNotContain("from-the-environment", File.ReadAllText(Path.Combine(_dir, "config", "app.json")));
    }
}
