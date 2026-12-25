namespace InvoiceMesh.Tests.Web;

/// <summary>What the files for an installation promise: no password that everybody knows, limits for the memory, and the settings that keep it small.</summary>
public class DeploymentTests
{
    private static string Read(string name)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "InvoiceMesh.slnx")))
        {
            dir = dir.Parent;
        }

        return File.ReadAllText(Path.Combine(dir!.FullName, name));
    }

    [Theory]
    [InlineData("docker-compose.yml")]
    [InlineData("README.md")]
    public void The_database_password_has_no_fallback_and_both_containers_have_a_limit(string file)
    {
        var text = Read(file);
        Assert.DoesNotContain("INVOICEMESH_DB_PASSWORD:-", text);
        Assert.Contains("INVOICEMESH_DB_PASSWORD:?", text);
        Assert.Contains("mem_limit: 1g", text);
        Assert.Contains("mem_limit: 512m", text);
        Assert.Equal("", new Configuration.DatabaseConfig().Password);
    }

    [Fact]
    public void The_compose_file_passes_on_every_variable_the_example_explains()
    {
        var compose = Read("docker-compose.yml");
        var names = Read(".env.example").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && l[0] != '#').Select(l => l.Split('=')[0]).ToList();

        Assert.True(names.Count >= 8);
        Assert.All(names, name => Assert.Contains("${" + name, compose));
    }

    [Theory]
    [InlineData("MALLOC_ARENA_MAX=2")]
    [InlineData("MALLOC_MMAP_THRESHOLD_=131072")]
    [InlineData("MALLOC_TRIM_THRESHOLD_=131072")]
    [InlineData("org.opencontainers.image.source=")]
    [InlineData("--healthcheck")]
    public void The_image_sets(string expected) => Assert.Contains(expected, Read("Dockerfile"));
}
