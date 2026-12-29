namespace Imara.Copies;

/// <summary>One changed place: tokens <c>[OldStart, OldEnd)</c> of the old version became <c>[NewStart, NewEnd)</c> of the new one.</summary>
internal readonly record struct Edit(int OldStart, int OldEnd, int NewStart, int NewEnd);

/// <summary>The smallest set of edits between two token lists (Myers' algorithm).</summary>
internal static class TokenDiff
{
    /// <summary>Beyond this many changed tokens it is a rewrite, and what "the same place" is becomes a guess.</summary>
    private const int MostChanges = 1500;

    /// <param name="gap">Edits with fewer unchanged tokens than this between them count as one.</param>
    /// <returns>Null when too much has changed.</returns>
    public static List<Edit>? Compare(ReadOnlySpan<Token> old, ReadOnlySpan<Token> now, int gap = 3)
    {
        var start = 0;
        while (start < old.Length && start < now.Length && old[start].Text == now[start].Text)
        {
            start++;
        }

        var end = 0;
        while (end < old.Length - start && end < now.Length - start && old[^(end + 1)].Text == now[^(end + 1)].Text)
        {
            end++;
        }

        var a = old[start..^end];
        var b = now[start..^end];
        var most = Math.Min(MostChanges, a.Length + b.Length);
        var reach = new int[(2 * most) + 3];
        var steps = new List<int[]>();
        for (var d = 0; d <= most; d++)
        {
            for (var k = -d; k <= d; k += 2)
            {
                var x = k == -d || (k != d && reach[most + k] < reach[most + k + 2]) ? reach[most + k + 2] : reach[most + k] + 1;
                while (x < a.Length && x - k < b.Length && x - k >= 0 && a[x].Text == b[x - k].Text)
                {
                    x++;
                }

                reach[most + k + 1] = x;
                if (x >= a.Length && x - k >= b.Length)
                {
                    return Trace(steps, d, k, most, x, start, gap);
                }
            }

            steps.Add(reach[(most - d)..(most + d + 3)]);
        }

        return null;
    }

    private static List<Edit> Trace(List<int[]> steps, int d, int k, int most, int x, int offset, int gap)
    {
        var edits = new List<Edit>();
        for (; d > 0; d--)
        {
            // steps[d - 1] holds reach for diagonals -(d-1)..(d-1), diagonal j at index j + d.
            var before = steps[d - 1];
            int At(int j) => before[j + d];
            var down = k == -d || (k != d && At(k - 1) < At(k + 1));
            var previous = down ? k + 1 : k - 1;
            var from = At(previous);
            var (oldAt, newAt) = (from + offset, from - previous + offset);
            edits.Add(down ? new Edit(oldAt, oldAt, newAt, newAt + 1) : new Edit(oldAt, oldAt + 1, newAt, newAt));
            (k, x) = (previous, from);
        }

        edits.Reverse();
        var merged = new List<Edit>();
        foreach (var edit in edits)
        {
            if (merged.Count > 0 && edit.OldStart - merged[^1].OldEnd < gap)
            {
                merged[^1] = merged[^1] with { OldEnd = edit.OldEnd, NewEnd = edit.NewEnd };
            }
            else
            {
                merged.Add(edit);
            }
        }

        return merged;
    }
}
