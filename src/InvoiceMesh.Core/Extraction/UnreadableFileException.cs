namespace InvoiceMesh.Core.Extraction;

/// <summary>
/// A file cannot be read, for a reason a person can do something about: the message says it in German. What the library or the program said about it goes into <see cref="Detail"/>,
/// for the history of the document and nowhere else.
/// </summary>
public sealed class UnreadableFileException(string message, string? detail = null, bool isDamaged = false) : Exception(message)
{
    public string? Detail { get; } = detail;

    /// <summary>The structure of the file is broken, but its pages may still be drawn: worth a try with the text recognition. (A password, a size or a time limit is not.)</summary>
    public bool IsDamaged { get; } = isDamaged;
}
