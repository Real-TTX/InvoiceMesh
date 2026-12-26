namespace InvoiceMesh.Storage;

/// <summary>A problem with the storage, with a message that says what to do (shown on the page).</summary>
public class StorageException(string message, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>There is no space left where the file was to go.</summary>
    public bool IsFull { get; init; }
}

/// <summary>
/// The storage of InvoiceMesh itself takes no file: it is full, away, or may not be written to. That is a fault of the installation and never one of the file that was to be stored:
/// the same file is taken when the storage works again.
/// </summary>
public sealed class StorageFaultException : StorageException
{
    private StorageFaultException(string message, Exception inner)
        : base(message, inner)
    {
    }

    // The error codes of a full disk: ENOSPC and EDQUOT on Linux, ERROR_DISK_FULL and ERROR_HANDLE_DISK_FULL on Windows.
    private static readonly int[] Full = OperatingSystem.IsWindows() ? [112, 39] : [28, 122];

    /// <summary>What went wrong while a file was stored, in one sentence without paths and names of servers: people read it who cannot do anything about them.</summary>
    public static StorageFaultException Of(Exception ex) => new(
        ex switch
        {
            Configuration.SecretException => ex.Message,
            StorageException { IsFull: true } => "Der Speicher von InvoiceMesh ist voll.",
            IOException io when Full.Contains(io.HResult & 0xFFFF) => "Der Speicher von InvoiceMesh ist voll.",
            UnauthorizedAccessException => "InvoiceMesh darf in seinem Speicher nicht schreiben.",
            _ => "Der Speicher von InvoiceMesh ist nicht erreichbar.",
        },
        ex);
}
