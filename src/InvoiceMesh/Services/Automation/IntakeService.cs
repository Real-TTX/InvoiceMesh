using System.Collections.Concurrent;
using InvoiceMesh.Configuration;
using InvoiceMesh.Core.Extraction;
using InvoiceMesh.Core.Xml;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.UiKit;
using InvoiceMesh.Storage;
using Microsoft.EntityFrameworkCore;

namespace InvoiceMesh.Services.Automation;

/// <summary>What came in: the documents (with the one each duplicates, if any) and what could not be taken in, in words.</summary>
public sealed class IntakeOutcome
{
    public List<InvoiceService.AddResult> Added { get; } = [];

    public List<string> Problems { get; } = [];

    /// <summary>Set when there was nothing that could be an invoice (a mail without an attachment): said to the person, but no failure.</summary>
    public string? Nothing { get; set; }

    /// <summary>
    /// Set when InvoiceMesh itself could not go on (its storage is full, its database is away): one sentence that says so. It is no failure of a file. Nothing was tried after it;
    /// <see cref="NotTaken"/> names what is left.
    /// </summary>
    public string? Fault { get; set; }

    /// <summary>The files that were not taken because of <see cref="Fault"/>, by name ("belege.zip: a.pdf" for one in a ZIP). They can be sent again as they are.</summary>
    public List<string> NotTaken { get; } = [];

    /// <summary>An earlier attempt at the same mail or file began then and was cut off: what it took is not taken a second time.</summary>
    internal DateTime? ResumedSince { get; init; }

    /// <summary>The documents of that earlier attempt.</summary>
    internal List<long> Known { get; } = [];

    /// <summary>The row of the mail or file these belong to.</summary>
    internal long ItemId { get; set; }

    /// <summary>Set for a mail whose documents go back into the mailbox as an XRechnung: makes the row that says so for one of them.</summary>
    internal Func<MailFiling>? Filing { get; set; }

    public int Duplicates => Added.Count(a => a.DuplicateOf is not null);

    public void Add(IntakeOutcome other)
    {
        Added.AddRange(other.Added);
        Problems.AddRange(other.Problems);
        NotTaken.AddRange(other.NotTaken);
        Fault ??= other.Fault;
    }
}

/// <summary>A file of a request. <paramref name="Open"/> gives its content, which must be able to seek; it is closed after it was read.</summary>
public sealed record IncomingFile(string Name, Func<Stream> Open);

/// <summary>What became of one mail or file of an intake source, and its row.</summary>
public sealed record ItemResult(long Id, IntakeState State, IntakeOutcome Outcome);

/// <summary>
/// Takes files in, whatever way they came (upload, API, folder, mail): one file is one document; a ZIP is unpacked and each file in it is one. Each document
/// keeps where it came from. The intake sources (folders, shares, mailboxes) are looked at when they are due. Every mail and every file of a source is on its own:
/// one that fails is written down by name, tried again and at last set aside, and the others go on.
/// </summary>
public sealed class IntakeService(
    ImDbContext db,
    InvoiceService invoices,
    ConfigStore config,
    FolderFactory folders,
    MailboxReader mailboxes,
    IServiceScopeFactory scopes,
    ActivityLogger log,
    TimeProvider clock,
    ILogger<IntakeService> logger)
{
    /// <summary>A file in a folder is only taken when it has not changed for this long (it may still be being written).</summary>
    public static readonly TimeSpan Settle = TimeSpan.FromSeconds(5);

    /// <summary>So many runs try a mail or a file that cannot be read before it is set aside.</summary>
    public const int MaxAttempts = 3;

    /// <summary>The folder below the source where files go that cannot be taken in.</summary>
    public const string FailedFolder = "fehler";

    private const int MaxFilesPerRun = 200;

    private const int KeptItems = 300;

    private static readonly ConcurrentDictionary<long, bool> Running = new();

    private long MaxFileBytes => config.Current.Processing.MaxUploadMb * 1024L * 1024L;

    /// <summary>
    /// Takes in the files of a request (the upload page, the API), one after the other, each with services of its own. Whatever happens to one of them, the answer says of every file
    /// whether it was taken. The run goes on to its end when the sender does not wait for it: nobody could say otherwise how far it came.
    /// </summary>
    public async Task<IntakeOutcome> AddAllAsync(IReadOnlyList<IncomingFile> files, InvoiceSource source, string? detail)
    {
        var outcome = new IntakeOutcome();
        foreach (var file in files)
        {
            if (outcome.Fault is not null)
            {
                outcome.NotTaken.Add(file.Name);
                continue;
            }

            try
            {
                using var scope = scopes.CreateScope();
                await using var content = file.Open();
                await scope.ServiceProvider.GetRequiredService<IntakeService>().AddAsync(outcome, file.Name, content, source, detail, CancellationToken.None);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "{File} could not be taken in.", file.Name);
                outcome.Problems.Add($"„{file.Name}“ ließ sich nicht aufnehmen. Versuche es noch einmal.");
            }
        }

        return outcome;
    }

    /// <summary>Takes one file in and adds what came of it to <paramref name="outcome"/>; a ZIP (by name and content) is unpacked first.</summary>
    internal async Task AddAsync(IntakeOutcome outcome, string fileName, byte[] bytes, InvoiceSource source, string? detail, CancellationToken ct = default)
    {
        if (Archives.IsZip(fileName, bytes))
        {
            using var zip = new MemoryStream(bytes, writable: false);
            await AddArchiveAsync(outcome, fileName, zip, source, detail, ct);
        }
        else
        {
            await AddOneAsync(outcome, fileName, fileName, bytes, source, detail, ct);
        }
    }

    /// <summary>
    /// Takes in a file of a request, which lies on the disk when it is large: a ZIP is unpacked from there, one file after the other, and a file beyond the limit is refused before it is read.
    /// </summary>
    /// <param name="content">The file; it must be able to seek.</param>
    private async Task AddAsync(IntakeOutcome outcome, string fileName, Stream content, InvoiceSource source, string? detail, CancellationToken ct)
    {
        var head = new byte[4];
        var read = await content.ReadAtLeastAsync(head, head.Length, throwOnEndOfStream: false, ct);
        content.Position = 0;
        if (Archives.IsZip(fileName, head.AsSpan(0, read)))
        {
            await AddArchiveAsync(outcome, fileName, content, source, detail, ct);
        }
        else if (content.Length > MaxFileBytes)
        {
            outcome.Problems.Add($"„{fileName}“ ist größer als {config.Current.Processing.MaxUploadMb} MB.");
        }
        else
        {
            var bytes = new byte[content.Length];
            await content.ReadExactlyAsync(bytes, ct);
            await AddOneAsync(outcome, fileName, fileName, bytes, source, detail, ct);
        }
    }

    private async Task AddArchiveAsync(IntakeOutcome outcome, string fileName, Stream zip, InvoiceSource source, string? detail, CancellationToken ct)
    {
        var skipped = new List<string>();
        var files = 0;
        foreach (var file in Archives.Unpack(zip, MaxFileBytes, UploadLimits.Unpacked, skipped))
        {
            files++;
            var inner = $"aus {fileName}: {file.Name}";
            await AddOneAsync(outcome, Path.GetFileName(file.Name), $"{fileName}: {file.Name}", file.Bytes, source, detail is null ? inner : $"{detail} · {inner}", ct);
        }

        outcome.Problems.AddRange(skipped.Select(s => $"{fileName}: {s}"));
        if (files == 0 && skipped.Count == 0)
        {
            outcome.Problems.Add($"„{fileName}“ enthält keine Dateien.");
        }
    }

    /// <param name="shown">What the file is called when it has to be sent again: with the name of its ZIP.</param>
    private async Task AddOneAsync(IntakeOutcome outcome, string fileName, string shown, byte[] bytes, InvoiceSource source, string? detail, CancellationToken ct)
    {
        if (outcome.Fault is not null)
        {
            // The rest of a ZIP: it is only named.
            outcome.NotTaken.Add(shown);
            return;
        }

        (fileName, detail) = (XmlText.Clean(fileName), detail is null ? null : XmlText.Clean(detail));
        try
        {
            if (outcome.ResumedSince is { } since && await FindKnownAsync(outcome, fileName, bytes, source, detail, since, ct) is { } known)
            {
                outcome.Known.Add(known);
                await FileKnownAsync(outcome, known, ct);
                return;
            }

            outcome.Added.Add(await invoices.AddAsync(bytes, fileName, source, detail, ct, outcome.Filing?.Invoke()));
        }
        catch (InvoiceException ex)
        {
            outcome.Problems.Add(ex.Message);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && Failure.OfInstallation(ex) is { } fault)
        {
            logger.LogError(ex, "{File} could not be taken in: the installation takes nothing at the moment.", shown);
            outcome.Fault = fault;
            outcome.NotTaken.Add(shown);
        }
    }

    /// <summary>A document of an earlier attempt belongs into the mailbox as well when that was only switched on in between.</summary>
    private async Task FileKnownAsync(IntakeOutcome outcome, long id, CancellationToken ct)
    {
        if (outcome.Filing?.Invoke() is { } filing && !await db.MailFiling.IgnoreQueryFilters().AnyAsync(f => f.IntakeSourceId == filing.IntakeSourceId && f.InvoiceId == id, ct))
        {
            filing.InvoiceId = id;
            db.MailFiling.Add(filing);
            await db.SaveChangesAsync(ct);
        }
    }

    /// <summary>The document that an earlier attempt at the same mail or file made of this very file before it was cut off.</summary>
    private Task<long?> FindKnownAsync(IntakeOutcome outcome, string fileName, byte[] bytes, InvoiceSource source, string? detail, DateTime since, CancellationToken ct)
    {
        var (name, sha, from) = (FileStoreService.SafeFileName(fileName), FileStoreService.HashOf(bytes), InvoiceService.DetailOf(detail));

        // Also one that a person has deleted since: it was taken, and it does not come back by itself.
        return db.Invoice.IgnoreQueryFilters().AsNoTracking()
            .Where(i => i.Sha256 == sha && i.FileName == name && i.Source == source && i.SourceDetail == from && i.ReceivedDate >= since && !outcome.Known.Contains(i.Id))
            .OrderBy(i => i.Id).Select(i => (long?)i.Id).FirstOrDefaultAsync(ct);
    }

    // ------------------------------------------------------------------------------------------------ intake sources

    public IQueryable<IntakeSource> Sources => db.IntakeSource.AsNoTracking();

    public Task<IntakeSource?> FindAsync(long id, CancellationToken ct = default) => db.IntakeSource.FirstOrDefaultAsync(s => s.Id == id, ct);

    /// <summary>What came in last through a source, the newest first; what was set aside and still waits for a person stands above everything else.</summary>
    public Task<List<IntakeItem>> ItemsAsync(long sourceId, int take, CancellationToken ct = default)
        => db.IntakeItem.AsNoTracking().Include(i => i.Invoice).Where(i => i.IntakeSourceId == sourceId)
            .OrderByDescending(i => i.State == IntakeState.SetAside && i.NotedDate == null).ThenByDescending(i => i.SeenDate).ThenByDescending(i => i.Id).Take(take).ToListAsync(ct);

    public async Task SaveAsync(IntakeSource source, CancellationToken ct = default)
    {
        var isNew = source.Id == 0;
        if (isNew)
        {
            db.IntakeSource.Add(source);
        }

        // Looked at with the next tick, with the new settings.
        source.NextRunDate = null;
        source.FailedAttempts = 0;
        var filesNoMore = !isNew && source.FileFolder is null && db.Entry(source).Property(s => s.FileFolder).OriginalValue is not null;
        await db.SaveChangesAsync(ct);
        if (filesNoMore)
        {
            // What still waits is dealt with in another way from now on, and so is what would have gone there with it. When filing is switched on again some day, only new mails count: nobody shall
            // book an old invoice twice.
            await db.MailFiling.IgnoreQueryFilters().Where(f => f.IntakeSourceId == source.Id && f.FiledDate == null
                && !db.MailFiling.Any(o => o.IntakeSourceId == f.IntakeSourceId && o.InvoiceId == f.CoveredById && o.FiledDate != null)).ExecuteDeleteAsync(ct);
        }

        // What the mailbox did not take is tried again at once as well. A run may have written these since the page read them, so they are set whatever they were.
        await db.IntakeSource.Where(s => s.Id == source.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.FilingOk, true).SetProperty(x => x.FilingStatus, (string?)null).SetProperty(x => x.FilingAttempts, 0).SetProperty(x => x.FilingNextDate, (DateTime?)null), ct);
        await db.MailFiling.Where(f => f.IntakeSourceId == source.Id && f.Attempts > 0)
            .ExecuteUpdateAsync(s => s.SetProperty(f => f.Attempts, 0).SetProperty(f => f.NextTryDate, (DateTime?)null).SetProperty(f => f.Message, (string?)null), ct);
        await log.LogAsync(isNew ? "Eingang angelegt" : "Eingang geändert", nameof(IntakeSource), source.Id, source.Name);
    }

    public async Task DeleteAsync(IntakeSource source, CancellationToken ct = default)
    {
        db.IntakeSource.Remove(source);
        await db.SaveChangesAsync(ct);
        await log.LogAsync("Eingang getrennt", nameof(IntakeSource), source.Id, source.Name);
    }

    /// <summary>Looks at every source that is due, each with services of its own. Called by the scheduler every half minute.</summary>
    public async Task RunDueAsync(CancellationToken ct = default)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var due = await db.IntakeSource.AsNoTracking().Where(s => s.IsEnabled && (s.NextRunDate == null || s.NextRunDate <= now)).OrderBy(s => s.NextRunDate).Select(s => s.Id).ToListAsync(ct);
        foreach (var id in due)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var intake = scope.ServiceProvider.GetRequiredService<IntakeService>();
                if (await intake.FindAsync(id, ct) is { } source)
                {
                    await intake.RunAsync(source, manual: false, ct);
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogError(ex, "The intake source {Id} could not be looked at; it is tried again at the next tick.", id);
            }
        }
    }

    /// <summary>
    /// Looks at one source now: takes in what is there and writes down how it went. Never throws for a problem of the source itself, nor when the storage or the database of InvoiceMesh
    /// is away: that ends the run, and nothing that was not taken is moved, marked or counted as tried.
    /// </summary>
    public async Task<IntakeOutcome> RunAsync(IntakeSource source, bool manual, CancellationToken ct = default)
    {
        var outcome = new IntakeOutcome();
        if (!Running.TryAdd(source.Id, true))
        {
            outcome.Problems.Add("Dieser Eingang wird gerade schon abgeholt.");
            return outcome;
        }

        var started = clock.GetUtcNow().UtcDateTime;
        try
        {
            string? failure = null;
            try
            {
                if (source.Kind == IntakeKind.Mailbox)
                {
                    await mailboxes.FetchAsync(source, this, outcome, ct);
                }
                else
                {
                    await FetchFolderAsync(source, outcome, ct);
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                failure = Failure.Of(ex, source.Host, source.Kind == IntakeKind.Mailbox ? source.Port : null);
                logger.LogWarning(ex, "The intake source {Name} could not be read.", source.Name);
            }

            failure ??= outcome.Fault;
            source.LastRunDate = started;
            source.NextRunDate = started.AddMinutes(Math.Clamp(source.IntervalMinutes, 1, 1440));
            source.LastRunOk = failure is null;
            source.FailedAttempts = failure is null ? 0 : source.FailedAttempts + 1;
            source.LastCount = outcome.Added.Count;
            source.LastStatus = Cut(failure is null ? Summary(outcome) : outcome.Added.Count == 0 ? failure : $"{failure} Vorher {Ui.CountNoun(outcome.Added.Count, "Belege")} aufgenommen.");
            try
            {
                await db.SaveChangesAsync(ct);
                await ForgetOldItemsAsync(source.Id, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && Failure.OfInstallation(ex) is { } away)
            {
                // The database is away. The row of the source keeps its old state, so the next tick tries again.
                logger.LogError(ex, "The result of the intake source {Name} could not be written down.", source.Name);
                failure ??= away;
                (source.LastRunOk, source.LastStatus) = (false, failure);
            }

            if (failure is not null)
            {
                outcome.Problems.Insert(0, failure);
            }

            if (manual || outcome.Added.Count > 0 || outcome.Problems.Count > 0)
            {
                await log.LogAsync(failure is null ? "Eingang abgeholt" : "Eingang fehlgeschlagen", nameof(IntakeSource), source.Id, $"{source.Name}: {source.LastStatus}");
            }

            return outcome;
        }
        finally
        {
            Running.TryRemove(source.Id, out _);
        }
    }

    /// <summary>"3 Belege aufgenommen, 1 davon doppelt. ..." for the lists and the message after "Jetzt abholen".</summary>
    public static string Summary(IntakeOutcome outcome)
    {
        var taken = outcome.Added.Count == 0
            ? outcome.Problems.Count == 0 ? "Nichts Neues." : "Nichts aufgenommen."
            : $"{Ui.CountNoun(outcome.Added.Count, "Belege")} aufgenommen{(outcome.Duplicates > 0 ? $", {outcome.Duplicates} davon doppelt" : "")}.";
        return outcome.Problems.Count == 0 ? taken : $"{taken} {string.Join(" ", outcome.Problems.Take(3))}{(outcome.Problems.Count > 3 ? $" Und {outcome.Problems.Count - 3} weitere." : "")}";
    }

    private static string Cut(string text) => text.Length > 1000 ? text[..1000] : text;

    private async Task ForgetOldItemsAsync(long sourceId, CancellationToken ct)
    {
        // What was set aside and nobody has looked at yet stays, however old it is: its row is the only sign that a document did not come in.
        var old = await db.IntakeItem.Where(i => i.IntakeSourceId == sourceId).OrderByDescending(i => i.Id).Skip(KeptItems).Where(i => i.State != IntakeState.SetAside || i.NotedDate != null)
            .Select(i => i.Id).Take(1000).ToListAsync(ct);
        if (old.Count > 0)
        {
            await db.IntakeItem.Where(i => old.Contains(i.Id)).ExecuteDeleteAsync(ct);
        }
    }

    /// <summary>Tries the settings: can the folder or the mailbox be reached? Nothing is taken in.</summary>
    public async Task<(bool Ok, string Message)> CheckAsync(IntakeSource source, CancellationToken ct = default)
    {
        try
        {
            return source.Kind == IntakeKind.Mailbox ? await mailboxes.CheckAsync(source, ct) : await folders.For(source).CheckAsync(ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogInformation(ex, "The intake source {Name} could not be checked.", source.Name);
            return (false, Failure.Of(ex, source.Host, source.Kind == IntakeKind.Mailbox ? source.Port : null));
        }
    }

    /// <summary>
    /// Takes one mail or file in and writes down what became of it. It has services of its own, so that a failure leaves nothing behind for the next one.
    /// An item that was taken in before and only could not be moved away is not taken a second time, nor is the part of it that was taken before a run was cut off.
    /// </summary>
    /// <param name="take">Takes the item in and adds what came of it to the outcome, piece by piece: what was taken before a failure stays known.</param>
    /// <param name="stillThere">Throws when the source itself is gone: then the failure is not one of this item and is not counted as a try.</param>
    internal async Task<ItemResult> TakeAsync(IntakeSource source, string key, string name, string? origin, Func<IntakeService, IntakeOutcome, Task> take, CancellationToken ct, Func<Task>? stillThere = null)
    {
        using var rows = scopes.CreateScope();
        var itemDb = rows.ServiceProvider.GetRequiredService<ImDbContext>();
        var item = await itemDb.IntakeItem.OrderByDescending(i => i.Id).FirstOrDefaultAsync(i => i.IntakeSourceId == source.Id && i.ItemKey == key, ct);
        if (item is not null && item.State != IntakeState.Retry)
        {
            return new ItemResult(item.Id, item.State, new IntakeOutcome());
        }

        var outcome = new IntakeOutcome { ResumedSince = item?.CreateDate };
        item ??= itemDb.IntakeItem.Add(new IntakeItem { IntakeSourceId = source.Id, ItemKey = key }).Entity;
        item.Name = Short(name.Length == 0 ? "ohne Betreff" : name, 300);
        item.Origin = origin is null ? null : Short(origin, 300);
        item.SeenDate = clock.GetUtcNow().UtcDateTime;
        item.State = IntakeState.Retry;

        // The row is there before anything is taken: whatever cuts this off, the next run knows that it had begun, and when.
        await itemDb.SaveChangesAsync(ct);
        outcome.ItemId = item.Id;

        Exception? failure = null;
        try
        {
            using var scope = scopes.CreateScope();
            await take(scope.ServiceProvider.GetRequiredService<IntakeService>(), outcome);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            outcome.Fault = Failure.OfInstallation(ex);
            if (outcome.Fault is null && stillThere is not null)
            {
                await stillThere();
            }

            failure = ex;
        }

        var taken = outcome.Added.Count + outcome.Known.Count;
        if (outcome.Fault is not null)
        {
            // Not a failure of this item: it is not counted, and it is tried again as often as it takes.
            logger.LogWarning(failure, "{Item} of the intake source {Name} waits: {Fault}", name, source.Name, outcome.Fault);
        }
        else if (failure is not null)
        {
            item.Attempts++;
            item.State = item.Attempts >= MaxAttempts ? IntakeState.SetAside : IntakeState.Retry;
            logger.LogWarning(failure, "{Item} of the intake source {Name} could not be taken in (attempt {Attempt}).", name, source.Name, item.Attempts);
            outcome.Problems.Add($"„{item.Name}“ ließ sich nicht aufnehmen{(item.State == IntakeState.Retry ? " und wird noch einmal versucht" : "")}: {Failure.Of(failure, source.Host)}");
        }
        else if (outcome.Nothing is { } nothing)
        {
            item.State = IntakeState.Nothing;
            outcome.Problems.Add(nothing);
        }
        else
        {
            item.State = taken == 0 ? IntakeState.SetAside : outcome.Duplicates == taken ? IntakeState.Duplicate : IntakeState.Taken;
        }

        item.DocumentCount = taken;
        item.InvoiceId = outcome.Known.Count > 0 ? outcome.Known[0] : outcome.Added.FirstOrDefault()?.Document.Id;
        var said = outcome.Problems.Select(p => Beside(p, name)).Concat(outcome.Fault is { } fault ? [fault] : []).ToList();
        item.Message = said.Count == 0 ? null : Short(string.Join(" ", said), 1000);
        try
        {
            await itemDb.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception ex) when (Failure.OfInstallation(ex) is { } away)
        {
            // What was taken is there. The row still says that the item is open, so the next run comes back to it and recognises it.
            logger.LogError(ex, "What became of {Item} of the intake source {Name} could not be written down.", name, source.Name);
            outcome.Fault ??= away;
        }

        return new ItemResult(item.Id, item.State, outcome);
    }

    /// <summary>A problem as it stands beside the name of its item: the name in front is left out.</summary>
    private static string Beside(string problem, string name) => name.Length > 0 && problem.StartsWith(name + ": ", StringComparison.Ordinal) ? problem[(name.Length + 2)..] : problem;

    /// <summary>The item was moved away: when the same file is put there again, it is a new one.</summary>
    internal Task ReleaseAsync(ItemResult result, CancellationToken ct)
        => db.IntakeItem.Where(i => i.Id == result.Id).ExecuteUpdateAsync(s => s.SetProperty(i => i.ItemKey, string.Empty), ct);

    /// <summary>Text from outside for a column: without control characters (PostgreSQL refuses a NUL) and not longer than fits.</summary>
    internal static string Short(string text, int max)
    {
        var clean = XmlText.Clean(text).ReplaceLineEndings(" ").Trim();
        return clean.Length > max ? clean[..(max - 1)] + "…" : clean;
    }

    /// <summary>
    /// The files of a folder that are settled: each is taken in, then moved below the folder ("verarbeitet", or "fehler" when nothing of it could be taken)
    /// or, without a done folder, deleted. Files that are still being written wait for the next run.
    /// </summary>
    private async Task FetchFolderAsync(IntakeSource source, IntakeOutcome outcome, CancellationToken ct)
    {
        var folder = folders.For(source);
        var now = clock.GetUtcNow().UtcDateTime;
        var files = (await folder.ListAsync(ct)).Where(f => now - f.ModifiedUtc >= Settle).OrderBy(f => f.ModifiedUtc).Take(MaxFilesPerRun).ToList();
        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            var key = FormattableString.Invariant($"{file.Size}|{file.ModifiedUtc.Ticks}|{file.Name}");
            var result = await TakeAsync(source, key, file.Name, null, async (intake, into) =>
            {
                if (file.Size > Math.Max(MaxFileBytes, 200L * 1024 * 1024))
                {
                    into.Problems.Add($"„{file.Name}“ ist zu groß.");
                    return;
                }

                await intake.AddAsync(into, file.Name, await folder.ReadAsync(file.Name, ct), InvoiceSource.Folder, $"{source.Name}: {folder.Describe}", ct);
            }, ct, stillThere: () => folder.ListAsync(ct));
            outcome.Add(result.Outcome);
            if (outcome.Fault is not null)
            {
                return;
            }

            if (result.State == IntakeState.Retry)
            {
                continue;
            }

            try
            {
                var stamped = $"{Fmt.Local(now):yyyyMMdd-HHmmss}_{file.Name}";
                if (result.State == IntakeState.SetAside)
                {
                    await folder.MoveAsync(file.Name, FailedFolder, stamped, ct);
                }
                else if (string.IsNullOrWhiteSpace(source.DoneFolder))
                {
                    await folder.DeleteAsync(file.Name, ct);
                }
                else
                {
                    await folder.MoveAsync(file.Name, source.DoneFolder.Trim(), stamped, ct);
                }

                await ReleaseAsync(result, ct);
            }
            catch (Exception ex) when (ex is StorageException or IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "{File} of the intake source {Name} could not be moved away.", file.Name, source.Name);
                outcome.Problems.Add($"„{file.Name}“ ließ sich nicht weglegen. Prüfe die Rechte des Ordners.");
            }
        }
    }

    /// <summary>"alle 15 Minuten", for lists.</summary>
    public static string Describe(int minutes) => minutes switch
    {
        1 => "jede Minute",
        < 60 => $"alle {minutes} Minuten",
        60 => "stündlich",
        1440 => "täglich",
        _ when minutes % 60 == 0 => $"alle {minutes / 60} Stunden",
        _ => $"alle {minutes} Minuten",
    };

    /// <summary>Where a source looks, for lists.</summary>
    public static string Where(IntakeSource s) => s.Kind == IntakeKind.Mailbox
        ? $"{s.UserName}{(string.Equals(s.MailFolder, "INBOX", StringComparison.OrdinalIgnoreCase) ? "" : $" · {s.MailFolder}")}"
        : FolderFactory.Where(s.Kind, s.Path, s.Host, s.Share);
}
