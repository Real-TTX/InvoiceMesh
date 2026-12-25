using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using InvoiceMesh.Data;
using InvoiceMesh.Storage;
using MailKit;
using MailKit.Security;
using Microsoft.EntityFrameworkCore;

namespace InvoiceMesh.Services.Automation;

/// <summary>
/// What went wrong with a folder, a NAS, a mailbox or an address, in words a person can act on: what happened and what to do. The technical text stays in the log.
/// </summary>
public static class Failure
{
    /// <summary>The message for a person. <paramref name="server"/> is the server that was asked, <paramref name="port"/> its port.</summary>
    public static string Of(Exception ex, string? server = null, int? port = null)
    {
        var who = string.IsNullOrWhiteSpace(server) ? "Der Server" : $"„{server}“";
        return ex switch
        {
            StorageException or DefinitionException or InvoiceException or DeliveryException => ex.Message,
            SslHandshakeException ssl => Certificate(ssl, who, port),
            MailKit.Security.AuthenticationException => $"{who} nimmt die Anmeldung nicht an. Prüfe Benutzername und Passwort; viele Anbieter verlangen für Programme ein eigenes App-Passwort.",
            System.Security.Authentication.AuthenticationException => $"Das Zertifikat von {who} ist nicht vertrauenswürdig. Es muss für diesen Namen ausgestellt und gültig sein.",
            FolderNotFoundException folder => $"Den Ordner „{folder.FolderName}“ gibt es im Postfach nicht. Prüfe den Namen.",
            HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError } => $"Das Zertifikat von {who} ist nicht vertrauenswürdig. Es muss für diesen Namen ausgestellt und gültig sein.",
            HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError } => $"Den Server {who} gibt es nicht. Prüfe die Adresse.",
            HttpRequestException { InnerException: SocketException socket } => Socket(socket, who, port),
            HttpRequestException => $"{who} hat nicht so geantwortet, wie es sein muss. Prüfe die Adresse.",
            SocketException socket => Socket(socket, who, port),
            IOException { InnerException: SocketException socket } => Socket(socket, who, port),
            OperationCanceledException or TimeoutException => $"{who} hat nicht rechtzeitig geantwortet.",
            ServiceNotConnectedException or ServiceNotAuthenticatedException or ProtocolException or CommandException => $"{who} hat die Verbindung abgebrochen oder versteht die Anfrage nicht. Prüfe Server und Port.",
            UnauthorizedAccessException => "InvoiceMesh darf hier nicht lesen oder schreiben. Prüfe die Rechte des Ordners.",
            DirectoryNotFoundException => "Den Ordner gibt es nicht. Prüfe den Pfad.",
            IOException io => $"Die Datei lässt sich nicht lesen oder schreiben: {io.Message}",
            DbUpdateException or Npgsql.NpgsqlException => "Das Ergebnis ließ sich nicht speichern. Es wird noch einmal versucht.",
            UriFormatException => "Das ist keine gültige Adresse.",
            _ => $"Ein unerwarteter Fehler ist aufgetreten: {ex.Message}",
        };
    }

    private static string Socket(SocketException ex, string who, int? port) => ex.SocketErrorCode switch
    {
        SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain => $"Den Server {who} gibt es nicht. Prüfe den Namen.",
        SocketError.ConnectionRefused => $"{who} nimmt {(port is { } p ? $"auf Port {p} " : "")}keine Verbindung an. Prüfe Server und Port.",
        SocketError.TimedOut or SocketError.HostUnreachable or SocketError.NetworkUnreachable => $"{who} ist nicht erreichbar. Prüfe, ob der Server läuft und eine Firewall ihn freigibt.",
        _ => $"Die Verbindung zu {who} ist abgebrochen.",
    };

    private static string Certificate(SslHandshakeException ex, string who, int? port)
    {
        if (ex.ServerCertificate is not X509Certificate2 certificate)
        {
            return $"{who} spricht {(port is { } p ? $"auf Port {p} " : "")}keine verschlüsselte Verbindung (TLS). Prüfe Port und Verschlüsselung.";
        }

        var now = DateTime.Now;
        if (certificate.NotAfter < now || certificate.NotBefore > now)
        {
            return $"Das Zertifikat von {who} ist {(certificate.NotAfter < now ? "abgelaufen" : "noch nicht gültig")} ({certificate.NotBefore:dd.MM.yyyy} bis {certificate.NotAfter:dd.MM.yyyy}). Der Betreiber des Servers muss es erneuern.";
        }

        var host = who.Trim('„', '“');
        return certificate.MatchesHostname(host)
            ? $"Das Zertifikat von {who} ist nicht vertrauenswürdig: Es stammt von keiner bekannten Stelle, zum Beispiel weil es selbst ausgestellt ist."
            : $"Das Zertifikat gehört nicht zu {who}, sondern zu „{certificate.GetNameInfo(X509NameType.DnsName, false)}“. Trage diesen Namen als Server ein.";
    }
}

/// <summary>An address took the file of an export and answered with an error.</summary>
public sealed class DeliveryException(string message) : Exception(message);
