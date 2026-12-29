using CodeGraph.Workspaces;
using Imara;

const string Usage = """
    imara check <solution or project> [--json] [--include-tests]

    Finds C# methods that run another program in a way that can hang.
    Exit code: 0 no problems, 1 problems found, 2 could not check everything.
    """;

if (args is ["-h" or "--help"])
{
    Console.WriteLine(Usage);
    return 0;
}

if (args is ["copies", var folder, ..])
{
    return Imara.Copies.CopiesCommand.Run(Path.GetFullPath(folder), args.Contains("--json"), Console.Out, Console.Error);
}

var options = args.Where(a => a.StartsWith('-')).ToList();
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
