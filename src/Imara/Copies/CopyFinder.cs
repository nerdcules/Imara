using System.Runtime.InteropServices;

namespace Imara.Copies;

/// <summary>Two functions that share most of their code. <see cref="Shared"/> is 1 when they are the same apart from layout, comments and strings.</summary>
internal sealed record CopyPair(Function A, Function B, double Shared);

/// <summary>Finds functions that share most of their code, by the short runs of tokens they have in common.</summary>
internal static class CopyFinder
{
    private const int RunLength = 4;

    /// <summary>A run in more functions than this is an idiom of the codebase and says nothing about copying.</summary>
    private const int Common = 60;

    public static List<CopyPair> Find(IEnumerable<Function> functions, int shortest = 40, double least = 0.5)
    {
        var all = functions.Where(f => f.Length >= shortest).ToList();
        var runs = all.AsParallel().AsOrdered().Select(Runs).ToList();
        var where = new Dictionary<ulong, List<int>>();
        for (var i = 0; i < all.Count; i++)
        {
            foreach (var run in runs[i].Keys)
            {
                (CollectionsMarshal.GetValueRefOrAddDefault(where, run, out _) ??= []).Add(i);
            }
        }

        return [.. Enumerable.Range(0, all.Count).AsParallel().AsOrdered().SelectMany(i =>
        {
            var seen = new Dictionary<int, int>();
            foreach (var run in runs[i].Keys)
            {
                var places = where[run];
                if (places.Count <= Common)
                {
                    foreach (var j in places.Where(j => j > i))
                    {
                        CollectionsMarshal.GetValueRefOrAddDefault(seen, j, out _)++;
                    }
                }
            }

            return seen.Where(s => s.Value >= 4 && !Overlap(all[i], all[s.Key]))
                .Select(s => new CopyPair(all[i], all[s.Key], Similarity(runs[i], runs[s.Key]))).Where(p => p.Shared >= least);
        })];
    }

    private static bool Overlap(Function a, Function b) => a.File == b.File && a.Start < b.End && b.Start < a.End;

    private static Dictionary<ulong, int> Runs(Function function)
    {
        var tokens = function.Tokens;
        var runs = new Dictionary<ulong, int>();
        for (var i = 0; i + RunLength <= tokens.Length; i++)
        {
            var hash = 14695981039346656037UL;
            foreach (var token in tokens.Slice(i, RunLength))
            {
                hash = (hash ^ (uint)(token.Kind == TokenKind.Code ? token.Text : "\"").GetHashCode(StringComparison.Ordinal)) * 1099511628211UL;
            }

            CollectionsMarshal.GetValueRefOrAddDefault(runs, hash, out _)++;
        }

        return runs;
    }

    private static double Similarity(Dictionary<ulong, int> a, Dictionary<ulong, int> b)
    {
        var both = a.Sum(run => Math.Min(run.Value, b.GetValueOrDefault(run.Key)));
        return (double)both / (a.Values.Sum() + b.Values.Sum() - both);
    }
}
