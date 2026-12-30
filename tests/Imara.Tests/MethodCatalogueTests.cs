using Imara;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Imara.Tests;

/// <summary>Methods that Imara is told about by a file. .NET 11's are declared here, because the tests run on .NET 10.</summary>
public sealed class MethodCatalogueTests
{
    private const string Net11 = """
        using System; using System.Collections.Generic; using System.Diagnostics; using System.Threading; using System.Threading.Tasks;
        namespace System.Diagnostics
        {
            public class ProcessStartInfo { public ProcessStartInfo(string f) { } public bool RedirectStandardOutput { get; set; } public bool RedirectStandardError { get; set; } }
            public class Text { public string StandardOutput = ""; }
            public class Process : IDisposable
            {
                public static Process Start(ProcessStartInfo i) => new();
                public static Text RunAndCaptureText(ProcessStartInfo i, TimeSpan? timeout = null) => new();
                public static Text RunAndCaptureText(string f, IEnumerable<string> a = null, TimeSpan? timeout = null) => new();
                public static Task<Text> RunAndCaptureTextAsync(ProcessStartInfo i, CancellationToken token = default) => null;
                public (string O, string E) ReadAllText(TimeSpan? timeout = null) => default;
                public Task<(string O, string E)> ReadAllTextAsync(CancellationToken token = default) => null;
                public bool TryWaitForExitStatus(TimeSpan timeout, out int status) { status = 0; return true; }
                public void WaitForExit() { }
                public void Kill() { }
                public void Dispose() { }
                public void Brand() { }
            }
        }
        static class Shell { public static string Run(string f, int retries = 0, int timeoutMs = -1) => f; public static Process Open(string f) => new(); public static void Finish(Process p) { } }

        """;

    private static readonly MetadataReference[] Core = [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)];

    private static CSharpCompilation Compile(string body, string returns = "object")
    {
        var compilation = CSharpCompilation.Create("t", [CSharpSyntaxTree.ParseText($$"""
            {{Net11}}
            class C
            {
                static ProcessStartInfo Info() => new("git");
                async Task<{{returns}}> M(CancellationToken token, TimeSpan? given = null)
                {
                    await Task.Yield();
                    {{body}}
                }
            }
            """, path: "t.cs", cancellationToken: TestContext.Current.CancellationToken)], Core, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        Assert.Empty(compilation.GetDiagnostics(TestContext.Current.CancellationToken).Where(d => d.Severity == DiagnosticSeverity.Error));
        return compilation;
    }

    private static CheckedMethod Site(string body, string? more = null) => Assert.Single(ProcessRule.Check(Compile(body), TestContext.Current.CancellationToken,
        more is null ? null : MethodCatalogue.BuiltIn.With(MethodCatalogue.Parse(more)))!);

    private const string Started = "using var p = Process.Start(new ProcessStartInfo(\"git\") { RedirectStandardOutput = true, RedirectStandardError = true });\n";

    [Theory]
    [InlineData("return Process.RunAndCaptureText(Info());", nameof(Verdict.Unsafe))]
    [InlineData("return Process.RunAndCaptureText(\"git\");", nameof(Verdict.Unsafe))]
    [InlineData("return Process.RunAndCaptureText(Info(), null);", nameof(Verdict.Unsafe))]
    [InlineData("return Process.RunAndCaptureText(Info(), default);", nameof(Verdict.Unsafe))]
    [InlineData("return Process.RunAndCaptureText(Info(), Timeout.InfiniteTimeSpan);", nameof(Verdict.Unsafe))]
    [InlineData("return Process.RunAndCaptureText(Info(), TimeSpan.FromSeconds(5));", nameof(Verdict.Safe))]
    [InlineData("return Process.RunAndCaptureText(\"git\", timeout: TimeSpan.FromSeconds(5));", nameof(Verdict.Safe))]
    [InlineData("return Process.RunAndCaptureText(Info(), given);", nameof(Verdict.NotJudged))]
    [InlineData("return await Process.RunAndCaptureTextAsync(Info());", nameof(Verdict.Unsafe))]
    [InlineData("return await Process.RunAndCaptureTextAsync(Info(), token);", nameof(Verdict.NotJudged))]
    [InlineData("return Process.RunAndCaptureTextAsync(Info());", nameof(Verdict.NotJudged))]
    [InlineData("using var c = new CancellationTokenSource(5000); return await Process.RunAndCaptureTextAsync(Info(), c.Token);", nameof(Verdict.Safe))]
    public void A_method_that_does_the_whole_job_needs_only_a_time_limit(string body, string verdict) =>
        Assert.Equal(verdict, Site(body).Verdict.ToString());

    [Theory]
    [InlineData("return p.ReadAllText(TimeSpan.FromSeconds(5)).O;", nameof(Verdict.Safe))]
    [InlineData("return p.ReadAllText().O;", nameof(Verdict.Unsafe))]
    [InlineData("return (await p.ReadAllTextAsync()).O;", nameof(Verdict.Unsafe))]
    [InlineData("var t = p.ReadAllText(TimeSpan.FromSeconds(5)); p.WaitForExit(); return t.O;", nameof(Verdict.Safe))]
    [InlineData("try { p.ReadAllText(TimeSpan.FromSeconds(5)); } catch (TimeoutException) { } p.WaitForExit(); return null;", nameof(Verdict.Unsafe))]
    public void Reading_both_streams_at_once_counts_as_reading_both(string body, string verdict)
    {
        var site = Site(Started + body);
        Assert.Equal(verdict, site.Verdict.ToString());
        Assert.DoesNotContain(site.Problems, p => p.Contains("never reads", StringComparison.Ordinal));
    }

    [Fact]
    public void Waiting_before_reading_is_still_a_problem_with_the_new_methods()
    {
        var site = Site(Started + "if (!p.TryWaitForExitStatus(TimeSpan.FromSeconds(5), out _)) { p.Kill(); return null; } return p.ReadAllText(TimeSpan.FromSeconds(5)).O;");
        Assert.Contains(site.Problems, p => p.Contains("only after waiting for the program to end", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("return Shell.Run(\"git\");", "argument", nameof(Verdict.Unsafe))]
    [InlineData("return Shell.Run(\"git\", 3);", "argument", nameof(Verdict.Unsafe))]
    [InlineData("return Shell.Run(\"git\", 3, 5000);", "argument", nameof(Verdict.Safe))]
    [InlineData("return Shell.Run(\"git\");", "always", nameof(Verdict.Safe))]
    public void A_file_can_teach_it_a_method_of_ones_own(string body, string limit, string verdict)
    {
        Assert.Empty(ProcessRule.Check(Compile(body), TestContext.Current.CancellationToken)!);
        Assert.Equal(verdict, Site(body, $$"""{ "methods": [ { "method": "Shell.Run", "does": "runs", "limit": "{{limit}}" } ] }""").Verdict.ToString());
    }

    [Fact]
    public void A_file_can_teach_it_a_helper_that_stops_the_program()
    {
        const string body = Started + "try { return p.ReadAllText(TimeSpan.FromSeconds(5)).O; } catch (TimeoutException) { Shell.Finish(p); } p.WaitForExit(); return null;";
        Assert.Equal(Verdict.NotJudged, Site(body).Verdict);
        Assert.Equal(Verdict.Safe, Site(body, """{ "methods": [ { "method": "Shell.Finish", "does": "stops" } ] }""").Verdict);
    }

    [Fact]
    public void A_later_file_replaces_what_is_known()
    {
        var known = MethodCatalogue.BuiltIn.With(MethodCatalogue.Parse("""{ "methods": [ { "method": "System.Diagnostics.Process.RunAndCaptureText", "does": "other" } ] }"""));
        Assert.Empty(ProcessRule.Check(Compile("return Process.RunAndCaptureText(Info());"), TestContext.Current.CancellationToken, known)!);
    }

    [Fact]
    public void The_best_ranked_method_that_the_project_has_is_suggested()
    {
        var known = MethodCatalogue.BuiltIn.With(MethodCatalogue.Parse("""
            { "methods": [ { "method": "Shell.Run", "does": "runs", "rank": 0 }, { "method": "Missing.Run", "does": "runs", "rank": -1 } ] }
            """));
        Assert.Equal(["Shell.Run", "Process.RunAndCaptureText", "Process.RunAndCaptureTextAsync"], known.Suggestions(Compile("return null;")).Select(s => s.ShortName));
        var text = CheckCommand.ToText(new CheckResult([new CheckedMethod("/r/a.cs", 1, "A.B", Verdict.Unsafe, ["x"])], [], 0, known.Suggestions(Compile("return null;")).First()), "/r");
        Assert.Contains("Shell.Run does all of it in one call, if you give it a time limit.", text);
    }

    [Fact]
    public void Unknown_methods_are_listed_with_the_most_used_first()
    {
        var found = MethodsCommand.Find([Compile("Shell.Finish(Shell.Open(\"a\")); Shell.Finish(null); return Process.Start(Info());")], MethodCatalogue.BuiltIn, ".", TestContext.Current.CancellationToken);
        Assert.Equal([("Shell.Finish", 2), ("C.Info", 1), ("Shell.Open", 1), ("System.Diagnostics.Process.Brand", 0)], found.Select(f => (f.Method, f.Calls)));
        Assert.StartsWith("t.cs:", found[0].First);
        Assert.Null(found[3].First);
    }

    [Fact]
    public void Everything_public_on_Process_today_is_known()
    {
        var known = MethodCatalogue.BuiltIn.All.Select(m => m.Method).ToHashSet();
        var methods = typeof(System.Diagnostics.Process).GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly);
        Assert.Equal([], methods.Where(m => !m.IsSpecialName).Select(m => "System.Diagnostics.Process." + m.Name).Distinct().Except(known));
    }

    [Theory]
    [InlineData("{ }", "methods")]
    [InlineData("""{ "methods": [ { "method": "A.B", "does": "runz" } ] }""", "does")]
    [InlineData("""{ "methods": [ { "method": "A.B" } ] }""", "does")]
    [InlineData("""{ "methods": [ { "method": "A.B", "does": "runs", "limits": "always" } ] }""", "limits")]
    [InlineData("""{ "methods": [ { "method": "Run", "does": "runs" } ] }""", "with its type")]
    [InlineData("""{ "methods": [ { "method": "A.B", "does": "waits", "rank": 1 } ] }""", "rank")]
    [InlineData("""{ "methods": [ null ] }""", "with its type")]
    public void A_file_with_a_mistake_is_refused_with_the_reason(string json, string reason)
    {
        var file = Path.Combine(Path.GetTempPath(), $"imara-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(file, json);
            var problem = Assert.Throws<InvalidDataException>(() => MethodCatalogue.Load(null, file, TextWriter.Null));
            Assert.Contains(file, problem.Message);
            Assert.Contains(reason, problem.Message);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void The_file_next_to_the_solution_is_read()
    {
        var folder = Directory.CreateTempSubdirectory("imara-");
        try
        {
            Assert.Same(MethodCatalogue.BuiltIn, MethodCatalogue.Load(folder.FullName, null, TextWriter.Null));
            File.WriteAllText(Path.Combine(folder.FullName, MethodCatalogue.FileName), """{ "methods": [ { "method": "Shell.Run", "does": "runs" } ] }""");
            var notes = new StringWriter();
            Assert.Contains(MethodCatalogue.Load(folder.FullName, null, notes).All, m => m.Method == "Shell.Run");
            Assert.Contains("using 1 method(s) from", notes.ToString());
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
