using InvoiceMesh.Data.Entities;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using MailKit.Security;
using MimeKit;

namespace InvoiceMesh.Services.Automation;

/// <summary>
/// Reads a mailbox over IMAP: the unread mails of a folder, their attachments taken in as documents. A mail is marked as read afterwards and, when a
/// done folder is set, moved there (made when missing). A mail that cannot be taken in stays where it is, read and flagged, so that a person finds it. Pictures
/// inside the text of a mail (a logo in the signature) are not attachments and are left out. The mails InvoiceMesh itself puts into a mailbox (<see cref="FilingMail"/>) are never taken in,
/// wherever somebody moves them.
/// </summary>
public sealed class MailboxReader(Mailbox mailbox, ILogger<MailboxReader> logger)
{
    private const int MaxMailsPerRun = 100;

    private static readonly string[] Documents = [".pdf", ".xml", ".zip"];

    private static readonly string[] Pictures = [".png", ".jpg", ".jpeg", ".tif", ".tiff"];

    /// <summary>Takes the unread mails in, one after the other, and adds what came of each to <paramref name="outcome"/>. Throws when the mailbox itself fails.</summary>
    /// <remarks>It ends without a word when <see cref="IntakeOutcome.Fault"/> is set: then InvoiceMesh itself takes nothing at the moment, and every mail stays unread where it is.</remarks>
    public async Task FetchAsync(IntakeSource source, IntakeService intake, IntakeOutcome outcome, CancellationToken ct)
    {
        using var client = await mailbox.ConnectAsync(source, ct);
        var folder = await Mailbox.FindAsync(client, source.MailFolder, ct) ?? throw new FolderNotFoundException(source.MailFolder);
        var done = string.IsNullOrWhiteSpace(source.DoneFolder) ? null : await mailbox.GetOrCreateAsync(client, source.DoneFolder, ct);
        await folder.OpenAsync(FolderAccess.ReadWrite, ct);

        // The subject and the sender come from the list of the mailbox: they are known also of a mail that cannot be read.
        foreach (var (uid, envelope) in await UnreadAsync(folder, source, ct))
        {
            ct.ThrowIfCancellationRequested();
            var subject = envelope?.Subject ?? "";
            var from = envelope?.From.Mailboxes.FirstOrDefault()?.Address ?? "unbekannt";
            var result = await intake.TakeAsync(source, $"{folder.UidValidity}:{uid.Id}", subject, from, (one, into) => TakeAsync(source, folder, uid, subject, from, one, into, ct), ct);
            outcome.Add(result.Outcome);
            if (outcome.Fault is not null)
            {
                break;
            }

            if (result.State == IntakeState.Retry)
            {
                if (!client.IsConnected || !client.IsAuthenticated)
                {
                    // The connection went with this mail: the next run goes on, and sets the mail aside when that happens again.
                    throw new ServiceNotConnectedException();
                }

                continue;
            }

            var aside = result.State == IntakeState.SetAside;
            await folder.AddFlagsAsync(uid, aside ? MessageFlags.Seen | MessageFlags.Flagged : MessageFlags.Seen, true, ct);
            if (done is not null && !aside)
            {
                await folder.MoveToAsync(uid, done, ct);
            }

            await intake.ReleaseAsync(result, ct);
        }

        await client.DisconnectAsync(true, ct);
    }

    /// <summary>The next unread mails, without those InvoiceMesh put there itself: however many of them there are, they do not take the place of the others.</summary>
    private static async Task<List<(UniqueId Uid, Envelope? Envelope)>> UnreadAsync(IMailFolder folder, IntakeSource source, CancellationToken ct)
    {
        var unread = new List<(UniqueId, Envelope?)>();
        foreach (var some in (await folder.SearchAsync(SearchQuery.NotSeen, ct)).OrderBy(u => u.Id).Chunk(MaxMailsPerRun))
        {
            // A server may also say something about mails nobody asked for (somebody flags one at the same time), and nothing about one that was asked for: what was searched for counts.
            var known = new Dictionary<uint, Envelope>();
            foreach (var mail in await folder.FetchAsync(some, MessageSummaryItems.Envelope | MessageSummaryItems.UniqueId, ct))
            {
                if (mail is { UniqueId.IsValid: true, Envelope: { } envelope })
                {
                    known[mail.UniqueId.Id] = envelope;
                }
            }

            unread.AddRange(some.Select(uid => (uid, known.GetValueOrDefault(uid.Id))).Where(m => !FilingMail.IsOwn(m.Item2, source.UserName)).Take(MaxMailsPerRun - unread.Count));
            if (unread.Count == MaxMailsPerRun)
            {
                break;
            }
        }

        return unread;
    }

    private static async Task TakeAsync(IntakeSource source, IMailFolder folder, UniqueId uid, string subject, string from, IntakeService intake, IntakeOutcome outcome, CancellationToken ct)
    {
        var message = await folder.GetMessageAsync(uid, ct);
        var sent = message.Date == DateTimeOffset.MinValue ? "" : $", gesendet {Fmt.Moment(message.Date.UtcDateTime)}";
        var detail = $"{source.Name}: von {from}, „{subject}“{sent}";
        var attachments = Attachments(message).Where(a => a.Content is not null).ToList();
        if (attachments.Count == 0)
        {
            outcome.Nothing = $"Die E-Mail „{subject}“ von {from} hat keinen Anhang, der eine Rechnung sein kann.";
        }

        if (source.FileFolder is not null)
        {
            DateTime? date = message.Date == DateTimeOffset.MinValue ? null : message.Date.UtcDateTime;
            outcome.Filing = () => new MailFiling { IntakeSourceId = source.Id, MailId = outcome.ItemId, Sender = IntakeService.Short(from, 300), Subject = IntakeService.Short(subject, 300), SentDate = date };
        }

        foreach (var part in attachments)
        {
            using var buffer = new MemoryStream();
            await part.Content!.DecodeToAsync(buffer, ct);
            await intake.AddAsync(outcome, part.FileName ?? "anhang", buffer.ToArray(), InvoiceSource.Mail, detail, ct);
        }
    }

    public async Task<(bool Ok, string Message)> CheckAsync(IntakeSource source, CancellationToken ct)
    {
        using var client = await mailbox.ConnectAsync(source, ct);
        var folder = await Mailbox.FindAsync(client, source.MailFolder, ct) ?? throw new FolderNotFoundException(source.MailFolder);
        await folder.OpenAsync(FolderAccess.ReadOnly, ct);
        var unread = (await folder.SearchAsync(SearchQuery.NotSeen, ct)).Count;
        var message = unread == 0 ? "Verbunden, keine ungelesene E-Mail." : $"Verbunden, {UiKit.Ui.Plural(unread, "ungelesene E-Mail", "ungelesene E-Mails")} gefunden.";
        if (source.FileFolder is not null)
        {
            message += " " + (await Mailbox.FindForFilingAsync(client, source, ct) is { } filing
                ? $"Der Ordner „{Mailbox.PathOf(filing)}“ ist da."
                : $"Der Ordner „{source.FileFolder}“ wird mit der ersten XRechnung angelegt.");
        }

        await client.DisconnectAsync(true, ct);
        return (true, message);
    }

    /// <summary>
    /// Finds the IMAP server of an address that is not of a known provider: the usual names of its domain are asked on port 993. Null when none answers; then the
    /// person enters it.
    /// </summary>
    public async Task<MailSettings?> FindAsync(string address, CancellationToken ct = default)
    {
        if (MailProviders.Of(address) is { } known)
        {
            return known;
        }

        foreach (var host in MailProviders.Guesses(address))
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(4));
            try
            {
                using var client = new ImapClient { Timeout = 4000 };
                await client.ConnectAsync(host, 993, SecureSocketOptions.SslOnConnect, limit.Token);
                await client.DisconnectAsync(true, limit.Token);
                return new MailSettings(host, host, 993, MailSecurity.Tls);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogDebug(ex, "No IMAP server at {Host}.", host);
            }
        }

        return null;
    }

    /// <summary>
    /// The parts of a mail that may be invoices: PDF, XML and ZIP files wherever they are (some programs send them "inline"), pictures only when they are
    /// real attachments. A mail attached to the mail is looked into as well.
    /// </summary>
    public static IEnumerable<MimePart> Attachments(MimeMessage message)
    {
        foreach (var entity in message.BodyParts)
        {
            if (entity is MessagePart { Message: { } inner })
            {
                foreach (var nested in Attachments(inner))
                {
                    yield return nested;
                }

                continue;
            }

            if (entity is not MimePart { FileName: { Length: > 0 } name } part)
            {
                continue;
            }

            var extension = Path.GetExtension(name).ToLowerInvariant();
            if (Documents.Contains(extension) || Pictures.Contains(extension) && part.IsAttachment)
            {
                yield return part;
            }
        }
    }
}
