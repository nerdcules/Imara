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
            class C
            {
                static readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(5) };
                HttpResponseMessage kept;
                static Task Use(Stream s) => Task.CompletedTask;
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
    [InlineData(Get + "await r.Content.LoadIntoBufferAsync(cts.Token); return await r.Content.ReadAsStringAsync();")]
    [InlineData(Open + "using var both = CancellationTokenSource.CreateLinkedTokenSource(token); both.CancelAfter(5000); await s.CopyToAsync(Stream.Null, both.Token); return null;")]
    public void A_limit_on_the_read_makes_it_safe(string body) => Assert.Equal(Verdict.Safe, Assert.Single(Check(Timed + body)).Verdict);

    [Theory]
    [InlineData(Open + "await s.CopyToAsync(Stream.Null, token); return null;", "The caller decides")]
    [InlineData(Get + "return r;", "handed to other code")]
    [InlineData(Get + "kept = r; return null;", "handed to other code")]
    [InlineData(Open + "await Use(s); return null;", "handed to other code")]
    [InlineData("return http.GetStreamAsync(url);", "handed to other code")]
    [InlineData(Get + "token.Register(() => r.Dispose()); return await r.Content.ReadAsStringAsync();", "alongside")]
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

    [Fact]
    public void Looking_only_at_the_headers_is_not_a_download() =>
        Assert.Equal(Verdict.NotApplicable, Assert.Single(Check(Get + "return r.Content.Headers.ContentLength;")).Verdict);

    [Fact]
    public void Downloads_get_a_section_of_their_own_in_the_text()
    {
        var text = CheckCommand.ToText(new CheckResult([new CheckedMethod("/r/a.cs", 3, "A.B", Verdict.Unsafe, ["x"], null, Job.Download)], [], 0), "/r");
        Assert.Contains("No problems found in the 0 method(s) that run a program", text);
        Assert.Contains("1 of the 1 methods that download something as a stream can hang:", text);
        Assert.Contains("Give each read a token", text);
    }
}
