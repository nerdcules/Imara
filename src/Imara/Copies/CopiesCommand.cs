using System.Text.Json;

namespace Imara.Copies;

/// <summary>One of the folders that were given. <see cref="Error"/> says why it, or the changes in it, could not be read.</summary>
internal sealed record ReadFolder(string Folder, int Files, int Functions, string? Error = null);

/// <summary>How much was read in one language.</summary>
internal sealed record ReadLanguage(string Name, int Files, int Functions);

/// <summary>What the copies in one or more repositories show.</summary>
/// <param name="Since">Set when only the changes since a commit were looked at.</param>
internal sealed record CopiesResult(IReadOnlyList<MissedChange> Missed, IReadOnlyList<CopyGroup> Groups, IReadOnlyList<ReadFolder> Folders, string? Since = null, Stopwatches? Times = null, IReadOnlyList<ReadLanguage>? Languages = null)
{
    public int Files => Folders.Sum(f => f.Files);

    public int Functions => Folders.Sum(f => f.Functions);

    /// <summary>A file's path in its repository, after the folder's name when there are several.</summary>
    public string Shown(SourceFile file) => Folders.Count == 1 ? file.Path : $"{Path.GetFileName(Path.TrimEndingDirectorySeparator(Folders[file.Repository].Folder))}/{file.Path}";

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
    public static int Run(IReadOnlyList<string> folders, string? since, bool json, bool all, TextWriter output, TextWriter error)
    {
        var result = Check(folders, since);
        var wrong = result.Folders.Where(f => f.Error is not null).ToList();
        foreach (var folder in wrong)
        {
            error.WriteLine($"{folder.Error}: {folder.Folder}");
        }

        if (wrong.Count == result.Folders.Count)
        {
            return 2;
        }

        if (result.Files == 0)
        {
            error.WriteLine($"no TypeScript, JavaScript, C# or Python file is tracked by git in {string.Join(", ", folders)}");
            return 2;
        }

        output.WriteLine(json ? ToJson(result) : ToText(result, all));
        return since is not null && result.Missed.Any(result.IsWorthALook) ? 1 : wrong.Count > 0 ? 2 : 0;
    }

    /// <summary>Copies are looked for across all the folders: a function may have been copied from one repository to another.</summary>
    internal static CopiesResult Check(IReadOnlyList<string> folders, string? since = null)
    {
        var times = new Stopwatches();
        var read = new List<ReadFolder>();
        var functions = new List<Function>();
        var sources = new List<SourceFile>();
        var histories = new List<(GitHistory History, IReadOnlyList<FileChange>? Changes, int Repository)>();
        var roots = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        try
        {
            foreach (var folder in folders)
            {
                if (GitHistory.Open(folder) is not { } repository)
                {
                    read.Add(new ReadFolder(folder, 0, 0, "not a git repository, or git is not installed"));
                    continue;
                }

                if (!roots.Add(repository.Root))
                {
                    read.Add(new ReadFolder(folder, 0, 0, "in the same git repository as a folder before it"));
                    continue;
                }

                var history = new GitHistory(repository.Root);
                IReadOnlyList<FileChange>? changes = null;
                var hasCommit = since is null || (changes = history.ChangesSince(since)) is not null;
                histories.Add((history, hasCommit ? changes : [], read.Count));

                // shadcn/ui, which many apps are built with, puts its stock components in the app's own folder.
                var hasStock = repository.Files.Any(f => Path.GetFileName(f) == "components.json");
                var index = read.Count;
                var projects = new Projects(repository.Files);
                var names = repository.Files.Where(f => SourceFile.IsSupported(f) && !IsLeftOut(f) && !(hasStock && f.Contains("components/ui/", StringComparison.Ordinal))).ToList();
                var started = 0;
                var files = names.AsParallel().AsOrdered().Select(f =>
                {
                    if (Interlocked.Increment(ref started) is var n && n % 100 == 0)
                    {
                        Stopwatches.Say("reading", n, names.Count);
                    }

                    return Path.Combine(repository.Root, f) is var full && File.Exists(full) ? SourceFile.Parse(f, File.ReadAllText(full), index, projects.Of(f)) : null;
                }).OfType<SourceFile>().ToList();
                sources.AddRange(files);
                var before = functions.Count;
                functions.AddRange(files.SelectMany(f => f.Functions));
                read.Add(new ReadFolder(folder, files.Count, functions.Count - before, hasCommit ? null : $"it has no commit {since}, so its changes were not looked at"));
            }

            times.Done("read");
            var pairs = CopyFinder.Find(functions);
            times.Done("compare");
            var missed = new List<MissedChange>();
            var edits = new Dictionary<Function, HashSet<string>>();
            foreach (var (history, changes, repository) in histories)
            {
                var found = MissedChanges.Find(pairs, history, changes, repository);
                missed.AddRange(found.Missed);
                foreach (var (function, commits) in found.Edits)
                {
                    edits[function] = commits;
                }
            }

            times.Done("history");
            var groups = since is null ? CopyGroups.Find(pairs, edits) : [];
            times.Done("group");
            var languages = sources.GroupBy(f => f.Language).Select(g => new ReadLanguage(g.Key, g.Count(), g.Sum(f => f.Functions.Count))).OrderByDescending(l => l.Functions).ThenBy(l => l.Name, StringComparer.Ordinal).ToList();
            return new CopiesResult(missed, groups, read, since, times, languages);
        }
        finally
        {
            foreach (var (history, _, _) in histories)
            {
                history.Dispose();
            }
        }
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
            WriteGroups(text, result, all);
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
                Write(text, result, group.Key.Commit, group.Key.Changed, [.. group]);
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
                Write(text, result, group.Key.Commit, group.Key.Changed, [.. group]);
            }
        }

        if (result.Since is not null)
        {
            return text.ToString().TrimEnd();
        }

        text.WriteLine();
        text.Write($"Read {result.Functions} functions in {result.Files} files{(result.Languages is { Count: > 0 } read ? $" ({string.Join(", ", read.Select(l => $"{l.Name} {l.Functions}"))})" : "")}. Test and generated files were left out.");
        if (!all && (rest.Count > 0 || result.Groups.Count > MostGroups))
        {
            text.Write($" --all also lists {rest.Count} other change(s) made in one copy only.");
        }

        return text.ToString();
    }

    private static void WriteGroups(StringWriter text, CopiesResult result, bool all)
    {
        var groups = result.Groups;
        if (groups.Count > 0)
        {
            text.WriteLine($"FUNCTIONS THAT EXIST MORE THAN ONCE: {groups.Count}, about {groups.Sum(g => g.ExtraLines)} extra lines");
            foreach (var group in all ? groups : groups.Take(MostGroups))
            {
                text.WriteLine();
                text.WriteLine($"{group.Functions.Count} copies, {(group.Alike >= 1 ? "the same code" : $"at least {Math.Floor(group.Alike * 100)}% alike")}, {group.ExtraLines} extra lines" + (group.Repeated > 0 ? $", {group.Repeated} commit(s) edited more than one" : ""));
                foreach (var function in group.Functions)
                {
                    text.WriteLine($"  {result.Shown(function.File)}:{function.Line}  {function.Name}");
                }

                text.WriteLine($"  Advice: {group.Advice}");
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

    private static void Write(StringWriter text, CopiesResult result, Commit commit, Function changed, IReadOnlyList<MissedChange> missed)
    {
        text.WriteLine();
        text.WriteLine(commit.Id is null ? commit.Subject : $"{commit.Id[..7]} {commit.Date:yyyy-MM-dd}  {commit.Subject}");
        text.WriteLine($"  changed:   {result.Shown(changed.File)}:{missed[0].Edits[0].ChangedLine}  {changed.Name}");
        foreach (var copy in missed)
        {
            text.WriteLine($"  not here:  {result.Shown(copy.Missed.File)}:{copy.Edits[0].MissedLine}  {copy.Missed.Name}");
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
        Copies = result.Groups.Select(g => new { g.Repeated, g.ExtraLines, Alike = Math.Floor(g.Alike * 100) / 100, g.Advice, Functions = g.Functions.Select(Place) }),
        result.Files,
        result.Functions,
        result.Folders,
        result.Languages,
        Performance = result.Times?.ToJson(),
    }, Json);

    private static object Place(Function function) => new { File = function.File.Path, Folder = function.File.Repository, function.Line, function.LastLine, function.Name };
}
