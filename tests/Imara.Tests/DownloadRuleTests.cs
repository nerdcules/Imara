using Imara;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Imara.Tests;

/// <summary>What ends a stalled download was measured on .NET 10 against a server that sends half an answer and then nothing.</summary>
public sealed class DownloadRuleTests
{
    private const string Get = "using var r = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);\n";
    private const string Timed = "using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));\n";
    private const string Open = Get + "using var s = await r.Content.ReadAsStreamAsync();\n";

    private static IReadOnlyList<CheckedMethod> Check(string body)
    {
        var compilation = CSharpCompilation.Create("t", [CSharpSyntaxTree.ParseText($$"""
            using System; using System.IO; using System.Net.Http; using System.Net.Http.Json; using System.Text.Json; using System.Threading; using System.Threading.Tasks;
            class Limited(Stream inner) : MemoryStream { public override int Read(byte[] b, int o, int n) => inner.ReadAsync(b, o, n).WaitAsync(TimeSpan.FromSeconds(5)).Result; }
            class Counted(Stream inner) : MemoryStream { long n; public override int Read(byte[] b, int o, int c) { var got = inner.Read(b, o, c); n += got; Check(); return got; } void Check() { if (n > 99) throw new IOException(); } }
            class C
            {
                static Stream Wrap(Stream s) => new Limited(s);
                static readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(5) };
                HttpResponseMessage kept;
                protected virtual Task Use(Stream s) => Task.CompletedTask;
                static async Task<byte[]> All(Stream s, CancellationToken t = default) { var m = new MemoryStream(); await s.CopyToAsync(m, t); return m.ToArray(); }
                static Task<byte[]> Through(HttpResponseMessage r, CancellationToken t) => All(r.Content.ReadAsStream(), t);
                static async Task<byte[]> Own(Stream s) { using var c = new CancellationTokenSource(500); return await All(s, c.Token); }
                static HttpResponseMessage Good(HttpResponseMessage r) { r.EnsureSuccessStatusCode(); return r; }
                static void Note(HttpResponseMessage r) => Console.WriteLine(r.StatusCode);
                static async Task Again(Stream s, int n) { if (n > 0) await Again(s, n - 1); else await s.ReadAsync(new byte[9]); }
                static int Sync(Stream s) => s.ReadByte();
                Task Keep(HttpResponseMessage r) { kept = r; return Task.CompletedTask; }
                static Task<T> Retry<T>(Func<Task<T>> what) => what();
                async Task<object> M(string url, CancellationToken token)
                {
                    await Task.Yield();
                    {{body}}
                }
            }
            """, path: "t.cs", cancellationToken: TestContext.Current.CancellationToken)], ProcessRuleTests.Framework, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        Assert.Empty(compilation.GetDiagnostics(TestContext.Current.CancellationToken).Where(d => d.Severity == DiagnosticSeverity.Error));
        return DownloadRule.Check(compilation, TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData(Get + "return await r.Content.ReadAsStringAsync();")]
    [InlineData(Get + "await r.Content.CopyToAsync(Stream.Null); return null;")]
    [InlineData(Get + "return await r.Content.ReadFromJsonAsync<object>();")]
    [InlineData(Get + "return r.Content.ReadAsStringAsync().Result;")]
    [InlineData(Open + "await s.CopyToAsync(Stream.Null); return null;")]
    [InlineData(Open + "var b = new byte[9]; while (await s.ReadAsync(b) > 0) { } return null;")]
    [InlineData(Open + "using var q = new StreamReader(s); return await q.ReadToEndAsync();")]
    [InlineData(Open + "using var q = new StreamReader(s); while (!q.EndOfStream) { await q.ReadLineAsync(token); } return null;")]
    [InlineData(Open + "return await JsonSerializer.DeserializeAsync<object>(s);")]
    [InlineData("return await (await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead)).Content.ReadAsStringAsync();")]
    [InlineData("var t = http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead); var r = t.Result; r.EnsureSuccessStatusCode(); r.Content.ReadAsStream().CopyTo(Stream.Null); return null;")]
    [InlineData("HttpResponseMessage r; r = await http.SendAsync(new HttpRequestMessage(), HttpCompletionOption.ResponseHeadersRead); return await r.Content.ReadAsByteArrayAsync();")]
    [InlineData("var r = await Retry(() => http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead)); return await r.Content.ReadAsStringAsync();")]
    [InlineData("using var s = await http.GetStreamAsync(url); await s.CopyToAsync(Stream.Null); return null;")]
    public void A_read_without_a_limit_of_its_own_can_hang(string body)
    {
        var site = Assert.Single(Check(body));
        Assert.Equal((Verdict.Unsafe, Job.Download, "C.M"), (site.Verdict, site.Job, site.Method));
        Assert.StartsWith("The client's time limit ends when the headers are in.", Assert.Single(site.Problems));
    }

    [Theory]
    [InlineData("using var r = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cts.Token); return await r.Content.ReadAsStringAsync();")]
    [InlineData("using var r = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cts.Token); using var s = await r.Content.ReadAsStreamAsync(cts.Token); await s.CopyToAsync(Stream.Null); return null;")]
    [InlineData("using var s = await http.GetStreamAsync(url, token); await s.CopyToAsync(Stream.Null); return null;")]
    public void A_token_given_only_to_the_request_does_not_help(string body) =>
        Assert.StartsWith("The token is given to the request but not to the read on line ", Assert.Single(Assert.Single(Check(Timed + body)).Problems));

    [Theory]
    [InlineData(Get + "return await r.Content.ReadAsStringAsync(cts.Token);")]
    [InlineData(Get + "await r.Content.CopyToAsync(Stream.Null).WaitAsync(TimeSpan.FromSeconds(5)); return null;")]
    [InlineData(Open + "await s.CopyToAsync(Stream.Null, cts.Token); return null;")]
    [InlineData(Open + "var b = new byte[9]; while (await s.ReadAsync(b, cts.Token).ConfigureAwait(false) > 0) { } return null;")]
    [InlineData(Open + "using var q = new StreamReader(s); return await q.ReadLineAsync(cts.Token);")]
    [InlineData(Open + "return await JsonSerializer.DeserializeAsync<object>(s, cancellationToken: cts.Token);")]
    [InlineData(Open + "await foreach (var x in JsonSerializer.DeserializeAsyncEnumerable<object>(s).WithCancellation(cts.Token)) { } return null;")]
    [InlineData(Open + "token = cts.Token; await s.CopyToAsync(Stream.Null, token); return null;")]
    [InlineData("using var c = new HttpClient { Timeout = Timeout.InfiniteTimeSpan }; using var s = await c.GetStreamAsync(url); await s.CopyToAsync(Stream.Null, cts.Token); return null;")]
    [InlineData(Get + "await r.Content.LoadIntoBufferAsync(cts.Token); return await r.Content.ReadAsStringAsync();")]
    [InlineData(Open + "using var both = CancellationTokenSource.CreateLinkedTokenSource(token); both.CancelAfter(5000); await s.CopyToAsync(Stream.Null, both.Token); return null;")]
    public void A_limit_on_the_read_makes_it_safe(string body) => Assert.Equal(Verdict.Safe, Assert.Single(Check(Timed + body)).Verdict);

    [Theory]
    [InlineData(Open + "await s.CopyToAsync(Stream.Null, token); return null;", "The caller decides")]
    [InlineData(Timed + Open + "cts.CancelAfter(Timeout.InfiniteTimeSpan); await s.CopyToAsync(Stream.Null, cts.Token); return null;", "The caller decides")]
    [InlineData(Get + "return r;", "handed to other code")]
    [InlineData(Open + "using var own = new Limited(s); own.CopyTo(Stream.Null); return null;", "handed to other code")]
    [InlineData(Timed + Open + "using var own = new Counted(s); await own.CopyToAsync(Stream.Null, cts.Token); return null;", "handed to other code")]
    [InlineData(Open + "Wrap(s).CopyTo(Stream.Null); return null;", "handed to other code")]
    [InlineData(Get + "kept = r; return null;", "handed to other code")]
    [InlineData(Open + "await Use(s); return null;", "handed to other code")]
    [InlineData("return http.GetStreamAsync(url);", "handed to other code")]
    [InlineData(Get + "token.Register(() => r.Dispose()); return await r.Content.ReadAsStringAsync();", "alongside")]
    [InlineData("using var c = new HttpClient { Timeout = Timeout.InfiniteTimeSpan }; using var q = new StreamReader(await c.GetStreamAsync(url)); while (await q.ReadLineAsync() is not null) { } return null;", "meant to stay open")]
    [InlineData(Timed + Open + "var t = cts.Token; t = token; await s.CopyToAsync(Stream.Null, t); return null;", "The caller decides")]
    [InlineData("var q = new HttpRequestMessage(); q.Headers.Add(\"Accept\", \"text/event-stream\"); using var r = await http.SendAsync(q, HttpCompletionOption.ResponseHeadersRead); return await r.Content.ReadAsStringAsync();", "meant to stay open")]
    public void What_other_code_decides_is_not_judged(string body, string reason)
    {
        var site = Assert.Single(Check(body));
        Assert.Equal(Verdict.NotJudged, site.Verdict);
        Assert.Contains(reason, site.Reason);
    }

    [Theory]
    [InlineData("using var r = await http.GetAsync(url); return await r.Content.ReadAsStringAsync();")]
    [InlineData("using var r = await http.GetAsync(url, HttpCompletionOption.ResponseContentRead); return await r.Content.ReadAsStringAsync();")]
    [InlineData("return await http.GetStringAsync(url);")]
    public void The_clients_time_limit_covers_an_answer_that_is_read_at_once(string body) => Assert.Empty(Check(body));

    [Theory]
    [InlineData(Open + "return await All(s);", "Unsafe")]
    [InlineData(Open + "return await All(s, cts.Token);", "Safe")]
    [InlineData(Open + "return await All(s, token);", "NotJudged")]
    [InlineData(Open + "return await All(t: cts.Token, s: s);", "Safe")]
    [InlineData(Open + "return await All(s).WaitAsync(TimeSpan.FromSeconds(5));", "Safe")]
    [InlineData(Open + "return await All(s, token).WaitAsync(TimeSpan.FromSeconds(5));", "Safe")]
    [InlineData(Open + "return await Own(s);", "Safe")]
    [InlineData(Open + "return Sync(s);", "Unsafe")]
    [InlineData(Open + "await Again(s, 3); return null;", "Unsafe")]
    [InlineData(Get + "return await Through(r, cts.Token);", "Safe")]
    [InlineData(Get + "return await Through(r, default);", "Unsafe")]
    [InlineData(Get + "return await Good(r).Content.ReadAsStringAsync();", "Unsafe")]
    [InlineData(Get + "var g = Good(r); return await g.Content.ReadAsStringAsync(cts.Token);", "Safe")]
    [InlineData(Get + "Note(r); return await r.Content.ReadAsStringAsync(cts.Token);", "Safe")]
    [InlineData(Get + "Note(r); return null;", "NotApplicable")]
    [InlineData(Get + "await Keep(r); return null;", "NotJudged")]
    [InlineData(Get + "return await Local(r); async Task<string> Local(HttpResponseMessage x) => await x.Content.ReadAsStringAsync();", "Unsafe")]
    public void It_follows_the_answer_into_methods_of_the_same_project(string body, string verdict) => Assert.Equal(verdict, Assert.Single(Check(Timed + body)).Verdict.ToString());

    [Fact]
    public void A_stream_of_the_project_that_only_counts_adds_no_limit() =>
        Assert.Equal(Verdict.Unsafe, Assert.Single(Check(Open + "using var own = new Counted(s); own.CopyTo(Stream.Null); return null;")).Verdict);

    private const string Fetch = "Task<string> Fetch(string u, CancellationToken t = default) { using var r = await http.GetAsync(u, HttpCompletionOption.ResponseHeadersRead, t); return await r.Content.ReadAsStringAsync(t); }\n";
    private const string TimedCall = "async Task A() { using var c = new CancellationTokenSource(5000); await Fetch(\"u\", c.Token); }\n";

    [Theory]
    [InlineData("private async " + Fetch + "async Task A() { await Fetch(\"u\"); }", "Unsafe")]
    [InlineData("public async " + Fetch + "async Task A() { await Fetch(\"u\"); }", "Unsafe")]
    [InlineData("private async " + Fetch + "async Task A() { await Fetch(\"u\", CancellationToken.None); }", "Unsafe")]
    [InlineData("private async " + Fetch + TimedCall, "Safe")]
    [InlineData("private async " + Fetch + "async Task A() { await Fetch(\"u\").WaitAsync(TimeSpan.FromSeconds(5)); }", "Safe")]
    [InlineData("private async " + Fetch + TimedCall + "async Task B() { await Fetch(\"u\"); }", "Unsafe")]
    [InlineData("public async " + Fetch + TimedCall, "NotJudged")] // somebody else may call it too
    [InlineData("private async " + Fetch + TimedCall + "Func<string, CancellationToken, Task<string>> F() => Fetch;", "NotJudged")]
    [InlineData("private async " + Fetch + "async Task A(CancellationToken t) { await Fetch(\"u\", t); }", "NotJudged")]
    [InlineData("private async " + Fetch + "async Task A(CancellationToken t) { await Fetch(\"u\", t); } async Task B() { await A(default); }", "Unsafe")]
    [InlineData("private async " + Fetch + "private Task A(CancellationToken t) => Fetch(\"u\", t); async Task B() { using var c = new CancellationTokenSource(5000); await A(c.Token); }", "Safe")]
    [InlineData("private async " + Fetch + "public Task A(CancellationToken t) => Fetch(\"u\", t); async Task B() { using var c = new CancellationTokenSource(5000); await A(c.Token); }", "NotJudged")] // A is open to others
    [InlineData("async Task Fetch(CancellationToken t) { using var c = CancellationTokenSource.CreateLinkedTokenSource(t); c.CancelAfter(5000); t = c.Token; using var s = await http.GetStreamAsync(\"u\", t); await s.CopyToAsync(System.IO.Stream.Null, t); } Task A() => Fetch(default);", "Safe")]
    [InlineData("private async " + Fetch + "Task A() => Fetch(\"u\");", "NotJudged")]
    [InlineData("private async " + Fetch + "Task A() => Fetch(\"u\"); async Task B() { await A(); }", "Unsafe")]
    [InlineData("private async " + Fetch + "async Task A() { await Task.WhenAny(Fetch(\"u\"), Task.Delay(5000)); }", "NotJudged")]
    [InlineData("private async " + Fetch + "async Task A(CancellationToken t) { await Fetch(\"u\", t); } void B() { Task.Run(() => A(default)).Wait(5000); }", "NotJudged")]
    [InlineData("private async " + Fetch + "async Task A(CancellationToken t) { await Fetch(\"u\", t); } async Task B() { await A(default).WaitAsync(TimeSpan.FromSeconds(5)); }", "Safe")]
    [InlineData("private async " + Fetch + "async Task A() { while (true) await A(); }", "NotJudged")]
    [InlineData("async Task<string> I.Fetch(string u, CancellationToken t) { using var r = await http.GetAsync(u, HttpCompletionOption.ResponseHeadersRead, t); return await r.Content.ReadAsStringAsync(t); } async Task A(I i) { await i.Fetch(\"u\"); }", "NotJudged")]
    [InlineData("public async " + Fetch + "async Task A(I i) { await i.Fetch(\"u\"); }", "Unsafe")]
    [InlineData("public async " + Fetch + "async Task A(I i) { await i.Fetch(\"u\"); } class D : I { public Task<string> Fetch(string u, CancellationToken t) => null; }", "NotJudged")]
    public void The_callers_tell_when_the_limit_is_theirs(string members, string verdict)
    {
        var compilation = CSharpCompilation.Create("t", [CSharpSyntaxTree.ParseText($$"""
            using System; using System.Net.Http; using System.Threading; using System.Threading.Tasks;
            public interface I { Task<string> Fetch(string u, CancellationToken t = default); }
            public class C {{(members.Contains("I i") ? ": I" : "")}} { static readonly HttpClient http = new(); {{members}} }
            """, path: "t.cs", cancellationToken: TestContext.Current.CancellationToken)], ProcessRuleTests.Framework, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        Assert.Empty(compilation.GetDiagnostics(TestContext.Current.CancellationToken).Where(d => d.Severity == DiagnosticSeverity.Error));
        var site = Assert.Single(DownloadRule.Check(compilation, TestContext.Current.CancellationToken));
        Assert.Equal(verdict, site.Verdict.ToString());
        Assert.All(site.Problems, p => Assert.StartsWith("The call on line ", p));
    }

    [Fact]
    public void A_read_that_cannot_be_resolved_is_not_passed_over()
    {
        const string code = "class C { static async System.Threading.Tasks.Task M(System.Net.Http.HttpClient h, Missing m) { using var c = new System.Threading.CancellationTokenSource(5000); using var s = await h.GetStreamAsync(\"u\"); await s.ReadAsync(new byte[9], c.Token); await s.ReadAsync(m.Buffer, m.Token); } }";
        var compilation = CSharpCompilation.Create("t", [CSharpSyntaxTree.ParseText(code, path: "t.cs", cancellationToken: TestContext.Current.CancellationToken)], ProcessRuleTests.Framework, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        Assert.Equal(Verdict.NotJudged, Assert.Single(DownloadRule.Check(compilation, TestContext.Current.CancellationToken)).Verdict);
    }

    [Theory] // measured in Edge: on .NET 8 the client's limit covers GetStreamAsync, on .NET 10 it does not
    [InlineData(8, true, "Microsoft.AspNetCore.Components.WebAssembly")]
    [InlineData(10, false, "Microsoft.AspNetCore.Components.WebAssembly")]
    [InlineData(8, false, "Microsoft.AspNetCore.Components.WebAssembly", "Microsoft.AspNetCore.Http")]
    [InlineData(8, false, "System.Net.Http")]
    public void In_a_browser_the_answer_depends_on_the_version(int version, bool isOld, params string[] references) => Assert.Equal(isOld, DownloadRule.IsOldBrowser(references, version));

    [Fact]
    public void Looking_only_at_the_headers_is_not_a_download() =>
        Assert.Equal(Verdict.NotApplicable, Assert.Single(Check(Get + "return r.Content.Headers.ContentLength;")).Verdict);

    [Fact]
    public async Task Generated_files_are_left_out_and_counted()
    {
        const string code = "class C { static async System.Threading.Tasks.Task M(System.Net.Http.HttpClient h) { using var s = await h.GetStreamAsync(\"u\"); s.CopyTo(System.IO.Stream.Null); } }";
        using var workspace = new AdhocWorkspace();
        var project = workspace.AddProject("p", LanguageNames.CSharp).WithCompilationOptions(new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)).WithMetadataReferences(ProcessRuleTests.Framework)
            .AddDocument("a.cs", code, filePath: "/r/a.cs").Project
            .AddDocument("b.cs", "//----\n// <auto-generated>\n//----\n" + code.Replace("class C", "class D"), filePath: "/r/b.cs").Project
            .AddDocument("e.g.cs", code.Replace("class C", "class E"), filePath: "/r/e.g.cs").Project;
        var result = await CheckCommand.CheckAsync([project], false, TestContext.Current.CancellationToken);
        Assert.Equal("/r/a.cs", Assert.Single(result.Unsafe).File);
        Assert.Equal(2, result.GeneratedSkipped);
        Assert.Null(result.Suggested); // that is for programs
        Assert.Contains("Left out 2 method(s)", CheckCommand.ToText(result, "/r"));
    }

    [Theory]
    [InlineData("await Lib.Save.To(s, default);", "Unsafe")]
    [InlineData("using var c = new System.Threading.CancellationTokenSource(5000); await Lib.Save.To(s, c.Token);", "Safe")]
    [InlineData("new Lib.Counted(s).CopyTo(System.IO.Stream.Null);", "Unsafe")]
    [InlineData("new Lib.Limited(s).CopyTo(System.IO.Stream.Null);", "NotJudged")]
    public async Task It_follows_the_answer_into_another_project(string body, string verdict)
    {
        using var workspace = new AdhocWorkspace();
        var options = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary);
        var library = workspace.AddProject("lib", LanguageNames.CSharp).WithCompilationOptions(options).WithMetadataReferences(ProcessRuleTests.Framework).AddDocument("l.cs", """
            namespace Lib;
            public static class Save { public static async System.Threading.Tasks.Task To(System.IO.Stream s, System.Threading.CancellationToken t) => await s.CopyToAsync(System.IO.Stream.Null, t); }
            public class Counted(System.IO.Stream inner) : System.IO.MemoryStream { public override int Read(byte[] b, int o, int n) => inner.Read(b, o, n); }
            public class Limited(System.IO.Stream inner) : System.IO.MemoryStream { public override int Read(byte[] b, int o, int n) => inner.ReadAsync(b, o, n).WaitAsync(System.TimeSpan.FromSeconds(5)).Result; }
            """, filePath: "/r/l.cs").Project;
        var app = library.Solution.AddProject("app", "app", LanguageNames.CSharp).WithCompilationOptions(options).WithMetadataReferences(ProcessRuleTests.Framework).AddProjectReference(new ProjectReference(library.Id))
            .AddDocument("a.cs", "class C { static async System.Threading.Tasks.Task M(System.Net.Http.HttpClient h) { using var s = await h.GetStreamAsync(\"u\"); " + body + " } }", filePath: "/r/a.cs").Project;
        Assert.Empty((await app.GetCompilationAsync(TestContext.Current.CancellationToken))!.GetDiagnostics(TestContext.Current.CancellationToken).Where(d => d.Severity == DiagnosticSeverity.Error));
        var result = await CheckCommand.CheckAsync(app.Solution.Projects, false, TestContext.Current.CancellationToken);
        Assert.Equal(verdict, Assert.Single(result.Sites).Verdict.ToString());
    }

    [Theory]
    [InlineData("static async System.Threading.Tasks.Task M(Lib.Api a) { await a.Get(default); }", "Unsafe")]
    [InlineData("static async System.Threading.Tasks.Task M(Lib.IApi a) { await a.Get(); }", "Unsafe")]
    [InlineData("static async System.Threading.Tasks.Task M(Lib.IApi a) { await a.Get(); } class Other : Lib.IApi { public System.Threading.Tasks.Task Get(System.Threading.CancellationToken t) => null; }", "NotJudged")]
    [InlineData("static async System.Threading.Tasks.Task M(Lib.Api a) { using var c = new System.Threading.CancellationTokenSource(5000); await a.Get(c.Token); }", "NotJudged")] // others may call a public method too
    [InlineData("static async System.Threading.Tasks.Task M(Mine a) { await a.Get(default); } class Mine { public System.Threading.Tasks.Task Get(System.Threading.CancellationToken t) => null; }", "NotJudged")]
    public async Task Callers_in_another_project_count(string members, string verdict)
    {
        using var workspace = new AdhocWorkspace();
        var options = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary);
        var library = workspace.AddProject("lib", LanguageNames.CSharp).WithCompilationOptions(options).WithMetadataReferences(ProcessRuleTests.Framework).AddDocument("l.cs", """
            namespace Lib;
            public interface IApi { System.Threading.Tasks.Task Get(System.Threading.CancellationToken t = default); }
            public class Api(System.Net.Http.HttpClient h) : IApi { public async System.Threading.Tasks.Task Get(System.Threading.CancellationToken t) { using var s = await h.GetStreamAsync("u", t); await s.CopyToAsync(System.IO.Stream.Null, t); } }
            """, filePath: "/r/l.cs").Project;
        var app = library.Solution.AddProject("app", "app", LanguageNames.CSharp).WithCompilationOptions(options).WithMetadataReferences(ProcessRuleTests.Framework).AddProjectReference(new ProjectReference(library.Id))
            .AddDocument("a.cs", "class C { " + members + " }", filePath: "/r/a.cs").Project;
        Assert.Empty((await app.GetCompilationAsync(TestContext.Current.CancellationToken))!.GetDiagnostics(TestContext.Current.CancellationToken).Where(d => d.Severity == DiagnosticSeverity.Error));
        var site = Assert.Single((await CheckCommand.CheckAsync(app.Solution.Projects, false, TestContext.Current.CancellationToken)).Sites);
        Assert.Equal(verdict, site.Verdict.ToString());
        Assert.All(site.Problems, p => Assert.StartsWith("The call on line 1 of r/a.cs gives it no time limit.", p));

        // A test may leave out the limit.
        var tested = app.Solution.WithProjectAssemblyName(app.Id, "app").AddMetadataReference(app.Id, CSharpCompilation.Create("xunit.core").ToMetadataReference());
        Assert.Equal(Verdict.NotJudged, Assert.Single((await CheckCommand.CheckAsync(tested.Projects, false, TestContext.Current.CancellationToken)).Sites).Verdict);
    }

    [Fact]
    public void Downloads_get_a_section_of_their_own_in_the_text()
    {
        var text = CheckCommand.ToText(new CheckResult([new CheckedMethod("/r/a.cs", 3, "A.B", Verdict.Unsafe, ["x"], null, Job.Download)], [], 0), "/r");
        Assert.Contains("No problems found in the 0 method(s) that run a program", text);
        Assert.Contains("1 of the 1 methods that download something as a stream can hang:", text);
        Assert.Contains("Give each read a token", text);
    }
}
