namespace InvoiceMesh.Data.Entities;

/// <summary>When something runs by itself: every few hours, or daily, weekly or monthly at a time of the installation's clock.</summary>
public interface ISchedulePlan
{
    ScheduleKind Schedule { get; }

    int IntervalHours { get; }

    TimeOnly TimeOfDay { get; }

    DayOfWeek DayOfWeek { get; }

    int DayOfMonth { get; }
}

public enum IntakeKind
{
    Folder,
    Smb,
    Mailbox,
}

public enum MailSecurity
{
    /// <summary>TLS from the start (IMAPS, port 993).</summary>
    Tls,

    /// <summary>Plain connection upgraded with STARTTLS (port 143).</summary>
    StartTls,

    /// <summary>No encryption: only inside a trusted network.</summary>
    None,
}

/// <summary>
/// A way documents come in by themselves: a folder (in the container or mounted), a folder on a share of a NAS, or a mailbox. It is looked at every few
/// minutes; what it finds is taken in like an upload. Files are moved to <see cref="DoneFolder"/> afterwards (or deleted when it is empty), mails are marked
/// as read and moved to <see cref="DoneFolder"/> when one is set.
/// </summary>
public class IntakeSource : AuditedEntity
{
    public string Name { get; set; } = "";

    public IntakeKind Kind { get; set; } = IntakeKind.Folder;

    public bool IsEnabled { get; set; } = true;

    /// <summary>How often it is looked at.</summary>
    public int IntervalMinutes { get; set; } = 15;

    /// <summary>Folder: the folder (absolute, or relative to the data volume). SMB: the folder inside the share.</summary>
    public string Path { get; set; } = "";

    /// <summary>Folder and SMB: where the files go after they were taken in (a folder below <see cref="Path"/>); empty deletes them. Mailbox: the IMAP folder mails are moved to; empty leaves them marked as read.</summary>
    public string? DoneFolder { get; set; } = "verarbeitet";

    /// <summary>SMB: the NAS. Mailbox: the IMAP server.</summary>
    public string? Host { get; set; }

    public int Port { get; set; } = 993;

    public string? Share { get; set; }

    public string? Domain { get; set; }

    public string? UserName { get; set; }

    /// <summary>Protected with the key ring of the application.</summary>
    public string? PasswordProtected { get; set; }

    public MailSecurity Security { get; set; } = MailSecurity.Tls;

    /// <summary>Mailbox: the folder that is read.</summary>
    public string MailFolder { get; set; } = "INBOX";

    public DateTime? NextRunDate { get; set; }

    public DateTime? LastRunDate { get; set; }

    public bool LastRunOk { get; set; } = true;

    public string? LastStatus { get; set; }

    public int LastCount { get; set; }

    public int FailedAttempts { get; set; }

    /// <summary>Mailbox: the IMAP folder every finished XRechnung is put into as a new mail (<see cref="MailFiling"/>); null: none is.</summary>
    public string? FileFolder { get; set; }

    /// <summary>False when the mailbox did not take the last ones: then <see cref="FilingStatus"/> says why.</summary>
    public bool FilingOk { get; set; } = true;

    public string? FilingStatus { get; set; }

    public int FilingAttempts { get; set; }

    /// <summary>Not before this moment is the mailbox asked again.</summary>
    public DateTime? FilingNextDate { get; set; }
}

/// <summary>What became of a mail or a file that an intake source found.</summary>
public enum IntakeState
{
    /// <summary>At least one document came out of it.</summary>
    Taken,

    /// <summary>Everything in it was there already (the documents are kept, marked as duplicates).</summary>
    Duplicate,

    /// <summary>Nothing in it can be an invoice (a mail without an attachment).</summary>
    Nothing,

    /// <summary>It could not be read this time; the next run tries it again.</summary>
    Retry,

    /// <summary>It cannot be taken in: moved to the folder "fehler", or left in the mailbox read and flagged.</summary>
    SetAside,
}

/// <summary>
/// A mail or a file an intake source found, and what became of it. One that fails is tried again a few times and then set aside, so that it never holds up the
/// others. The newest ones are shown on the page of the source; old ones are removed.
/// </summary>
public class IntakeItem : AuditedEntity
{
    public long IntakeSourceId { get; set; }

    public IntakeSource? IntakeSource { get; set; }

    /// <summary>Finds the same mail or file again in the next run (the id of the mail in its folder; name, size and time of the file).</summary>
    public string ItemKey { get; set; } = "";

    /// <summary>The name of the file, or the subject of the mail.</summary>
    public string Name { get; set; } = "";

    /// <summary>The sender of the mail.</summary>
    public string? Origin { get; set; }

    public DateTime SeenDate { get; set; }

    public IntakeState State { get; set; }

    /// <summary>What went wrong or was left out, in words.</summary>
    public string? Message { get; set; }

    public int DocumentCount { get; set; }

    /// <summary>The first document that came out of it.</summary>
    public long? InvoiceId { get; set; }

    public InvoiceDocument? Invoice { get; set; }

    /// <summary>How often it was tried and failed. A run that ended because InvoiceMesh itself could take nothing (no room, no database) does not count.</summary>
    public int Attempts { get; set; }

    /// <summary>When a person said that what was set aside is dealt with. Until then the lists and the state of the system point to it.</summary>
    public DateTime? NotedDate { get; set; }
}

/// <summary>
/// A document that came out of a mailbox and whose XRechnung belongs back into it (<see cref="IntakeSource.FileFolder"/>): the mail it was in, and what lies in the folder by now. The row is
/// made together with the document; one without a row is never put into a mailbox.
/// </summary>
public class MailFiling : AuditedEntity
{
    public long IntakeSourceId { get; set; }

    public IntakeSource? IntakeSource { get; set; }

    public long InvoiceId { get; set; }

    public InvoiceDocument? Invoice { get; set; }

    /// <summary>The <see cref="IntakeItem"/> of the mail: the documents of one mail have the same. That row is removed one day, so it is only its number.</summary>
    public long MailId { get; set; }

    public string? Sender { get; set; }

    public string? Subject { get; set; }

    public DateTime? SentDate { get; set; }

    // ------------------------------------------------------------------------------------------- the same invoice twice in one mail

    /// <summary>The document of the same mail that is the same invoice and goes into the folder instead of this one (an XML and its PDF); null when this one does.</summary>
    public long? CoveredById { get; set; }

    /// <summary>The last change of a document of the mail when they were compared. What was changed since is compared again.</summary>
    public DateTime? PairedDate { get; set; }

    // ------------------------------------------------------------------------------------------- what lies in the folder

    /// <summary>How many mails were made of it; the first one has the number 1.</summary>
    public int Number { get; set; }

    /// <summary>When the last of them was put into the folder; null as long as there is none.</summary>
    public DateTime? FiledDate { get; set; }

    /// <summary>The XRechnung of that mail (<see cref="GeneratedFile"/>). As long as it is a current one of the document there is nothing to do.</summary>
    public long? GeneratedFileId { get; set; }

    /// <summary>Its hash: the same one never comes twice.</summary>
    public string? FileHash { get; set; }

    /// <summary>The hash of the XRechnung that was about to be put there: when a run is cut off, the next one first looks whether it lies there.</summary>
    public string? PendingHash { get; set; }

    // ------------------------------------------------------------------------------------------- why it does not lie there yet

    /// <summary>When the document was changed last before an XRechnung could not be made of it. As long as it is the same nothing is tried again.</summary>
    public DateTime? SeenDate { get; set; }

    /// <summary>How often the mailbox did not take it, since the last time it did.</summary>
    public int Attempts { get; set; }

    public DateTime? NextTryDate { get; set; }

    /// <summary>What the mailbox said, or what an XRechnung could not carry, in one sentence.</summary>
    public string? Message { get; set; }
}

/// <summary>Which documents a planned export takes.</summary>
public enum ExportSelection
{
    /// <summary>
    /// Those this plan has not delivered yet, and those whose data were changed after the delivery: they come again, marked as changed. The first run goes back
    /// <see cref="ExportPlan.Days"/> days.
    /// </summary>
    New,

    /// <summary>Every document once; a later change is not delivered.</summary>
    OnlyNew,

    /// <summary>All processed in the last <see cref="ExportPlan.Days"/> days, every time.</summary>
    LastDays,
}

public enum DeliveryKind
{
    Folder,
    Smb,
    Webhook,
}

/// <summary>An export that runs by itself and delivers its file: into a folder, onto a share of a NAS, or to an address over HTTP (a webhook).</summary>
public class ExportPlan : AuditedEntity, ISchedulePlan
{
    public string Name { get; set; } = "";

    public long ExportProfileId { get; set; }

    public ExportProfile? ExportProfile { get; set; }

    public bool IsEnabled { get; set; } = true;

    public ExportSelection Selection { get; set; } = ExportSelection.New;

    public int Days { get; set; } = 7;

    /// <summary>Only documents that are not invalid.</summary>
    public bool OnlyValid { get; set; } = true;

    /// <summary>No file when there is nothing to export.</summary>
    public bool SkipEmpty { get; set; } = true;

    public ScheduleKind Schedule { get; set; } = ScheduleKind.Daily;

    public int IntervalHours { get; set; } = 6;

    public TimeOnly TimeOfDay { get; set; } = new(6, 0);

    public DayOfWeek DayOfWeek { get; set; } = DayOfWeek.Monday;

    public int DayOfMonth { get; set; } = 1;

    public DeliveryKind Delivery { get; set; } = DeliveryKind.Folder;

    /// <summary>Folder: the folder (absolute, or relative to the data volume). SMB: the folder inside the share.</summary>
    public string Path { get; set; } = "";

    public string? Host { get; set; }

    public string? Share { get; set; }

    public string? Domain { get; set; }

    public string? UserName { get; set; }

    public string? PasswordProtected { get; set; }

    /// <summary>Webhook: the address the file is posted to.</summary>
    public string? Url { get; set; }

    /// <summary>Webhook: an optional header that proves the sender (for example Authorization), its value protected.</summary>
    public string? HeaderName { get; set; }

    public string? HeaderValueProtected { get; set; }

    /// <summary>Set by the first run (<see cref="Days"/> before it): documents processed earlier are none of the new ones.</summary>
    public DateTime? SinceDate { get; set; }

    public DateTime? NextRunDate { get; set; }

    public DateTime? LastRunDate { get; set; }

    public bool LastRunOk { get; set; } = true;

    public string? LastStatus { get; set; }

    public int LastCount { get; set; }

    public int FailedAttempts { get; set; }
}

/// <summary>
/// A document a planned export has delivered: in which state, so that the next run knows what is new and what was changed since. One row per plan and document.
/// </summary>
public class ExportDelivery : AuditedEntity
{
    public long ExportPlanId { get; set; }

    public ExportPlan? ExportPlan { get; set; }

    public long InvoiceId { get; set; }

    public InvoiceDocument? Invoice { get; set; }

    /// <summary>The revision that was delivered (or compared last and found to be the same).</summary>
    public long? RevisionId { get; set; }

    /// <summary>The hash of what the recipient got of the document (<see cref="Core.Output.Exporter.Fingerprint"/>); null when it is not known.</summary>
    public string? DataHash { get; set; }

    public DateTime DeliveredDate { get; set; }
}

/// <summary>One run of a planned export, for its page. The newest ones are kept.</summary>
public class ExportPlanRun : AuditedEntity
{
    public long ExportPlanId { get; set; }

    public ExportPlan? ExportPlan { get; set; }

    public DateTime StartedDate { get; set; }

    public bool IsManual { get; set; }

    public bool Ok { get; set; }

    public string Message { get; set; } = "";

    /// <summary>The documents in the file, those that were changed among them.</summary>
    public int Count { get; set; }

    public int ChangedCount { get; set; }

    /// <summary>Documents left out because they are invalid; they come when they were corrected.</summary>
    public int InvalidCount { get; set; }

    public string? FileName { get; set; }
}

/// <summary>
/// A key for the API. The key itself is shown once when it is made; only its SHA-256 and its first characters are kept. The token is the identity of the
/// record (in addresses of the pages), never the key.
/// </summary>
public class ApiKey : AuditedEntity
{
    public string Name { get; set; } = "";

    public Guid Token { get; set; } = Guid.NewGuid();

    public string KeyHash { get; set; } = "";

    /// <summary>The first characters of the key, so that a person recognises it ("im_3fA9x…").</summary>
    public string KeyPrefix { get; set; } = "";

    public bool CanImport { get; set; } = true;

    public bool CanRead { get; set; } = true;

    public bool IsEnabled { get; set; } = true;

    public DateTime? ExpiresDate { get; set; }

    public DateTime? LastUsedDate { get; set; }
}
