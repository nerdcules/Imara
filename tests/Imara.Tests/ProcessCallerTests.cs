using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Imara.Tests;

public class ProcessCallerTests
{
    private const string Body = "using var p = Process.Start(new ProcessStartInfo(\"git\") { RedirectStandardOutput = true }); var o = await p.StandardOutput.ReadToEndAsync(t); await p.WaitForExitAsync(t); return o; }\n";
    private const string Run = "async Task<string> Run(CancellationToken t = default) { " + Body;
    private const string TimedCall = "async Task A() { using var c = new CancellationTokenSource(5000); await Run(c.Token); }\n";

    [Theory]
    [InlineData("private " + Run + "async Task A() { await Run(); }", "Unsafe")]
    [InlineData("public " + Run + "async Task A() { await Run(CancellationToken.None); }", "Unsafe")]
    [InlineData("private " + Run + "void A() { Run().GetAwaiter().GetResult(); }", "Unsafe")]
    [InlineData("private " + Run + TimedCall, "Safe")]
    [InlineData("private " + Run + TimedCall + "async Task B() { await Run(); }", "Unsafe")]
    [InlineData("private " + Run, "NotJudged")] // nobody calls it
    [InlineData("public " + Run + TimedCall, "NotJudged")] // somebody else may call it too
    [InlineData("private " + Run + "async Task A(CancellationToken t) { await Run(t); }", "NotJudged")]
    [InlineData("private " + Run + "async Task A(CancellationToken t) { await Run(t); } async Task B() { await A(default); }", "Unsafe")]
    [InlineData("private " + Run + "readonly CancellationTokenSource closing = new(); async Task A() { await Run(closing.Token); }", "NotJudged")]
    [InlineData("private " + Run + "async Task A() { await Task.WhenAny(Run(), Task.Delay(5000)); }", "NotJudged")]
    [InlineData("private async Task<string> Run(CancellationToken t) { using var stop = t.Register(() => { }); " + Body + "async Task A() { await Run(default); }", "Unsafe")]
    [InlineData("private async Task<string> Run(CancellationToken t) { Process p2 = null; using var stop = t.Register(() => p2.Kill()); " + Body + TimedCall, "NotJudged")] // still something alongside
    public void The_callers_tell_when_the_limit_is_theirs(string members, string verdict)
    {
        var site = Check(members);
        Assert.Equal(verdict, site.Verdict.ToString());
        Assert.All(site.Problems, p => Assert.StartsWith("The call on line ", p));
    }

    [Fact]
    public void A_limit_that_the_method_wastes_is_not_blamed_on_the_caller()
    {
        var site = Check("private async Task Run(CancellationToken t) { using var p = Process.Start(new ProcessStartInfo(\"git\") { RedirectStandardOutput = true }); p.BeginOutputReadLine(); try { await p.WaitForExitAsync(t); } catch (OperationCanceledException) { } p.WaitForExit(); }\n" + TimedCall);
        Assert.Equal(Verdict.Unsafe, site.Verdict);
        Assert.StartsWith("When its time limit runs out, it does not stop the program", Assert.Single(site.Problems), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("if (!await p.EndsWithin(5000)) return; await o; ", "NotJudged")] // it may well stop the program
    [InlineData("await o; await p.EndsWithin(5000); ", "Unsafe")] // too late
    public void An_extension_method_of_the_project_may_end_the_program(string rest, string verdict) => Assert.Equal(verdict, Check(
        "private async Task Run(CancellationToken t) { using var p = Process.Start(new ProcessStartInfo(\"git\") { RedirectStandardOutput = true }); var o = p.StandardOutput.ReadToEndAsync(t); " + rest + "}\n"
        + "async Task A() { await Run(default); } }\nstatic class E { public static Task<bool> EndsWithin(this Process p, int limit) => null; ").Verdict.ToString());

    [Fact]
    public void A_call_further_up_is_said_to_lead_here() => Assert.StartsWith("The call on line 5 leads here with no time limit.",
        Assert.Single(Check("private " + Run + "async Task A(CancellationToken t) { await Run(t); }\nasync Task B() { await A(default); }").Problems), StringComparison.Ordinal);

    [Theory]
    [InlineData("await a.Get(default);", "Unsafe")]
    [InlineData("using var c = new System.Threading.CancellationTokenSource(5000); await a.Get(c.Token);", "NotJudged")] // others may call a public method too
    public async Task Callers_in_another_project_count(string call, string verdict)
    {
        using var workspace = new AdhocWorkspace();
        var options = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary);
        var library = workspace.AddProject("lib", LanguageNames.CSharp).WithCompilationOptions(options).WithMetadataReferences(ProcessRuleTests.Framework).AddDocument("l.cs",
            "using System.Diagnostics; using System.Threading; using System.Threading.Tasks; public class Api { public async Task<string> Get(CancellationToken t) { " + Body + "}", filePath: "/r/l.cs").Project;
        var app = library.Solution.AddProject("app", "app", LanguageNames.CSharp).WithCompilationOptions(options).WithMetadataReferences(ProcessRuleTests.Framework).AddProjectReference(new ProjectReference(library.Id))
            .AddDocument("a.cs", "class C { static async System.Threading.Tasks.Task M(Api a) { " + call + " } }", filePath: "/r/a.cs").Project;
        Assert.Empty((await app.GetCompilationAsync(TestContext.Current.CancellationToken))!.GetDiagnostics(TestContext.Current.CancellationToken).Where(d => d.Severity == DiagnosticSeverity.Error));
        var site = Assert.Single((await CheckCommand.CheckAsync(app.Solution.Projects, false, TestContext.Current.CancellationToken)).Sites);
        Assert.Equal(verdict, site.Verdict.ToString());
        Assert.All(site.Problems, p => Assert.StartsWith("The call on line 1 of r/a.cs gives it no time limit.", p));
    }

    private static CheckedMethod Check(string members)
    {
        var compilation = CSharpCompilation.Create("t", [CSharpSyntaxTree.ParseText("using System; using System.Diagnostics; using System.Threading; using System.Threading.Tasks;\npublic class C {\n" + members + "}",
            path: "t.cs", cancellationToken: TestContext.Current.CancellationToken)], ProcessRuleTests.Framework, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        Assert.Empty(compilation.GetDiagnostics(TestContext.Current.CancellationToken).Where(d => d.Severity == DiagnosticSeverity.Error));
        return Assert.Single(ProcessRule.Check(compilation, TestContext.Current.CancellationToken)!);
    }
}
