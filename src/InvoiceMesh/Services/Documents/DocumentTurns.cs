namespace InvoiceMesh.Services.Documents;

/// <summary>
/// One change of a document at a time: a correction, a new run and a new normalization each write the next revision, and two at once (two people, a double tap on "Speichern", the
/// worker beside a person) would give it the same number. Everybody waits for the one before and then goes on with what that one wrote. InvoiceMesh is one process, so a lock in
/// memory is enough; a turn must not be taken again inside a turn.
/// </summary>
public static class DocumentTurns
{
    private static readonly SemaphoreSlim[] Gates = [.. Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1))];

    public static async Task<IDisposable> TakeAsync(long documentId, CancellationToken ct = default)
    {
        var gate = Gates[(int)(documentId % Gates.Length)];
        await gate.WaitAsync(ct);
        return new Turn(gate);
    }

    private sealed class Turn(SemaphoreSlim gate) : IDisposable
    {
        private SemaphoreSlim? _gate = gate;

        public void Dispose() => Interlocked.Exchange(ref _gate, null)?.Release();
    }
}
