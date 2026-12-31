namespace Imara;

/// <summary>What both programs, imara and imara-check, say about their use.</summary>
internal static class Usage
{
    public const string Text = """
        imara copies <folder in a git repository>... [--changed[=<commit>]] [--json] [--all]

        Finds functions that exist more than once, and changes that reached only one of the copies. Give several folders to
        find copies across repositories.
        --changed looks only at your work since a commit (HEAD if you name none): run it before you commit.
        Reads C#, TypeScript, JavaScript and Python. Needs no build and no .NET.
        Exit code: 0 done, 1 with --changed when a copy may have been missed, 2 could not check.

        imara check <solution or project> [--json] [--include-tests] [--methods=<file>]

        Finds C# methods that run another program in a way that can hang. Needs the .NET SDK, 10 or newer.
        Exit code: 0 no problems, 1 problems found, 2 could not check everything.

        imara methods [<solution or project>] [--json]

        Lists the methods Imara knows that run programs or, for a solution, those it does not know yet, most used first.

        imara --version

        check and methods also read imara.methods.json next to the solution, and --methods=<file>. See the README.
        """;
}
