namespace InvoiceMesh.Services.Processing;

/// <summary>
/// The languages of the text recognition with their names. Which ones there are says Tesseract itself; where it is not installed (a PC of a developer) the six of
/// the image are offered, so that the setting can be read and changed anyway.
/// </summary>
public static class OcrLanguages
{
    private static readonly Dictionary<string, string> Names = new(StringComparer.Ordinal)
    {
        ["deu"] = "Deutsch", ["eng"] = "Englisch", ["fra"] = "Französisch", ["ita"] = "Italienisch", ["nld"] = "Niederländisch", ["spa"] = "Spanisch",
        ["ces"] = "Tschechisch", ["dan"] = "Dänisch", ["fin"] = "Finnisch", ["hrv"] = "Kroatisch", ["hun"] = "Ungarisch", ["nor"] = "Norwegisch", ["pol"] = "Polnisch",
        ["por"] = "Portugiesisch", ["ron"] = "Rumänisch", ["slk"] = "Slowakisch", ["slv"] = "Slowenisch", ["swe"] = "Schwedisch", ["tur"] = "Türkisch",
    };

    private static readonly string[] InTheImage = ["deu", "eng", "fra", "ita", "nld", "spa"];

    private static readonly Lazy<IReadOnlyList<string>> Found = new(() =>
        ExternalProgram.RunAsync("tesseract", ["--list-langs"], null, TimeSpan.FromSeconds(10)).GetAwaiter().GetResult() is { ExitCode: 0 } r ? Read(r.Output) : []);

    /// <summary>The codes that can be chosen, by name.</summary>
    public static IReadOnlyList<string> Available => Found.Value.Count > 0 ? Found.Value : InTheImage;

    /// <summary>"Deutsch" for "deu"; a code without a name stays as it is.</summary>
    public static string NameOf(string code) => Names.GetValueOrDefault(code, code);

    /// <summary>The languages in the answer of <c>tesseract --list-langs</c>: the first line is a heading, "osd" and "equ" are no languages.</summary>
    public static IReadOnlyList<string> Read(string output)
        => [.. output.Split('\n').Skip(1).Select(l => l.Trim()).Where(l => l.Length > 0 && l is not ("osd" or "equ") && !l.Contains('/')).OrderBy(NameOf, StringComparer.Create(Fmt.Culture, ignoreCase: true))];

    /// <summary>The codes of the setting ("deu+eng") as a list.</summary>
    public static IReadOnlyList<string> Split(string setting) => setting.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
