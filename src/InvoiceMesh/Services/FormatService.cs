using InvoiceMesh.Configuration;
using InvoiceMesh.Core.Formats;
using InvoiceMesh.Data;
using Microsoft.EntityFrameworkCore;

namespace InvoiceMesh.Services;

/// <summary>A standard for invoices with everything that is known of it: one line for a person, however many identifiers belong to it.</summary>
/// <param name="CustomIndex">The place in the list of the administrator; null for a built-in one.</param>
public sealed record KnownStandard(string Name, IReadOnlyList<string> Profiles, IReadOnlyList<string> Versions, RuleSets Rules, int Documents, int? CustomIndex);

/// <summary>
/// The standards InvoiceMesh recognises: the built-in ones, and the ones the administrator added (national formats, new versions), which are configuration
/// (<c>app.json</c>) and win over the built-in ones.
/// </summary>
public sealed class FormatService(ConfigStore config, ImDbContext db)
{
    public IReadOnlyList<CustomSpecification> Custom => config.Current.Formats.Custom;

    /// <summary>The own entries first, then every built-in standard once.</summary>
    public async Task<IReadOnlyList<KnownStandard>> ListAsync(CancellationToken ct = default)
    {
        var counts = await db.Invoice.Where(i => i.Standard != null).GroupBy(i => i.Standard!).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        return
        [
            .. Custom.Select((c, index) => new KnownStandard(c.Standard, [c.Profile], [c.Version], c.ToSpecification().Rules, counts.GetValueOrDefault(c.Standard), index)),
            .. Group(SpecificationRegistry.BuiltIn, counts),
        ];
    }

    /// <summary>One line per standard: the profiles and the versions in the order of the table, each once.</summary>
    public static IEnumerable<KnownStandard> Group(IEnumerable<Specification> specifications, IReadOnlyDictionary<string, int> counts)
        => specifications.GroupBy(s => s.Standard).Select(g => new KnownStandard(g.Key,
            [.. g.Select(s => s.Profile).Distinct()], [.. g.Select(s => s.Version).Distinct()],
            g.Aggregate(RuleSets.None, (rules, s) => rules | s.Rules), counts.GetValueOrDefault(g.Key), null));

    public CustomSpecification? Get(int index) => index >= 0 && index < Custom.Count ? Custom[index] : null;

    /// <summary>Saves an entry of the administrator: in its place, or at the end when it is new.</summary>
    public void Save(int? index, CustomSpecification entry) => config.Update(c =>
    {
        if (index is { } i && i >= 0 && i < c.Formats.Custom.Count)
        {
            c.Formats.Custom[i] = entry;
        }
        else
        {
            c.Formats.Custom.Add(entry);
        }
    });

    public void Delete(int index) => config.Update(c =>
    {
        if (index >= 0 && index < c.Formats.Custom.Count)
        {
            c.Formats.Custom.RemoveAt(index);
        }
    });

    /// <summary>The rules in words: "EN 16931, XRechnung".</summary>
    public static string RulesText(RuleSets rules) => rules == RuleSets.None ? "Allgemeine Prüfung"
        : string.Join(", ", new[] { (RuleSets.En16931, "EN 16931"), (RuleSets.XRechnung, "XRechnung"), (RuleSets.Peppol, "Peppol") }.Where(r => rules.HasFlag(r.Item1)).Select(r => r.Item2));
}
