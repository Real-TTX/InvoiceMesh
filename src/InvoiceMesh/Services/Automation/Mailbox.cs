using InvoiceMesh.Configuration;
using InvoiceMesh.Data.Entities;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Security;

namespace InvoiceMesh.Services.Automation;

/// <summary>The connection to a mailbox and the way to its folders: the same for the mails that are fetched and for those that are put there.</summary>
public sealed class Mailbox(SecretProtector secrets, ILogger<Mailbox> logger)
{
    /// <summary>What every mail server calls the inbox.</summary>
    public const string Inbox = "INBOX";

    public async Task<ImapClient> ConnectAsync(IntakeSource source, CancellationToken ct)
    {
        var password = secrets.Require(source.PasswordProtected, "Das Passwort des Postfachs ist nicht mehr lesbar. Gib es im Eingang neu ein.");
        var client = new ImapClient { Timeout = 60_000 };
        try
        {
            var security = source.Security switch
            {
                MailSecurity.Tls => SecureSocketOptions.SslOnConnect,
                MailSecurity.StartTls => SecureSocketOptions.StartTls,
                _ => SecureSocketOptions.None,
            };
            await client.ConnectAsync(source.Host ?? "", source.Port, security, ct);
            await client.AuthenticateAsync(source.UserName ?? "", password, ct);
            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    // ------------------------------------------------------------------------------------------------ folders

    /// <summary>
    /// The folder a person means, null when there is none that holds mails. They write what their mail program shows ("Rechnungen/Processed", also with a slash in front); on many servers it is
    /// called something else ("INBOX.Rechnungen.Processed"), and that name is taken as well.
    /// </summary>
    public static async Task<IMailFolder?> FindAsync(ImapClient client, string name, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        if (await TryAsync(() => client.GetFolderAsync(name.Trim(), ct)) is { } exact && HoldsMails(exact))
        {
            return exact;
        }

        var (folder, path) = Start(client, name);
        foreach (var part in path)
        {
            if (await ChildAsync(folder, part, ct) is not { } next)
            {
                return null;
            }

            folder = next;
        }

        return HoldsMails(folder) && (path.Count > 0 || IsInbox(folder)) ? folder : null;
    }

    /// <summary>The folder a person means; what is missing of it is made. A new one is subscribed to, else many mail programs do not show it.</summary>
    /// <exception cref="DeliveryException">The server does not let it be made.</exception>
    public async Task<IMailFolder> GetOrCreateAsync(ImapClient client, string name, CancellationToken ct)
    {
        if (await FindAsync(client, name, ct) is { } there)
        {
            return there;
        }

        var (folder, path) = Start(client, name);
        if (path.Count == 0)
        {
            throw new FolderNotFoundException(name);
        }

        for (var i = 0; i < path.Count; i++)
        {
            var next = await ChildAsync(folder, path[i], ct);
            if (next is null || (i == path.Count - 1 && !HoldsMails(next)))
            {
                try
                {
                    next = await folder.CreateAsync(path[i], true, ct);
                }
                catch (ImapCommandException ex)
                {
                    // Some servers only say that it is there already.
                    next = await ChildAsync(folder, path[i], ct);
                    if (next is null || !HoldsMails(next))
                    {
                        logger.LogWarning(ex, "The folder {Folder} could not be made.", name);
                        throw new DeliveryException($"Der Ordner „{name.Trim()}“ lässt sich nicht anlegen. Lege ihn im Postfach selbst an.");
                    }
                }

                await SubscribeAsync(next ?? throw new FolderNotFoundException(name), ct);
            }

            folder = next;
        }

        return folder;
    }

    /// <summary>Many mail programs show only the folders that are subscribed to. A server that does not know that is no reason to stop.</summary>
    public async Task SubscribeAsync(IMailFolder folder, CancellationToken ct)
    {
        try
        {
            await folder.SubscribeAsync(ct);
        }
        catch (ImapCommandException ex)
        {
            logger.LogInformation(ex, "The folder {Folder} could not be subscribed to.", folder.FullName);
        }
    }

    /// <summary>
    /// The folder the finished XRechnungen of this mailbox go into, null when it is not there yet. It is none of the two the intake works with: there the mails would come in again, or lie beside
    /// the ones they were made of.
    /// </summary>
    /// <exception cref="DeliveryException">It is one of them, or nothing can be put into it.</exception>
    public static async Task<IMailFolder?> FindForFilingAsync(ImapClient client, IntakeSource source, CancellationToken ct)
    {
        if (await FindAsync(client, source.FileFolder ?? "", ct) is not { } folder)
        {
            return null;
        }

        if (await FindAsync(client, source.MailFolder, ct) is { } read && AreSame(read, folder))
        {
            throw new DeliveryException(IsReadFrom);
        }

        if (source.DoneFolder is { Length: > 0 } name && await FindAsync(client, name, ct) is { } done && AreSame(done, folder))
        {
            throw new DeliveryException(IsForDone);
        }

        if (await folder.OpenAsync(FolderAccess.ReadWrite, ct) != FolderAccess.ReadWrite)
        {
            throw new DeliveryException($"In den Ordner „{PathOf(folder)}“ darf InvoiceMesh nichts legen. Nimm einen anderen.");
        }

        return folder;
    }

    public const string IsReadFrom = "Aus diesem Ordner holt InvoiceMesh ab. Nimm einen anderen.";

    public const string IsForDone = "Hier liegen schon die eingegangenen E-Mails. Nimm einen anderen Ordner.";

    /// <summary>The way to a folder as mail programs show it: "INBOX/Processed".</summary>
    public static string PathOf(IMailFolder folder) => folder.DirectorySeparator is '\0' or '/' ? folder.FullName : folder.FullName.Replace(folder.DirectorySeparator, '/');

    /// <summary>Whether two names a person wrote mean the same folder, as far as that can be said without asking the server.</summary>
    public static bool AreSame(string a, string b)
    {
        static string Plain(string name)
        {
            var (fromInbox, path) = Split(name, "", '/');
            return path.Count == 0 && fromInbox ? Inbox : string.Join('/', path);
        }

        return Plain(a).Equals(Plain(b), StringComparison.OrdinalIgnoreCase);
    }

    private static bool AreSame(IMailFolder a, IMailFolder b) => a.FullName == b.FullName || (IsInbox(a) && IsInbox(b));

    private static bool IsInbox(IMailFolder folder) => folder.FullName.Equals(Inbox, StringComparison.OrdinalIgnoreCase);

    private static bool HoldsMails(IMailFolder folder) => (folder.Attributes & (FolderAttributes.NoSelect | FolderAttributes.NonExistent)) == 0;

    /// <summary>
    /// The names on the way to a folder, from the inbox or from where the folders of the person begin. That place has a name of its own on some servers (<paramref name="root"/>, mostly "INBOX"),
    /// which people may write or leave out.
    /// </summary>
    public static (bool FromInbox, IReadOnlyList<string> Path) Split(string name, string root, char separator)
    {
        char[] between = separator == '\0' ? ['/', '\\'] : ['/', '\\', separator];
        List<string> Parts(string text) => [.. text.Split(between, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
        var (path, start) = (Parts(name), Parts(root));
        if (start.Count > 0 && path.Count >= start.Count && start.Zip(path).All(p => p.First.Equals(p.Second, StringComparison.OrdinalIgnoreCase)))
        {
            path.RemoveRange(0, start.Count);
            return (path.Count == 0 && start is [var only] && only.Equals(Inbox, StringComparison.OrdinalIgnoreCase), path);
        }

        if (path.Count > 0 && (path[0].Equals(Inbox, StringComparison.OrdinalIgnoreCase) || path[0].Equals("Posteingang", StringComparison.OrdinalIgnoreCase)))
        {
            path.RemoveAt(0);
            return (true, path);
        }

        return (false, path);
    }

    /// <summary>Where the way to a folder begins, and the names on it.</summary>
    private static (IMailFolder Folder, IReadOnlyList<string> Path) Start(ImapClient client, string name)
    {
        var root = client.PersonalNamespaces.Count > 0 ? client.GetFolder(client.PersonalNamespaces[0]) : client.Inbox.ParentFolder ?? client.Inbox;
        var (fromInbox, path) = Split(name, root.FullName, root.DirectorySeparator == '\0' ? client.Inbox.DirectorySeparator : root.DirectorySeparator);
        return (fromInbox ? client.Inbox : root, path);
    }

    /// <summary>A folder in another one. When there is none with this very name, one that differs only in capital letters is meant.</summary>
    private static async Task<IMailFolder?> ChildAsync(IMailFolder folder, string name, CancellationToken ct)
        => await TryAsync(() => folder.GetSubfolderAsync(name, ct))
           ?? (await folder.GetSubfoldersAsync(false, ct)).FirstOrDefault(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    private static async Task<IMailFolder?> TryAsync(Func<Task<IMailFolder>> find)
    {
        try
        {
            return await find();
        }
        catch (FolderNotFoundException)
        {
            return null;
        }
    }
}
