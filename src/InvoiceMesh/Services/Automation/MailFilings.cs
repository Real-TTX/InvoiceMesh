using InvoiceMesh.Data;
using InvoiceMesh.Data.Entities;

namespace InvoiceMesh.Services.Automation;

/// <summary>
/// Which documents out of a mailbox still have to go back into it as an XRechnung. The conditions are defined once, here: the runs, the page of the mailbox, the start page, the list and the state
/// of the system ask the same.
/// </summary>
public static class MailFilings
{
    /// <summary>From this try on the state of the system says that a mailbox does not take an XRechnung.</summary>
    public const int WorthSaying = 3;

    /// <summary>
    /// Those whose XRechnung does not lie in the folder, or only an earlier one. A document that is deleted is not among them, nor one whose invoice goes there with another document of its mail,
    /// nor anything of a mailbox where filing is switched off.
    /// </summary>
    public static IQueryable<MailFiling> Waiting(ImDbContext db)
    {
        var files = GeneratedFiles.CurrentXRechnung(db);
        return db.MailFiling.Where(f => f.CoveredById == null && db.IntakeSource.Any(s => s.Id == f.IntakeSourceId && s.FileFolder != null) && db.Invoice.Any(i => i.Id == f.InvoiceId)
            && (f.GeneratedFileId == null || !files.Any(g => g.Id == f.GeneratedFileId)));
    }

    /// <summary>
    /// The documents that are done and still do not get there by themselves: an XRechnung needs more than the invoice says, or could not carry all of it. They stand in no other list of what is
    /// to do.
    /// </summary>
    public static IQueryable<InvoiceDocument> Incomplete(ImDbContext db)
    {
        var waiting = Waiting(db);
        var files = GeneratedFiles.CurrentXRechnung(db);
        return db.Invoice.Where(DocumentViews.Done)
            .Where(i => waiting.Any(f => f.InvoiceId == i.Id && (!i.XRechnungReady || (f.Message != null && f.Attempts == 0 && !files.Any(g => g.InvoiceId == i.Id)))));
    }
}
