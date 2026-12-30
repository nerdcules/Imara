using System.Diagnostics;
using System.Globalization;
using System.Text;
using CodeGraph.Processes;

namespace Imara.Copies;

/// <param name="Id">Null for changes that are not committed yet, or that are looked at together.</param>
internal sealed record Commit(string? Id, DateTimeOffset Date, string Subject);

/// <summary>One commit's change to a file that still exists, under the name the file has now. <see cref="NewBlob"/> is null for the file as it is on disk.</summary>
internal sealed record FileChange(Commit Commit, string Path, string OldBlob, string? NewBlob);

/// <summary>Reads a repository's history. It only reads: nothing here writes to the repository.</summary>
internal sealed class GitHistory(string root) : IDisposable
{
    private static readonly TimeSpan Longest = TimeSpan.FromMinutes(2);
    private Process? _blobs;

    /// <summary>The files git tracks, relative to the root. Null when this is not a git repository.</summary>
    public static (string Root, IReadOnlyList<string> Files)? Open(string folder)
    {
        if (Git(folder, "rev-parse", "--show-toplevel") is not { } top || Git(folder, "ls-files", "--full-name") is not { } files)
        {
            return null;
        }

        return (Path.GetFullPath(top.Trim()), [.. Lines(files).Select(Unquote)]);
    }

    /// <summary>Every change to one of these files, newest first, followed back through renames. Merges are left out: they repeat changes made elsewhere.</summary>
    public IReadOnlyList<FileChange> Changes(IReadOnlySet<string> files)
    {
        // Through a file, because git writes UTF-8 and the shared runner reads the console's code page.
        var log = Path.GetTempFileName();
        try
        {
            if (Git(root, "-c", "core.quotepath=off", "log", "--no-merges", "--raw", "--no-abbrev", "-M", "--topo-order", "--format=%x01%H%x09%at%x09%s", "--output=" + log) is null)
            {
                return [];
            }

            var changes = new List<FileChange>();
            var now = files.ToDictionary(f => f, f => f, StringComparer.Ordinal);
            Commit? commit = null;
            foreach (var line in File.ReadLines(log))
            {
                if (line.StartsWith('\x01'))
                {
                    var head = line[1..].Split('\t', 3);
                    commit = new Commit(head[0], DateTimeOffset.FromUnixTimeSeconds(long.Parse(head[1], CultureInfo.InvariantCulture)), head[2]);
                }
                else if (line.StartsWith(':') && commit is not null)
                {
                    // :100644 100644 <old> <new> M<TAB>path, or R090<TAB>old<TAB>new
                    var parts = line.Split('\t');
                    var info = parts[0].Split(' ');
                    if (!now.TryGetValue(parts[^1], out var current))
                    {
                        continue;
                    }

                    if (info[4][0] is 'M' or 'R')
                    {
                        changes.Add(new FileChange(commit, current, info[2], info[3]));
                    }

                    if (info[4][0] is 'R')
                    {
                        now.Remove(parts[2]);
                        now[parts[1]] = current;
                    }
                }
            }

            return changes;
        }
        finally
        {
            File.Delete(log);
        }
    }

    /// <summary>What has changed since a commit, committed or not. Null when git does not know the commit.</summary>
    public IReadOnlyList<FileChange>? ChangesSince(string commit)
    {
        if (commit.StartsWith('-') || Git(root, "diff", "--raw", "--no-abbrev", "-M", commit, "--") is not { } diff)
        {
            return null;
        }

        var together = new Commit(null, DateTimeOffset.Now, "since " + commit);
        return [.. Lines(diff).Where(l => l.StartsWith(':')).Select(l => l.Split('\t')).Select(p => (Info: p[0].Split(' '), Path: Unquote(p[^1])))
            .Where(c => c.Info[4][0] is 'M' or 'R').Select(c => new FileChange(together, c.Path, c.Info[2], null))];
    }

    /// <summary>The text of a stored version of a file. One git process answers all requests, one at a time.</summary>
    public string? Read(string blob)
    {
        _blobs ??= Process.Start(new ProcessStartInfo("git", ["cat-file", "--batch"])
        {
            WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true,
        })!;
        using var limit = new CancellationTokenSource(Longest);
        using var stop = limit.Token.Register(() => _blobs.Kill());
        _blobs.StandardInput.Write(blob + "\n");
        _blobs.StandardInput.Flush();
        var stream = _blobs.StandardOutput.BaseStream;
        var head = new StringBuilder();
        for (int b; (b = stream.ReadByte()) != '\n';)
        {
            if (b < 0)
            {
                return null;
            }

            head.Append((char)b);
        }

        // <id> blob <size>, or <id> missing
        if (head.ToString().Split(' ') is not [_, "blob", var size])
        {
            return null;
        }

        var bytes = new byte[int.Parse(size, CultureInfo.InvariantCulture) + 1];
        stream.ReadExactly(bytes);
        return Encoding.UTF8.GetString(bytes.AsSpan(0, bytes.Length - 1));
    }

    public void Dispose()
    {
        if (_blobs is not null)
        {
            _blobs.StandardInput.Close();
            if (!_blobs.WaitForExit(2000))
            {
                _blobs.Kill();
            }

            _blobs.Dispose();
        }
    }

    private static string? Git(string folder, params string[] arguments) =>
        CommandRunner.Run("git", ["--no-optional-locks", .. arguments], Longest, folder) is { Succeeded: true } done ? done.Output : null;

    private static string[] Lines(string text) => text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>Git writes unusual paths as <c>"caf\303\251.ts"</c>.</summary>
    internal static string Unquote(string path)
    {
        if (path is not ['"', .., '"'])
        {
            return path;
        }

        var bytes = new List<byte>();
        for (var i = 1; i < path.Length - 1; i++)
        {
            if (path[i] != '\\')
            {
                bytes.AddRange(Encoding.UTF8.GetBytes([path[i]]));
            }
            else if (path[i + 1] is >= '0' and <= '3')
            {
                bytes.Add(Convert.ToByte(path.Substring(i + 1, 3), 8));
                i += 3;
            }
            else
            {
                bytes.Add((byte)(path[++i] switch { 't' => '\t', 'n' => '\n', var other => other }));
            }
        }

        return Encoding.UTF8.GetString([.. bytes]);
    }
}
