using InvoiceMesh.Core.Extraction;
using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace InvoiceMesh.Services.Automation;

/// <summary>A document of a mailbox as it stands beside its settings.</summary>
/// <param name="Text">Why it does not lie in the folder yet, or when it was put there.</param>
/// <param name="Url">The page where somebody can do something about it.</param>
public sealed record FilingLine(string Name, string Text, string Url);

/// <param name="Waiting">How many documents do not lie in the folder yet.</param>
/// <param name="Next">The first of them, each with the reason: those the mailbox did not take, then the oldest.</param>
/// <param name="Filed">What was put there last.</param>
/// <param name="NextTry">When the first of those the mailbox did not take is tried again; null when there is one that goes with the next run.</param>
public sealed record FilingOverview(int Waiting, IReadOnlyList<FilingLine> Next, IReadOnlyList<FilingLine> Filed, DateTime? NextTry);

/// <summary>Says for a mailbox which finished XRechnungen lie in its folder and what the others wait for.</summary>
public sealed class MailFilingOverview(ImDbContext db)
{
    public const int Shown = 10;

    public async Task<FilingOverview> OfAsync(long sourceId, CancellationToken ct = default)
    {
        var waiting = MailFilings.Waiting(db).AsNoTracking().Where(f => f.IntakeSourceId == sourceId);
        var busy = db.Invoice.Where(DocumentViews.Waiting);
        var files = GeneratedFiles.CurrentXRechnung(db);
        var next = await waiting.OrderByDescending(f => f.Attempts > 0).ThenBy(f => f.InvoiceId).Take(Shown).Select(f => new
        {
            Filing = f, Doc = f.Invoice!, OthersBusy = db.MailFiling.Any(o => o.MailId == f.MailId && o.Id != f.Id && busy.Any(i => i.Id == o.InvoiceId)), HasFile = files.Any(g => g.InvoiceId == f.InvoiceId),
        }).ToListAsync(ct);
        var filed = await db.MailFiling.AsNoTracking().Where(f => f.IntakeSourceId == sourceId && f.FiledDate != null).OrderByDescending(f => f.FiledDate).ThenByDescending(f => f.Id).Take(Shown)
            .Select(f => new { f.FiledDate, f.Number, Doc = f.Invoice! }).ToListAsync(ct);
        var finished = db.Invoice.Where(DocumentViews.Done).Where(i => i.XRechnungReady);
        var tried = waiting.Where(f => finished.Any(i => i.Id == f.InvoiceId));
        return new FilingOverview(
            await waiting.CountAsync(ct),
            [.. next.Select(n => Line(n.Filing, n.Doc, n.OthersBusy, n.HasFile))],
            [.. filed.Select(f => new FilingLine(NameOf(f.Doc), Fmt.Moment(f.FiledDate) + (f.Number > 1 ? ", geändert" : ""), $"/Invoices/Details?id={f.Doc.Id}"))],
            await tried.AnyAsync(f => f.NextTryDate == null, ct) ? null : await tried.MinAsync(f => f.NextTryDate, ct));
    }

    /// <summary>How many documents of a mailbox do not lie in the folder yet: they never get there when it is taken away.</summary>
    public Task<int> WaitingAsync(long sourceId, CancellationToken ct = default) => MailFilings.Waiting(db).CountAsync(f => f.IntakeSourceId == sourceId, ct);

    private static FilingLine Line(MailFiling filing, InvoiceDocument doc, bool othersBusy, bool hasFile)
    {
        string page = $"/Invoices/Details?id={doc.Id}", missing = $"/Invoices/XRechnung?id={doc.Id}", outputs = $"/Invoices/Files?id={doc.Id}";
        var review = DocumentViews.IsInReview(doc);
        var (text, url) = doc switch
        {
            { ProcessingStatus: ProcessingStatus.Failed } => ("Nicht lesbar.", page),
            { ProcessingStatus: ProcessingStatus.Queued or ProcessingStatus.Processing } => ("Wird gelesen.", page),
            _ when DocumentViews.IsOpenDouble(doc) => ("Datei gibt es schon: bestätigen oder löschen.", page),
            _ when review && doc.ErrorCount > 0 => ("Fehler beheben.", page),
            _ when review => ("Werte prüfen und bestätigen.", page),
            { XRechnungReady: false } when doc.Method is null or nameof(ExtractionMethod.None) || doc is { InvoiceNumber: null, GrossTotal: null, SellerName: null } => ("Nichts gelesen: ergänzen oder löschen.", page),
            { XRechnungReady: false } => ("Für die XRechnung fehlen noch Angaben.", missing),
            _ when filing.Attempts > 0 => ($"{filing.Message} Nächster Versuch um {Fmt.Time(filing.NextTryDate)} Uhr.", page),
            _ when filing.Message is not null && !hasFile => ("Die XRechnung wäre nicht vollständig: selbst erstellen.", outputs),
            _ when othersBusy => ("Wartet auf die anderen Anhänge der E-Mail.", page),
            _ => ("Kommt gleich.", page),
        };
        return new FilingLine(NameOf(doc), filing.FiledDate is { } before ? $"{text} Im Ordner liegt noch die vom {Fmt.Date(before)}." : text, url);
    }

    private static string NameOf(InvoiceDocument doc) => doc.InvoiceNumber is null ? doc.FileName : string.Join(" · ", new[] { doc.InvoiceNumber, doc.SellerName }.Where(t => !string.IsNullOrWhiteSpace(t)));
}
