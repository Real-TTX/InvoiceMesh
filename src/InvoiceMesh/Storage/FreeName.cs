namespace InvoiceMesh.Storage;

/// <summary>The names a new file may take when an existing one must stay: its own first, then "export-2.csv", "export-3.csv" and so on.</summary>
public static class FreeName
{
    private const int Most = 1000;

    public static IEnumerable<string> Of(string name)
    {
        yield return name;
        var stem = Path.GetFileNameWithoutExtension(name);
        var extension = Path.GetExtension(name);
        for (var i = 2; i <= Most; i++)
        {
            yield return FormattableString.Invariant($"{stem}-{i}{extension}");
        }
    }
}
