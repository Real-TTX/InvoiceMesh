using System.Collections.Concurrent;
using System.Threading.Channels;
using InvoiceMesh.Core.Formats;

namespace InvoiceMesh.Services.Processing;

/// <summary>
/// The two queues a document can wait in. XML and the text of a PDF take a moment; a scan takes seconds for every page. In one queue an XML invoice would wait behind a folder of scans.
/// </summary>
public enum ProcessingLane
{
    /// <summary>What is read at once. A PDF starts here, and moves over when its pages turn out to be pictures.</summary>
    Quick,

    /// <summary>What takes long: the text recognition, and very large XML files.</summary>
    Scans,
}

/// <summary>The documents waiting for their processing. An upload returns at once; the worker reads the files of each lane one after the other.</summary>
public sealed class ProcessingQueue
{
    private static readonly UnboundedChannelOptions OneReader = new() { SingleReader = true };

    private readonly Channel<long>[] _lanes = [Channel.CreateUnbounded<long>(OneReader), Channel.CreateUnbounded<long>(OneReader)];

    private readonly ConcurrentDictionary<long, bool> _known = new();

    /// <summary>An XML above this has thousands of lines: the official rules take their time for it.</summary>
    private const int LargeXml = 1024 * 1024;

    /// <summary>The lane a file starts in.</summary>
    public static ProcessingLane LaneOf(string fileKind, long sizeBytes)
        => fileKind == nameof(FileKind.Image) || (fileKind == nameof(FileKind.Xml) && sizeBytes > LargeXml) ? ProcessingLane.Scans : ProcessingLane.Quick;

    public void Enqueue(long invoiceId, ProcessingLane lane = ProcessingLane.Quick)
    {
        _known[invoiceId] = true;
        _lanes[(int)lane].Writer.TryWrite(invoiceId);
    }

    public IAsyncEnumerable<long> ReadAllAsync(ProcessingLane lane, CancellationToken ct) => _lanes[(int)lane].Reader.ReadAllAsync(ct);

    /// <summary>Whether a document waits here or is being processed right now; one that is neither was lost on the way.</summary>
    public bool IsKnown(long invoiceId) => _known.ContainsKey(invoiceId);

    /// <summary>The processing of the document ended, whatever came of it.</summary>
    public void Done(long invoiceId) => _known.TryRemove(invoiceId, out _);
}
