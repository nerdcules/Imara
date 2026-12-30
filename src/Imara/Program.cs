using CodeGraph.Workspaces;
using Imara;

const string Usage = """
    imara copies <folder in a git repository> [--changed[=<commit>]] [--json] [--all]

    Finds functions that exist more than once, and changes that reached only one of the copies.
    --changed looks only at your work since a commit (HEAD if you name none): run it before you commit.
    Reads TypeScript, JavaScript, C# and Python. Needs no build.
    Exit code: 0 done, 1 with --changed when a copy may have been missed, 2 could not check.

    imara check <solution or project> [--json] [--include-tests]

    Finds C# methods that run another program in a way that can hang.
    Exit code: 0 no problems, 1 problems found, 2 could not check everything.
    """;

if (args is ["-h" or "--help"])
{
    Console.WriteLine(Usage);
    return 0;
}

var options = args.Where(a => a.StartsWith('-')).ToList();
if (args.Where(a => !a.StartsWith('-')).ToList() is ["copies", var folder] && options.All(o => o is "--json" or "--all" or "--changed" || o.StartsWith("--changed=", StringComparison.Ordinal)))
{
    if (!Directory.Exists(folder))
    {
        Console.Error.WriteLine($"not a folder: {folder}");
        return 2;
    }

    // File names and commit titles can be in any language.
    Console.OutputEncoding = System.Text.Encoding.UTF8;
    var since = options.LastOrDefault(o => o.StartsWith("--changed", StringComparison.Ordinal))?.Split('=', 2) is { } changed ? changed.ElementAtOrDefault(1) ?? "HEAD" : null;
    return Imara.Copies.CopiesCommand.Run(Path.GetFullPath(folder), since, options.Contains("--json"), options.Contains("--all"), Console.Out, Console.Error);
}

if (args.Where(a => !a.StartsWith('-')).ToList() is not ["check", var path] || options.Any(o => o is not ("--json" or "--include-tests")))
{
    Console.Error.WriteLine(Usage);
    return 2;
}

var target = Path.GetFullPath(path);
if (!File.Exists(target) || Path.GetExtension(target).ToLowerInvariant() is not (".sln" or ".slnx" or ".csproj"))
{
    Console.Error.WriteLine($"not a .sln, .slnx or .csproj file: {target}");
    return 2;
}

if (MsBuildSetup.Register("imara") is { } problem)
{
    Console.Error.WriteLine(problem);
    return 2;
}

return await CheckCommand.RunAsync(target, options.Contains("--json"), options.Contains("--include-tests"), Console.Out, Console.Error, CancellationToken.None);
