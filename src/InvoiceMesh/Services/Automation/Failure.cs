using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using InvoiceMesh.Data;
using InvoiceMesh.Storage;
using MailKit;
using MailKit.Security;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace InvoiceMesh.Services.Automation;

/// <summary>
/// What went wrong with a folder, a NAS, a mailbox or an address, in words a person can act on: what happened and what to do. The technical text stays in the log.
/// </summary>
public static class Failure
{
    /// <summary>
    /// The sentence when InvoiceMesh itself cannot go on because its storage or its database takes nothing at the moment, null when it is anything else. Such a failure says nothing about
    /// the file or the mail that was just being taken in: that one stays where it is and is taken when the installation works again.
    /// </summary>
    public static string? OfInstallation(Exception ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
        {
            switch (e)
            {
                case StorageFaultException:
                    return e.Message;
                case PostgresException { SqlState: PostgresErrorCodes.DiskFull }:
                    return "Die Datenbank von InvoiceMesh hat keinen Platz mehr.";
                case PostgresException postgres when IsAway(postgres.SqlState):
                case NpgsqlException and not PostgresException:
                    return "Die Datenbank von InvoiceMesh ist nicht erreichbar.";
            }
        }

        return null;
    }

    /// <summary>The database refuses everybody (it starts, it stops, it has no room, the sign-in is not valid any more), and not this one statement.</summary>
    private static bool IsAway(string state)
        => state[..2] is "08" or "28" or "3D" or "53" or "57" or "58" || state == PostgresErrorCodes.ReadOnlySqlTransaction;

    /// <summary>The message for a person. <paramref name="server"/> is the server that was asked, <paramref name="port"/> its port.</summary>
    public static string Of(Exception ex, string? server = null, int? port = null)
    {
        var name = string.IsNullOrWhiteSpace(server) ? null : server.Trim();
        var who = name is null ? "Der Server" : $"„{name}“";
        return OfInstallation(ex) ?? ex switch
        {
            StorageException or DefinitionException or InvoiceException or DeliveryException => ex.Message,
            SslHandshakeException ssl => Certificate(ssl, name, who, port),
            MailKit.Security.AuthenticationException => $"{who} nimmt die Anmeldung nicht an. Prüfe Benutzername und Passwort; viele Anbieter verlangen für Programme ein eigenes App-Passwort.",
            System.Security.Authentication.AuthenticationException => $"{CertificateOf(name)} ist nicht vertrauenswürdig. Es muss für diesen Namen ausgestellt und gültig sein.",
            FolderNotFoundException folder => $"Den Ordner „{folder.FolderName}“ gibt es im Postfach nicht. Prüfe den Namen.",
            HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError } => $"{CertificateOf(name)} ist nicht vertrauenswürdig. Es muss für diesen Namen ausgestellt und gültig sein.",
            HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError } => $"{Unknown(name)} Prüfe die Adresse.",
            HttpRequestException { InnerException: SocketException socket } => Socket(socket, name, who, port),
            HttpRequestException => $"{who} hat nicht so geantwortet, wie es sein muss. Prüfe die Adresse.",
            SocketException socket => Socket(socket, name, who, port),
            IOException { InnerException: SocketException socket } => Socket(socket, name, who, port),
            OperationCanceledException or TimeoutException => $"{who} hat nicht rechtzeitig geantwortet.",
            ServiceNotConnectedException or ServiceNotAuthenticatedException or ProtocolException or CommandException => $"{who} hat die Verbindung abgebrochen oder versteht die Anfrage nicht. Prüfe Server und Port.",
            UnauthorizedAccessException => "InvoiceMesh darf hier nicht lesen oder schreiben. Prüfe die Rechte des Ordners.",
            DirectoryNotFoundException => "Den Ordner gibt es nicht. Prüfe den Pfad.",
            IOException io when (io.HResult & 0xFFFF) is 32 or 33 => "Die Datei ist noch in einem anderen Programm geöffnet.",
            IOException => "Die Datei lässt sich nicht lesen oder schreiben.",
            DbUpdateException or NpgsqlException => "Das Ergebnis ließ sich nicht speichern. Es wird noch einmal versucht.",
            UriFormatException => "Das ist keine gültige Adresse.",
            _ => $"Ein unerwarteter Fehler ist aufgetreten: {ex.Message}",
        };
    }

    private static string CertificateOf(string? name) => name is null ? "Das Zertifikat des Servers" : $"Das Zertifikat von „{name}“";

    private static string Unknown(string? name) => name is null ? "Den Server gibt es nicht." : $"Den Server „{name}“ gibt es nicht.";

    private static string Socket(SocketException ex, string? name, string who, int? port) => ex.SocketErrorCode switch
    {
        SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain => $"{Unknown(name)} Prüfe den Namen.",
        SocketError.ConnectionRefused => $"{who} nimmt {(port is { } p ? $"auf Port {p} " : "")}keine Verbindung an. Prüfe Server und Port.",
        SocketError.TimedOut or SocketError.HostUnreachable or SocketError.NetworkUnreachable => $"{who} ist nicht erreichbar. Prüfe, ob der Server läuft und eine Firewall ihn freigibt.",
        _ => $"Die Verbindung {(name is null ? "zum Server" : $"zu {who}")} ist abgebrochen.",
    };

    private static string Certificate(SslHandshakeException ex, string? name, string who, int? port)
    {
        if (ex.ServerCertificate is not X509Certificate2 certificate)
        {
            return $"{who} spricht {(port is { } p ? $"auf Port {p} " : "")}keine verschlüsselte Verbindung (TLS). Prüfe Port und Verschlüsselung.";
        }

        var now = DateTime.Now;
        if (certificate.NotAfter < now || certificate.NotBefore > now)
        {
            return $"{CertificateOf(name)} ist {(certificate.NotAfter < now ? "abgelaufen" : "noch nicht gültig")} ({certificate.NotBefore:dd.MM.yyyy} bis {certificate.NotAfter:dd.MM.yyyy}). Der Betreiber des Servers muss es erneuern.";
        }

        return name is null || certificate.MatchesHostname(name)
            ? $"{CertificateOf(name)} ist nicht vertrauenswürdig: Es stammt von keiner bekannten Stelle, zum Beispiel weil es selbst ausgestellt ist."
            : $"Das Zertifikat gehört nicht zu {who}, sondern zu „{certificate.GetNameInfo(X509NameType.DnsName, false)}“. Trage diesen Namen als Server ein.";
    }
}

/// <summary>An address took the file of an export and answered with an error.</summary>
public sealed class DeliveryException(string message) : Exception(message);
