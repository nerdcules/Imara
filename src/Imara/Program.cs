using CodeGraph.Workspaces;
using Imara;

const string Usage = """
    imara copies <folder in a git repository>... [--changed[=<commit>]] [--json] [--all]

    Finds functions that exist more than once, and changes that reached only one of the copies. Give several folders to
    find copies across repositories.
    --changed looks only at your work since a commit (HEAD if you name none): run it before you commit.
    Reads TypeScript, JavaScript, C# and Python. Needs no build.
    Exit code: 0 done, 1 with --changed when a copy may have been missed, 2 could not check.

    imara check <solution or project> [--json] [--include-tests] [--methods=<file>]

    Finds C# methods that run another program in a way that can hang.
    Exit code: 0 no problems, 1 problems found, 2 could not check everything.

    imara methods [<solution or project>] [--json]

    Lists the methods Imara knows that run programs or, for a solution, those it does not know yet, most used first.

    imara --version

    check and methods also read imara.methods.json next to the solution, and --methods=<file>. See the README.
    """;

if (args is ["-h" or "--help"])
{
    Console.WriteLine(Usage);
    return 0;
}

if (args is ["--version"])
{
    Console.WriteLine(typeof(Verdict).Assembly.GetName().Version!.ToString(3));
    return 0;
}

var options = args.Where(a => a.StartsWith('-')).ToList();
if (args.Where(a => !a.StartsWith('-')).ToList() is ["copies", _, ..] and [_, .. var folders] && options.All(o => o is "--json" or "--all" or "--changed" || o.StartsWith("--changed=", StringComparison.Ordinal)))
{
    if (folders.Find(f => !Directory.Exists(f)) is { } folder)
    {
        Console.Error.WriteLine($"not a folder: {folder}");
        return 2;
    }

    // File names and commit titles can be in any language.
    Console.OutputEncoding = System.Text.Encoding.UTF8;
    var since = options.LastOrDefault(o => o.StartsWith("--changed", StringComparison.Ordinal))?.Split('=', 2) is { } changed ? changed.ElementAtOrDefault(1) ?? "HEAD" : null;
    return Imara.Copies.CopiesCommand.Run(folders.ConvertAll(Path.GetFullPath), since, options.Contains("--json"), options.Contains("--all"), Console.Out, Console.Error);
}

var words = args.Where(a => !a.StartsWith('-')).ToList();
var file = options.LastOrDefault(o => o.StartsWith("--methods=", StringComparison.Ordinal))?["--methods=".Length..];
options.RemoveAll(o => o.StartsWith("--methods=", StringComparison.Ordinal));
if (words is ["methods"] && options.Count == 0)
{
    return Load(null) is { } all ? Print(MethodsCommand.ToText(all)) : 2;
}

if (words is not ["check" or "methods", var path] || file == "" || options.Any(o => o != "--json" && (o != "--include-tests" || words[0] != "check")))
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

if (Load(Path.GetDirectoryName(target)) is not { } known)
{
    return 2;
}

if (MsBuildSetup.Register("imara") is { } problem)
{
    Console.Error.WriteLine(problem);
    return 2;
}

return words[0] == "methods"
    ? await MethodsCommand.RunAsync(target, options.Contains("--json"), known, Console.Out, Console.Error, CancellationToken.None)
    : await CheckCommand.RunAsync(target, options.Contains("--json"), options.Contains("--include-tests"), known, Console.Out, Console.Error, CancellationToken.None);

MethodCatalogue? Load(string? folder)
{
    try
    {
        return MethodCatalogue.Load(folder, file, Console.Error);
    }
    catch (InvalidDataException e)
    {
        Console.Error.WriteLine(e.Message);
        return null;
    }
}

static int Print(string text)
{
    Console.WriteLine(text);
    return 0;
}
