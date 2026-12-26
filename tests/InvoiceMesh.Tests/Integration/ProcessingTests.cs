using System.Net;
using System.Text;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using InvoiceMesh.Services;
using InvoiceMesh.Services.Automation;
using InvoiceMesh.Services.Backup;
using InvoiceMesh.Services.Documents;
using InvoiceMesh.Services.Processing;
using InvoiceMesh.Tests.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace InvoiceMesh.Tests.Integration;

/// <summary>What happens to a document when its processing is cut off, put off or fails, and to the drawn pages that are kept for the screen.</summary>
[Collection(IntegrationCollection.Name)]
public sealed class ProcessingTests : IClassFixture<AppFixture>
{
    private readonly AppFixture _app;

    public ProcessingTests(AppFixture app) => _app = app;

    private static byte[] Scan(string text) => DemoData.Scan(text);

    private async Task<InvoiceDocument> AddAsync(byte[] bytes, string name)
    {
        var id = await _app.WithScopeAsync(async sp => (await sp.GetRequiredService<InvoiceService>().AddAsync(bytes, name)).Document.Id);
        return (await _app.ProcessedAsync(id)).Document;
    }

    /// <summary>Puts the document into a state without telling the queue, as if the application had been ended in it.</summary>
    private Task SetAsync(long id, ProcessingStatus status, int attempts) => _app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().Invoice.Where(i => i.Id == id)
        .ExecuteUpdateAsync(s => s.SetProperty(i => i.ProcessingStatus, status).SetProperty(i => i.ProcessingAttempts, attempts)));

    private Task<InvoiceDocument> GetAsync(long id) => _app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().Invoice.AsNoTracking().FirstAsync(i => i.Id == id));

    [DatabaseFact]
    public async Task A_document_whose_processing_was_cut_off_is_tried_once_more_and_then_given_up()
    {
        await _app.EnsureAdminAsync();
        var (doc, _) = await _app.CreateDocumentAsync("Abbruch");
        Assert.Equal(0, doc.ProcessingAttempts);

        // The application ended while it read the file, for the first time: once more.
        await SetAsync(doc.Id, ProcessingStatus.Processing, 1);
        Assert.True(await _app.WithScopeAsync(sp => sp.GetRequiredService<InvoiceService>().RecoverAsync(doc.Id)));
        Assert.Equal(ProcessingStatus.Queued, (await GetAsync(doc.Id)).ProcessingStatus);

        // For the second time: the file may be the reason, so it is not tried a third time.
        await SetAsync(doc.Id, ProcessingStatus.Processing, 2);
        Assert.False(await _app.WithScopeAsync(sp => sp.GetRequiredService<InvoiceService>().RecoverAsync(doc.Id)));
        var failed = await GetAsync(doc.Id);
        Assert.Equal(ProcessingStatus.Failed, failed.ProcessingStatus);
        Assert.StartsWith("Das Lesen dieser Datei wurde zweimal abgebrochen.", failed.ProcessingError);

        // A person can still ask for it, and the count starts again.
        await _app.WithScopeAsync(async sp =>
        {
            var service = sp.GetRequiredService<InvoiceService>();
            await service.ReprocessAsync((await service.LoadAsync(doc.Id))!.Doc);
        });
        var (again, _) = await _app.ProcessedAsync(doc.Id);
        Assert.Equal((ProcessingStatus.Processed, 0, null), (again.ProcessingStatus, again.ProcessingAttempts, again.ProcessingError));
    }

    [DatabaseFact]
    public async Task The_quick_lane_puts_a_scan_back_untouched()
    {
        await _app.EnsureAdminAsync();
        var doc = await AddAsync(Scan("Rechnung S-1"), "scan.png");
        await SetAsync(doc.Id, ProcessingStatus.Queued, 0);

        Assert.False(await _app.WithScopeAsync(sp => sp.GetRequiredService<InvoiceService>().ProcessAsync(doc.Id, recognize: false)));
        var waiting = await GetAsync(doc.Id);
        Assert.Equal((ProcessingStatus.Queued, 0), (waiting.ProcessingStatus, waiting.ProcessingAttempts));

        // An XML is finished there.
        var (xml, _) = await _app.CreateDocumentAsync("Schnell");
        await SetAsync(xml.Id, ProcessingStatus.Queued, 0);
        Assert.True(await _app.WithScopeAsync(sp => sp.GetRequiredService<InvoiceService>().ProcessAsync(xml.Id, recognize: false)));
        Assert.Equal(ProcessingStatus.Processed, (await GetAsync(xml.Id)).ProcessingStatus);
        await _app.ProcessedAsync(doc.Id);
    }

    [DatabaseFact]
    public async Task After_an_update_documents_are_validated_with_the_present_rules_and_what_was_confirmed_stays_so()
    {
        await _app.EnsureAdminAsync();
        var wrong = Encoding.UTF8.GetString(Samples.Bytes("xrechnung-ubl.xml")).Replace("RE-2026-0815", "RE-RULES", StringComparison.Ordinal).Replace("<cbc:PayableAmount currencyID=\"EUR\">", "<cbc:PayableAmount currencyID=\"EUR\">1", StringComparison.Ordinal);
        var doc = await AddAsync(Encoding.UTF8.GetBytes(wrong), "rules.xml");
        Assert.Equal(InvoiceMesh.Core.Validation.ValidationStatus.Invalid, doc.ValidationStatus);

        // As an earlier version left it: valid, because that version did not know the rule.
        var reviewed = new DateTime(2026, 11, 1, 8, 0, 0, DateTimeKind.Utc);
        await _app.WithScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<ImDbContext>();
            await db.InvoiceValidation.Where(v => v.InvoiceId == doc.Id).ExecuteUpdateAsync(s => s.SetProperty(v => v.Rules, (string?)null).SetProperty(v => v.Status, InvoiceMesh.Core.Validation.ValidationStatus.Valid));
            await db.Invoice.Where(i => i.Id == doc.Id).ExecuteUpdateAsync(s => s.SetProperty(i => i.ValidationStatus, InvoiceMesh.Core.Validation.ValidationStatus.Valid).SetProperty(i => i.ErrorCount, 0).SetProperty(i => i.ReviewedDate, reviewed));
        });

        var worker = ActivatorUtilities.CreateInstance<RulesUpdateWorker>(_app.Services);
        Assert.True(await worker.RunAsync() >= 1);
        var after = await GetAsync(doc.Id);
        Assert.Equal(InvoiceMesh.Core.Validation.ValidationStatus.Invalid, after.ValidationStatus);
        Assert.Equal(reviewed, after.ReviewedDate);
        Assert.Equal(doc.CurrentRevisionId, after.CurrentRevisionId);
        Assert.Equal(0, await worker.RunAsync());
    }

    [Fact]
    public async Task The_two_lanes_do_not_wait_for_each_other()
    {
        var queue = new ProcessingQueue();
        queue.Enqueue(1, ProcessingQueue.LaneOf("Image", 20_000));
        queue.Enqueue(2, ProcessingQueue.LaneOf("Image", 20_000));
        queue.Enqueue(3, ProcessingQueue.LaneOf("Xml", 20_000));
        queue.Enqueue(4, ProcessingQueue.LaneOf("Pdf", 20_000));

        static async Task<long> FirstAsync(IAsyncEnumerable<long> lane)
        {
            await foreach (var id in lane)
            {
                return id;
            }

            return 0;
        }

        // Nobody took the scans, and the XML comes at once.
        Assert.Equal(3, await FirstAsync(queue.ReadAllAsync(ProcessingLane.Quick, default)));
        Assert.Equal(4, await FirstAsync(queue.ReadAllAsync(ProcessingLane.Quick, default)));
        Assert.Equal(1, await FirstAsync(queue.ReadAllAsync(ProcessingLane.Scans, default)));
        Assert.True(queue.IsKnown(3));
        queue.Done(3);
        Assert.False(queue.IsKnown(3));
    }

    [DatabaseFact]
    public async Task When_the_application_stops_a_document_waits_for_the_next_start()
    {
        await _app.EnsureAdminAsync();
        var (doc, _) = await _app.CreateDocumentAsync("Ende");
        await SetAsync(doc.Id, ProcessingStatus.Queued, 0);

        // A PDF that takes a second to read is broken off after a moment.
        await _app.WithScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<ImDbContext>();
            var file = await sp.GetRequiredService<Storage.FileStoreService>().SaveAsync(TestPdf.Document([.. Enumerable.Range(1, 240).Select(n => Enumerable.Repeat($"Seite {n} mit etwas Text, der gelesen werden will", 50).ToArray())]), "lang.pdf", "application/pdf");
            await db.SaveChangesAsync();
            await db.Invoice.Where(i => i.Id == doc.Id).ExecuteUpdateAsync(s => s.SetProperty(i => i.OriginalFileId, file.Id));
        });
        using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(400));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _app.WithScopeAsync(sp => sp.GetRequiredService<InvoiceService>().ProcessAsync(doc.Id, stop.Token)));

        var after = await GetAsync(doc.Id);
        Assert.Equal((ProcessingStatus.Queued, 0, null), (after.ProcessingStatus, after.ProcessingAttempts, after.ProcessingError));
        await _app.ProcessedAsync(doc.Id);
    }

    [DatabaseFact]
    public async Task What_the_library_said_is_kept_for_whoever_looks_for_the_cause_and_not_shown()
    {
        await _app.EnsureAdminAsync();
        var doc = await AddAsync("<Invoice>\n<cbc:ID>"u8.ToArray(), "kaputt2.xml");
        Assert.Equal("Das XML ist beschädigt oder unvollständig (Zeile 2). Lass dir die Datei noch einmal schicken.", doc.ProcessingError);
        var ctx = await _app.WithScopeAsync(sp => sp.GetRequiredService<InvoiceService>().LoadAsync(doc.Id));
        Assert.Contains("undeclared prefix", Assert.Single(ctx!.Messages).Detail);
        var events = await _app.WithScopeAsync(sp => sp.GetRequiredService<ImDbContext>().InvoiceEvent.AsNoTracking().Where(e => e.InvoiceId == doc.Id).Select(e => e.Message).ToListAsync());
        Assert.DoesNotContain(events, e => e.Contains("prefix", StringComparison.OrdinalIgnoreCase));
    }

    // ------------------------------------------------------------------------------------------------ the drawn pages

    private Task<Preview> PreviewAsync(long id) => _app.WithScopeAsync(async sp => await sp.GetRequiredService<PreviewService>().GetAsync((await sp.GetRequiredService<InvoiceService>().LoadAsync(id))!));

    private string FolderOf(long id) => _app.Services.GetRequiredService<PreviewCache>().FolderOf(id);

    [DatabaseFact]
    public async Task Two_people_who_open_a_document_at_the_same_time_have_it_drawn_once()
    {
        await _app.EnsureAdminAsync();
        var doc = await AddAsync(Scan("Rechnung V-1"), "vorschau.png");
        var reader = _app.Services.GetRequiredService<DocumentReader>();
        var before = reader.Jobs;

        var previews = await Task.WhenAll(PreviewAsync(doc.Id), PreviewAsync(doc.Id), PreviewAsync(doc.Id));

        Assert.All(previews, p => Assert.Equal(1, Assert.Single(p.Pages).Number));
        Assert.InRange(previews[0].Pages[0].Height, 1520, 1560); // with the text recognition the page may be turned by a fraction of a degree
        Assert.Equal(before + 1, reader.Jobs);
        await PreviewAsync(doc.Id);
        Assert.Equal(before + 1, reader.Jobs);

        // The page itself comes from the cache, and only by names the cache gives out.
        await _app.WithScopeAsync(sp =>
        {
            var service = sp.GetRequiredService<PreviewService>();
            Assert.True(File.Exists(service.PageFileOf(doc.Id, previews[0].Version, 1)!.Value.Path));
            Assert.Null(service.PageFileOf(doc.Id, "..", 1));
            Assert.Null(service.PageFileOf(doc.Id, "../../config", 1));
            Assert.Null(service.PageFileOf(doc.Id, previews[0].Version, 2));
            return Task.CompletedTask;
        });
    }

    [DatabaseFact]
    public async Task The_pages_go_with_their_document_and_when_nobody_needs_them()
    {
        await _app.EnsureAdminAsync();
        var (kept, old, deleted) = (await AddAsync(Scan("Rechnung V-2"), "v2.png"), await AddAsync(Scan("Rechnung V-3"), "v3.png"), await AddAsync(Scan("Rechnung V-4"), "v4.png"));
        foreach (var doc in new[] { kept, old, deleted })
        {
            await PreviewAsync(doc.Id);
            Assert.True(Directory.Exists(FolderOf(doc.Id)));
        }

        await _app.WithScopeAsync(async sp =>
        {
            var service = sp.GetRequiredService<InvoiceService>();
            await service.DeleteAsync((await service.LoadAsync(deleted.Id))!.Doc);
        });
        Assert.False(Directory.Exists(FolderOf(deleted.Id)));

        // Not opened for a month, and one of a document that does not exist (any more).
        Directory.SetLastWriteTimeUtc(Assert.Single(Directory.GetDirectories(FolderOf(old.Id))), DateTime.UtcNow.AddDays(-31));
        Directory.CreateDirectory(Path.Combine(FolderOf(987654321), "o2-x"));
        var cache = _app.Services.GetRequiredService<PreviewCache>();
        await _app.WithScopeAsync(sp => cache.CleanAsync(sp.GetRequiredService<ImDbContext>()));
        Assert.True(Directory.Exists(FolderOf(kept.Id)));
        Assert.False(Directory.Exists(FolderOf(old.Id)));
        Assert.False(Directory.Exists(FolderOf(987654321)));

        // It is only a cache: made again when somebody asks, and gone when there is no room.
        Assert.Single((await PreviewAsync(old.Id)).Pages);
        await _app.WithScopeAsync(sp => cache.CleanAsync(sp.GetRequiredService<ImDbContext>(), maxBytes: 1));
        Assert.False(Directory.Exists(FolderOf(old.Id)));
    }

    // ------------------------------------------------------------------------------------------------ the ways in

    [DatabaseFact]
    public async Task A_ZIP_gives_its_documents_and_says_in_words_what_it_left_out()
    {
        await _app.EnsureAdminAsync();
        using var zip = new MemoryStream();
        using (var archive = new System.IO.Compression.ZipArchive(zip, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var entry = archive.CreateEntry("ordner/zip-1.xml").Open())
            {
                entry.Write(Encoding.UTF8.GetBytes(Samples.Text("xrechnung-ubl.xml").Replace("RE-2026-0815", "RE-ZIP-1", StringComparison.Ordinal)));
            }

            using (var entry = archive.CreateEntry("riesig.pdf").Open())
            {
                entry.Write(new byte[60 * 1024 * 1024]);
            }
        }

        zip.Position = 0;
        var outcome = await _app.WithScopeAsync(sp => sp.GetRequiredService<IntakeService>().AddAllAsync([new IncomingFile("post.zip", () => zip)], InvoiceSource.Upload, null));
        Assert.Equal("RE-ZIP-1", (await _app.ProcessedAsync(Assert.Single(outcome.Added).Document.Id)).Document.InvoiceNumber);
        Assert.Contains("riesig.pdf", Assert.Single(outcome.Problems));
    }

    [DatabaseFact]
    public async Task The_XML_of_a_hybrid_invoice_can_be_fetched()
    {
        await _app.EnsureAdminAsync();
        var xml = Encoding.UTF8.GetBytes(Samples.Text("facturx-en16931.xml").Replace("FA-2026-117", "FA-EMBEDDED", StringComparison.Ordinal));
        var doc = await AddAsync(TestPdf.Hybrid(xml, TestPdf.Invoice), "hybrid.pdf");
        Assert.Equal("FA-EMBEDDED", doc.InvoiceNumber);

        var key = await _app.WithScopeAsync(async sp => (await sp.GetRequiredService<ApiKeyService>().CreateAsync("Eingebettet", false, true, null)).Plain);
        using var client = _app.NewClient();
        client.DefaultRequestHeaders.Add("Authorization", "Bearer " + key);
        Assert.Contains($"/api/v1/invoices/{doc.Id}/embedded", await client.GetStringAsync($"/api/v1/invoices/{doc.Id}"));
        Assert.Equal(xml, await client.GetByteArrayAsync($"/api/v1/invoices/{doc.Id}/embedded"));

        var (plain, _) = await _app.CreateDocumentAsync("OhneXml");
        Assert.Equal(HttpStatusCode.Conflict, (await client.GetAsync($"/api/v1/invoices/{plain.Id}/embedded")).StatusCode);
    }

    [DatabaseFact]
    public async Task The_drawn_pages_are_in_no_backup()
    {
        await _app.EnsureAdminAsync();
        var doc = await AddAsync(Scan("Rechnung V-5"), "v5.png");
        await PreviewAsync(doc.Id);
        var names = await _app.WithScopeAsync(async sp =>
        {
            var path = (await sp.GetRequiredService<BackupService>().CreateFileAsync(BackupScope.SystemAndFiles, null)).Path;
            try
            {
                using var zip = System.IO.Compression.ZipFile.OpenRead(path);
                return zip.Entries.Select(e => e.FullName).ToList();
            }
            finally
            {
                File.Delete(path);
            }
        });
        Assert.NotEmpty(names);
        Assert.DoesNotContain(names, n => n.Contains("cache", StringComparison.Ordinal) || n.Contains("page-1", StringComparison.Ordinal));
    }
}
