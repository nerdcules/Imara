namespace Imara.Copies;

/// <summary>Functions that are the same or nearly so. <see cref="Repeated"/>: commits that had to edit more than one of them.</summary>
internal sealed record CopyGroup(IReadOnlyList<Function> Functions, int Repeated)
{
    public int ExtraLines => (Functions.Count - 1) * Functions.Min(f => f.LastLine - f.Line + 1);
}

internal static class CopyGroups
{
    /// <summary>Copies differ in little more than strings; below this they start to be different functions of one shape.</summary>
    private const double NearlyTheSame = 0.9;

    private const int Shortest = 60;

    /// <param name="edits">For each function, the commits that changed it.</param>
    public static IReadOnlyList<CopyGroup> Find(IEnumerable<CopyPair> pairs, IReadOnlyDictionary<Function, HashSet<string>> edits)
    {
        var parent = new Dictionary<Function, Function>();
        Function Root(Function f) => parent.TryGetValue(f, out var p) && p != f ? parent[f] = Root(p) : f;
        foreach (var pair in pairs.Where(p => p.Shared >= NearlyTheSame && Math.Min(p.A.Length, p.B.Length) >= Shortest))
        {
            parent.TryAdd(pair.A, pair.A);
            parent.TryAdd(pair.B, pair.B);
            parent[Root(pair.B)] = Root(pair.A);
        }

        var groups = parent.Keys.ToList().GroupBy(Root).Select(g => g.OrderBy(f => f.File.Path, StringComparer.Ordinal).ThenBy(f => f.Line).ToList())
            .Select(g => g.Where(f => !g.Any(o => o != f && Contains(o, f))).ToList()).Where(g => g.Count > 1).ToList();

        // Whatever is copied inside copied functions is part of that copy, not another finding.
        var inGroups = groups.SelectMany(g => g).ToLookup(f => f.File.Path);
        return [.. groups.Where(g => !g.All(f => inGroups[f.File.Path].Any(o => o != f && Contains(o, f))))
            .Select(g => new CopyGroup(g, g.SelectMany(f => edits.GetValueOrDefault(f) ?? []).GroupBy(c => c).Count(c => c.Count() > 1)))
            .OrderByDescending(g => g.Repeated).ThenByDescending(g => g.ExtraLines)];
    }

    private static bool Contains(Function outer, Function inner) => outer.File == inner.File && outer.Start <= inner.Start && outer.End >= inner.End;
}
