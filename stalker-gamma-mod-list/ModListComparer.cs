namespace Stalker.Gamma.ModList;

/// <param name="Differences">Lines that install something else</param>
/// <param name="Addresses">
/// Lines that only have another address for the addon's page, which the CLI just shows
/// </param>
public sealed record ModListComparison(List<string> Differences, List<string> Addresses);

public static class ModListComparer
{
    private const int AddressColumn = 4;

    /// <summary>Compares lines like the CLI reads them, without the spaces around the columns</summary>
    /// <param name="lines">The whole list, or some of its lines in the same order</param>
    /// <param name="other">The whole list to compare with</param>
    /// <param name="onlyIds">The download ids the lines are of, null for the whole list</param>
    public static ModListComparison Compare(
        List<string> lines,
        string other,
        IReadOnlySet<string>? onlyIds = null
    )
    {
        var theirs = other
            .TrimEnd('\r', '\n')
            .Split('\n')
            .Where(l =>
                onlyIds is null || (ModListBuilder.DownloadId(l) is { } id && onlyIds.Contains(id))
            )
            .Select(Columns)
            .ToList();
        var ours = lines.Select(Columns).ToList();
        var comparison = new ModListComparison([], []);
        for (var i = 0; i < Math.Max(ours.Count, theirs.Count); i++)
        {
            var (our, their) = (
                ours.ElementAtOrDefault(i) ?? [],
                theirs.ElementAtOrDefault(i) ?? []
            );
            if (our.SequenceEqual(their))
            {
                continue;
            }
            (
                WithoutAddress(our).SequenceEqual(WithoutAddress(their))
                    ? comparison.Addresses
                    : comparison.Differences
            ).Add($"  ours:   {string.Join('\t', our)}\n  theirs: {string.Join('\t', their)}");
        }
        return comparison;
    }

    private static string[] Columns(string line) => [.. line.Split('\t').Select(c => c.Trim())];

    private static IEnumerable<string> WithoutAddress(string[] columns) =>
        columns.Where((_, i) => i != AddressColumn);
}
