namespace Imara.Copies;

/// <summary>One changed place: the code before and after, and where it is in both copies now.</summary>
internal sealed record MissedEdit(int ChangedLine, int MissedLine, string Old, string New, bool Protects, bool Fits);

/// <summary>A commit changed one copy, and another copy still has the old code.</summary>
internal sealed record MissedChange(Commit Commit, Function Changed, Function Missed, double Shared, IReadOnlyList<MissedEdit> Edits)
{
    /// <summary>
    /// The change would make sense in the other copy as it stands, and it is a repair: it added a check, error handling
    /// or a wait. In functions of the same name, a commit that says it repairs something is enough.
    /// </summary>
    public bool IsLikely => (Shared >= 0.6 || SameName) && Edits.Any(e => e.Fits && (e.Protects || (SameName && Words.SaysFix(Commit.Subject))));

    private bool SameName => LastName(Changed.Name) == LastName(Missed.Name);

    /// <summary>The function's own name. One without a name, such as a callback, goes by the functions around it as well.</summary>
    private static string LastName(string name) => name.LastIndexOf('.') is var dot && (name.EndsWith("()", StringComparison.Ordinal) || name.EndsWith("function", StringComparison.Ordinal)) ? name : name[(dot + 1)..];

    private static string LastName(Function function) => function.Name[(function.Name.LastIndexOf('.') + 1)..];
}

/// <summary>
/// Replays the history of functions that have copies. When a commit replaced some code in one copy, and another copy
/// still has that code between the same neighbours, the commit missed it, or someone decided it should: the report
/// shows the evidence and leaves that to the reader.
/// </summary>
internal static class MissedChanges
{
    /// <summary>How many tokens on each side must match for a place in another copy to be the same place.</summary>
    private const int Neighbours = 5;

    /// <param name="repository">Whose history this is. The other copy may be in another one.</param>
    /// <returns>The missed changes, newest first, and for each function that has a copy the commits that changed it.</returns>
    public static (List<MissedChange> Missed, Dictionary<Function, HashSet<string>> Edits) Find(IReadOnlyList<CopyPair> pairs, GitHistory history, IReadOnlyList<FileChange>? only = null, int repository = 0)
    {
        var editedBy = new Dictionary<Function, HashSet<string>>();
        var copies = pairs.SelectMany(p => new[] { (Of: p.A, Copy: p.B, p.Shared), (Of: p.B, Copy: p.A, p.Shared) }).Where(p => p.Of.File.Repository == repository)
            .GroupBy(p => (p.Of.File.Path, p.Of.Name)).ToLookup(g => g.Key.Path);
        var versions = new Dictionary<string, SourceFile?>();
        var found = new List<(Commit Commit, Function Changed, Function Missed, double Shared, MissedEdit Edit)>();
        foreach (var change in only ?? history.Changes(copies.Select(c => c.Key).ToHashSet(StringComparer.Ordinal)))
        {
            if (!copies.Contains(change.Path) || Version(change.OldBlob, change.Path) is not { } before
                || (change.NewBlob is { } blob ? Version(blob, change.Path) : copies[change.Path].First().First().Of.File) is not { } after)
            {
                continue;
            }

            foreach (var group in copies[change.Path])
            {
                if (Same(before, group.Key.Name) is not { } old || Same(after, group.Key.Name) is not { } changed
                    || TokenDiff.Compare(old.Tokens, changed.Tokens) is not { Count: > 0 } edits)
                {
                    continue;
                }

                var function = group.First().Of;
                (editedBy.TryGetValue(function, out var commits) ? commits : editedBy[function] = []).Add(change.Commit.Id ?? "");
                foreach (var edit in edits)
                {
                    foreach (var (now, copy, shared) in group)
                    {
                        if (Missed(old.Tokens, changed.Tokens, edit, now.Tokens, copy.Tokens) is { } at)
                        {
                            found.Add((change.Commit, now, copy, shared, new MissedEdit(now.Tokens[at.Now].Line, copy.Tokens[at.Copy].Line,
                                Text(old.Tokens[edit.OldStart..edit.OldEnd]), Text(changed.Tokens[edit.NewStart..edit.NewEnd]),
                                Words.Guards(changed.Tokens[edit.NewStart..edit.NewEnd]) > Words.Guards(old.Tokens[edit.OldStart..edit.OldEnd]),
                                Words.Fits(changed.Tokens[edit.NewStart..edit.NewEnd], copy) && !Words.IsAlreadyIn(changed.Tokens[edit.NewStart..edit.NewEnd], Words.Outermost(copy)))));
                        }
                    }
                }
            }
        }

        // A change inside a nested function is seen again in every function around it. Keep the innermost, then put
        // together what one commit missed between the same two functions.
        return ([.. found.GroupBy(f => (f.Commit.Id, f.Changed.File.Path, f.Edit.ChangedLine, Other: f.Missed.File, f.Edit.MissedLine, f.Edit.New))
            .Select(g => g.MinBy(f => f.Changed.Length + f.Missed.Length))
            .GroupBy(f => (f.Commit.Id, f.Changed.File.Path, f.Edit.ChangedLine, f.Edit.New))
            .SelectMany(g => g.Where(f => f.Changed == g.MinBy(o => o.Changed.Length).Changed))
            .GroupBy(f => (f.Commit, f.Changed, f.Missed))
            .Select(g => new MissedChange(g.Key.Commit, g.Key.Changed, g.Key.Missed, g.First().Shared, [.. g.Select(f => f.Edit).OrderBy(e => e.ChangedLine)]))], editedBy);

        SourceFile? Version(string blob, string path)
        {
            if (!versions.TryGetValue(blob, out var file))
            {
                versions[blob] = file = history.Read(blob) is { } text ? SourceFile.Parse(path, text) : null;
            }

            return file;
        }
    }

    private static Function? Same(SourceFile file, string name) => file.Functions.Where(f => f.Name == name).Take(2).ToList() is [var only] ? only : null;

    private static (int Now, int Copy)? Missed(ReadOnlySpan<Token> old, ReadOnlySpan<Token> changed, Edit edit, ReadOnlySpan<Token> now, ReadOnlySpan<Token> copy)
    {
        if (!Words.ChangesBehaviour(old[edit.OldStart..edit.OldEnd], changed[edit.NewStart..edit.NewEnd]))
        {
            return null;
        }

        var before = Math.Min(Neighbours, edit.OldStart);
        var after = Math.Min(Neighbours, old.Length - edit.OldEnd);
        var was = old[(edit.OldStart - before)..(edit.OldEnd + after)];
        var became = changed[Math.Max(0, edit.NewStart - before)..Math.Min(edit.NewEnd + after, changed.Length)];
        var (inCopy, inNow) = (IndexOf(copy, was), IndexOf(now, became));
        return inCopy >= 0 && inNow >= 0 && IndexOf(now, was) < 0 && IndexOf(copy, became) < 0 ? (inNow + Math.Min(before, edit.NewStart), inCopy + before) : null;
    }

    private static int IndexOf(ReadOnlySpan<Token> tokens, ReadOnlySpan<Token> part)
    {
        for (var i = 0; i + part.Length <= tokens.Length; i++)
        {
            var j = 0;
            while (j < part.Length && tokens[i + j].Text == part[j].Text)
            {
                j++;
            }

            if (j == part.Length)
            {
                return i;
            }
        }

        return -1;
    }

    private static string Text(ReadOnlySpan<Token> tokens)
    {
        var text = new System.Text.StringBuilder();
        for (var i = 0; i < tokens.Length; i++)
        {
            text.Append(i > 0 && tokens[i].Line != tokens[i - 1].Line ? "\n" : i > 0 && char.IsLetterOrDigit(tokens[i].Text[0]) && char.IsLetterOrDigit(tokens[i - 1].Text[^1]) ? " " : "");
            text.Append(tokens[i].Text);
        }

        return text.ToString();
    }
}
