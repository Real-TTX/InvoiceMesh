using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using InvoiceMesh.Configuration;
using InvoiceMesh.Core.Output;
using InvoiceMesh.Core.Schemas;
using InvoiceMesh.Core.Validation;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services.Backup;
using InvoiceMesh.Storage;
using InvoiceMesh.UiKit;
using Microsoft.EntityFrameworkCore;

namespace InvoiceMesh.Services.Automation;

/// <summary>
/// Runs planned exports: picks the documents, writes the file of the export and delivers it into a folder, onto a share of a NAS or to an address over HTTP.
/// Which documents a plan has delivered, and in which state, is written down (<see cref="ExportDelivery"/>): what is new and what was changed since does not
/// depend on the clock, so nothing falls through and nothing comes twice. A run that fails is tried again after 15, 30 and 45 minutes, then at the next planned
/// time; it never stops the other plans.
/// <para>
/// A file that has left the house cannot be called back. So everything that can fail is done before it is delivered, and from then on nothing ends the run any more: not a person who
/// leaves the page, not a database that is away for a moment.
/// </para>
/// </summary>
public sealed class ExportPlanService(
    ImDbContext db,
    ExportService exports,
    FolderFactory folders,
    SecretProtector secrets,
    IHttpClientFactory http,
    IServiceScopeFactory scopes,
    ActivityLogger log,
    TimeProvider clock,
    ILogger<ExportPlanService> logger)
{
    public const string HttpClientName = "webhook";

    private const int KeptRuns = 100;

    private static readonly ConcurrentDictionary<long, bool> Running = new();

    /// <summary>The waits between the tries to write down what was delivered, when the database is away (it is being restarted).</summary>
    private static readonly int[] SecondsToWait = [1, 2, 4, 8, 16];

    public sealed record RunResult(bool Ok, string Message, int Count, int Changed = 0, int Invalid = 0, string? FileName = null);

    // ------------------------------------------------------------------------------------------------ the plans

    /// <summary>The plans with their profiles, also a deleted one: a plan never disappears from the list.</summary>
    public IQueryable<ExportPlan> Plans => db.ExportPlan.AsNoTracking().IgnoreQueryFilters().Include(p => p.ExportProfile);

    public Task<ExportPlan?> FindAsync(long id, CancellationToken ct = default) => db.ExportPlan.FirstOrDefaultAsync(p => p.Id == id, ct);

    public Task<List<ExportPlanRun>> RunsAsync(long planId, int take, CancellationToken ct = default)
        => db.ExportPlanRun.AsNoTracking().Where(r => r.ExportPlanId == planId).OrderByDescending(r => r.Id).Take(take).ToListAsync(ct);

    /// <summary>Saves a plan and works out when it runs next. Another selection of documents or another profile starts from the present state of the deliveries.</summary>
    public async Task SaveAsync(ExportPlan plan, CancellationToken ct = default)
    {
        var isNew = plan.Id == 0;
        if (isNew)
        {
            db.ExportPlan.Add(plan);
        }

        plan.NextRunDate = plan.IsEnabled ? BackupSchedule.Next(plan, clock.GetUtcNow().UtcDateTime, Fmt.Zone) : null;
        await db.SaveChangesAsync(ct);
        await log.LogAsync(isNew ? "Geplanter Export angelegt" : "Geplanter Export geändert", nameof(ExportPlan), plan.Id, plan.Name);
    }

    public async Task DeleteAsync(ExportPlan plan, CancellationToken ct = default)
    {
        db.ExportPlan.Remove(plan);
        await db.SaveChangesAsync(ct);
        await log.LogAsync("Geplanter Export gelöscht", nameof(ExportPlan), plan.Id, plan.Name);
    }

    // ------------------------------------------------------------------------------------------------ running

    /// <summary>Runs every plan that is due, each with services of its own: what one of them does wrong stays with it.</summary>
    public async Task RunDueAsync(CancellationToken ct = default)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var due = await db.ExportPlan.AsNoTracking().Where(p => p.IsEnabled && (p.NextRunDate == null || p.NextRunDate <= now)).OrderBy(p => p.NextRunDate).Select(p => p.Id).ToListAsync(ct);
        foreach (var id in due)
        {
            try
            {
                using var scope = scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<ExportPlanService>().RunDueAsync(id, now, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogError(ex, "The planned export {Id} could not be run; it is tried again at the next tick.", id);
            }
        }
    }

    private async Task RunDueAsync(long id, DateTime now, CancellationToken ct)
    {
        if (await FindAsync(id, ct) is not { } plan)
        {
            return;
        }

        if (plan.NextRunDate is null)
        {
            plan.NextRunDate = BackupSchedule.Next(plan, now, Fmt.Zone);
            await db.SaveChangesAsync(ct);
            return;
        }

        await RunAsync(plan, manual: false, ct);
    }

    /// <summary>
    /// Runs a plan now and writes down how it went. It never throws for a problem of the export itself. <paramref name="ct"/> ends it only as long as nothing was delivered; a page passes
    /// none, because leaving the page is no reason to stop.
    /// </summary>
    public async Task<RunResult> RunAsync(ExportPlan plan, bool manual, CancellationToken ct = default)
    {
        if (!Running.TryAdd(plan.Id, true))
        {
            return new RunResult(false, "Dieser Export läuft gerade schon.", 0);
        }

        var now = clock.GetUtcNow().UtcDateTime;
        try
        {
            RunResult result;
            try
            {
                result = await ExportAsync(plan, now, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "The planned export {Name} failed.", plan.Name);
                result = new RunResult(false, Failure.Of(ex, ServerOf(plan)), 0);
                Forget(plan);
            }

            plan.LastRunDate = now;
            plan.LastRunOk = result.Ok;
            plan.LastCount = result.Count;
            plan.LastStatus = Cut(result.Message);
            plan.FailedAttempts = result.Ok ? 0 : plan.FailedAttempts + 1;
            if (!manual || plan.NextRunDate is null)
            {
                plan.NextRunDate = !plan.IsEnabled ? null : !result.Ok && plan.FailedAttempts <= 3 ? now.AddMinutes(15 * plan.FailedAttempts) : BackupSchedule.Next(plan, now, Fmt.Zone);
            }

            db.ExportPlanRun.Add(new ExportPlanRun
            {
                ExportPlanId = plan.Id, StartedDate = now, IsManual = manual, Ok = result.Ok, Message = Cut(result.Message), Count = result.Count, ChangedCount = result.Changed,
                InvalidCount = result.Invalid, FileName = result.FileName,
            });
            try
            {
                await WriteDownAsync(plan, delivered: result.FileName is not null);
                var old = await db.ExportPlanRun.Where(r => r.ExportPlanId == plan.Id).OrderByDescending(r => r.Id).Skip(KeptRuns).Select(r => r.Id).Take(1000).ToListAsync(CancellationToken.None);
                if (old.Count > 0)
                {
                    await db.ExportPlanRun.Where(r => old.Contains(r.Id)).ExecuteDeleteAsync(CancellationToken.None);
                }
            }
            catch (Exception ex) when (Failure.OfInstallation(ex) is { } away)
            {
                logger.LogError(ex, "The result of the planned export {Name} could not be written down (delivered: {File}).", plan.Name, result.FileName ?? "nothing");
                return result with { Ok = false, Message = result.FileName is null ? result.Message : $"{away} „{result.FileName}“ ist geliefert, der nächste Lauf liefert dieselben Belege noch einmal." };
            }

            await log.LogAsync(result.Ok ? "Geplanter Export ausgeführt" : "Geplanter Export fehlgeschlagen", nameof(ExportPlan), plan.Id, $"{plan.Name}: {plan.LastStatus}");
            return result;
        }
        finally
        {
            Running.TryRemove(plan.Id, out _);
        }
    }

    /// <summary>
    /// Saves the run, the state of the plan and what the recipient has now, all in one go. After a delivery it is tried for half a minute: what is not written down would be delivered
    /// again.
    /// </summary>
    private async Task WriteDownAsync(ExportPlan plan, bool delivered)
    {
        for (var i = 0; ; i++)
        {
            try
            {
                await db.SaveChangesAsync(CancellationToken.None);
                return;
            }
            catch (Exception ex) when (delivered && i < SecondsToWait.Length && Failure.OfInstallation(ex) is not null)
            {
                logger.LogWarning(ex, "The result of the planned export {Name} could not be written down yet; trying again in {Seconds} s.", plan.Name, SecondsToWait[i]);
                await Task.Delay(TimeSpan.FromSeconds(SecondsToWait[i]), CancellationToken.None);
            }
        }
    }

    /// <summary>What a failed run left half done in the context must not be saved with its result.</summary>
    private void Forget(ExportPlan plan)
    {
        foreach (var entry in db.ChangeTracker.Entries().Where(e => !ReferenceEquals(e.Entity, plan)).ToList())
        {
            entry.State = EntityState.Detached;
        }
    }

    private static string Cut(string text) => text.Length > 1000 ? text[..1000] : text;

    private sealed record Picked(IReadOnlyList<CollectedRecord> Records, SchemaDefinition Schema, int Invalid, int Doubles, int Skipped, int Waiting);

    private async Task<RunResult> ExportAsync(ExportPlan plan, DateTime now, CancellationToken ct)
    {
        var profile = await db.ExportProfile.AsNoTracking().FirstOrDefaultAsync(e => e.Id == plan.ExportProfileId, ct)
            ?? throw new DefinitionException("Das Exportprofil dieses Plans gibt es nicht mehr. Wähle ein anderes.");
        var options = ExportService.Options(profile);
        var everyTime = plan.Selection == ExportSelection.LastDays;
        options.MarkChanges = plan.Selection == ExportSelection.New;
        if (!everyTime)
        {
            plan.SinceDate ??= now.AddDays(-Math.Clamp(plan.Days, 1, 3660));
        }

        var picked = await PickAsync(plan, profile, options, now, ct);
        var changed = picked.Records.Count(r => r.Record.Change == ExportChange.Changed);
        var notes = new StringBuilder();
        if (picked.Invalid > 0)
        {
            notes.Append($" {Ui.Plural(picked.Invalid, "ungültiger Beleg wartet auf eine Korrektur.", "ungültige Belege warten auf eine Korrektur.")}");
        }

        if (picked.Doubles > 0)
        {
            notes.Append($" {Ui.Plural(picked.Doubles, "doppelter Beleg ausgelassen.", "doppelte Belege ausgelassen.")}");
        }

        if (picked.Skipped > 0)
        {
            notes.Append($" {Ui.Plural(picked.Skipped, "Beleg ohne Daten ausgelassen.", "Belege ohne Daten ausgelassen.")}");
        }

        if (picked.Waiting > 0)
        {
            notes.Append($" {Ui.CountNoun(picked.Waiting, "Belege")} kommen mit dem nächsten Lauf.");
        }

        if (picked.Records.Count == 0 && plan.SkipEmpty)
        {
            return new RunResult(true, "Nichts Neues." + notes, 0, 0, picked.Invalid);
        }

        var (bytes, type, extension) = Exporter.Write([.. picked.Records.Select(r => r.Record)], picked.Schema, options);
        var file = new ExportService.ExportResult(bytes, type, exports.FileName(profile, extension), picked.Records.Count, []);
        if (!everyTime)
        {
            await RememberAsync(plan, picked, options, now, ct);
        }

        ct.ThrowIfCancellationRequested();
        var name = await DeliverAsync(plan, file, changed, DeliveryOf(plan, picked, options, everyTime || picked.Records.Count == 0 ? now : null));
        var count = Ui.CountNoun(file.Count, "Belege") + (changed > 0 ? $", davon {changed} geändert" : "");
        return new RunResult(true, $"{count}.{notes}", file.Count, changed, picked.Invalid, name);
    }

    /// <summary>
    /// The number of a delivery for the recipient of a webhook: the same documents of this plan in the same state have the same one. When InvoiceMesh ended before it could write down that
    /// the file had arrived, the recipient sees by it that the file comes a second time.
    /// </summary>
    /// <param name="moment">For a run that is one of its own whatever it holds (the last days every time, an empty file): then the number is a new one each time.</param>
    private static string DeliveryOf(ExportPlan plan, Picked picked, ExportOptions options, DateTime? moment)
    {
        var text = new StringBuilder().Append(CultureInfo.InvariantCulture, $"{plan.Id}|{moment?.Ticks}");
        foreach (var r in picked.Records)
        {
            text.Append(CultureInfo.InvariantCulture, $"|{r.Record.Id}:{Exporter.Fingerprint(r.Record.Data, picked.Schema, options)}");
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())))[..32].ToLowerInvariant();
    }

    /// <summary>The documents of a run: all of the last days, or those this plan has not delivered yet and those that were changed since.</summary>
    private async Task<Picked> PickAsync(ExportPlan plan, ExportProfile profile, ExportOptions options, DateTime now, CancellationToken ct)
    {
        var query = db.Invoice.AsNoTracking().Where(i => i.ProcessingStatus == ProcessingStatus.Processed);
        if (plan.Selection == ExportSelection.LastDays)
        {
            var after = now.AddDays(-Math.Clamp(plan.Days, 1, 3660));
            query = query.Where(i => i.ProcessedDate > after);
        }
        else
        {
            var since = plan.SinceDate;
            var deliveries = db.ExportDelivery.Where(d => d.ExportPlanId == plan.Id);
            var again = plan.Selection == ExportSelection.New;
            query = query.Where(i => (i.ProcessedDate > since && !deliveries.Any(d => d.InvoiceId == i.Id)) || (again && deliveries.Any(d => d.InvoiceId == i.Id && d.RevisionId != i.CurrentRevisionId)));
        }

        // The same file came in before, and nobody has said yet that this one is wanted as well: the recipient would book it twice. What this plan has delivered already goes on as before.
        var sent = db.ExportDelivery.Where(d => d.ExportPlanId == plan.Id);
        var doubles = await query.Where(DocumentViews.OpenDouble).Where(i => !sent.Any(d => d.InvoiceId == i.Id)).Select(i => i.Id).ToListAsync(ct);
        if (doubles.Count > 0)
        {
            query = query.Where(i => !doubles.Contains(i.Id));
        }

        var invalid = 0;
        if (plan.OnlyValid)
        {
            invalid = await query.CountAsync(i => i.ValidationStatus == ValidationStatus.Invalid, ct);
            query = query.Where(i => i.ValidationStatus != ValidationStatus.Invalid);
        }

        var total = await query.CountAsync(ct);
        var ids = await query.OrderBy(i => i.ProcessedDate).ThenBy(i => i.Id).Select(i => i.Id).Take(ExportService.MaxDocuments).ToListAsync(ct);
        var data = await exports.CollectAsync(profile.TargetSchemaId, ids, ct);
        var records = data.Records;
        if (plan.Selection == ExportSelection.New && ids.Count > 0)
        {
            var known = await db.ExportDelivery.Where(d => d.ExportPlanId == plan.Id && ids.Contains(d.InvoiceId)).ToDictionaryAsync(d => d.InvoiceId, ct);
            await CompleteAsync(known.Values, profile, data.Schema, options, ct);
            var take = new List<CollectedRecord>();
            foreach (var r in records)
            {
                if (!known.TryGetValue(r.Record.Id, out var before))
                {
                    take.Add(r);
                }
                else if (before.DataHash is null || before.DataHash != Exporter.Fingerprint(r.Record.Data, data.Schema, options))
                {
                    take.Add(r with { Record = r.Record with { Change = ExportChange.Changed } });
                }
                else
                {
                    // The data were made again (a confirmed value, another version of the mapping), but the recipient would get the same: nothing to deliver.
                    before.RevisionId = r.RevisionId;
                }
            }

            records = take;
        }

        return new Picked(records, data.Schema, invalid, doubles.Count, data.Skipped.Count, total - ids.Count);
    }

    /// <summary>
    /// Deliveries made before 26 December 2026 are known without a hash. What the recipient got then is worked out from the data of the revision that was delivered: only a document whose
    /// data really differ comes again. When those data are gone, or are of other fields, nobody can say, and the hash stays empty.
    /// </summary>
    private async Task CompleteAsync(IEnumerable<ExportDelivery> deliveries, ExportProfile profile, SchemaDefinition schema, ExportOptions options, CancellationToken ct)
    {
        foreach (var some in deliveries.Where(d => d.DataHash is null && d.RevisionId is not null).Chunk(200))
        {
            var revisions = some.Select(d => d.RevisionId!.Value).ToList();
            var data = await db.InvoiceRevision.AsNoTracking().Where(r => revisions.Contains(r.Id) && r.SchemaVersion!.TargetSchemaId == profile.TargetSchemaId)
                .Select(r => new { r.Id, r.DataJson }).ToDictionaryAsync(r => r.Id, r => r.DataJson, ct);
            foreach (var delivery in some)
            {
                if (data.TryGetValue(delivery.RevisionId!.Value, out var json) && JsonNode.Parse(json) is JsonObject sent)
                {
                    delivery.DataHash = Exporter.Fingerprint(sent, schema, options);
                }
            }
        }
    }

    /// <summary>What the recipient has after this run, ready to be saved with its result. It is made before the delivery, so that after it there is nothing left to be read.</summary>
    private async Task RememberAsync(ExportPlan plan, Picked picked, ExportOptions options, DateTime now, CancellationToken ct)
    {
        var ids = picked.Records.Select(r => r.Record.Id).ToList();
        var known = await db.ExportDelivery.Where(d => d.ExportPlanId == plan.Id && ids.Contains(d.InvoiceId)).ToDictionaryAsync(d => d.InvoiceId, ct);
        foreach (var r in picked.Records)
        {
            if (!known.TryGetValue(r.Record.Id, out var delivery))
            {
                delivery = db.ExportDelivery.Add(new ExportDelivery { ExportPlanId = plan.Id, InvoiceId = r.Record.Id }).Entity;
            }

            delivery.RevisionId = r.RevisionId;
            delivery.DataHash = Exporter.Fingerprint(r.Record.Data, picked.Schema, options);
            delivery.DeliveredDate = now;
        }
    }

    /// <summary>Delivers the file and returns the name it has there. It is not cut off from outside: of half a delivery nobody could say whether it arrived.</summary>
    private async Task<string> DeliverAsync(ExportPlan plan, ExportService.ExportResult file, int changed, string delivery)
    {
        if (plan.Delivery != DeliveryKind.Webhook)
        {
            return await folders.For(plan).WriteAsync(file.FileName, file.Bytes, CancellationToken.None);
        }

        using var content = new ByteArrayContent(file.Bytes);
        content.Headers.ContentType = MediaTypeHeaderValue.Parse(file.ContentType);
        content.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment") { FileNameStar = file.FileName };
        using var request = Request(plan, content, file.Count, changed, delivery);
        using var response = await http.CreateClient(HttpClientName).SendAsync(request, CancellationToken.None);
        if (!response.IsSuccessStatusCode)
        {
            throw new DeliveryException(Refused(plan, response));
        }

        return file.FileName;
    }

    private static string Refused(ExportPlan plan, HttpResponseMessage response) => $"„{ServerOf(plan)}“ " + (int)response.StatusCode switch
    {
        401 or 403 => $"weist die Sendung ab ({(int)response.StatusCode}). Prüfe den Header mit den Zugangsdaten.",
        404 or 405 => $"kennt diese Adresse nicht ({(int)response.StatusCode}). Prüfe die Adresse.",
        >= 300 and < 400 => $"leitet auf eine andere Adresse um ({(int)response.StatusCode}). Trage die neue Adresse ein.",
        >= 500 => $"meldet einen eigenen Fehler ({(int)response.StatusCode}).",
        var code => $"nimmt die Datei nicht an ({code}).",
    };

    private static string? ServerOf(ExportPlan plan)
        => plan.Delivery switch
        {
            DeliveryKind.Webhook => Uri.TryCreate(plan.Url, UriKind.Absolute, out var url) ? url.Host : plan.Url,
            DeliveryKind.Smb => plan.Host,
            _ => null,
        };

    /// <summary>Tries the delivery: writes and removes a file in the folder, or sends a small test message to the address.</summary>
    public async Task<(bool Ok, string Message)> CheckAsync(ExportPlan plan, CancellationToken ct = default)
    {
        try
        {
            if (plan.Delivery != DeliveryKind.Webhook)
            {
                return await folders.For(plan).CheckAsync(ct);
            }

            using var content = new StringContent("{\"test\":true,\"from\":\"InvoiceMesh\"}", Encoding.UTF8, "application/json");
            using var request = Request(plan, content, 0, 0, Guid.NewGuid().ToString("N"));
            request.Headers.Add("X-InvoiceMesh-Test", "true");
            using var response = await http.CreateClient(HttpClientName).SendAsync(request, ct);
            return response.IsSuccessStatusCode
                ? (true, "Verbunden, die Testnachricht ist angekommen.")
                : (false, Refused(plan, response));
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogInformation(ex, "The delivery of the planned export {Name} could not be checked.", plan.Name);
            return (false, Failure.Of(ex, ServerOf(plan)));
        }
    }

    /// <summary>The request with everything a delivery sends, so that a check fails where a delivery would. A header can only hold ASCII: the name is percent-encoded.</summary>
    private HttpRequestMessage Request(ExportPlan plan, HttpContent content, int count, int changed, string delivery)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, plan.Url) { Content = content };
        request.Headers.Add("X-InvoiceMesh-Export", Uri.EscapeDataString(plan.Name));
        request.Headers.Add("X-InvoiceMesh-Count", count.ToString(CultureInfo.InvariantCulture));
        request.Headers.Add("X-InvoiceMesh-Changed", changed.ToString(CultureInfo.InvariantCulture));
        request.Headers.Add("X-InvoiceMesh-Delivery", delivery);
        if (!string.IsNullOrWhiteSpace(plan.HeaderName))
        {
            request.Headers.TryAddWithoutValidation(plan.HeaderName.Trim(), secrets.Require(plan.HeaderValueProtected, "Der Wert des Headers ist nicht mehr lesbar. Gib ihn im Plan neu ein."));
        }

        return request;
    }

    /// <summary>Where the file goes, for lists.</summary>
    public static string Where(ExportPlan p) => p.Delivery switch
    {
        DeliveryKind.Webhook => p.Url ?? "",
        DeliveryKind.Smb => $"\\\\{p.Host}\\{p.Share}\\{p.Path}".TrimEnd('\\'),
        _ => string.IsNullOrWhiteSpace(p.Path) ? "exporte" : p.Path,
    };

    public static string Of(ExportSelection s) => s switch
    {
        ExportSelection.New => "Neue und geänderte",
        ExportSelection.OnlyNew => "Nur neue, jeden Beleg einmal",
        _ => "Alle der letzten Tage",
    };

    public static string Describe(ExportPlan p) => p.Selection == ExportSelection.LastDays ? $"Alle der letzten {p.Days} Tage" : Of(p.Selection);
}
