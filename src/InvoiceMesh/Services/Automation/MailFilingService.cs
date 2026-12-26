using System.Collections.Concurrent;
using InvoiceMesh.Core;
using InvoiceMesh.Core.Extraction;
using InvoiceMesh.Core.Formats;
using InvoiceMesh.Core.Semantics;
using InvoiceMesh.Core.Validation;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Storage;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using Microsoft.EntityFrameworkCore;

namespace InvoiceMesh.Services.Automation;

/// <summary>
/// Puts the finished XRechnung of every document that came out of a mailbox back into it: as a new mail in one folder (<see cref="IntakeSource.FileFolder"/>), so that whoever books the
/// invoices has to look at nothing else. Finished means what it means everywhere (<see cref="DocumentViews.Done"/>) and that there is a valid XRechnung.
/// <para>
/// What lies in the folder is written down (<see cref="MailFiling"/>), and the Message-Id says which file it is. When a run is cut off after the mail was handed over, the next one finds it in
/// the folder and does not put it there again. An invoice that is changed afterwards goes there once more, as a changed one; a mail that lies there is never touched.
/// </para>
/// </summary>
public sealed class MailFilingService(ImDbContext db, Mailbox mailbox, IServiceScopeFactory scopes, InstanceSettings instance, TimeProvider clock, ILogger<MailFilingService> logger)
{
    /// <summary>A document that was changed or confirmed is left alone for this long: whoever does that may not be through, or takes it back.</summary>
    public static readonly TimeSpan Settle = TimeSpan.FromMinutes(3);

    /// <summary>The kind of the entry in the history of a document.</summary>
    public const string Filed = "Ins Postfach gelegt";

    private const int MaxPerRun = 50;

    private const int MaxMailsPerRun = 500;

    /// <summary>From this size on it may be the size that a mailbox does not like: then the original is left out at the next try.</summary>
    private const long Large = 5 * 1024 * 1024;

    private static readonly ConcurrentDictionary<long, bool> Running = new();

    /// <summary>The waits between the tries to write down what lies in the mailbox, when the database is away (it is being restarted).</summary>
    private static readonly int[] SecondsToWait = [1, 2, 4, 8, 16];

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    // ------------------------------------------------------------------------------------------------ running

    /// <summary>Puts into the mailboxes what is finished. Called by the scheduler every half minute: a mailbox is only asked when there is something for it.</summary>
    public async Task RunDueAsync(CancellationToken ct = default)
    {
        var now = Now;
        var due = await db.IntakeSource.AsNoTracking().Where(s => s.Kind == IntakeKind.Mailbox && s.FileFolder != null && (s.FilingNextDate == null || s.FilingNextDate <= now)).OrderBy(s => s.Id).ToListAsync(ct);
        foreach (var source in due)
        {
            try
            {
                await RunAsync(source, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogError(ex, "Nothing could be put into the mailbox of {Name}; it is tried again at the next tick.", source.Name);
            }
        }
    }

    /// <summary>
    /// Puts into one mailbox what is finished, and returns how many mails that were. A problem of the mailbox is written down at the source, one of a document at its row; when the storage or the
    /// database of InvoiceMesh is away, the run ends and nothing is counted.
    /// </summary>
    public async Task<int> RunAsync(IntakeSource source, CancellationToken ct = default)
    {
        if (source.FileFolder is null || !Running.TryAdd(source.Id, true))
        {
            return 0;
        }

        try
        {
            await PairAsync(source.Id, ct);
            var ready = await Ready(source.Id).OrderBy(f => f.Attempts).ThenBy(f => f.InvoiceId).Select(f => new { f.Id, f.SentDate, f.Invoice!.ReceivedDate }).Take(MaxPerRun).ToListAsync(ct);
            if (ready.Count == 0)
            {
                if (!source.FilingOk)
                {
                    await LookAgainAsync(source, ct);
                }

                return 0;
            }

            var filed = 0;
            using var there = new Folder(mailbox, source, ready.Min(r => SinceOf(r.SentDate, r.ReceivedDate)), Now);
            try
            {
                foreach (var row in ready)
                {
                    ct.ThrowIfCancellationRequested();
                    using var scope = scopes.CreateScope();
                    filed += await scope.ServiceProvider.GetRequiredService<MailFilingService>().FileAsync(row.Id, source, there, ct) ? 1 : 0;
                    if (filed == 0 && there.Refusals is [_, var last])
                    {
                        // Two in a row and none that was taken: that has nothing to do with the invoices.
                        throw new DeliveryException(last);
                    }
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "The mailbox of {Name} takes no XRechnung at the moment.", source.Name);
                if (Failure.OfInstallation(ex) is null)
                {
                    await SayAsync(source, Failure.Of(ex, source.Host, source.Port), ct);
                }

                return filed;
            }

            if (there.IsOpen && (filed > 0 || there.Refusals.Count == 0))
            {
                await SayAsync(source, null, ct);
            }
            else if (!source.FilingOk && there.Refusals is [var refused])
            {
                // It answers, and has still taken none. Its next run stays where it is: another invoice may be the first one it takes.
                await db.IntakeSource.Where(s => s.Id == source.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.FilingStatus, IntakeService.Short(refused, 1000)), ct);
            }

            return filed;
        }
        finally
        {
            Running.TryRemove(source.Id, out _);
        }
    }

    /// <summary>
    /// Since when a mail about an invoice can lie in the folder. That may be long before it was taken in: after a backup was restored, the mails that came since are fetched once more. The date of a
    /// mail is what its sender says, so it only counts for a year.
    /// </summary>
    private static DateTime SinceOf(DateTime? sent, DateTime received)
        => sent is not { } date || date >= received ? received : date > received.AddYears(-1) ? date : received.AddYears(-1);

    /// <summary>
    /// Nothing can go into a mailbox now that did not take the last ones. Either their next try comes later than its own (it stays due meanwhile: another invoice does not wait for them), or nobody
    /// wants them there any more: then nothing is wrong with it, as far as anybody knows.
    /// </summary>
    private async Task LookAgainAsync(IntakeSource source, CancellationToken ct)
    {
        if (!await Finished(source.Id).AnyAsync(f => f.NextTryDate != null, ct))
        {
            await SayAsync(source, null, ct);
        }
    }

    /// <summary>Writes down whether the mailbox took the last ones. One that does not is asked again after 5 and 15 minutes, then every hour.</summary>
    private async Task SayAsync(IntakeSource source, string? failure, CancellationToken ct)
    {
        if (failure is null && source is { FilingOk: true, FilingAttempts: 0, FilingNextDate: null })
        {
            return;
        }

        var attempts = failure is null ? 0 : source.FilingAttempts + 1;
        DateTime? next = failure is null ? null : Now.AddMinutes(attempts switch { 1 => 5, 2 => 15, _ => 60 });
        var status = failure is null ? null : IntakeService.Short(failure, 1000);
        await db.IntakeSource.Where(s => s.Id == source.Id).ExecuteUpdateAsync(s => s
            .SetProperty(x => x.FilingOk, failure is null).SetProperty(x => x.FilingStatus, status).SetProperty(x => x.FilingAttempts, attempts).SetProperty(x => x.FilingNextDate, next), ct);
    }

    // ------------------------------------------------------------------------------------------------ which documents

    /// <summary>Those whose XRechnung goes into the mailbox now.</summary>
    private IQueryable<MailFiling> Ready(long sourceId)
    {
        var now = Now;
        return Finished(sourceId).Where(f => f.NextTryDate == null || f.NextTryDate <= now);
    }

    /// <summary>
    /// Those whose XRechnung belongs into the mailbox, as far as the database can say it: finished, nobody is working on them, the whole mail is taken in and read, and not looked at in vain
    /// since the last change.
    /// </summary>
    private IQueryable<MailFiling> Finished(long sourceId)
    {
        var now = Now;
        var (settled, taking) = (now - Settle, now.AddDays(-2));
        var finished = db.Invoice.Where(DocumentViews.Done).Where(i => i.XRechnungReady);
        var busy = db.Invoice.Where(DocumentViews.Waiting);
        var files = GeneratedFiles.CurrentXRechnung(db);
        return MailFilings.Waiting(db).Where(f => f.IntakeSourceId == sourceId)
            .Where(f => finished.Any(i => i.Id == f.InvoiceId && (f.SeenDate == null || f.SeenDate != i.UpdateDate || files.Any(g => g.InvoiceId == i.Id))))
            .Where(f => !db.MailFiling.Any(o => o.MailId == f.MailId && (db.InvoiceCorrection.Any(c => c.InvoiceId == o.InvoiceId && c.CreateDate > settled) || db.Invoice.Any(i => i.Id == o.InvoiceId && i.ReviewedDate > settled))))
            .Where(f => !db.IntakeItem.Any(t => t.Id == f.MailId && t.State == IntakeState.Retry && t.SeenDate > taking))
            .Where(f => !db.MailFiling.Any(o => o.MailId == f.MailId && busy.Any(i => i.Id == o.InvoiceId)))
            .Where(f => !db.MailFiling.Any(o => o.MailId == f.MailId && o.Id != f.Id && (f.PairedDate == null || db.Invoice.Any(i => (i.Id == o.InvoiceId || i.Id == f.InvoiceId) && i.UpdateDate > f.PairedDate))));
    }

    /// <summary>
    /// Finds the documents of one mail that are the same invoice (an XML and its PDF): only one of them goes into the folder. That is worked out again whenever one of them changes, so nothing is
    /// left out for good because of a document that was deleted or corrected. What was the same when it was put there stays so when the one that lies there is changed.
    /// </summary>
    private async Task PairAsync(long sourceId, CancellationToken ct)
    {
        // Also for documents that were deleted since: they cover nothing any more, unless their XRechnung lies in the folder already.
        var all = db.MailFiling.IgnoreQueryFilters().AsNoTracking();
        var mails = await all.Where(f => f.IntakeSourceId == sourceId && db.MailFiling.Any(o => o.MailId == f.MailId && o.Id != f.Id)
                && (f.PairedDate == null || db.MailFiling.Any(o => o.MailId == f.MailId && db.Invoice.Any(i => i.Id == o.InvoiceId && i.UpdateDate > f.PairedDate)))
                && !db.MailFiling.Any(o => o.MailId == f.MailId
                    && db.Invoice.Any(i => i.Id == o.InvoiceId && i.UpdateState != UpdateState.Deleted && (i.ProcessingStatus == ProcessingStatus.Queued || i.ProcessingStatus == ProcessingStatus.Processing))))
            .Select(f => f.MailId).Distinct().OrderBy(id => id).Take(MaxMailsPerRun).ToListAsync(ct);
        foreach (var mail in mails)
        {
            var rows = await all.Where(f => f.MailId == mail).Include(f => f.Invoice).ToListAsync(ct);
            var (stamp, ids) = (rows.Max(r => r.Invoice!.UpdateDate), rows.Select(r => r.InvoiceId).ToList());
            var corrections = (await db.InvoiceCorrection.AsNoTracking().Where(c => c.Scope == CorrectionScope.Source && ids.Contains(c.InvoiceId)).ToListAsync(ct)).ToLookup(c => c.InvoiceId);
            var kept = new List<Candidate>();
            foreach (var one in rows.Where(r => r.FiledDate is not null || r.Invoice!.UpdateState != UpdateState.Deleted).Select(r => new Candidate(r, r.Invoice!, [.. corrections[r.InvoiceId]])).OrderBy(c => c.Rank).ThenBy(c => c.Doc.Id))
            {
                // One that has a mail of its own there stays an invoice of its own: whatever changes at it has to follow that mail.
                var isOpen = one.Row.FiledDate is null;
                var same = isOpen ? kept.Find(k => k.Doc.Id == one.Row.CoveredById && k.Row.FiledDate is { } filed && !one.IsNamedSince(filed)) : null;
                for (var i = 0; isOpen && same is null && i < kept.Count; i++)
                {
                    same = await IsSameAsync(kept[i], one, ct) ? kept[i] : null;
                }

                if (same is { Doc.UpdateState: UpdateState.Deleted } && one.IsCorrected)
                {
                    await TakeOverAsync(one.Row, same.Row, ct);
                    kept.Remove(same);
                    foreach (var other in rows.Where(r => r.CoveredById == same.Doc.Id))
                    {
                        other.CoveredById = one.Doc.Id;
                    }

                    same = null;
                }

                if (same is null)
                {
                    kept.Add(one);
                }

                one.Row.CoveredById = same?.Doc.Id;
            }

            foreach (var by in rows.GroupBy(r => r.CoveredById))
            {
                var together = by.Select(r => r.Id).ToList();
                await db.MailFiling.IgnoreQueryFilters().Where(f => together.Contains(f.Id)).ExecuteUpdateAsync(s => s.SetProperty(f => f.CoveredById, by.Key).SetProperty(f => f.PairedDate, stamp), ct);
            }
        }
    }

    /// <summary>
    /// The one that lies in the folder was deleted, and the other one of the same invoice is one that somebody worked on: from now on that one goes there, as a changed one.
    /// </summary>
    private async Task TakeOverAsync(MailFiling next, MailFiling deleted, CancellationToken ct)
    {
        var rows = await db.MailFiling.IgnoreQueryFilters().Where(f => f.Id == next.Id || f.Id == deleted.Id).ToDictionaryAsync(f => f.Id, ct);
        var (to, from) = (rows[next.Id], rows[deleted.Id]);
        (to.Number, to.FiledDate, to.FileHash) = (from.Number, from.FiledDate, from.FileHash);
        (from.FiledDate, from.FileHash, from.GeneratedFileId) = (null, null, null);
        await db.SaveChangesAsync(ct);
        next.FiledDate = to.FiledDate;
    }

    /// <summary>What an invoice says about itself: enough to recognise it.</summary>
    private sealed record Facts(string? Number, decimal? Total, bool? IsCredit)
    {
        public static bool? IsCreditType(string? type) => type is null ? null : CodeLists.CreditNoteTypes.Contains(type);
    }

    /// <summary>A document of a mail while its mail is sorted out.</summary>
    /// <param name="corrections">What was ever corrected at it.</param>
    private sealed class Candidate(MailFiling row, InvoiceDocument doc, List<InvoiceCorrection> corrections)
    {
        private const string NumberKey = "BT-1";

        private readonly List<InvoiceCorrection> _active = [.. new InvoiceContext { Doc = doc, Corrections = corrections }.ActiveCorrections(CorrectionScope.Source)];

        public MailFiling Row => row;

        public InvoiceDocument Doc => doc;

        /// <summary>The invoice is data, not text that was read from pages.</summary>
        public bool IsData { get; } = doc.Method is nameof(ExtractionMethod.Xml) or nameof(ExtractionMethod.EmbeddedXml) && doc.Syntax is nameof(InvoiceSyntax.Ubl) or nameof(InvoiceSyntax.Cii);

        public Facts Now { get; } = new(doc.InvoiceNumber, doc.GrossTotal, Facts.IsCreditType(doc.TypeCode));

        /// <summary>The smaller, the rather this one goes into the folder: what lies there already, what can go there now, then the better data.</summary>
        public int Rank => (row.FiledDate is not null ? 0 : 8) + (DocumentViews.IsDone(doc) && doc.XRechnungReady ? 0 : 4) + (IsData ? 0 : 2) + (doc.Method == nameof(ExtractionMethod.Xml) ? 0 : 1);

        public bool IsCorrected => _active.Exists(c => c.FilledFor is null);

        /// <summary>Whether a person entered the invoice number, be it another one or the one that was read.</summary>
        public bool HasEnteredNumber => _active.Any(c => c.Key == NumberKey);

        /// <summary>Whether a person said since then which invoice it is: with another number, or with a confirmation of what was read from pages.</summary>
        public bool IsNamedSince(DateTime filed) => corrections.Any(c => c.Key == NumberKey && c.CreateDate > filed) || (!IsData && doc.ReviewedDate > filed);

        /// <summary>What was read from the original; looked up when it is needed.</summary>
        public Reading? Read { get; set; }
    }

    /// <param name="Facts">What the original says.</param>
    /// <param name="IsRenumbered">A person gave it another number than the original has.</param>
    /// <param name="Numbers">The numbers that are certain: the one that was read without doubt, and the one a person entered or confirmed.</param>
    /// <param name="Text">The text of its pages.</param>
    private sealed record Reading(Facts Facts, bool IsRenumbered, IReadOnlyList<string> Numbers, string? Text);

    private async Task<Reading> ReadingOfAsync(Candidate one, CancellationToken ct)
    {
        if (one.Read is { } known)
        {
            return known;
        }

        var doc = one.Doc;
        var read = await db.InvoiceExtraction.AsNoTracking().Where(e => e.Id == doc.CurrentExtractionId).Select(e => new { e.Text, e.SemanticJson }).FirstOrDefaultAsync(ct);
        var said = read is null ? new SemanticDocument() : CoreJson.Deserialize<SemanticDocument>(read.SemanticJson);
        var number = said.Lookup("BT-1");
        var isCertain = number is { Confidence: not Confidence.Low };
        var isRenumbered = one.HasEnteredNumber && !HybridCheck.IsSameNumber(number?.Value, doc.InvoiceNumber);

        // A person entered the number that is printed there: then the other one was read wrongly, and says nothing.
        var isMisread = isRenumbered && HybridCheck.HasNumber(read?.Text, doc.InvoiceNumber);
        var numbers = new[] { isCertain && !isMisread ? number!.Value : null, isCertain || one.HasEnteredNumber || doc.ReviewedDate is not null ? doc.InvoiceNumber : null };
        return one.Read = new Reading(new Facts(number?.Value, said.Decimal("BT-112") ?? said.Decimal("BT-115"), Facts.IsCreditType(said.Get("BT-3"))), isRenumbered, [.. numbers.OfType<string>()], read?.Text);
    }

    /// <summary>
    /// Whether two documents of one mail are the same invoice. Only what is certain counts: a missing number or total never makes two the same, else an invoice would be left out that nobody
    /// misses. What the originals say counts beside what they were corrected to: a person corrects one of the two and not the other. Only when that was the number of the one in question, and both
    /// are data, it is another invoice.
    /// </summary>
    /// <param name="first">The one that goes into the folder.</param>
    /// <param name="one">The one in question.</param>
    private async Task<bool> IsSameAsync(Candidate first, Candidate one, CancellationToken ct)
    {
        if (first.Doc.Sha256 == one.Doc.Sha256)
        {
            return true;
        }

        if (!first.IsData && !one.IsData)
        {
            return false; // two papers: nothing says it for sure
        }

        var (data, other) = first.IsData ? (first, one) : (one, first);
        Facts[] facts = [data.Now, (await ReadingOfAsync(data, ct)).Facts];
        var reading = await ReadingOfAsync(other, ct);
        if (other.IsData)
        {
            Facts[] theirs = reading.IsRenumbered ? [other.Now] : [other.Now, reading.Facts];
            return facts.Any(f => theirs.Any(o => HybridCheck.IsSameNumber(f.Number, o.Number) && f.Total is not null && f.Total == o.Total && f.IsCredit == o.IsCredit));
        }

        return facts.Any(f => (other.Now.IsCredit is not { } credit || credit == (f.IsCredit ?? false))
            && (reading.Numbers.Count == 0 || reading.Numbers.Any(n => HybridCheck.IsSameNumber(n, f.Number)))
            && HybridCheck.IsTextOf(f.Number, f.Total, reading.Text));
    }

    // ------------------------------------------------------------------------------------------------ one document

    /// <summary>
    /// One document, with services of its own. True when a mail was put into the folder. It throws when the mailbox or the installation fails; what the mailbox says about this one alone is
    /// written down at its row.
    /// </summary>
    private async Task<bool> FileAsync(long id, IntakeSource source, Folder there, CancellationToken ct)
    {
        if (await db.MailFiling.FirstOrDefaultAsync(f => f.Id == id, ct) is not { } row)
        {
            return false;
        }

        // Read before anything else: a change that comes in between is another date, and the document is looked at again.
        var seen = await db.Invoice.Where(i => i.Id == row.InvoiceId).Select(i => (DateTime?)i.UpdateDate).FirstOrDefaultAsync(ct);
        FinishedInvoice? finished;
        try
        {
            using var scope = scopes.CreateScope();
            finished = await scope.ServiceProvider.GetRequiredService<InvoiceService>().FinishAsync(row.InvoiceId, await ReadableOfTwinAsync(row, ct), Now - Settle, ct);
        }
        catch (InvoiceException ex)
        {
            // It waits for a person, not for the mailbox: it is looked at again when the document changes or somebody makes the XRechnung.
            (row.SeenDate, row.Message, row.Attempts, row.NextTryDate) = (seen, IntakeService.Short(ex.Message, 1000), 0, null);
            await db.SaveChangesAsync(ct);
            return false;
        }
        catch (Exception ex) when (IsOfDocument(ex, ct))
        {
            await CountAsync(row, source, ex, ex is StorageException ? ex.Message : NotMade, ct);
            return false;
        }

        try
        {
            return finished is not null && await FileAsync(row, finished, source, there, ct);
        }
        catch (RefusedException ex)
        {
            if (!ex.IsOfDocument)
            {
                there.Refusals.Add(ex.Message);
            }

            await CountAsync(row, source, ex, ex.Message, ct);
            return false;
        }
    }

    /// <summary>Said when the files or the mail of a document cannot be made, whatever the reason.</summary>
    private const string NotMade = "Die Dateien des Belegs ließen sich nicht erstellen.";

    /// <summary>Whether something went wrong with this document alone. It is counted there, and the others go on.</summary>
    private static bool IsOfDocument(Exception ex, CancellationToken ct) => !ct.IsCancellationRequested && Failure.OfInstallation(ex) is null;

    /// <summary>One more try in vain, with the next one later each time.</summary>
    private async Task CountAsync(MailFiling row, IntakeSource source, Exception ex, string message, CancellationToken ct)
    {
        row.Attempts++;
        row.NextTryDate = Now.AddMinutes(row.Attempts switch { 1 => 5, 2 => 30, 3 => 120, _ => 360 });
        row.Message = IntakeService.Short(message, 1000);
        await db.SaveChangesAsync(ct);
        logger.LogWarning(ex, "The XRechnung of document {Id} could not be put into the mailbox of {Name} (attempt {Attempt}).", row.InvoiceId, source.Name, row.Attempts);
    }

    private async Task<bool> FileAsync(MailFiling row, FinishedInvoice finished, IntakeSource source, Folder there, CancellationToken ct)
    {
        var folder = await there.OpenAsync(ct);
        var covered = await db.MailFiling.Where(f => f.MailId == row.MailId && f.CoveredById == row.InvoiceId).Select(f => f.InvoiceId).ToListAsync(ct);
        if (row.PendingHash is { } pending && pending != finished.Hash && there.DateOf(FilingMail.IdOf(row.Number + 1, pending)) is { } put)
        {
            // A run was cut off after that one was handed over, and the invoice was changed since: this one takes its place.
            await WriteDownAsync(row, source, null, pending, put, covered);
        }

        if (row.FileHash == finished.Hash)
        {
            // The document was read again, and nothing of the invoice changed.
            (row.GeneratedFileId, row.PendingHash, row.Message) = (finished.FileId, null, null);
            await db.SaveChangesAsync(ct);
            return false;
        }

        // The same file lies there already: from a run that was cut off, from a mail that was sent twice, or from the time before a backup was restored.
        var messageId = FilingMail.IdOf(row.Number + 1, finished.Hash);
        if ((there.DateOf(messageId) ?? (row.FiledDate is null ? await LiesThereSinceAsync(row, finished, there, ct) : null)) is { } since)
        {
            await WriteDownAsync(row, source, finished.FileId, finished.Hash, since, covered, row.PendingHash == finished.Hash ? null : AlreadyThere);
            return false;
        }

        var invoice = new FiledInvoice(finished, row, source.UserName, await EarlierAsync(row, finished.Document, ct), instance.PublicUrl is { } url ? $"{url}/Invoices/Details?id={row.InvoiceId}" : null);
        MimeKit.MimeMessage message;
        try
        {
            message = FilingMail.Of(invoice, messageId, Now);
            var size = SizeOf(message);
            if (size > there.Limit || (size > Large && row.Attempts > 0 && row.PendingHash == finished.Hash))
            {
                message = FilingMail.Of(invoice, messageId, Now, withReadable: false);
                size = SizeOf(message);
            }

            if (size > there.Limit)
            {
                throw new RefusedException("Die XRechnung ist zu groß für dieses Postfach.") { IsOfDocument = true };
            }
        }
        catch (Exception ex) when (ex is not RefusedException && IsOfDocument(ex, ct))
        {
            throw new RefusedException(NotMade, ex) { IsOfDocument = true };
        }

        row.PendingHash = finished.Hash;
        await db.SaveChangesAsync(ct);
        try
        {
            await folder.AppendAsync(new AppendRequest(message, MessageFlags.None), ct);
        }
        catch (ImapCommandException ex)
        {
            var said = FilingMail.OneLine(ex.ResponseText, 200);
            throw IsFull(said) ? new DeliveryException("Das Postfach ist voll.") : new RefusedException(said.Length == 0 ? "Das Postfach nimmt die E-Mail nicht an." : $"Das Postfach nimmt die E-Mail nicht an: „{said}“");
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is not FolderNotFoundException)
        {
            // The connection broke. The server may have taken it all the same: then somebody books it, and it must not come again.
            if (!await there.HoldsAfterAllAsync(messageId, ct))
            {
                // It may have been this very mail that broke it, so it does not stand in the way of the others next time.
                await CountAsync(row, source, ex, Failure.Of(ex, source.Host, source.Port), ct);
                throw;
            }
        }

        // From here on it lies there, and that has to be written down whatever happens.
        there.Add(messageId);
        await WriteDownAsync(row, source, finished.FileId, finished.Hash, Now, covered);
        return true;
    }

    /// <summary>The PDF or picture of the same invoice from the same mail: people know that one better than a view of the data.</summary>
    private Task<StoredFile?> ReadableOfTwinAsync(MailFiling row, CancellationToken ct)
        => db.MailFiling.Where(o => o.MailId == row.MailId && o.CoveredById == row.InvoiceId)
            .SelectMany(o => db.Invoice.Where(i => i.Id == o.InvoiceId && (i.FileKind == nameof(FileKind.Pdf) || i.FileKind == nameof(FileKind.Image)))).OrderBy(i => i.Id).Select(i => i.OriginalFile).FirstOrDefaultAsync(ct);

    /// <summary>
    /// Since when this very XRechnung lies in the folder with another document; null when it does not. Of one that still exists that is taken as said: whoever books them may have moved the mail.
    /// When it was deleted, or nothing is known of it, the folder is asked: perhaps somebody only tried it out and removed both.
    /// </summary>
    private async Task<DateTime?> LiesThereSinceAsync(MailFiling row, FinishedInvoice finished, Folder there, CancellationToken ct)
    {
        var (hash, sha) = (finished.Hash, finished.Document.Sha256);
        if (await db.MailFiling.Where(f => f.IntakeSourceId == row.IntakeSourceId && f.Id != row.Id && f.FileHash == hash && db.Invoice.Any(i => i.Id == f.InvoiceId)).MinAsync(f => f.FiledDate, ct) is { } filed)
        {
            return filed;
        }

        var first = await db.MailFiling.IgnoreQueryFilters().Where(f => f.IntakeSourceId == row.IntakeSourceId && f.Id != row.Id && (f.FileHash == hash || db.Invoice.Any(i => i.Id == f.InvoiceId && i.Sha256 == sha)))
            .MinAsync(f => (DateTime?)f.Invoice!.ReceivedDate, ct);
        await there.LookBackAsync(first, ct);
        return there.DateOfFile(hash);
    }

    /// <summary>When a mail about another document with the same number from the same seller was put into the folder. It is not said to be the same: perhaps somebody sent a reminder.</summary>
    private Task<DateTime?> EarlierAsync(MailFiling row, InvoiceDocument doc, CancellationToken ct)
    {
        var (number, seller) = (doc.InvoiceNumber?.ToLowerInvariant(), doc.SellerName?.ToLowerInvariant());
        return db.MailFiling.IgnoreQueryFilters().Where(f => f.IntakeSourceId == row.IntakeSourceId && f.Id != row.Id && f.FiledDate != null
            && db.Invoice.Any(i => i.Id == f.InvoiceId && i.InvoiceNumber != null && i.InvoiceNumber.ToLower() == number && i.SellerName != null && i.SellerName.ToLower() == seller)).MinAsync(f => f.FiledDate, ct);
    }

    /// <summary>Whether a server says that there is no room. MailKit does not hand on the code for it, only the words.</summary>
    private static bool IsFull(string said) => new[] { "quota", "full", "voll", "space" }.Any(w => said.Contains(w, StringComparison.OrdinalIgnoreCase));

    private static long SizeOf(MimeKit.MimeMessage message)
    {
        using var measure = new MimeKit.IO.MeasuringStream();
        var options = MimeKit.FormatOptions.Default.Clone();
        options.NewLineFormat = MimeKit.NewLineFormat.Dos;
        message.WriteTo(options, measure);
        return measure.Length;
    }

    /// <summary>In the history of a document whose XRechnung was not put there because the same file is there.</summary>
    private const string AlreadyThere = "Dieselbe XRechnung kam schon früher ins Postfach.";

    /// <summary>
    /// Writes down that this XRechnung lies in the folder. When the database is away right then, it is tried again for a while; when that does not help, the next run finds the mail there.
    /// </summary>
    /// <param name="since">When the mail was put there: a later one names it, and whoever books looks for it.</param>
    /// <param name="covered">The documents of the same mail that are the same invoice: their history says where it went.</param>
    /// <param name="how">What the history says when no mail was made for it.</param>
    private async Task WriteDownAsync(MailFiling row, IntakeSource source, long? fileId, string hash, DateTime since, IReadOnlyList<long> covered, string? how = null)
    {
        var (again, now) = (row.FiledDate is not null, Now);
        (row.Number, row.FiledDate, row.GeneratedFileId, row.FileHash) = (row.Number + 1, since, fileId, hash);
        (row.PendingHash, row.SeenDate, row.Attempts, row.NextTryDate, row.Message) = (null, null, 0, null, null);
        var where = $"Ordner „{source.FileFolder}“, {source.UserName}.";
        void Event(long invoiceId, string message)
            => db.InvoiceEvent.Add(new InvoiceEvent { InvoiceId = invoiceId, OccurredDate = now, Kind = Filed, Message = message, UserName = "System" });

        Event(row.InvoiceId, how ?? (again ? $"Geändert, {where}" : where));
        if (!again)
        {
            foreach (var id in covered)
            {
                Event(id, "Zusammen mit einem anderen Beleg aus derselben E-Mail.");
            }
        }

        for (var i = 0; ; i++)
        {
            try
            {
                await db.SaveChangesAsync(CancellationToken.None);
                return;
            }
            catch (Exception ex) when (i < SecondsToWait.Length && Failure.OfInstallation(ex) is not null)
            {
                logger.LogWarning(ex, "That the XRechnung of document {Id} lies in the mailbox could not be written down yet; trying again in {Seconds} s.", row.InvoiceId, SecondsToWait[i]);
                await Task.Delay(TimeSpan.FromSeconds(SecondsToWait[i]), CancellationToken.None);
            }
        }
    }

    /// <summary>The mailbox works, and this one mail does not get there.</summary>
    private sealed class RefusedException(string message, Exception? inner = null) : Exception(message, inner)
    {
        /// <summary>It was not even offered to the mailbox: that says nothing about the others.</summary>
        public bool IsOfDocument { get; init; }
    }

    /// <summary>The folder of a run. The mailbox is asked when the first XRechnung is really there to be put into it.</summary>
    private sealed class Folder(Mailbox mailbox, IntakeSource source, DateTime since, DateTime now) : IDisposable
    {
        /// <summary>Our mails that lie there, by their Message-Id, with their date.</summary>
        private readonly Dictionary<string, DateTime> _own = new(StringComparer.OrdinalIgnoreCase);

        private DateTime _since = since;

        private ImapClient? _client;

        private IMailFolder? _folder;

        public bool IsOpen => _folder is not null;

        /// <summary>What the mailbox said when it did not take a mail.</summary>
        public List<string> Refusals { get; } = [];

        /// <summary>How large a mail may be; null when the server does not say it.</summary>
        public long? Limit => _folder?.AppendLimit ?? _client?.AppendLimit;

        /// <summary>The date of the mail with this Message-Id; null when it does not lie there.</summary>
        public DateTime? DateOf(string messageId) => _own.TryGetValue(messageId, out var date) ? date : null;

        /// <summary>The date of the first mail with this XRechnung, whichever document it was made for; null when none lies there.</summary>
        public DateTime? DateOfFile(string hash) => _own.Where(m => FilingMail.IsOf(m.Key, hash)).Min(m => (DateTime?)m.Value);

        public void Add(string messageId) => _own[messageId] = now;

        /// <summary>Looks at older mails as well, those since this date.</summary>
        public async Task LookBackAsync(DateTime? since, CancellationToken ct)
        {
            if (since < _since && _folder is not null)
            {
                _since = since.Value;
                await ListAsync(_folder, ct);
            }
        }

        /// <summary>After the connection broke while a mail was handed over: whether it lies there now. False when that cannot be found out.</summary>
        public async Task<bool> HoldsAfterAllAsync(string messageId, CancellationToken ct)
        {
            try
            {
                Dispose();
                (_client, _folder) = (null, null);
                await OpenAsync(ct);
                return DateOf(messageId) is not null;
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                return false;
            }
        }

        public async Task<IMailFolder> OpenAsync(CancellationToken ct)
        {
            if (_folder is not null)
            {
                return _folder;
            }

            _client = await mailbox.ConnectAsync(source, ct);
            var folder = await Mailbox.FindForFilingAsync(_client, source, ct);
            if (folder is null)
            {
                await mailbox.GetOrCreateAsync(_client, source.FileFolder!, ct);
                folder = await Mailbox.FindForFilingAsync(_client, source, ct) ?? throw new FolderNotFoundException(source.FileFolder!);
            }

            await mailbox.SubscribeAsync(folder, ct);

            await ListAsync(folder, ct);
            return _folder = folder;
        }

        /// <summary>
        /// Notes which of our mails lie there. Not every server can search for a Message-Id, so they are picked out of the list. None is older than the mails the documents of this run came with.
        /// </summary>
        private async Task ListAsync(IMailFolder folder, CancellationToken ct)
        {
            foreach (var some in (await folder.SearchAsync(SearchQuery.DeliveredAfter(_since.AddDays(-2)), ct)).Chunk(500))
            {
                foreach (var mail in await folder.FetchAsync(some, MessageSummaryItems.UniqueId | MessageSummaryItems.Envelope, ct))
                {
                    if (mail.Envelope?.MessageId is { } id && FilingMail.IsOwn(id))
                    {
                        _own[id.Trim().Trim('<', '>')] = mail.Envelope.Date?.UtcDateTime ?? now;
                    }
                }
            }
        }

        public void Dispose()
        {
            try
            {
                _client?.Disconnect(true);
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or ServiceNotConnectedException or CommandException or ProtocolException or OperationCanceledException)
            {
                // It is gone already.
            }

            _client?.Dispose();
        }
    }
}
