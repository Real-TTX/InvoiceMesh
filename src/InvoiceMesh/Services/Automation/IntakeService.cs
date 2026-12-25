using System.Collections.Concurrent;
using InvoiceMesh.Configuration;
using InvoiceMesh.Core.Extraction;
using InvoiceMesh.Core.Output;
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

    public int Duplicates => Added.Count(a => a.DuplicateOf is not null);

    public void Add(IntakeOutcome other)
    {
        Added.AddRange(other.Added);
        Problems.AddRange(other.Problems);
    }
}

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

    /// <summary>Takes one file in; a ZIP (by name and content) is unpacked first.</summary>
    public async Task<IntakeOutcome> AddAsync(string fileName, byte[] bytes, InvoiceSource source, string? detail, CancellationToken ct = default)
    {
        var outcome = new IntakeOutcome();
        if (Archives.IsZip(fileName, bytes))
        {
            using var zip = new MemoryStream(bytes, writable: false);
            await AddArchiveAsync(outcome, fileName, zip, source, detail, ct);
        }
        else
        {
            await AddOneAsync(outcome, fileName, bytes, source, detail, ct);
        }

        return outcome;
    }

    /// <summary>
    /// Takes in a file of a request, which lies on the disk when it is large: a ZIP is unpacked from there, one file after the other, and a file beyond the limit is refused before it is read.
    /// </summary>
    /// <param name="content">The file; it must be able to seek.</param>
    public async Task<IntakeOutcome> AddAsync(string fileName, Stream content, InvoiceSource source, string? detail, CancellationToken ct = default)
    {
        var outcome = new IntakeOutcome();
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
            await AddOneAsync(outcome, fileName, bytes, source, detail, ct);
        }

        return outcome;
    }

    private async Task AddArchiveAsync(IntakeOutcome outcome, string fileName, Stream zip, InvoiceSource source, string? detail, CancellationToken ct)
    {
        var skipped = new List<string>();
        var files = 0;
        foreach (var file in Archives.Unpack(zip, MaxFileBytes, UploadLimits.Unpacked, skipped))
        {
            files++;
            var inner = $"aus {fileName}: {file.Name}";
            await AddOneAsync(outcome, Path.GetFileName(file.Name), file.Bytes, source, detail is null ? inner : $"{detail} · {inner}", ct);
        }

        outcome.Problems.AddRange(skipped.Select(s => $"{fileName}: {s}"));
        if (files == 0 && skipped.Count == 0)
        {
            outcome.Problems.Add($"„{fileName}“ enthält keine Dateien.");
        }
    }

    private async Task AddOneAsync(IntakeOutcome outcome, string fileName, byte[] bytes, InvoiceSource source, string? detail, CancellationToken ct)
    {
        try
        {
            outcome.Added.Add(await invoices.AddAsync(bytes, XmlText.Clean(fileName), source, detail is null ? null : XmlText.Clean(detail), ct));
        }
        catch (InvoiceException ex)
        {
            outcome.Problems.Add(ex.Message);
        }
    }

    // ------------------------------------------------------------------------------------------------ intake sources

    public IQueryable<IntakeSource> Sources => db.IntakeSource.AsNoTracking();

    public Task<IntakeSource?> FindAsync(long id, CancellationToken ct = default) => db.IntakeSource.FirstOrDefaultAsync(s => s.Id == id, ct);

    /// <summary>What came in last through a source, the newest first.</summary>
    public Task<List<IntakeItem>> ItemsAsync(long sourceId, int take, CancellationToken ct = default)
        => db.IntakeItem.AsNoTracking().Include(i => i.Invoice).Where(i => i.IntakeSourceId == sourceId).OrderByDescending(i => i.SeenDate).ThenByDescending(i => i.Id).Take(take).ToListAsync(ct);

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
        await db.SaveChangesAsync(ct);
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

    /// <summary>Looks at one source now: takes in what is there and writes down how it went. Never throws for a problem of the source itself.</summary>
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

            source.LastRunDate = started;
            source.NextRunDate = started.AddMinutes(Math.Clamp(source.IntervalMinutes, 1, 1440));
            source.LastRunOk = failure is null;
            source.FailedAttempts = failure is null ? 0 : source.FailedAttempts + 1;
            source.LastCount = outcome.Added.Count;
            source.LastStatus = Cut(failure ?? Summary(outcome));
            await db.SaveChangesAsync(ct);
            await ForgetOldItemsAsync(source.Id, ct);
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
        var old = await db.IntakeItem.Where(i => i.IntakeSourceId == sourceId).OrderByDescending(i => i.Id).Skip(KeptItems).Select(i => i.Id).Take(1000).ToListAsync(ct);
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
    /// An item that was taken in before and only could not be moved away is not taken a second time.
    /// </summary>
    internal async Task<ItemResult> TakeAsync(IntakeSource source, string key, string name, string? origin, Func<IntakeService, Task<IntakeOutcome>> take, CancellationToken ct)
    {
        using var rows = scopes.CreateScope();
        var itemDb = rows.ServiceProvider.GetRequiredService<ImDbContext>();
        var item = await itemDb.IntakeItem.OrderByDescending(i => i.Id).FirstOrDefaultAsync(i => i.IntakeSourceId == source.Id && i.ItemKey == key, ct);
        if (item is not null && item.State != IntakeState.Retry)
        {
            return new ItemResult(item.Id, item.State, new IntakeOutcome());
        }

        item ??= itemDb.IntakeItem.Add(new IntakeItem { IntakeSourceId = source.Id, ItemKey = key }).Entity;
        item.Name = Short(name.Length == 0 ? "ohne Betreff" : name, 300);
        item.Origin = origin is null ? null : Short(origin, 300);
        item.SeenDate = clock.GetUtcNow().UtcDateTime;
        item.Attempts++;

        var outcome = new IntakeOutcome();
        try
        {
            using var scope = scopes.CreateScope();
            outcome = await take(scope.ServiceProvider.GetRequiredService<IntakeService>());
            item.State = outcome.Nothing is not null ? IntakeState.Nothing
                : outcome.Added.Count == 0 ? IntakeState.SetAside
                : outcome.Duplicates == outcome.Added.Count ? IntakeState.Duplicate : IntakeState.Taken;
            if (outcome.Nothing is { } nothing)
            {
                outcome.Problems.Add(nothing);
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "{Item} of the intake source {Name} could not be taken in (attempt {Attempt}).", name, source.Name, item.Attempts);
            item.State = item.Attempts >= MaxAttempts ? IntakeState.SetAside : IntakeState.Retry;
            outcome.Problems.Add($"„{item.Name}“ ließ sich nicht aufnehmen{(item.State == IntakeState.Retry ? " und wird noch einmal versucht" : "")}: {Failure.Of(ex, source.Host)}");
        }

        item.DocumentCount = outcome.Added.Count;
        item.InvoiceId = outcome.Added.FirstOrDefault()?.Document.Id;
        item.Message = outcome.Problems.Count == 0 ? null : Short(string.Join(" ", outcome.Problems.Select(p => Beside(p, name))), 1000);
        await itemDb.SaveChangesAsync(ct);
        return new ItemResult(item.Id, item.State, outcome);
    }

    /// <summary>A problem as it stands beside the name of its item: the name in front is left out.</summary>
    private static string Beside(string problem, string name) => name.Length > 0 && problem.StartsWith(name + ": ", StringComparison.Ordinal) ? problem[(name.Length + 2)..] : problem;

    /// <summary>The item was moved away: when the same file is put there again, it is a new one.</summary>
    internal Task ReleaseAsync(ItemResult result, CancellationToken ct)
        => db.IntakeItem.Where(i => i.Id == result.Id).ExecuteUpdateAsync(s => s.SetProperty(i => i.ItemKey, string.Empty), ct);

    /// <summary>Text from outside for a column: without control characters (PostgreSQL refuses a NUL) and not longer than fits.</summary>
    private static string Short(string text, int max)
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
            var result = await TakeAsync(source, key, file.Name, null, async intake =>
            {
                if (file.Size > Math.Max(MaxFileBytes, 200L * 1024 * 1024))
                {
                    var tooLarge = new IntakeOutcome();
                    tooLarge.Problems.Add($"„{file.Name}“ ist zu groß.");
                    return tooLarge;
                }

                return await intake.AddAsync(file.Name, await folder.ReadAsync(file.Name, ct), InvoiceSource.Folder, $"{source.Name}: {folder.Describe}", ct);
            }, ct);
            outcome.Add(result.Outcome);
            if (result.State == IntakeState.Retry)
            {
                // Is it this file, or is the folder gone? Without the folder the run ends here.
                await folder.ListAsync(ct);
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
