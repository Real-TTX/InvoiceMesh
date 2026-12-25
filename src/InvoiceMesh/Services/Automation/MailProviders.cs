using InvoiceMesh.Data.Entities;

namespace InvoiceMesh.Services.Automation;

/// <summary>How a mailbox is reached over IMAP. <paramref name="Hint"/> says what the provider wants besides the address and the password.</summary>
public sealed record MailSettings(string Name, string Host, int Port, MailSecurity Security, string? Hint = null, bool Possible = true);

/// <summary>The IMAP servers of the usual providers, by the domain of the address, so that nobody has to look them up.</summary>
public static class MailProviders
{
    private const string AppPassword = "Erzeuge in deinem Konto ein App-Passwort und trage es hier ein.";

    private const string SwitchOn = "Schalte in den Einstellungen deines Postfachs den Zugriff über IMAP ein.";

    private static readonly (string[] Domains, MailSettings Settings)[] Known =
    [
        (["gmail.com", "googlemail.com"], new("Gmail", "imap.gmail.com", 993, MailSecurity.Tls, AppPassword)),
        (["outlook.com", "outlook.de", "hotmail.com", "hotmail.de", "live.com", "live.de", "msn.com"], new("Outlook.com", "outlook.office365.com", 993, MailSecurity.Tls,
            "Microsoft erlaubt keine Anmeldung mit Passwort mehr. Leite die Rechnungen an ein anderes Postfach weiter.", Possible: false)),
        (["gmx.de", "gmx.net", "gmx.at", "gmx.ch", "gmx.eu", "gmx.com"], new("GMX", "imap.gmx.net", 993, MailSecurity.Tls, SwitchOn)),
        (["web.de", "email.de"], new("WEB.DE", "imap.web.de", 993, MailSecurity.Tls, SwitchOn)),
        (["t-online.de", "magenta.de"], new("Telekom", "secureimap.t-online.de", 993, MailSecurity.Tls, "Trage das Passwort für E-Mail-Programme ein, nicht das des Kundencenters.")),
        (["icloud.com", "me.com", "mac.com"], new("iCloud", "imap.mail.me.com", 993, MailSecurity.Tls, AppPassword)),
        (["yahoo.com", "yahoo.de", "ymail.com"], new("Yahoo", "imap.mail.yahoo.com", 993, MailSecurity.Tls, AppPassword)),
        (["aol.com", "aol.de"], new("AOL", "imap.aol.com", 993, MailSecurity.Tls, AppPassword)),
        (["freenet.de"], new("freenet", "mx.freenet.de", 993, MailSecurity.Tls)),
        (["posteo.de", "posteo.net", "posteo.at", "posteo.ch"], new("Posteo", "posteo.de", 993, MailSecurity.Tls)),
        (["mailbox.org"], new("mailbox.org", "imap.mailbox.org", 993, MailSecurity.Tls)),
        (["ionos.de", "online.de", "onlinehome.de"], new("IONOS", "imap.ionos.de", 993, MailSecurity.Tls)),
        (["vodafone.de", "arcor.de", "vodafonemail.de", "unitybox.de"], new("Vodafone", "imap.vodafonemail.de", 993, MailSecurity.Tls)),
        (["fastmail.com", "fastmail.fm"], new("Fastmail", "imap.fastmail.com", 993, MailSecurity.Tls, AppPassword)),
    ];

    /// <summary>The settings of the provider of an address; null when it is none of the known ones.</summary>
    public static MailSettings? Of(string? address)
        => Domain(address) is { } domain ? Known.FirstOrDefault(k => k.Domains.Contains(domain)).Settings : null;

    /// <summary>The names under which the IMAP server of an own domain usually answers.</summary>
    public static IReadOnlyList<string> Guesses(string? address) => Domain(address) is { } domain ? [$"imap.{domain}", $"mail.{domain}", domain] : [];

    private static string? Domain(string? address)
    {
        var at = address?.LastIndexOf('@') ?? -1;
        var domain = at < 1 ? "" : address![(at + 1)..].Trim().TrimEnd('.').ToLowerInvariant();
        return Uri.CheckHostName(domain) == UriHostNameType.Dns && domain.Contains('.', StringComparison.Ordinal) ? domain : null;
    }
}
