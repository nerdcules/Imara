using CodeGraph.Processes;
using Imara.Copies;
using Xunit;

namespace Imara.Tests;

/// <summary>Each test builds a small git repository, because the evidence for a missed change is in the history.</summary>
public sealed class CopiesTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("imara-copies-").FullName;

    public CopiesTests() => Git("init", "-q");

    public void Dispose()
    {
        // Git marks its files read-only, which stops Windows from deleting them.
        foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(_root, recursive: true);
    }

    private void Git(params string[] arguments)
    {
        var done = CommandRunner.Run("git", ["-c", "user.name=t", "-c", "user.email=t@example.invalid", "-c", "commit.gpgsign=false", "-c", "core.autocrlf=false", .. arguments], TimeSpan.FromSeconds(30), _root);
        Assert.True(done is { Succeeded: true }, done?.Error);
    }

    private void Commit(string title, params (string Path, string Text)[] files)
    {
        Write(files);
        Git("add", "-A");
        Git("commit", "-q", "-m", title);
    }

    private void Write(params (string Path, string Text)[] files)
    {
        foreach (var (path, text) in files)
        {
            var full = Path.Combine(_root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, text);
        }
    }

    private CopiesResult Check(string? since = null) => CopiesCommand.Check(_root, since)!;

    private static string Save(string name, string guard = "", string url = "'/api/items'") => $$"""
        export async function {{name}}(form, setError, setSaving) {
          setSaving(true);
          const body = JSON.stringify({ title: form.title, text: form.text });{{guard}}
          const response = await fetch({{url}}, { method: 'POST', body });
          const saved = await response.json();
          setSaving(false);
          return saved.id;
        }
        """;

    private const string Guard = "\n  if (form.title.length > 100) { throw new Error('too long'); }";

    [Fact]
    public void A_fix_that_reached_one_copy_is_reported_with_its_commit()
    {
        Commit("first", ("create.ts", Save("saveNew")), ("edit.ts", Save("saveEdit")));
        Commit("Limit the title", ("create.ts", Save("saveNew", Guard)));

        var missed = Assert.Single(Check().Missed);
        Assert.True(missed.IsLikely);
        Assert.Equal(("Limit the title", "saveNew", "saveEdit"), (missed.Commit.Subject, missed.Changed.Name, missed.Missed.Name));
        Assert.Equal((4, 4), (Assert.Single(missed.Edits).ChangedLine, missed.Edits[0].MissedLine));

        var text = CopiesCommand.ToText(Check(), all: false);
        Assert.Contains("changed:   create.ts:4  saveNew", text, StringComparison.Ordinal);
        Assert.Contains("not here:  edit.ts:4  saveEdit", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Nothing_is_missed_once_every_copy_has_the_fix()
    {
        Commit("first", ("create.ts", Save("saveNew")), ("edit.ts", Save("saveEdit")));
        Commit("Limit the title", ("create.ts", Save("saveNew", Guard)));
        Commit("Limit it there too", ("edit.ts", Save("saveEdit", Guard)));
        Assert.Empty(Check().Missed);
    }

    [Fact]
    public void A_change_is_followed_through_a_renamed_file()
    {
        Commit("first", ("create.ts", Save("saveNew")), ("edit.ts", Save("saveEdit")));
        Commit("Limit the title", ("create.ts", Save("saveNew", Guard)));
        Git("mv", "create.ts", "новый.ts");
        Git("commit", "-q", "-m", "rename");
        Assert.Equal("новый.ts", Assert.Single(Check().Missed).Changed.File.Path);
    }

    [Theory]
    [InlineData("\n  if (!activeRole) { return; }")] // a name that the other copy does not have
    [InlineData("\n  if (!form.location) { return; }")] // a property that it does not have
    [InlineData("\n  console.log('saving');")]
    public void A_change_that_means_nothing_to_the_other_copy_is_not_reported(string guard)
    {
        Commit("first", ("create.ts", Save("saveNew")), ("edit.ts", Save("saveEdit")));
        Commit("fix: one", ("create.ts", Save("saveNew", guard)));
        Assert.DoesNotContain(Check().Missed, m => m.IsLikely);
    }

    [Fact]
    public void Different_strings_are_what_copies_are_for() // the address differs from the start, and changes in one only
    {
        Commit("first", ("create.ts", Save("saveNew")), ("edit.ts", Save("saveEdit")));
        Commit("fix: the address", ("create.ts", Save("saveNew", url: "'/api/other'")));
        Assert.Empty(Check().Missed);
    }

    [Fact]
    public void Work_in_progress_is_checked_before_it_is_committed()
    {
        Commit("first", ("create.ts", Save("saveNew")), ("edit.ts", Save("saveEdit")));
        Assert.Empty(Check("HEAD").Missed);
        Write(("create.ts", Save("saveNew", Guard)));

        var result = Check("HEAD");
        Assert.True(result.IsWorthALook(Assert.Single(result.Missed)));
        Assert.StartsWith("CHANGES THAT MAY HAVE MISSED A COPY: 1", CopiesCommand.ToText(result, all: false), StringComparison.Ordinal);
        Write(("edit.ts", Save("saveEdit", Guard)));
        Assert.Empty(Check("HEAD").Missed);
        Assert.Null(CopiesCommand.Check(_root, "no-such-commit"));
    }

    [Fact]
    public void Only_work_in_progress_can_fail_a_build() // the history is too often deliberate
    {
        Commit("first", ("create.ts", Save("saveNew")), ("edit.ts", Save("saveEdit")));
        Commit("Limit the title", ("create.ts", Save("saveNew", Guard)));
        Assert.Contains(Check().Missed, m => m.IsLikely);
        Assert.Equal(0, CopiesCommand.Run(_root, null, false, false, TextWriter.Null, TextWriter.Null));
        Assert.Equal(1, CopiesCommand.Run(_root, "HEAD~1", false, false, TextWriter.Null, TextWriter.Null));
        Assert.Equal(0, CopiesCommand.Run(_root, "HEAD", false, false, TextWriter.Null, TextWriter.Null));
    }

    [Theory]
    [InlineData("/* Generated by build.mjs from src/ */", false)]
    [InlineData("// Code generated by protoc. DO NOT EDIT.", false)]
    [InlineData("// Generated by Claude", true)]
    public void Generated_code_is_left_out_unless_an_agent_wrote_it(string top, bool isRead) =>
        Assert.Equal(isRead, SourceFile.Parse("a.ts", top + "\n" + Save("save")) is not null);

    [Fact]
    public void Functions_that_exist_more_than_once_are_listed_with_the_commits_that_edited_several()
    {
        Commit("first", ("a.ts", Save("save")), ("b/b.ts", Save("store")), ("a.test.ts", Save("save")), ("out.js", "var __commonJS = 1;\n" + Save("save")));
        Commit("both", ("a.ts", Save("save", Guard)), ("b/b.ts", Save("store", Guard)));
        var group = Assert.Single(Check().Groups);
        Assert.Equal(["a.ts", "b/b.ts"], group.Functions.Select(f => f.File.Path));
        Assert.Equal((1, 9), (group.Repeated, group.ExtraLines));
    }

    [Theory]
    [InlineData("x.cs", "class C { int First(int[] xs) { BODY } int Second(int[] xs) { BODY } }", "var sum = 0; foreach (var x in xs) { if (x > 0) { sum += x * 2; } else { sum -= x; } } System.Console.WriteLine(sum); System.Console.WriteLine(xs.Length); return sum + xs.Length;")]
    [InlineData("x.py", "def first(xs):\nBODY\n\ndef second(xs):\nBODY\n", "    total = 0\n    for x in xs:\n        if x > 0:\n            total += x * 2\n        else:\n            total -= x\n    print(total)\n    print(len(xs))\n    values = [x for x in xs if x > 1]\n    return total + len(values) + len(xs)")]
    [InlineData("x.jsx", "const first = (xs) => { BODY };\nconst second = (xs) => { BODY };", "let sum = 0; for (const x of xs) { if (x > 0) { sum += x * 2; } else { sum -= x; } } console.log(sum); console.log(xs.length); return <p className=\"a\">{sum + xs.length}</p>;")]
    public void Every_language_is_read(string path, string code, string body)
    {
        Commit("first", (path, code.Replace("BODY", body, StringComparison.Ordinal).Replace("; ", ";\n", StringComparison.Ordinal)));
        Assert.Equal(2, Assert.Single(Check().Groups).Functions.Count);
    }

    [Fact]
    public void A_folder_without_git_or_without_code_is_never_called_clean()
    {
        var (output, error) = (new StringWriter(), new StringWriter());
        Assert.Equal(2, CopiesCommand.Run(_root, null, false, false, output, error));
        Assert.Contains("no TypeScript", error.ToString(), StringComparison.Ordinal);
        Assert.Empty(output.ToString());
    }

    /// <summary>The differences are applied to the old text, which must give the new one, for many random texts.</summary>
    [Fact]
    public void Applying_the_differences_gives_the_new_text()
    {
        var random = new Random(1);
        for (var round = 0; round < 2000; round++)
        {
            var (old, now) = (Some(), Some());
            var edits = TokenDiff.Compare(old, now, round % 4)!;
            var (made, at) = (new List<Token>(), 0);
            foreach (var edit in edits)
            {
                made.AddRange(old[at..edit.OldStart]);
                made.AddRange(now[edit.NewStart..edit.NewEnd]);
                at = edit.OldEnd;
            }

            made.AddRange(old[at..]);
            Assert.Equal(now, made);
        }

        Token[] Some() => [.. Enumerable.Range(0, random.Next(12)).Select(_ => new Token(((char)('a' + random.Next(4))).ToString(), 1, TokenKind.Code))];
    }

    [Theory]
    [InlineData("\"caf\\303\\251 \\\"a\\\".ts\"", "café \"a\".ts")]
    [InlineData("plain.ts", "plain.ts")]
    public void Paths_that_git_quotes_are_read(string quoted, string path) => Assert.Equal(path, GitHistory.Unquote(quoted));
}
