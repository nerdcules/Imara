using System.Text.Json;
using CodeGraph.Workspaces;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Imara;

/// <summary>What a check found, over the whole solution. <see cref="NotChecked"/> names projects whose references did not load.</summary>
/// <param name="GeneratedSkipped">Unsafe methods left out because a tool writes their file, so a fix there would be lost.</param>
/// <param name="Suggested">The best method that does the whole job and exists in every project with a problem.</param>
internal sealed record CheckResult(IReadOnlyList<CheckedMethod> Sites, IReadOnlyList<string> NotChecked, int TestProjectsSkipped, KnownMethod? Suggested = null, int GeneratedSkipped = 0, Stopwatches? Times = null)
{
    public IEnumerable<CheckedMethod> Unsafe => Sites.Where(s => s.Verdict == Verdict.Unsafe);

    /// <summary>0: nothing found. 1: findings. 2: some code could not be checked, so "nothing found" would mislead.</summary>
    public int ExitCode => Unsafe.Any() ? 1 : NotChecked.Count > 0 ? 2 : 0;
}

/// <summary><c>imara check</c>. Kept out of Program: MSBuild must be registered before the JIT meets the workspace types.</summary>
internal static class CheckCommand
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static async Task<int> RunAsync(string target, bool json, bool includeTests, MethodCatalogue known, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        var times = new Stopwatches();
        using var workspace = await SolutionLoader.OpenAsync(target, error.WriteLine, cancellationToken);
        var projects = workspace.CurrentSolution.Projects.Where(p => p.Language == LanguageNames.CSharp).ToList();
        if (projects.Count == 0)
        {
            error.WriteLine($"no C# project was loaded from {target}");
            return 2;
        }

        times.Done("load");
        var result = await CheckAsync(projects, includeTests, cancellationToken, known, times);
        var root = Path.GetDirectoryName(target)!;
        output.WriteLine(json ? ToJson(result, root) : ToText(result, root));
        return result.ExitCode;
    }

    internal static async Task<CheckResult> CheckAsync(IEnumerable<Project> projects, bool includeTests, CancellationToken cancellationToken, MethodCatalogue? methods = null, Stopwatches? times = null)
    {
        var known = methods ?? MethodCatalogue.BuiltIn;
        List<KnownMethod>? suggestions = null;
        // A file can belong to several projects or target frameworks; it counts once.
        var sites = new Dictionary<(string, int, Job), CheckedMethod>();
        var notChecked = new List<string>();
        var skipped = 0;
        var generated = new HashSet<(string, int, Job)>();
        var compilations = new List<(string Project, Compilation Compilation)>();
        foreach (var project in projects)
        {
            if (await project.GetCompilationAsync(cancellationToken) is not { } compilation)
            {
                notChecked.Add(project.Name);
                continue;
            }

            if (!includeTests && IsTestProject(compilation))
            {
                skipped++;
                continue;
            }

            compilations.Add((project.Name, compilation));
        }

        times?.Done("compile");
        var callers = new Callers([.. compilations.Select(c => c.Compilation)], cancellationToken);
        foreach (var (name, compilation) in compilations)
        {
            if (ProcessRule.Check(compilation, cancellationToken, known, callers) is not { } all)
            {
                notChecked.Add(name);
                continue;
            }

            var generatedFiles = compilation.SyntaxTrees.Where(t => IsGenerated(t, cancellationToken)).Select(t => t.FilePath).ToHashSet();
            var byHand = all.Concat(DownloadRule.Check(compilation, cancellationToken, known, callers)).ToLookup(s => !generatedFiles.Contains(s.File));
            generated.UnionWith(byHand[false].Where(s => s.Verdict == Verdict.Unsafe).Select(s => (s.File, s.Line, s.Job)));
            var found = byHand[true].ToList();

            if (found.Any(s => s is { Verdict: Verdict.Unsafe, Job: Job.Program }))
            {
                suggestions = [.. known.Suggestions(compilation).Where(s => suggestions?.Contains(s) != false)];
            }

            foreach (var site in found)
            {
                sites.TryAdd((site.File, site.Line, site.Job), site);
            }
        }

        times?.Done("judge");
        return new CheckResult([.. sites.Values.OrderBy(s => s.File, StringComparer.OrdinalIgnoreCase).ThenBy(s => s.Line)], notChecked, skipped, suggestions?.FirstOrDefault(), generated.Count, times);
    }

    private static bool IsGenerated(SyntaxTree tree, CancellationToken cancellationToken)
    {
        if (tree.FilePath.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase) || tree.FilePath.EndsWith(".g.i.cs", StringComparison.OrdinalIgnoreCase)
            || tree.FilePath.EndsWith(".generated.cs", StringComparison.OrdinalIgnoreCase) || tree.FilePath.EndsWith(".designer.cs", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var text = tree.GetText(cancellationToken);
        return text.ToString(new TextSpan(0, Math.Min(text.Length, 2000))).Contains("<auto-generated", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsTestProject(Compilation compilation) => compilation.ReferencedAssemblyNames.Any(a =>
        a.Name.StartsWith("xunit", StringComparison.OrdinalIgnoreCase)
        || a.Name.StartsWith("nunit.framework", StringComparison.OrdinalIgnoreCase)
        || a.Name.StartsWith("Microsoft.VisualStudio.TestPlatform.TestFramework", StringComparison.OrdinalIgnoreCase)
        || a.Name.StartsWith("MSTest.TestFramework", StringComparison.OrdinalIgnoreCase));

    internal static string ToText(CheckResult result, string root)
    {
        var text = new StringWriter();
        Describe(Job.Program, "run a program and capture its output");
        if (result.Sites.Any(s => s.Job == Job.Download && s.Verdict != Verdict.NotApplicable))
        {
            text.WriteLine();
            Describe(Job.Download, "download something as a stream");
        }

        var notJudged = result.Sites.Where(s => s.Verdict == Verdict.NotJudged).ToList();
        if (notJudged.Count > 0)
        {
            text.WriteLine();
            text.WriteLine("Not judged:");
            foreach (var group in notJudged.GroupBy(s => s.Reason).OrderByDescending(g => g.Count()))
            {
                text.WriteLine($"  {group.Key}");
                foreach (var site in group)
                {
                    text.WriteLine($"    {At(site, root)}  {site.Method}");
                }
            }
        }

        if (result.TestProjectsSkipped > 0)
        {
            text.WriteLine();
            text.WriteLine($"Skipped {result.TestProjectsSkipped} test project(s); --include-tests checks them.");
        }

        if (result.GeneratedSkipped > 0)
        {
            text.WriteLine();
            text.WriteLine($"Left out {result.GeneratedSkipped} method(s) that can hang in generated files. The tool that writes those files has to change.");
        }

        if (result.NotChecked.Count > 0)
        {
            text.WriteLine();
            text.WriteLine($"NOT CHECKED, because references did not load (run dotnet restore): {string.Join(", ", result.NotChecked)}");
        }

        return text.ToString().TrimEnd();

        void Describe(Job job, string what)
        {
            var bad = result.Unsafe.Where(s => s.Job == job).ToList();
            var safe = result.Sites.Where(s => s.Job == job && s.Verdict == Verdict.Safe).ToList();
            if (bad.Count == 0)
            {
                text.WriteLine($"No problems found in the {safe.Count} method(s) that {what}.");
                return;
            }

            text.WriteLine($"{bad.Count} of the {bad.Count + safe.Count} methods that {what} can hang:");
            foreach (var site in bad)
            {
                text.WriteLine();
                text.WriteLine($"{At(site, root)}  {site.Method}");
                foreach (var problem in site.Problems)
                {
                    text.WriteLine($"  - {problem}");
                }
            }

            text.WriteLine();
            text.WriteLine(safe.Count > 0 ? "These methods already do it safely. Reuse one instead of writing another:" : $"No method here does it safely yet. {Advice(result, job)}");
            foreach (var site in safe)
            {
                text.WriteLine($"  {At(site, root)}  {site.Method}");
            }
        }
    }

    /// <summary>What to do when no method here does it safely yet.</summary>
    private static string Advice(CheckResult result, Job job) => job == Job.Download
        ? "Give each read a token from a CancellationTokenSource with a time. If the answer is small, leave out ResponseHeadersRead instead: the client's time limit then covers all of it."
        : result.Suggested is { } suggested ? $"{suggested.ShortName} does all of it in one call{(suggested.Limit == LimitedBy.Always ? "" : ", if you give it a time limit")}."
        : "Write one shared helper that reads both streams while it waits with a time limit.";

    private static string? Advice(CheckResult result, CheckedMethod site, string root) => site.Verdict != Verdict.Unsafe ? null
        : result.Sites.FirstOrDefault(s => s.Job == site.Job && s.Verdict == Verdict.Safe) is { } safe ? $"{safe.Method} ({At(safe, root)}) already does this safely. Use it here if it fits."
        : Advice(result, site.Job);

    internal static string ToJson(CheckResult result, string root) => JsonSerializer.Serialize(new
    {
        Sites = result.Sites.Select(s => new { File = Relative(s, root), s.Line, s.Method, Job = s.Job.ToString(), Verdict = s.Verdict.ToString(), s.Problems, s.Reason, Advice = Advice(result, s, root) }),
        result.NotChecked,
        result.TestProjectsSkipped,
        result.GeneratedSkipped,
        Suggested = result.Suggested?.Method,
        Performance = result.Times?.ToJson(),
    }, Json);

    private static string At(CheckedMethod site, string root) => $"{Relative(site, root)}:{site.Line}";

    private static string Relative(CheckedMethod site, string root) => Path.GetRelativePath(root, site.File).Replace('\\', '/');
}
