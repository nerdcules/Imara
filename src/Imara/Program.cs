using System.ComponentModel;
using System.Diagnostics;
using Imara;

if (args is ["-h" or "--help"])
{
    Console.WriteLine(Usage.Text);
    return 0;
}

if (args is ["--version"])
{
    Console.WriteLine(typeof(Usage).Assembly.GetName().Version!.ToString(3));
    return 0;
}

var words = args.Where(a => !a.StartsWith('-')).ToList();
if (words is ["check" or "methods", ..])
{
    return HandOver(args);
}

var options = args.Where(a => a.StartsWith('-')).ToList();
if (words is not ["copies", _, ..] || !options.All(o => o is "--json" or "--all" or "--changed" || o.StartsWith("--changed=", StringComparison.Ordinal)))
{
    Console.Error.WriteLine(Usage.Text);
    return 2;
}

var folders = words[1..];
if (folders.Find(f => !Directory.Exists(f)) is { } folder)
{
    Console.Error.WriteLine($"not a folder: {folder}");
    return 2;
}

// File names and commit titles can be in any language.
Console.OutputEncoding = System.Text.Encoding.UTF8;
var since = options.LastOrDefault(o => o.StartsWith("--changed", StringComparison.Ordinal))?.Split('=', 2) is { } changed ? changed.ElementAtOrDefault(1) ?? "HEAD" : null;
return Imara.Copies.CopiesCommand.Run(folders.ConvertAll(Path.GetFullPath), since, options.Contains("--json"), options.Contains("--all"), Console.Out, Console.Error);

// The part that needs .NET is a program of its own, beside this one. It writes to the same output, for as long as this one runs.
static int HandOver(string[] args)
{
    var file = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "imara-check.exe" : "imara-check");
    var start = new ProcessStartInfo(file, args) { UseShellExecute = false };
    start.Environment["IMARA_PARENT"] = Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture);
    try
    {
        using var check = Process.Start(start)!;
        check.WaitForExit();
        return check.ExitCode is 0 or 1 ? check.ExitCode : 2; // .NET has its own codes for a missing .NET.
    }
    catch (Win32Exception e)
    {
        Console.Error.WriteLine($"could not start {file}: {e.Message}");
        return 2;
    }
}
