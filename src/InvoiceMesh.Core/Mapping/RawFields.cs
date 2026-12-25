using InvoiceMesh.Core.Extraction;

namespace InvoiceMesh.Core.Mapping;

/// <summary>
/// The raw fields of a document, found by a path. A step of the path without an index stands for the first element of that name that has the value; with an index it stands for that
/// element only: what is not there gives nothing, never the value of a neighbour.
/// </summary>
internal sealed class RawFields(IReadOnlyList<SourceField> fields)
{
    private readonly Dictionary<string, List<string>> _elements = new(StringComparer.Ordinal);
    private Dictionary<string, SourceField>? _byPath;
    private Dictionary<string, List<SourceField>>? _byPattern;

    public IReadOnlyList<SourceField> All => fields;

    public string? Value(string path)
    {
        if (_byPath is null || _byPattern is null)
        {
            _byPath = new Dictionary<string, SourceField>(StringComparer.Ordinal);
            _byPattern = new Dictionary<string, List<SourceField>>(StringComparer.Ordinal);
            foreach (var field in fields)
            {
                _byPath.TryAdd(field.Path, field);
                if (!_byPattern.TryGetValue(field.Pattern, out var same))
                {
                    _byPattern[field.Pattern] = same = [];
                }

                same.Add(field);
            }
        }

        if (_byPath.TryGetValue(path, out var exact))
        {
            return exact.Value;
        }

        return _byPattern.TryGetValue(SourceField.StripIndexes(path), out var candidates) ? candidates.FirstOrDefault(f => Stands(path, f.Path))?.Value : null;
    }

    /// <summary>The paths of the elements a path stands for, in the order of the document.</summary>
    public IEnumerable<string> Elements(string path)
    {
        var pattern = SourceField.StripIndexes(path);
        if (!_elements.TryGetValue(pattern, out var all))
        {
            var depth = Steps(pattern).Length;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            _elements[pattern] = all = [];
            foreach (var field in fields.Where(f => f.Pattern.StartsWith(pattern, StringComparison.Ordinal) && (f.Pattern.Length == pattern.Length || f.Pattern[pattern.Length] == '/')))
            {
                var element = "/" + string.Join("/", Steps(field.Path).Take(depth));
                if (seen.Add(element))
                {
                    all.Add(element);
                }
            }
        }

        return all.Where(e => Stands(path, e));
    }

    private static string[] Steps(string path) => path.Split('/', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Whether a path a rule names stands for an actual one: the same steps, and where the rule names an index, the same index (a single element is the first).</summary>
    private static bool Stands(string path, string actual)
    {
        if (!path.Contains('[', StringComparison.Ordinal))
        {
            return true; // the caller compared the names already
        }

        var (wanted, found) = (Steps(path), Steps(actual));
        return wanted.Length == found.Length && wanted.Zip(found).All(p => IndexOf(p.First) is not { } index || index == (IndexOf(p.Second) ?? "1"));
    }

    private static string? IndexOf(string step)
    {
        var open = step.IndexOf('[', StringComparison.Ordinal);
        return open < 0 ? null : step[(open + 1)..].TrimEnd(']').Trim();
    }
}
