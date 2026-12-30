using Xunit;

namespace Imara.Tests;

/// <summary>"Safe" must mean that the method comes back even if the program never ends: a limit that is set but not acted on is no limit.</summary>
public sealed class ProcessLimitTests
{
    private const string Start = "using var p = Process.Start(info); var o = p.StandardOutput.ReadToEndAsync(); var e = p.StandardError.ReadToEndAsync(); ";
    private const string All = " return o.Result + e.Result;";
    private const string Timed = "using var c = new CancellationTokenSource(5000); ";

    private static CheckedMethod Site(string body) => ProcessRuleTests.Site(body);

    [Theory]
    [InlineData("p.WaitForExit(5000);")]
    [InlineData("p.WaitForExit(5000); p.WaitForExit();")]
    [InlineData("if (!p.WaitForExit(5000)) Console.WriteLine(\"slow\");")]
    [InlineData("if (p.WaitForExit(5000)) { Console.WriteLine(\"done\"); }")]
    [InlineData("var ended = p.WaitForExit(5000); Console.WriteLine(\"on\");")]
    [InlineData("var ended = p.WaitForExit(5000); if (!ended) { Console.WriteLine(\"slow\"); }")]
    [InlineData("o.Wait(5000);")]
    [InlineData("Task.WaitAll([o, e], 5000);")]
    [InlineData(Timed + "try { await p.WaitForExitAsync(c.Token); } catch (OperationCanceledException) { }")]
    [InlineData(Timed + "try { await p.WaitForExitAsync(c.Token); } catch { Console.WriteLine(\"slow\"); }")]
    [InlineData(Timed + "try { await p.WaitForExitAsync(c.Token); } finally { p.WaitForExit(); }")]
    public void A_limit_that_runs_out_without_stopping_anything_is_reported(string wait)
    {
        var site = Site(Start + wait + All);
        Assert.StartsWith("When its time limit runs out, it does not stop the program", Assert.Single(site.Problems), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("if (!p.WaitForExit(5000)) p.Kill();")]
    [InlineData("if (!p.WaitForExit(5000)) { try { p.Kill(true); } catch { } }")]
    [InlineData("if (!p.WaitForExit(5000)) return null;")]
    [InlineData("if (!p.WaitForExit(5000)) throw new TimeoutException();")]
    [InlineData("if (p.WaitForExit(5000) == false) { return null; }")]
    [InlineData("if (!p.WaitForExit(5000) || p.ExitCode != 0) return null;")]
    [InlineData("if (p.WaitForExit(5000) && p.ExitCode == 0) { return o.Result; } else { return null; }")]
    [InlineData("var ended = p.WaitForExit(5000); if (!ended) { return null; }")]
    [InlineData("bool ended; ended = p.WaitForExit(5000); if (!ended) { return null; }")]
    [InlineData("p.WaitForExit(5000); if (!p.HasExited) { return null; }")]
    [InlineData("if (!o.Wait(5000) || o.Result != null) { return null; }")]
    [InlineData("if (o.Wait(5000) && o.Result != null) { return null; } p.Kill();")]
    [InlineData("Debug.Assert(p.WaitForExit(5000));")]
    [InlineData("if (!Task.WaitAll([o, e], 5000)) return null;")]
    [InlineData(Timed + "await p.WaitForExitAsync(c.Token);")]
    [InlineData(Timed + "try { await p.WaitForExitAsync(c.Token); } catch (OperationCanceledException) { p.Kill(); }")]
    [InlineData(Timed + "try { await p.WaitForExitAsync(c.Token); } catch (OperationCanceledException) { return null; }")]
    [InlineData(Timed + "try { await p.WaitForExitAsync(c.Token); } catch (InvalidOperationException) { }")]
    [InlineData("await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));")]
    public void A_limit_that_stops_the_program_or_leaves_is_safe(string wait)
    {
        var site = Site(Start + wait + All);
        Assert.Equal((Verdict.Safe, null), (site.Verdict, site.Reason));
    }

    [Fact]
    public void Reading_the_result_only_when_the_program_ended_is_safe() =>
        Assert.Equal(Verdict.Safe, Site(Start + "return p.WaitForExit(5000) ? o.Result + e.Result : null;").Verdict);

    [Fact]
    public void A_limit_whose_effect_is_not_visible_is_not_judged()
    {
        var site = Site(Start + "Note(p.WaitForExit(5000)); static void Note(bool ended) { }" + All);
        Assert.Equal((Verdict.NotJudged, "It is not clear what happens when the time limit runs out."), (site.Verdict, site.Reason));
    }

    [Theory]
    [InlineData("using var c = new CancellationTokenSource(5000);", true)]
    [InlineData("using var c = new CancellationTokenSource(); c.CancelAfter(5000);", true)]
    [InlineData("using var c = CancellationTokenSource.CreateLinkedTokenSource(token); c.CancelAfter(TimeSpan.FromSeconds(5));", true)]
    [InlineData("using var t = new CancellationTokenSource(5000); using var c = CancellationTokenSource.CreateLinkedTokenSource(token, t.Token);", true)]
    [InlineData("using var c = CancellationTokenSource.CreateLinkedTokenSource(token);", false)]
    [InlineData("using var other = new CancellationTokenSource(5000); using var c = new CancellationTokenSource();", false)]
    [InlineData("using var c = new CancellationTokenSource(); if (longest > 0) c.CancelAfter(longest);", false)]
    [InlineData("using var c = new CancellationTokenSource(Timeout.Infinite);", false)]
    public void Only_a_token_that_is_itself_on_a_timer_is_a_limit(string source, bool isLimit)
    {
        Assert.Equal(isLimit, Site(Start + source + " await p.WaitForExitAsync(c.Token);" + All).Verdict == Verdict.Safe);
        Assert.Equal(isLimit, Site(Start + source + " var stop = c.Token; await p.WaitForExitAsync(stop);" + All).Verdict == Verdict.Safe);
    }

    [Fact]
    public void The_size_of_a_read_is_not_a_time_limit() =>
        Assert.Equal(Verdict.Unsafe, Site("using var p = Process.Start(info); p.BeginErrorReadLine(); var b = new char[99]; while (await p.StandardOutput.ReadAsync(b, 0, 99) > 0) { } if (!p.WaitForExit(5000)) p.Kill(); return null;").Verdict);

    [Fact]
    public void A_wait_that_the_caller_can_end_comes_before_the_limit() // so the limit may never start
    {
        var site = Site("using var p = Process.Start(info); p.BeginErrorReadLine(); var o = await p.StandardOutput.ReadToEndAsync(token); if (!p.WaitForExit(5000)) p.Kill(); return o;");
        Assert.Equal((Verdict.NotJudged, "The caller decides when it stops waiting."), (site.Verdict, site.Reason));
    }

    [Theory]
    [InlineData("p.StandardInput.Write(text);", false)]
    [InlineData("var w = p.StandardInput; w.WriteLine(text);", false)]
    [InlineData("await p.StandardInput.WriteAsync(text);", false)]
    [InlineData("new System.IO.MemoryStream().CopyTo(p.StandardInput.BaseStream);", false)]
    [InlineData("var b = new byte[99]; p.StandardInput.BaseStream.Write(b, 0, b.Length);", false)]
    [InlineData("p.StandardInput.WriteLine(\"exit\"); p.StandardInput.Close();", true)]
    [InlineData("await p.StandardInput.WriteAsync(text.AsMemory(), c.Token);", true)]
    public void Input_that_is_written_without_a_limit_is_never_safe(string write, bool safe)
    {
        var site = ProcessRuleTests.Site(Start + "var text = info.FileName; " + Timed + write + " if (!p.WaitForExit(5000)) p.Kill();" + All, ProcessRuleTests.Both + ", RedirectStandardInput = true");
        Assert.Equal(safe ? (Verdict.Safe, null) : (Verdict.NotJudged, "It writes input with no time limit, which can block if the program does not read it."), (site.Verdict, site.Reason));
    }

    [Theory]
    [InlineData("await Task.Run(() => p.WaitForExit());", false)]
    [InlineData("Task.Run(() => p.WaitForExit()).Wait();", false)]
    [InlineData("if (!Task.Run(() => p.WaitForExit()).Wait(5000)) p.Kill();", true)]
    public void A_wait_inside_a_task_that_is_waited_for_counts(string wait, bool safe) =>
        Assert.Equal(safe ? Verdict.Safe : Verdict.Unsafe, Site("using var p = Process.Start(info); p.BeginOutputReadLine(); p.BeginErrorReadLine(); " + wait + " return null;").Verdict);

    [Theory]
    [InlineData("for (var i = 0; i < 3; i++) { using var p = Process.Start(info); var o = p.StandardOutput.ReadToEndAsync(); var e = p.StandardError.ReadToEndAsync(); if (!p.WaitForExit(100)) { p.Kill(); continue; } return o.Result + e.Result; } return null;")]
    [InlineData("using var cts = new CancellationTokenSource(5000); using var p = Process.Start(info); p.BeginErrorReadLine(); var t = \"\"; while (await p.StandardOutput.ReadLineAsync(cts.Token) is { } line) t += line; await p.WaitForExitAsync(cts.Token); return t;")]
    public void A_retry_or_one_deadline_for_the_whole_loop_is_safe(string body) => Assert.Equal(Verdict.Safe, Site(body).Verdict);

    // From the trial on 98 unseen projects.
    [Theory]
    [InlineData("using var p = Process.Start(info); var o = p.StandardOutput.ReadToEndAsync(); var e = p.StandardError.ReadToEndAsync(); Use(p); return o.Result + e.Result;", "The program is handed to other code.")]
    [InlineData("using var p = Process.Start(info); p.BeginErrorReadLine(); using var r = token.Register(End); var o = p.StandardOutput.ReadToEnd(); return o; void End() { p.Kill(); }", "Something that runs alongside stops the program, which this check does not follow.")]
    [InlineData("cancellable = Process.Start(info); cancellable.BeginOutputReadLine(); cancellable.BeginErrorReadLine(); cancellable.WaitForExit(); return null;", "The program is kept in a field, so other methods read or stop it.")]
    [InlineData("using var p = Process.Start(info); p.BeginOutputReadLine(); await Task.Delay(1000); if (p.HasExited) { return await p.StandardError.ReadToEndAsync(); } return null;", "Nothing here waits for the program.")]
    // From the trial on 131 more: both were wrongly safe, as only the user's "cancel" ends them.
    [InlineData("using var p = Process.Start(info); var o = p.StandardOutput.ReadToEndAsync(); var e = p.StandardError.ReadToEndAsync(); while (!p.WaitForExit(100)) { if (token.IsCancellationRequested) { p.Kill(); return null; } } return o.Result + e.Result;", "It waits again and again in a loop, and this check does not follow what ends the loop.")]
    [InlineData("using var p = Process.Start(info); p.BeginErrorReadLine(); var w = Task.Run(() => { if (token.IsCancellationRequested) p.Kill(); }); var o = p.StandardOutput.ReadToEnd(); if (!p.WaitForExit(1000)) p.Kill(); return o;", "Something that runs alongside stops the program, which this check does not follow.")]
    public void A_wait_that_something_else_may_end_is_not_called_unsafe(string body, string reason)
    {
        var site = Site(body);
        Assert.Equal((Verdict.NotJudged, reason), (site.Verdict, site.Reason));
    }

    [Theory]
    [InlineData("kept = Process.Start(info); return null;", "The program is kept in a field, so other methods read or stop it.")]
    [InlineData("var p = Process.Start(info); Use(p); return null;", "The program is handed to other code.")]
    [InlineData("using var p = Process.Start(info); p.BeginOutputReadLine(); p.BeginErrorReadLine(); await p.WaitForExitAsync(token); return null;", "The caller decides when it stops waiting.")]
    [InlineData("var p = Process.Start(info); p.BeginOutputReadLine(); p.BeginErrorReadLine(); return null;", "Nothing here waits for the program.")]
    public void What_is_not_judged_says_why(string body, string reason) => Assert.Equal(reason, Site(body).Reason);

    [Theory]
    [InlineData("TimeSpan.FromSeconds(5)", "Timeout.InfiniteTimeSpan", nameof(Verdict.NotJudged))]
    [InlineData("TimeSpan.FromSeconds(5)", "TimeSpan.FromSeconds(60)", nameof(Verdict.Safe))]
    [InlineData("Timeout.InfiniteTimeSpan", "Timeout.InfiniteTimeSpan", nameof(Verdict.Unsafe))]
    public void A_choice_of_limits_is_worth_its_weakest(string one, string other, string verdict) =>
        Assert.Equal(verdict, Site(Start + $"try {{ await p.WaitForExitAsync().WaitAsync(capture ? {one} : ({other})); }} catch {{ p.Kill(); throw; }}" + All).Verdict.ToString());

    [Theory]
    [InlineData("TimeSpan.FromSeconds(30)", nameof(Verdict.Safe))]
    [InlineData("Timeout.InfiniteTimeSpan", nameof(Verdict.NotJudged))]
    public void An_optional_limit_is_worth_what_replaces_it(string other, string verdict) =>
        Assert.Equal(verdict, Site($"return Inner(); string Inner(TimeSpan? limit = null) {{ {Start}using var c = new CancellationTokenSource(limit ?? {other}); try {{ p.WaitForExitAsync(c.Token).Wait(); }} catch {{ p.Kill(); throw; }}{All} }}").Verdict.ToString());

    [Theory]
    [InlineData("Feed(p, token.ToString()); static void Feed(Process q, string s) => q.StandardInput.Write(s);", nameof(Verdict.NotJudged))]
    [InlineData("await FeedAsync(p, c.Token); static async Task FeedAsync(Process q, CancellationToken t) => await q.StandardInput.WriteAsync(new string('x', 99999).AsMemory(), t);", nameof(Verdict.Safe))]
    [InlineData("Feed(p); static void Feed(Process q) { q.StandardInput.WriteLine(\"y\"); q.StandardInput.Close(); }", nameof(Verdict.Safe))]
    public void Input_that_another_method_writes_counts_too(string feed, string verdict) =>
        Assert.Equal(verdict, Site(Timed + Start + feed + " try { await p.WaitForExitAsync(c.Token); } catch { p.Kill(); throw; }" + All).Verdict.ToString());
}
