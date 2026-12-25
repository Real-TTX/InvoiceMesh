using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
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

    /// <summary>Runs a plan now and writes down how it went. It never throws for a problem of the export itself.</summary>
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
            await db.SaveChangesAsync(ct);
            var old = await db.ExportPlanRun.Where(r => r.ExportPlanId == plan.Id).OrderByDescending(r => r.Id).Skip(KeptRuns).Select(r => r.Id).Take(1000).ToListAsync(ct);
            if (old.Count > 0)
            {
                await db.ExportPlanRun.Where(r => old.Contains(r.Id)).ExecuteDeleteAsync(ct);
            }

            await log.LogAsync(result.Ok ? "Geplanter Export ausgeführt" : "Geplanter Export fehlgeschlagen", nameof(ExportPlan), plan.Id, $"{plan.Name}: {plan.LastStatus}");
            return result;
        }
        finally
        {
            Running.TryRemove(plan.Id, out _);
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

    private sealed record Picked(IReadOnlyList<CollectedRecord> Records, SchemaDefinition Schema, int Invalid, int Skipped, int Waiting);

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
        await DeliverAsync(plan, file, changed, ct);
        if (!everyTime)
        {
            await RememberAsync(plan, picked, options, now, ct);
        }

        var count = Ui.CountNoun(file.Count, "Belege") + (changed > 0 ? $", davon {changed} geändert" : "");
        return new RunResult(true, $"{count}.{notes}", file.Count, changed, picked.Invalid, file.FileName);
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

        return new Picked(records, data.Schema, invalid, data.Skipped.Count, total - ids.Count);
    }

    /// <summary>Writes down what the recipient has now.</summary>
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

    private async Task DeliverAsync(ExportPlan plan, ExportService.ExportResult file, int changed, CancellationToken ct)
    {
        if (plan.Delivery != DeliveryKind.Webhook)
        {
            await folders.For(plan).WriteAsync(file.FileName, file.Bytes, ct);
            return;
        }

        using var content = new ByteArrayContent(file.Bytes);
        content.Headers.ContentType = MediaTypeHeaderValue.Parse(file.ContentType);
        content.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment") { FileNameStar = file.FileName };
        using var request = Request(plan, content, file.Count, changed);
        using var response = await http.CreateClient(HttpClientName).SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new DeliveryException(Refused(plan, response));
        }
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
            using var request = Request(plan, content, 0, 0);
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
    private HttpRequestMessage Request(ExportPlan plan, HttpContent content, int count, int changed)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, plan.Url) { Content = content };
        request.Headers.Add("X-InvoiceMesh-Export", Uri.EscapeDataString(plan.Name));
        request.Headers.Add("X-InvoiceMesh-Count", count.ToString(CultureInfo.InvariantCulture));
        request.Headers.Add("X-InvoiceMesh-Changed", changed.ToString(CultureInfo.InvariantCulture));
        if (!string.IsNullOrWhiteSpace(plan.HeaderName))
        {
            request.Headers.TryAddWithoutValidation(plan.HeaderName.Trim(), secrets.Unprotect(plan.HeaderValueProtected));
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
