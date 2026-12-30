# Field test: the process rule on open-source code

29 and 30 December 2026. The rule was run on the C# files of 255 open-source projects, in five rounds. In the first three (26 projects), every method it called unsafe or safe was then read by hand. In the last two (229 projects), every safe one was read, and part of the unsafe ones.

The projects were not built. The files of each were compiled together against .NET 10 only, so code that depends on other packages was seen less completely than `imara check` would see it.

## Results

| Run | Unsafe, correct | Safe, correct |
|---|---|---|
| First 8 projects, original rule | 12 of 13 | 3 of 6 |
| 6 unseen projects, after the first round of fixes | 8 of 9 | 0 of 2 |
| All 14, second version | 22 of 22 | 3 of 3 |
| **12 unseen projects, second version unchanged** | **68 of 72** | **23 of 27** |
| All 26, third version | 92 of 92 | 27 of 28 |
| **98 unseen projects, fourth version** (`1f46026`) | 5 wrong found in about 100 read, of 224 | **25 of 27** |
| **131 unseen projects, fifth version** (`7985bdb`) | **40 of 40** in a random sample, of 360 | **20 of 22** |

**The rows in bold are the guide to how the rule does on new code.** The third and fifth rows are measured on code the rule was tuned on.

Correction: the fourth and fifth rows first said 24 of 27 and 28 of 28 for "safe". duplicati `GPGPassphraseLineEndingTests.Run` was counted as rightly safe, but its time limit does nothing when it runs out.

**So a "safe" verdict on new code was right 45 times out of 49 in the last two trials**, against 23 of 27 before. The numbers are small, so the true rate could be some points higher or lower. The causes of all four mistakes are fixed, but that last version has not met new code.

The fourth row (12 projects) leans on a few projects: 44 of its 99 verdicts are from duplicati, and 18 of its 27 safe ones are from duplicati and VFSForGit.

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

## What trials 4 and 5 were about: is "safe" reliable?

Before trial 4, seven small methods were written to probe the rule. Five were wrongly called safe. The rule had counted any time limit, whatever the code did when it ran out. Now a limit counts only if the program is then stopped or the method leaves. Other changes: a token counts only if that token is on a timer, and a method that writes input before it reads is not called safe.

Trial 4 (98 projects, 93 of which start programs) gave 27 safe, 224 unsafe and 48 not judged. Two safe ones were wrong:

- TcAgent `BridgePackage.RunFormatter` and `BridgePackage.FmtRun`: they write all input first, and the number of bytes was taken for a time limit.

Five false alarms were found in it: TcAgent `ChatControl.RunStep` and `BridgePackage.RunStep`, FH6-Miaomiao-Tools `OcrReader.RunTesseract`, rclnet `WorkerProcess.Run` and PAMP `ServerService.StartMariaDbAsync`. In each, other code stops the program or waits for it, or it has already ended. All are now "not judged".

Trial 5 (131 projects, 126 of which start programs) gave 22 safe, 360 unsafe and 68 not judged. Two safe ones were wrong:

- waifu2x-ncnn-vulkan-GUI `FormProgress.RunRealCuganAttempt`: it waits 100 ms at a time in a loop that only the user's "cancel" ends.
- ECK-Screen-Mirroring `H264Encoder.Run`: only a "cancel" ends its long read. The time limit comes after that.

Both are now "not judged". The final version was run again on all 255 projects. Apart from these two, one verdict changed: duplicati `RunScript.Execute` is unsafe again, as it was before trial 5.

"Not judged" fell from 64 of 184 methods (35%) to 48 of 299 (16%) and 68 of 450 (15%). That is mostly because these projects are simpler, not because the rule sees more. Each now comes with a reason. The most common is that nothing in the method waits for the program.

The projects and their commits are in `field-test-projects.md`.

## Strongest findings

`azure-pipelines-agent`: `FileContainerProvider.ExtractTar` and `TeeUtil.SetPermissions` wait without a limit, and read the error output only afterwards. If `tar` or `chmod` prints more errors than the pipe holds, both sides wait for each other. 

duplicati: `ServiceControl` starts its certificate tool with the output captured, but reads it only when the service runs in debug mode. If the tool prints more than the pipe holds, it stops, and is killed after 60 seconds as if it had timed out.

duplicati: `SynologyDsmAuthMiddleware.ShellExecAsync` runs the login program with no time limit in one of its calls, so a stuck program holds up that sign-in for good.

All of these were found by reading. None was reproduced or reported.

## Known gaps

- About one in seven methods that capture output is not judged.
- A method that writes input before it reads any output can block both sides. The rule does not call it safe, but does not report it either.
- "Safe" is about waiting for good. If a time limit makes the method leave but nobody stops the program, the program may keep running.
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
