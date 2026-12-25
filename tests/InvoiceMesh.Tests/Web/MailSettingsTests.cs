using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using InvoiceMesh.Services.Automation;
using MailKit.Security;

namespace InvoiceMesh.Tests.Web;

/// <summary>The server of a mailbox by its address, and what a person reads when a server does not answer as it should.</summary>
public class MailSettingsTests
{
    [Theory]
    [InlineData("rechnung@gmail.com", "imap.gmail.com", true)]
    [InlineData("Rechnung@GMX.de ", "imap.gmx.net", true)]
    [InlineData("x@web.de", "imap.web.de", true)]
    [InlineData("x@t-online.de", "secureimap.t-online.de", true)]
    [InlineData("x@outlook.com", "outlook.office365.com", false)]
    public void The_usual_providers_are_known(string address, string host, bool possible)
    {
        var settings = MailProviders.Of(address);
        Assert.Equal(host, settings?.Host);
        Assert.Equal(possible, settings?.Possible);
        Assert.Equal(993, settings?.Port);
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("ohne-at")]
    [InlineData("x@localhost")]
    [InlineData("x@10.0.0.1")]
    [InlineData("x@a b.de")]
    [InlineData("@gmail.com")]
    public void What_is_no_address_asks_no_server(string? address)
    {
        Assert.Null(MailProviders.Of(address));
        Assert.Empty(MailProviders.Guesses(address));
    }

    [Fact]
    public void An_own_domain_is_asked_under_the_usual_names()
        => Assert.Equal(["imap.firma.example", "mail.firma.example", "firma.example"], MailProviders.Guesses("rechnungen@firma.example"));

    [Fact]
    public void Failures_say_what_happened_and_what_to_do()
    {
        Assert.Contains("App-Passwort", Failure.Of(new MailKit.Security.AuthenticationException("NO [AUTHENTICATIONFAILED]"), "imap.example.com"), StringComparison.Ordinal);
        Assert.Contains("„imap.example.com“ gibt es nicht", Failure.Of(new SocketException((int)SocketError.HostNotFound), "imap.example.com"), StringComparison.Ordinal);
        Assert.Contains("auf Port 143 keine Verbindung", Failure.Of(new SocketException((int)SocketError.ConnectionRefused), "imap.example.com", 143), StringComparison.Ordinal);
        Assert.Contains("nicht rechtzeitig", Failure.Of(new OperationCanceledException(), "imap.example.com"), StringComparison.Ordinal);
        Assert.Contains("keine verschlüsselte Verbindung", Failure.Of(new SslHandshakeException("The handshake failed"), "imap.example.com", 143), StringComparison.Ordinal);
        Assert.Contains("„Rechnungen“", Failure.Of(new MailKit.FolderNotFoundException("Rechnungen")), StringComparison.Ordinal);
    }

    [Fact]
    public void Without_the_name_of_a_server_the_sentence_is_still_one()
    {
        Assert.Equal("Den Server gibt es nicht. Prüfe den Namen.", Failure.Of(new SocketException((int)SocketError.HostNotFound)));
        Assert.Equal("Die Verbindung zum Server ist abgebrochen.", Failure.Of(new SocketException((int)SocketError.ConnectionReset)));
        Assert.StartsWith("Das Zertifikat des Servers ist nicht", Failure.Of(new System.Security.Authentication.AuthenticationException("The remote certificate is invalid")), StringComparison.Ordinal);
    }

    [Fact]
    public void A_certificate_says_whether_it_is_old_self_made_or_of_another_name()
    {
        string Message(string subject, DateTimeOffset from, DateTimeOffset to, string server)
        {
            using var key = RSA.Create(2048);
            var request = new CertificateRequest("CN=" + subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            var names = new SubjectAlternativeNameBuilder();
            names.AddDnsName(subject);
            request.CertificateExtensions.Add(names.Build());
            using var certificate = request.CreateSelfSigned(from, to);
            var ex = new SslHandshakeException("The SSL handshake failed");
            typeof(SslHandshakeException).GetProperty(nameof(SslHandshakeException.ServerCertificate))!.SetValue(ex, certificate);
            return Failure.Of(ex, server);
        }

        var now = DateTimeOffset.Now;
        Assert.Contains("„mail.example“ ist abgelaufen", Message("mail.example", now.AddYears(-2), now.AddYears(-1), "mail.example"), StringComparison.Ordinal);
        Assert.Contains("von keiner bekannten Stelle", Message("mail.example", now.AddDays(-1), now.AddYears(1), "mail.example"), StringComparison.Ordinal);
        Assert.Contains("gehört nicht zu „imap.example“, sondern zu „mail.example“", Message("mail.example", now.AddDays(-1), now.AddYears(1), "imap.example"), StringComparison.Ordinal);
    }

    [Fact]
    public void A_file_that_is_open_elsewhere_is_said_without_a_path_of_the_server()
    {
        var path = Path.GetTempFileName();
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var ex = Record.Exception(() => File.ReadAllBytes(path));
            Assert.DoesNotContain(Path.GetFileName(path), Failure.Of(ex!), StringComparison.Ordinal);
            Assert.DoesNotContain("process", Failure.Of(ex!), StringComparison.OrdinalIgnoreCase);
        }

        File.Delete(path);
    }
}
