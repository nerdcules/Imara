using System.Text.Json;

namespace Imara.Copies;

/// <summary>What the copies in a repository show.</summary>
/// <param name="Since">Set when only the changes since a commit were looked at.</param>
internal sealed record CopiesResult(IReadOnlyList<MissedChange> Missed, IReadOnlyList<CopyGroup> Groups, int Files, int Functions, string? Since = null)
{
    /// <summary>For work in progress, whoever made the change is there to judge it, so it need not look like a repair.</summary>
    public bool IsWorthALook(MissedChange missed) => Since is null ? missed.IsLikely : missed.Edits.Any(e => e.Fits);
}

/// <summary><c>imara copies</c>: code that exists more than once, and changes that reached only one of the copies.</summary>
internal static class CopiesCommand
{
    private const int MostGroups = 15;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <returns>
    /// 1 only when changes since a commit may have missed a copy: their author can tell. What the history shows is
    /// too often deliberate to fail a build. 2: could not check. Otherwise 0.
    /// </returns>
    public static int Run(string folder, string? since, bool json, bool all, TextWriter output, TextWriter error)
    {
        if (Check(folder, since) is not { } result)
        {
            error.WriteLine(since is null ? $"not a git repository, or git is not installed: {folder}" : $"not a git repository, or it has no commit {since}: {folder}");
            return 2;
        }

        if (result.Files == 0)
        {
            error.WriteLine($"no TypeScript, JavaScript, C# or Python file is tracked by git in {folder}");
            return 2;
        }

        output.WriteLine(json ? ToJson(result) : ToText(result, all));
        return since is not null && result.Missed.Any(result.IsWorthALook) ? 1 : 0;
    }

    internal static CopiesResult? Check(string folder, string? since = null)
    {
        if (GitHistory.Open(folder) is not { } repository)
        {
            return null;
        }

        using var history = new GitHistory(repository.Root);
        IReadOnlyList<FileChange>? changes = null;
        if (since is not null && (changes = history.ChangesSince(since)) is null)
        {
            return null;
        }

        // shadcn/ui, which many apps are built with, puts its stock components in the app's own folder.
        var hasStock = repository.Files.Any(f => Path.GetFileName(f) == "components.json");
        var files = repository.Files.Where(f => SourceFile.IsSupported(f) && !IsLeftOut(f) && !(hasStock && f.Contains("components/ui/", StringComparison.Ordinal))).AsParallel().AsOrdered()
            .Select(f => Path.Combine(repository.Root, f) is var full && File.Exists(full) ? SourceFile.Parse(f, File.ReadAllText(full)) : null)
            .OfType<SourceFile>().ToList();
        var functions = files.SelectMany(f => f.Functions).ToList();
        var pairs = CopyFinder.Find(functions);
        var (missed, edits) = MissedChanges.Find(pairs, history, changes);
        return new CopiesResult(missed, since is null ? CopyGroups.Find(pairs, edits) : [], files.Count, functions.Count, since);
    }

    /// <summary>Tests repeat themselves on purpose, and generated or bundled code is not edited by hand.</summary>
    internal static bool IsLeftOut(string path) => path.ToLowerInvariant().Split('/') is var parts
        && (parts.Any(p => p is "test" or "tests" or "__tests__" or "__mocks__" or "e2e" or "spec" or "fixtures" or "node_modules" or "dist" or "build" or "vendor" or "generated" or "migrations")
            || parts[^1].Contains(".test.", StringComparison.Ordinal) || parts[^1].Contains(".spec.", StringComparison.Ordinal) || parts[^1].Contains(".stories.", StringComparison.Ordinal)
            || parts[^1].StartsWith("test_", StringComparison.Ordinal) || parts[^1].EndsWith("tests.cs", StringComparison.Ordinal));

    internal static string ToText(CopiesResult result, bool all)
    {
        var text = new StringWriter();
        if (result.Since is null)
        {
            WriteGroups(text, result.Groups, all);
            text.WriteLine();
        }

        var likely = result.Missed.Where(result.IsWorthALook).GroupBy(m => (m.Commit, m.Changed)).ToList();
        if (likely.Count > 0)
        {
            text.WriteLine($"CHANGES THAT MAY HAVE MISSED A COPY: {likely.Count}");
            text.WriteLine(result.Since is null
                ? "A similar function still has the old code. Often that is deliberate, so read both before you change anything."
                : "A similar function still has the old code. Should it change too?");
            foreach (var group in likely)
            {
                Write(text, group.Key.Commit, group.Key.Changed, [.. group]);
            }
        }
        else
        {
            text.WriteLine("No change seems to have missed a copy.");
        }

        var rest = result.Missed.Where(m => !result.IsWorthALook(m)).GroupBy(m => (m.Commit, m.Changed)).ToList();
        if (all && rest.Count > 0)
        {
            text.WriteLine();
            text.WriteLine($"OTHER CHANGES MADE IN ONE COPY ONLY: {rest.Count}");
            foreach (var group in rest)
            {
                Write(text, group.Key.Commit, group.Key.Changed, [.. group]);
            }
        }

        if (result.Since is not null)
        {
            return text.ToString().TrimEnd();
        }

        text.WriteLine();
        text.Write($"Read {result.Functions} functions in {result.Files} files. Test and generated files were left out.");
        if (!all && (rest.Count > 0 || result.Groups.Count > MostGroups))
        {
            text.Write($" --all also lists {rest.Count} other change(s) made in one copy only.");
        }

        return text.ToString();
    }

    private static void WriteGroups(StringWriter text, IReadOnlyList<CopyGroup> groups, bool all)
    {
        if (groups.Count > 0)
        {
            text.WriteLine($"FUNCTIONS THAT EXIST MORE THAN ONCE: {groups.Count}, about {groups.Sum(g => g.ExtraLines)} extra lines");
            foreach (var group in all ? groups : groups.Take(MostGroups))
            {
                text.WriteLine();
                text.WriteLine($"{group.Functions.Count} copies, {group.ExtraLines} extra lines" + (group.Repeated > 0 ? $", {group.Repeated} commit(s) edited more than one" : ""));
                foreach (var function in group.Functions)
                {
                    text.WriteLine($"  {function.File.Path}:{function.Line}  {function.Name}");
                }
            }

            if (!all && groups.Count > MostGroups)
            {
                text.WriteLine();
                text.WriteLine($"... and {groups.Count - MostGroups} more.");
            }
        }
        else
        {
            text.WriteLine("No function of this size exists more than once.");
        }
    }

    private static void Write(StringWriter text, Commit commit, Function changed, IReadOnlyList<MissedChange> missed)
    {
        text.WriteLine();
        text.WriteLine(commit.Id is null ? commit.Subject : $"{commit.Id[..7]} {commit.Date:yyyy-MM-dd}  {commit.Subject}");
        text.WriteLine($"  changed:   {changed.File.Path}:{missed[0].Edits[0].ChangedLine}  {changed.Name}");
        foreach (var copy in missed)
        {
            text.WriteLine($"  not here:  {copy.Missed.File.Path}:{copy.Edits[0].MissedLine}  {copy.Missed.Name}");
        }

        foreach (var edit in missed[0].Edits.OrderByDescending(e => e.Fits && e.Protects).Take(2))
        {
            Show("-", edit.Old);
            Show("+", edit.New);
        }

        void Show(string sign, string code)
        {
            var line = string.Join(' ', code.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (line.Length > 0)
            {
                text.WriteLine($"    {sign} {(line.Length > 200 ? line[..200] + "..." : line)}");
            }
        }
    }

    internal static string ToJson(CopiesResult result) => JsonSerializer.Serialize(new
    {
        Missed = result.Missed.Select(m => new
        {
            WorthALook = result.IsWorthALook(m),
            Commit = m.Commit.Id, m.Commit.Date, m.Commit.Subject,
            Changed = Place(m.Changed), Missed = Place(m.Missed),
            Shared = Math.Round(m.Shared, 2),
            Edits = m.Edits.Select(e => new { e.ChangedLine, e.MissedLine, e.Old, e.New }),
        }),
        Copies = result.Groups.Select(g => new { g.Repeated, g.ExtraLines, Functions = g.Functions.Select(Place) }),
        result.Files,
        result.Functions,
    }, Json);

    private static object Place(Function function) => new { File = function.File.Path, function.Line, function.LastLine, function.Name };
}
