using System.Net.Sockets;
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
}
