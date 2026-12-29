using System.Text.Json;

namespace Imara.Copies;

internal static class CopiesCommand
{
    public static int Run(string folder, bool json, TextWriter output, TextWriter error)
    {
        if (GitHistory.Open(folder) is not { } repository)
        {
            error.WriteLine($"not a git repository: {folder}");
            return 2;
        }

        var clock = System.Diagnostics.Stopwatch.StartNew();
        var files = repository.Files.Where(f => SourceFile.IsSupported(f) && !IsTest(f)).AsParallel().AsOrdered()
            .Select(f => Path.Combine(repository.Root, f) is var full && File.Exists(full) ? SourceFile.Parse(f, File.ReadAllText(full)) : null).OfType<SourceFile>().ToList();
        var functions = files.SelectMany(f => f.Functions).ToList();
        error.WriteLine($"{files.Count} files, {functions.Count} functions, {clock.ElapsedMilliseconds} ms");
        var pairs = CopyFinder.Find(functions);
        error.WriteLine($"{pairs.Count} pairs, {clock.ElapsedMilliseconds} ms");
        using var history = new GitHistory(repository.Root);
        var missed = MissedChanges.Find(pairs, history);
        error.WriteLine($"{missed.Count} missed, {clock.ElapsedMilliseconds} ms");
        output.WriteLine(JsonSerializer.Serialize(missed.Select(m => new { m.Commit.Id, m.Commit.Date, m.Commit.Subject, m.IsLikely, A = m.Changed.File.Path, AName = m.Changed.Name, B = m.Missed.File.Path, BName = m.Missed.Name, m.Shared, m.Edits })));
        return missed.Count > 0 ? 1 : 0;
    }

    internal static bool IsTest(string path) => path.Split('/') is var parts
        && (parts.Any(p => p.ToLowerInvariant() is "test" or "tests" or "__tests__" or "__mocks__" or "e2e" or "spec" or "fixtures" or "node_modules" or "dist" or "build" or "vendor")
            || parts[^1].Contains(".test.", StringComparison.OrdinalIgnoreCase) || parts[^1].Contains(".spec.", StringComparison.OrdinalIgnoreCase) || parts[^1].Contains(".stories.", StringComparison.OrdinalIgnoreCase));
}
