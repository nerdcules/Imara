using CodeGraph.Workspaces;
using Imara;

// Started by "imara", which hands over its arguments. Someone who stops that program means this one too.
using var stop = new CancellationTokenSource();
if (int.TryParse(Environment.GetEnvironmentVariable("IMARA_PARENT"), out var parent))
{
    _ = EndWith(parent);
}

var options = args.Where(a => a.StartsWith('-')).ToList();
var words = args.Where(a => !a.StartsWith('-')).ToList();
var file = options.LastOrDefault(o => o.StartsWith("--methods=", StringComparison.Ordinal))?["--methods=".Length..];
options.RemoveAll(o => o.StartsWith("--methods=", StringComparison.Ordinal));
if (words is ["methods"] && options.Count == 0)
{
    return Load(null) is { } all ? Print(MethodsCommand.ToText(all)) : 2;
}

if (words is not ["check" or "methods", var path] || file == "" || options.Any(o => o != "--json" && (o != "--include-tests" || words[0] != "check")))
{
    Console.Error.WriteLine(Usage.Text);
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

try
{
    return words[0] == "methods"
        ? await MethodsCommand.RunAsync(target, options.Contains("--json"), known, Console.Out, Console.Error, stop.Token)
        : await CheckCommand.RunAsync(target, options.Contains("--json"), options.Contains("--include-tests"), known, Console.Out, Console.Error, stop.Token);
}
catch (OperationCanceledException) when (stop.IsCancellationRequested)
{
    return 2;
}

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

async Task EndWith(int parent)
{
    try
    {
        using var process = System.Diagnostics.Process.GetProcessById(parent);
        await process.WaitForExitAsync();
    }
    catch (ArgumentException)
    {
        // It has ended already.
    }

    // Quitting at once can leave a helper of Roslyn's behind that waits for ever to be called. Cancelled, Roslyn ends it.
    await stop.CancelAsync();
    await Task.Delay(TimeSpan.FromSeconds(10));
    Environment.Exit(2);
}
