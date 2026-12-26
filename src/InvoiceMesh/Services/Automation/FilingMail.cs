using System.Globalization;
using System.Text;
using InvoiceMesh.Core.Validation;
using InvoiceMesh.Core.Xml;
using InvoiceMesh.Data.Entities;
using MailKit;
using MimeKit;

namespace InvoiceMesh.Services.Automation;

/// <summary>What the mail says that brings a finished XRechnung back into the mailbox.</summary>
/// <param name="Filing">The mail the invoice came with, and what lies in the folder already.</param>
/// <param name="Mailbox">The account of the mailbox.</param>
/// <param name="Earlier">When a mail about another document with this number was put into the folder; null when none was.</param>
/// <param name="Url">The document in InvoiceMesh; null when nobody said under which address that is reached.</param>
public sealed record FiledInvoice(FinishedInvoice Finished, MailFiling Filing, string? Mailbox, DateTime? Earlier, string? Url);

/// <summary>
/// The mail that brings a finished XRechnung back into the mailbox. Whoever books the invoices sees only this mail: it says which invoice it is, from whom, and what to look at. Its Message-Id
/// names the file, so that InvoiceMesh recognises its own mails: it never puts the same one there twice, and never takes one in.
/// </summary>
/// <remarks>
/// An answer goes to the mailbox and never to the sender of the invoice, whose address nobody has checked. The mail does not refer to the original one either: mail programs would fold the
/// invoices of one mail into a single row, and whoever goes through the folder would miss the others.
/// </remarks>
public static class FilingMail
{
    private const string IdStart = "invoicemesh.";

    private const string IdDomain = "invoicemesh.local";

    /// <summary>The Message-Id of the mail with this XRechnung. The number tells apart a value that was changed and changed back.</summary>
    public static string IdOf(int number, string hash) => FormattableString.Invariant($"{IdStart}{number}.{hash[..32]}@{IdDomain}");

    /// <summary>Whether the mail with this Message-Id has this XRechnung, whatever its number.</summary>
    public static bool IsOf(string messageId, string hash) => messageId.Contains($".{hash[..32]}@", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether InvoiceMesh wrote the mail with this Message-Id.</summary>
    public static bool IsOwn(string? messageId)
        => messageId?.Trim().Trim('<', '>') is { } id && id.StartsWith(IdStart, StringComparison.OrdinalIgnoreCase) && id.EndsWith("@" + IdDomain, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether InvoiceMesh put this mail into this mailbox. One that somebody redirected here from another mailbox keeps the address it was put under: it brings an invoice like any other mail.
    /// </summary>
    public static bool IsOwn(Envelope? envelope, string? mailbox)
        => IsOwn(envelope?.MessageId) && (AddressOf(mailbox) is not { } own || !envelope!.To.Mailboxes.Any() || envelope.To.Mailboxes.Any(m => m.Address.Equals(own.Address, StringComparison.OrdinalIgnoreCase)));

    /// <summary>The address of a mailbox; null when its account is called otherwise.</summary>
    private static MailboxAddress? AddressOf(string? mailbox) => MailboxAddress.TryParse(mailbox, out var address) && address.Address.Contains('@', StringComparison.Ordinal) ? address : null;

    /// <param name="withReadable">False when the mailbox takes no mail of that size: then only the XRechnung goes there, and the text says so.</param>
    public static MimeMessage Of(FiledInvoice invoice, string messageId, DateTime now, bool withReadable = true)
    {
        var finished = invoice.Finished;
        var message = new MimeMessage
        {
            Subject = SubjectOf(finished.Document, invoice.Filing.FiledDate is not null),
            MessageId = messageId,
            Date = new DateTimeOffset(DateTime.SpecifyKind(now, DateTimeKind.Utc)),
        };
        message.From.Add(new MailboxAddress("InvoiceMesh", "invoicemesh@" + IdDomain));
        if (AddressOf(invoice.Mailbox) is { } own)
        {
            message.To.Add(new MailboxAddress("", own.Address));
            message.ReplyTo.Add(new MailboxAddress("", own.Address));
        }

        message.Headers.Add("Auto-Submitted", "auto-generated");
        var body = new BodyBuilder { TextBody = TextOf(invoice, withReadable) };
        foreach (var file in withReadable && finished.Readable is { } readable ? new[] { finished.XRechnung, readable } : [finished.XRechnung])
        {
            var type = ContentType.TryParse(file.ContentType, out var parsed) && !parsed.IsMimeType("text", "*") && !parsed.IsMimeType("message", "*") ? parsed : new ContentType("application", "octet-stream");
            if (body.Attachments.Add(NameOf(file), file.Bytes, type) is MimePart part)
            {
                part.ContentTransferEncoding = ContentEncoding.Base64; // byte for byte: the XML is what was checked
            }
        }

        message.Body = body.ToMessageBody();
        return message;
    }

    /// <summary>"Rechnung RE-2026-7 · Muster GmbH · 1.190,00 €", for a changed one with that word in front.</summary>
    public static string SubjectOf(InvoiceDocument doc, bool changed)
    {
        var type = InvoicePdf.TypeLabel(doc.TypeCode);
        if (type == "Rechnung" && doc.TypeCode is { } code && CodeLists.CreditNoteTypes.Contains(code))
        {
            type = "Gutschrift";
        }

        var amount = doc.GrossTotal is { } total ? Fmt.Money(total, doc.Currency ?? "") : null;
        var parts = new[] { $"{type} {OneLine(doc.InvoiceNumber, 80)}".Trim(), OneLine(doc.SellerName, 120), amount };
        return (changed ? "Geändert: " : "") + string.Join(" · ", parts.Where(p => !string.IsNullOrWhiteSpace(p)));
    }

    private static string TextOf(FiledInvoice invoice, bool withReadable)
    {
        var (finished, filing) = (invoice.Finished, invoice.Filing);
        var doc = finished.Document;
        var text = new StringBuilder();
        void Line(string line = "") => text.Append(line).Append('\n');
        void Row(string label, string? value)
        {
            if (OneLine(value, 300) is { Length: > 0 } shown)
            {
                Line($"{label}: {shown}");
            }
        }

        Line(filing.FiledDate is { } before ? $"Diese XRechnung ersetzt die E-Mail vom {Fmt.Moment(before)}." : "Die XRechnung ist fertig.");
        if (invoice.Earlier is { } since)
        {
            Line($"Eine Rechnung mit dieser Nummer kam hier schon am {Fmt.Date(since)} an.");
        }

        foreach (var note in finished.Notes)
        {
            Line(OneLine(note, 500));
        }

        Line();
        Row("Rechnungsnummer", doc.InvoiceNumber);
        Row("Rechnungsdatum", Fmt.Date(doc.InvoiceDate));
        Row("Fälligkeitsdatum", Fmt.Date(doc.DueDate));
        Row("Verkäufer", doc.SellerName);
        Row("Käufer", doc.BuyerName);
        Row("Betrag", doc.GrossTotal is { } total ? Fmt.Money(total, doc.Currency ?? "") : null);
        Line();
        Line($"Zum Buchen: {NameOf(finished.XRechnung)}");
        Line(finished.Readable is not { } shown ? "Eine Ansicht als PDF gibt es nicht. Du findest die Rechnung in InvoiceMesh."
            : withReadable ? $"Zum Ansehen: {NameOf(shown)}" : "Das Original ist zu groß für dieses Postfach. Du findest es in InvoiceMesh.");
        Line();
        Line($"Gekommen mit der E-Mail „{OneLine(filing.Subject, 200)}“ von {OneLine(filing.Sender, 200)}{(filing.SentDate is { } sent ? $" vom {Fmt.Moment(sent)}" : "")}.");
        if (invoice.Url is { } url)
        {
            Line($"In InvoiceMesh öffnen: {url}");
        }

        return text.ToString();
    }

    /// <summary>The name of a file as every computer can store it.</summary>
    private static string NameOf(FinishedFile file) => string.Concat(OneLine(file.Name, 200).Select(c => "<>:\"/\\|?*;".Contains(c, StringComparison.Ordinal) ? '_' : c));

    /// <summary>
    /// Text of an invoice or of a mail as a part of one line. It comes from strangers and stands in a mail of ours: nothing of it can look like a line of its own, turn the text around it or
    /// become a link.
    /// </summary>
    internal static string OneLine(string? text, int max)
    {
        var visible = string.Concat(XmlText.Clean(text ?? "").EnumerateRunes().Where(r => Rune.GetUnicodeCategory(r) != UnicodeCategory.Format).Select(r => r.ToString()));
        var clean = string.Join(' ', visible.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .Replace("://", ": //", StringComparison.Ordinal).Replace("www.", "www ", StringComparison.OrdinalIgnoreCase);
        return clean.Length > max ? clean[..(max - 1)].TrimEnd() + "…" : clean;
    }
}
