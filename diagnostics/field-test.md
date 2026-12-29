# Field test: the process rule on open-source code

29 December 2026. The rule was run on the C# files of 14 open-source projects. Every method it called unsafe or safe was then read by hand.

The projects were not built. The files of each were compiled together against .NET 10 only, so code that depends on other packages was seen less completely than `imara check` would see it.

## Results

| Run | Unsafe, correct | Safe, correct |
|---|---|---|
| First 8 projects, original rule | 12 of 13 | 3 of 6 |
| 6 unseen projects, after the first round of fixes | 8 of 9 | 0 of 2 |
| All 14, final rule | 22 of 22 | 3 of 3 |

**Only the second row says how the rule does on new code.** The last row is measured on the code the rule was tuned on.

In the first row, one of the 12 correct verdicts had the wrong reason, and two missed a second problem.

"Correct" means the described weakness is in the code. It does not mean it is likely: `which` or `chmod` rarely gets stuck.

## What was wrong and is now fixed

- Reads inside tasks were treated as one after the other.
- Reads that are awaited, line by line, or through a local variable were not seen as blocking.
- A method that waits for the program to end and only then reads its output was called safe.
- Code on branches that cannot both run was put in order.
- A token passed in by the caller, a time limit that is infinite by default, and a process kept in a field were called safe. They are now "not judged".
- A watchdog that kills the program was not noticed. It is now "not judged".
- Output captured only under some condition was ignored. It is now "not judged".

## Strongest finding

`azure-pipelines-agent`: `FileContainerProvider.ExtractTar` and `TeeUtil.SetPermissions` wait without a limit, and read the error output only afterwards. If `tar` or `chmod` prints more errors than the pipe holds, both sides wait for each other. This was found by reading; it was not reproduced or reported.

## Known gaps

- 24 of the 49 methods that capture output are not judged.
- Only methods the rule calls safe or unsafe were all read. Methods it calls "not judged" or ignores were sampled, so missed problems are possible.
- A method is called safe if its limit holds for the program itself. If the program ends but leaves a child that keeps the output open, a later unlimited read can still block.

## Versions

| First 8 | Commit | 6 unseen | Commit |
|---|---|---|---|
| GitVersion | 6070133 | gitextensions | c7012d9 |
| cake | 5825128 | docfx | 4548b8c |
| BenchmarkDotNet | 8905ee6 | choco | 5ba11be |
| jellyfin | 8d9b2e8 | omnisharp-roslyn | adae9f3 |
| nuke | 27e8077 | Sonarr | 47a6448 |
| stryker-net | 177da3a | azure-pipelines-agent | 60c819e |
| component-detection | fbddbb5 | | |
| dotnet-outdated | ede188c | | |
