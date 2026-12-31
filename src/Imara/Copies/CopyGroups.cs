namespace Imara.Copies;

/// <summary>Functions that are the same or nearly so. <see cref="Repeated"/>: commits that had to edit more than one of them.
/// <see cref="Alike"/>: how much code the two least similar ones share, 1 only when nothing differs but the functions' own names, who may call them, layout, comments, strings and numbers.</summary>
internal sealed record CopyGroup(IReadOnlyList<Function> Functions, int Repeated, double Alike)
{
    public string Advice => Copies.Advice.For(Functions, Repeated, Alike >= 1);

    public int ExtraLines => (Functions.Count - 1) * Functions.Min(f => f.LastLine - f.Line + 1);
}

internal static class CopyGroups
{
    /// <summary>Copies differ in little more than strings; below this they start to be different functions of one shape.</summary>
    private const double NearlyTheSame = 0.9;

    private const int Shortest = 60;

    /// <param name="edits">For each function, the commits that changed it.</param>
    public static IReadOnlyList<CopyGroup> Find(IReadOnlyCollection<CopyPair> pairs, IReadOnlyDictionary<Function, HashSet<string>> edits)
    {
        var parent = new Dictionary<Function, Function>();
        Function Root(Function f) => parent.TryGetValue(f, out var p) && p != f ? parent[f] = Root(p) : f;
        foreach (var pair in pairs.Where(p => p.Shared >= NearlyTheSame && Math.Min(p.A.Length, p.B.Length) >= Shortest))
        {
            parent.TryAdd(pair.A, pair.A);
            parent.TryAdd(pair.B, pair.B);
            parent[Root(pair.B)] = Root(pair.A);
        }

        var groups = parent.Keys.ToList().GroupBy(Root).Select(g => g.OrderBy(f => f.File.Repository).ThenBy(f => f.File.Path, StringComparer.Ordinal).ThenBy(f => f.Line).ToList())
            .Select(g => g.Where(f => !g.Any(o => o != f && Contains(o, f))).ToList()).Where(g => g.Count > 1).ToList();

        // Whatever is copied inside copied functions is part of that copy, not another finding.
        var inGroups = groups.SelectMany(g => g).ToLookup(f => f.File);
        return [.. groups.Where(g => !g.All(f => inGroups[f.File].Any(o => o != f && Contains(o, f))))
            .Select(g => new CopyGroup(g, g.SelectMany(f => edits.GetValueOrDefault(f) ?? []).GroupBy(c => c).Count(c => c.Count() > 1), Alike(g)))
            .OrderByDescending(g => g.Repeated).ThenByDescending(g => g.ExtraLines)];

        double Alike(List<Function> group)
        {
            if (group.Skip(1).All(f => IsSame(group[0], f)))
            {
                return 1;
            }

            var members = group.ToHashSet();
            return Math.Min(0.99, pairs.Where(p => members.Contains(p.A) && members.Contains(p.B)).Min(p => p.Shared));
        }
    }

    private static bool IsSame(Function a, Function b)
    {
        var left = Advice.WithoutAccess(a);
        var right = Advice.WithoutAccess(b);
        var (leftName, rightName) = (Advice.OwnName(a), Advice.OwnName(b));
        if (left.Length != right.Length)
        {
            return false;
        }

        for (var i = 0; i < left.Length; i++)
        {
            var isCode = left[i].Kind == TokenKind.Code;
            if (isCode != (right[i].Kind == TokenKind.Code)
                || (isCode && left[i].Text != right[i].Text && !(left[i].Text == leftName && right[i].Text == rightName)))
            {
                return false;
            }
        }

        return true;
    }

    private static bool Contains(Function outer, Function inner) => outer.File == inner.File && outer.Start <= inner.Start && outer.End >= inner.End;
}
