using System.Net.Sockets;
using InvoiceMesh.Services.Automation;
using InvoiceMesh.Storage;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace InvoiceMesh.Tests.Web;

/// <summary>What is a fault of the installation, and what is one of the file, the mail or the server that was asked.</summary>
public sealed class FailureTests
{
    private static PostgresException Postgres(string state) => new("text", "ERROR", "ERROR", state);

    [Theory]
    [InlineData("53100", "Die Datenbank von InvoiceMesh hat keinen Platz mehr.")]
    [InlineData("53300", "Die Datenbank von InvoiceMesh ist nicht erreichbar.")]
    [InlineData("57P01", "Die Datenbank von InvoiceMesh ist nicht erreichbar.")]
    [InlineData("57P03", "Die Datenbank von InvoiceMesh ist nicht erreichbar.")]
    [InlineData("28P01", "Die Datenbank von InvoiceMesh ist nicht erreichbar.")]
    [InlineData("25006", "Die Datenbank von InvoiceMesh ist nicht erreichbar.")]
    [InlineData("23505", null)]
    [InlineData("22021", null)]
    [InlineData("22001", null)]
    public void A_database_that_refuses_everybody_is_no_failure_of_the_file(string state, string? expected)
        => Assert.Equal(expected, Failure.OfInstallation(new DbUpdateException("save", Postgres(state))));

    [Fact]
    public void A_database_that_does_not_answer_is_no_failure_of_the_file()
        => Assert.Equal("Die Datenbank von InvoiceMesh ist nicht erreichbar.", Failure.OfInstallation(new InvalidOperationException("retry", new NpgsqlException("connect", new SocketException((int)SocketError.ConnectionRefused)))));

    [Fact]
    public void A_storage_says_whether_it_is_full_away_or_closed_and_names_no_path()
    {
        var full = new IOException("There is not enough space on /data/files", OperatingSystem.IsWindows() ? unchecked((int)0x80070070) : 28);
        Assert.Equal("Der Speicher von InvoiceMesh ist voll.", Failure.OfInstallation(StorageFaultException.Of(full)));
        Assert.Equal("Der Speicher von InvoiceMesh ist voll.", Failure.OfInstallation(StorageFaultException.Of(new StorageException("Auf „nas“ ist kein Platz mehr.") { IsFull = true })));
        Assert.Equal("Der Speicher von InvoiceMesh ist nicht erreichbar.", Failure.OfInstallation(StorageFaultException.Of(new DirectoryNotFoundException("/data/files"))));
        Assert.Equal("InvoiceMesh darf in seinem Speicher nicht schreiben.", Failure.OfInstallation(StorageFaultException.Of(new UnauthorizedAccessException("/data/files"))));
    }

    [Fact]
    public void A_file_that_is_open_elsewhere_or_a_server_that_is_away_is_not_the_installation()
    {
        Assert.Null(Failure.OfInstallation(new IOException("locked", unchecked((int)0x80070020))));
        Assert.Null(Failure.OfInstallation(new SocketException((int)SocketError.ConnectionRefused)));
        Assert.Null(Failure.OfInstallation(new StorageException("„nas“ ist nicht erreichbar.")));
    }

    [Fact]
    public async Task A_file_that_could_not_be_stored_leaves_nothing_behind()
    {
        var root = Path.Combine(Path.GetTempPath(), "im-rest-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var store = new LocalFileStore(root);
            await Assert.ThrowsAsync<IOException>(() => store.SaveAsync("2026/12/a.xml", new Breaking()));
            Assert.Empty(Directory.Exists(root) ? Directory.GetFiles(root, "*", SearchOption.AllDirectories) : []);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    /// <summary>Gives a few bytes and then fails, as a disk does that becomes full.</summary>
    private sealed class Breaking : MemoryStream
    {
        private bool _given;

        public override int Read(Span<byte> buffer)
        {
            if (_given)
            {
                throw new IOException("no more");
            }

            _given = true;
            buffer[..4].Fill(1);
            return 4;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => ValueTask.FromResult(Read(buffer.Span));

        public override Task CopyToAsync(Stream destination, int bufferSize, CancellationToken cancellationToken)
        {
            destination.Write([1, 2, 3, 4]);
            throw new IOException("no more");
        }
    }
}
