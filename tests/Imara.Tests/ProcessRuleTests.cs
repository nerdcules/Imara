using CodeGraph.Processes;
using Imara;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Imara.Tests;

public sealed class ProcessRuleTests
{
    internal const string Both = "RedirectStandardOutput = true, RedirectStandardError = true";

    internal static readonly MetadataReference[] Framework = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
        .Split(Path.PathSeparator).Where(p => Path.GetFileName(p).StartsWith("System.", StringComparison.Ordinal))
        .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p)).ToArray();

    private static CSharpCompilation Compile(string code, IEnumerable<MetadataReference> references) => CSharpCompilation.Create("t",
        [CSharpSyntaxTree.ParseText("using System; using System.Diagnostics; using System.Threading; using System.Threading.Tasks;\n" + code, path: "t.cs", cancellationToken: TestContext.Current.CancellationToken)],
        references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

    /// <summary>The one site in a method with this body. The code must compile, or a test could pass on names that did not resolve.</summary>
    internal static CheckedMethod Site(string body, string redirects = Both, string returns = "object")
    {
        var compilation = Compile($$"""
            class C
            {
                Process kept, cancellable;
                void Cancel() => cancellable?.Kill();
                int unset; int never = -1; readonly int five = 5000; static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);
                static void Use(Process p) { }
                async Task<{{returns}}> M(CancellationToken token, bool capture = true, int longest = Timeout.Infinite)
                {
                    await Task.Yield();
                    var info = new ProcessStartInfo("git") { {{redirects}} };
                    {{body}}
                }
            }
            """, Framework);
        Assert.Empty(compilation.GetDiagnostics(TestContext.Current.CancellationToken).Where(d => d.Severity == DiagnosticSeverity.Error));
        return Assert.Single(ProcessRule.Check(compilation, TestContext.Current.CancellationToken)!);
    }

    [Fact]
    public void Reading_both_streams_while_waiting_with_a_limit_is_safe()
    {
        var site = Site("""
            using var p = Process.Start(info);
            var o = p.StandardOutput.ReadToEndAsync(); var e = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(5000)) { p.Kill(); return null; }
            return o.Result + e.Result;
            """);
        Assert.Equal(("C.M", Verdict.Safe), (site.Method, site.Verdict));
        Assert.Empty(site.Problems);
    }

    [Fact]
    public void A_limit_after_reading_everything_is_too_late()
    {
        var site = Site("""
            using var p = Process.Start(info);
            var text = p.StandardOutput.ReadToEnd();
            if (!p.WaitForExit(5000)) { p.Kill(); return null; }
            return text;
            """);
        Assert.Equal(Verdict.Unsafe, site.Verdict);
        Assert.Contains(site.Problems, p => p.StartsWith("The time limit starts only after", StringComparison.Ordinal));
        Assert.Contains(site.Problems, p => p.StartsWith("It captures error output but never reads it", StringComparison.Ordinal));
        Assert.Equal(2, site.Problems.Count);
    }

    [Theory]
    [InlineData("p.WaitForExit();")]
    [InlineData("await p.WaitForExitAsync();")]
    [InlineData("")]
    public void Reading_to_the_end_without_a_limit_is_reported(string wait)
    {
        var site = Site($"using var p = Process.Start(info); var text = p.StandardOutput.ReadToEnd(); {wait} return text;", "RedirectStandardOutput = true");
        Assert.Equal("Nothing limits how long it waits, so a stuck program blocks it for good.", Assert.Single(site.Problems));
    }

    [Fact]
    public void Reading_one_stream_to_its_end_before_the_other_is_reported()
    {
        var site = Site("using var p = Process.Start(info); var o = p.StandardOutput.ReadToEnd(); var e = p.StandardError.ReadToEnd(); p.WaitForExit(); return o + e;");
        Assert.Contains(site.Problems, p => p.StartsWith("It reads error output only after the other stream", StringComparison.Ordinal));
    }

    [Fact]
    public void A_token_from_the_caller_leaves_the_limit_to_the_caller()
    {
        var site = Site("using var p = Process.Start(info); p.BeginOutputReadLine(); p.BeginErrorReadLine(); await p.WaitForExitAsync(token); return null;");
        Assert.Equal(Verdict.NotJudged, site.Verdict);
    }

    [Fact]
    public void A_program_whose_output_is_not_captured_may_run_as_long_as_it_likes() =>
        Assert.Equal(Verdict.NotApplicable, Site("using var p = Process.Start(info); p.WaitForExit(); return null;", "UseShellExecute = false").Verdict);

    [Theory]
    [InlineData("kept = Process.Start(info); return null;", "object")]
    [InlineData("var p = Process.Start(info); Use(p); p.WaitForExit(5000); return null;", "object")]
    [InlineData("return Process.Start(info);", "Process")]
    [InlineData("var p = Process.Start(info); return null;", "object")]
    public void A_process_that_other_code_handles_is_not_judged(string body, string returns) =>
        Assert.Equal(Verdict.NotJudged, Site(body, returns: returns).Verdict);

    [Fact]
    public void Passing_the_process_to_a_helper_is_fine_when_the_method_does_the_rest_itself() =>
        Assert.Equal(Verdict.Safe, Site("""
            using var p = Process.Start(info);
            var o = p.StandardOutput.ReadToEndAsync(); var e = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(5000)) { Use(p); return null; }
            return o.Result + e.Result;
            """).Verdict);

    // The cases below come from running the rule on open-source projects: see diagnostics/field-test.md.

    [Theory]
    [InlineData("return p.StandardOutput.ReadToEnd();")]
    [InlineData("return await p.StandardOutput.ReadToEndAsync();")]
    [InlineData("using var reader = p.StandardOutput; return reader.ReadToEnd();")]
    public void Reading_only_after_the_program_has_ended_is_reported(string read)
    {
        var site = Site($"using var p = Process.Start(info); if (!p.WaitForExit(5000)) {{ p.Kill(); return null; }} {read}", "RedirectStandardOutput = true");
        Assert.StartsWith("It reads standard output only after waiting for the program to end", Assert.Single(site.Problems), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("var o = await p.StandardOutput.ReadToEndAsync(); var e = await p.StandardError.ReadToEndAsync();")]
    [InlineData("var o = p.StandardOutput.ReadToEndAsync().GetAwaiter().GetResult(); var e = p.StandardError.ReadToEndAsync().Result;")]
    [InlineData("var t = p.StandardOutput.ReadToEndAsync(); var o = await t.ConfigureAwait(false); var e = p.StandardError.ReadToEnd();")]
    [InlineData("string o; while ((o = p.StandardOutput.ReadLine()) != null) { } var e = p.StandardError.ReadToEnd();")]
    public void Finishing_one_stream_before_starting_the_other_is_reported_however_it_is_written(string reads)
    {
        var site = Site($"using var p = Process.Start(info); {reads} p.WaitForExit(5000); return null;");
        Assert.Contains(site.Problems, p => p.StartsWith("The time limit starts only after", StringComparison.Ordinal));
        Assert.Contains(site.Problems, p => p.StartsWith("It reads error output only after the other stream", StringComparison.Ordinal));
    }

    [Fact]
    public void Waiting_for_both_reads_before_the_limit_is_too_late()
    {
        var site = Site("""
            using var p = Process.Start(info);
            var o = p.StandardOutput.ReadToEndAsync(); var e = p.StandardError.ReadToEndAsync();
            await Task.WhenAll(o, e);
            p.WaitForExit(5000);
            return null;
            """);
        Assert.StartsWith("The time limit starts only after", Assert.Single(site.Problems), StringComparison.Ordinal);
    }

    [Fact]
    public void Reads_inside_tasks_run_side_by_side()
    {
        const string Reads = "using var p = Process.Start(info); var o = Task.Run(() => p.StandardOutput.ReadToEnd()); var e = Task.Run(() => p.StandardError.ReadToEnd());";
        Assert.Equal(Verdict.Safe, Site(Reads + " if (!p.WaitForExit(5000)) { p.Kill(); } return null;").Verdict);
        Assert.Equal(Verdict.NotJudged, Site(Reads + " return null;").Verdict);
    }

    [Fact]
    public void A_whole_run_inside_one_lambda_is_still_read_in_order() =>
        Assert.Equal(Verdict.Unsafe, Site("Func<string> f = () => { using var p = Process.Start(info); var o = p.StandardOutput.ReadToEnd(); p.WaitForExit(); return o; }; return f();").Verdict);

    [Theory]
    [InlineData("await Task.WhenAll(o, e, p.WaitForExitAsync());")]
    [InlineData("p.WaitForExit(); await Task.WhenAll(o, e).WaitAsync(token);")]
    public void No_limit_is_not_explained_as_a_late_or_partial_one(string wait) =>
        Assert.StartsWith("Nothing limits how long it waits", Assert.Single(Site($"using var p = Process.Start(info); var o = p.StandardOutput.ReadToEndAsync(); var e = p.StandardError.ReadToEndAsync(); {wait} return null;").Problems), StringComparison.Ordinal);

    [Theory]
    [InlineData("var o = p.StandardOutput.ReadToEnd(); p.WaitForExit(); return o;", nameof(Verdict.Unsafe))]
    [InlineData("var o = p.StandardOutput.ReadToEnd(); var e = p.StandardError.ReadToEnd(); p.WaitForExit(); return o;", nameof(Verdict.Unsafe))]
    [InlineData("p.BeginOutputReadLine(); p.BeginErrorReadLine(); if (!p.WaitForExit(5000)) p.Kill(); return null;", nameof(Verdict.Safe))]
    [InlineData("p.BeginOutputReadLine(); if (info.RedirectStandardError) p.BeginErrorReadLine(); if (!p.WaitForExit(5000)) p.Kill(); return null;", nameof(Verdict.Safe))]
    [InlineData("p.BeginOutputReadLine(); if (!p.WaitForExit(5000)) p.Kill(); return null;", nameof(Verdict.NotJudged))]
    [InlineData("p.WaitForExit(); return null;", nameof(Verdict.NotApplicable))]
    public void Reading_the_output_proves_it_is_captured_when_the_settings_come_from_elsewhere(string rest, string expected) =>
        Assert.Equal(expected, Site($"using var p = Process.Start(info); {rest}", "FileName = \"x\"").Verdict.ToString());

    [Fact]
    public void A_program_that_is_set_up_elsewhere_and_kept_in_a_field_is_not_judged() =>
        Assert.StartsWith("The program is kept in a field", Site("kept.Start(); kept.BeginOutputReadLine(); kept.WaitForExit(); return null;", "FileName = \"x\"").Reason, StringComparison.Ordinal);

    [Fact]
    public void Code_on_different_paths_is_not_put_in_order()
    {
        var site = Site("""
            using var p = Process.Start(info);
            if (token.IsCancellationRequested) { var all = p.StandardOutput.ReadToEnd(); p.WaitForExit(); return all; }
            var o = p.StandardOutput.ReadToEndAsync();
            if (!o.Wait(5000) || !p.WaitForExit(5000)) return null;
            return o.Result;
            """, "RedirectStandardOutput = true");
        Assert.StartsWith("On one path, nothing limits how long it waits", Assert.Single(site.Problems), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("p.WaitForExit(-1);")]
    [InlineData("p.WaitForExit(Timeout.Infinite);")]
    [InlineData("await p.WaitForExitAsync(CancellationToken.None);")]
    [InlineData("await p.WaitForExitAsync(default);")]
    public void A_limit_that_never_ends_is_no_limit(string wait) =>
        Assert.StartsWith("Nothing limits", Assert.Single(Site($"using var p = Process.Start(info); p.BeginOutputReadLine(); {wait} return null;", "RedirectStandardOutput = true").Problems), StringComparison.Ordinal);

    [Theory]
    [InlineData("using var limit = new CancellationTokenSource(5000); await p.WaitForExitAsync(limit.Token);")]
    [InlineData("using var limit = CancellationTokenSource.CreateLinkedTokenSource(token); limit.CancelAfter(5000); await p.WaitForExitAsync(limit.Token);")]
    [InlineData("await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));")]
    public void Limits_set_in_the_method_count(string wait) =>
        Assert.Equal(Verdict.Safe, Site($"using var p = Process.Start(info); p.BeginOutputReadLine(); p.BeginErrorReadLine(); {wait} return null;").Verdict);

    [Fact]
    public void Cleaning_up_after_a_limit_needs_no_limit_of_its_own() =>
        Assert.Equal(Verdict.Safe, Site("""
            using var p = Process.Start(info); p.BeginOutputReadLine(); p.BeginErrorReadLine();
            if (!p.WaitForExit(5000)) { p.Kill(); }
            p.WaitForExit();
            return null;
            """).Verdict);

    [Theory]
    [InlineData("using var p = Process.Start(info); p.BeginOutputReadLine(); p.BeginErrorReadLine(); p.WaitForExit(longest); return null;")]
    [InlineData("kept = Process.Start(info); kept.BeginOutputReadLine(); kept.BeginErrorReadLine(); if (kept.WaitForExit(100)) throw new Exception(); return null;")]
    [InlineData("using var p = Process.Start(info); _ = Task.Run(() => p.Kill()); p.BeginOutputReadLine(); p.BeginErrorReadLine(); p.WaitForExit(); return null;")]
    public void A_limit_that_may_be_infinite_or_is_kept_elsewhere_is_not_judged(string body) =>
        Assert.Equal(Verdict.NotJudged, Site(body).Verdict);

    [Fact]
    public void Output_that_is_only_sometimes_captured_is_not_judged() =>
        Assert.Equal(Verdict.NotJudged, Site("using var p = Process.Start(info); p.WaitForExit(); return null;", "RedirectStandardOutput = capture").Verdict);

    [Fact]
    public void Reads_that_were_started_with_a_limit_end_with_it()
    {
        const string Start = "using var p = Process.Start(info); using var cts = new CancellationTokenSource(); cts.CancelAfter(5000);";
        Assert.Equal(Verdict.Safe, Site(Start + """
            var o = p.StandardOutput.ReadToEndAsync(cts.Token); var e = p.StandardError.ReadToEndAsync(cts.Token);
            await Task.WhenAll(o, e, p.WaitForExitAsync(cts.Token)).ConfigureAwait(false);
            return await o + await e;
            """).Verdict);
        // One read without the token is enough to wait for good.
        Assert.Equal(Verdict.Unsafe, Site(Start + """
            var o = p.StandardOutput.ReadToEndAsync(cts.Token); var e = p.StandardError.ReadToEndAsync();
            await Task.WhenAll(o, e, p.WaitForExitAsync(cts.Token));
            return await o + await e;
            """).Verdict);
    }

    [Theory]
    [InlineData("five", true)]
    [InlineData("Minute", true)]
    [InlineData("unset", false)]
    [InlineData("never", false)]
    public void A_limit_kept_in_a_field_counts_only_when_its_value_is_known(string limit, bool known) =>
        Assert.Equal(known ? Verdict.Safe : Verdict.NotJudged, Site($"using var p = Process.Start(info); p.BeginOutputReadLine(); p.BeginErrorReadLine(); if (!p.WaitForExit({limit})) p.Kill(); return null;").Verdict);

    [Fact]
    public void Output_that_is_only_sometimes_read_is_reported()
    {
        var site = Site("using var p = Process.Start(info); if (capture) { p.BeginOutputReadLine(); p.BeginErrorReadLine(); } if (!p.WaitForExit(5000)) p.Kill(); return null;");
        Assert.Equal(Verdict.Unsafe, site.Verdict);
        Assert.All(site.Problems, p => Assert.StartsWith("On one path, it captures", p, StringComparison.Ordinal));
        Assert.Equal(2, site.Problems.Count);
        Assert.Equal(Verdict.Safe, Site("using var p = Process.Start(info); if (capture) { p.BeginOutputReadLine(); } else { p.StandardOutput.ReadToEndAsync(); } p.BeginErrorReadLine(); if (!p.WaitForExit(5000)) p.Kill(); return null;").Verdict);
    }

    [Fact]
    public void Two_programs_in_one_method_are_not_mixed_up()
    {
        // The second program's output is never read, which the first one's reads must not hide.
        Assert.Equal(Verdict.NotJudged, Site("""
            using var other = Process.Start(info); using var p = Process.Start(info);
            p.BeginOutputReadLine(); p.BeginErrorReadLine();
            if (!p.WaitForExit(5000)) p.Kill();
            if (!other.WaitForExit(5000)) other.Kill();
            return null;
            """).Verdict);
        // A limit on one program does not limit the other.
        foreach (var read in new[] { "using var p = Process.Start(info); return p.StandardOutput.ReadToEnd();", "if (capture) { var p = Process.Start(info); p.StandardOutput.ReadToEnd(); } other.WaitForExit(5000); return null;" })
        {
            var site = Site("using var other = Process.Start(\"x\"); other.WaitForExit(5000); " + read, "RedirectStandardOutput = true");
            Assert.Equal("Nothing limits how long it waits, so a stuck program blocks it for good.", Assert.Single(site.Problems));
        }
    }

    [Fact]
    public void Reading_one_line_is_neither_reading_to_the_end_nor_emptying_the_stream() =>
        Assert.Equal(Verdict.NotJudged, Site("""
            var p = Process.Start(info);
            var ready = p.StandardOutput.ReadLineAsync();
            if (!ready.Wait(5000)) { p.Kill(); throw new Exception(p.StandardError.ReadToEnd()); }
            return new Lazy<Process>(p);
            """).Verdict);

    [Fact]
    public void Each_local_function_is_its_own_method_and_same_named_types_do_not_count()
    {
        var compilation = Compile("""
            class Fake { public static Fake Start() => null; public void WaitForExit() { } }
            class C
            {
                void M()
                {
                    Fake.Start().WaitForExit();
                    void Inner() { using var p = Process.Start(new ProcessStartInfo("git") { RedirectStandardOutput = true }); p.WaitForExit(); }
                    Inner();
                }
            }
            """, Framework);
        var site = Assert.Single(ProcessRule.Check(compilation, TestContext.Current.CancellationToken)!);
        Assert.Equal(("C.Inner", 2), (site.Method, site.Problems.Count));
    }

    [Fact]
    public void Code_whose_references_did_not_load_is_never_called_clean()
    {
        Assert.Null(ProcessRule.Check(Compile("class C { }", []), TestContext.Current.CancellationToken));
        var result = new CheckResult([], ["App"], 0);
        Assert.Equal(2, result.ExitCode);
        Assert.Contains("NOT CHECKED", CheckCommand.ToText(result, "."), StringComparison.Ordinal);
    }

    [Fact]
    public void The_report_names_a_safe_method_to_reuse()
    {
        var root = Path.GetFullPath("repo");
        var result = new CheckResult(
        [
            new(Path.Combine(root, "A.cs"), 7, "A.Bad", Verdict.Unsafe, ["It hangs."]),
            new(Path.Combine(root, "B.cs"), 9, "B.Good", Verdict.Safe, []),
        ], [], 1);
        var text = CheckCommand.ToText(result, root);
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("1 of the 2 methods", text, StringComparison.Ordinal);
        Assert.Contains("A.cs:7  A.Bad", text, StringComparison.Ordinal);
        Assert.Contains("Reuse one", text, StringComparison.Ordinal);
        Assert.Contains("B.cs:9  B.Good", text, StringComparison.Ordinal);
        Assert.Contains("\"verdict\": \"Unsafe\"", CheckCommand.ToJson(result, root), StringComparison.Ordinal);
    }

    /// <summary>End to end, on Imara's own project: the program starts, loads a real project through MSBuild and reports on it.</summary>
    [Fact]
    public void Imara_checks_its_own_project()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "Imara.slnx")))
        {
            root = root.Parent!;
        }

        var result = CommandRunner.Run("dotnet",
            [Path.Combine(AppContext.BaseDirectory, "imara-check.dll"), "check", Path.Combine(root.FullName, "src", "Imara", "Imara.csproj")], TimeSpan.FromMinutes(2));

        Assert.NotNull(result);
        Assert.True(result.Succeeded, result.Output + result.Error);
        Assert.Contains("No problems found", result.Output, StringComparison.Ordinal);
    }
}
