# Field test: the process rule on open-source code

29 December 2026. The rule was run on the C# files of 26 open-source projects, in three rounds. Every method it called unsafe or safe was then read by hand.

The projects were not built. The files of each were compiled together against .NET 10 only, so code that depends on other packages was seen less completely than `imara check` would see it.

## Results

| Run | Unsafe, correct | Safe, correct |
|---|---|---|
| First 8 projects, original rule | 12 of 13 | 3 of 6 |
| 6 unseen projects, after the first round of fixes | 8 of 9 | 0 of 2 |
| All 14, second version | 22 of 22 | 3 of 3 |
| **12 unseen projects, second version unchanged** | **68 of 72** | **24 of 27** |
| All 26, third version | 92 of 92 | 28 of 28 |

**The fourth row is the best guide to how the rule does on new code.** The third and last rows are measured on code the rule was tuned on.

The fourth row leans on a few projects: 44 of its 99 verdicts are from duplicati, and 18 of its 27 safe ones are from duplicati and VFSForGit.

In the first row, one of the 12 correct verdicts had the wrong reason, and two missed a second problem. In the fourth row, two of the 68 had a wrong reason. One of those two is still there (`CreatePlaceholderTests` in VFSForGit).

"Correct" means the described weakness is in the code. It does not mean it is likely: `which` or `chmod` rarely gets stuck.

## What was wrong and is now fixed

- Reads inside tasks were treated as one after the other.
- Reads that are awaited, line by line, or through a local variable were not seen as blocking.
- A method that waits for the program to end and only then reads its output was called safe.
- Code on branches that cannot both run was put in order.
- A token passed in by the caller, a time limit that is infinite by default, and a process kept in a field were called safe. They are now "not judged".
- A watchdog that kills the program was not noticed. It is now "not judged".
- Output captured only under some condition was ignored. It is now "not judged".

## What the 12 unseen projects showed, also fixed

Three methods were wrongly called safe:

- arcade `RealSignTool.RunMSBuild`: its limit is a field whose value is set elsewhere and is "never" by default. Now "not judged".
- duplicati `ServiceControl.ReadAndExecuteTlsCertsCommandFromRegistry`: it reads the output only in debug mode. Now unsafe.
- VFSForGit `GitReadAndGitLockTests.RunWithLockHolder`: it runs two programs, and reads the second one's output too late or not at all. Now "not judged".

Four were wrongly called unsafe:

- duplicati `UnixPassProvider`, three methods: the reads were started with a time limit, which the rule did not notice. Now safe.
- duplicati `UpdateInstallTests.HoldExclusiveLockForTest`: reading one line was taken for reading to the end. Now "not judged".

The fixes cost some coverage: two methods that were rightly called safe are now "not judged". They also turned one method from the earlier projects, docfx `CommandUtility.RunCommand`, from "not judged" into a correct unsafe.

## Strongest findings

`azure-pipelines-agent`: `FileContainerProvider.ExtractTar` and `TeeUtil.SetPermissions` wait without a limit, and read the error output only afterwards. If `tar` or `chmod` prints more errors than the pipe holds, both sides wait for each other. 

duplicati: `ServiceControl` starts its certificate tool with the output captured, but reads it only when the service runs in debug mode. If the tool prints more than the pipe holds, it stops, and is killed after 60 seconds as if it had timed out.

duplicati: `SynologyDsmAuthMiddleware.ShellExecAsync` runs the login program with no time limit in one of its calls, so a stuck program holds up that sign-in for good.

All of these were found by reading. None was reproduced or reported.

## Known gaps

- 64 of the 184 methods that capture output are not judged.
- A method that writes a lot of input before it reads any output can block both sides. The rule does not check for this.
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

| 12 unseen | Commit | 12 unseen | Commit |
|---|---|---|---|
| Flow.Launcher | 052e14f | git-credential-manager | bfddd82 |
| ILSpy | ec3ff21 | interactive | 098a01b |
| VFSForGit | 79ba245 | msbuild | 7f3de5f |
| arcade | 4196914 | testcontainers-dotnet | 13a7827 |
| diagnostics | b7fcc69 | uno.templates | dbb3bf0 |
| duplicati | 73378d2 | vstest | ca2843d |
