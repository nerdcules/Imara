# Imara diagnostic: CodeGraph

29 December 2026. Commit `663c763`, about 51,000 lines, mostly C#. All work was done on a copy; the repository was not changed.

## Verdict: leave the design alone, repair three small things

This is a healthy codebase. It builds with no warnings, all 559 .NET tests ran without a failure (5 were skipped on Windows), and there is very little copy-paste or dead code. It does not need a rebuild or a cleanup sprint. The defects worth fixing share one cause: code that starts another program was written separately in several places, and only some copies are right.

## Fix these first

### 1. `compare` can hang forever
`CodeGraph.Indexer/CompareCommand.cs:410` (`TreeState`)

It captures git's error output but never reads it, and has no time limit. If git prints enough warnings, both programs wait on each other. **Reproduced** with a stand-in `git` that printed 4,000 warnings: still blocked at the 10-second cutoff. `RepoSetup.Run` handled the same output in 0.4 seconds. No test that ran on Windows reaches this method.

### 2. Two time limits do not work
`CodeGraph.Core/Worktree.cs:166` (`HeadFromGit`, 5 s) and `CodeGraph.Indexer/MsBuildSetup.cs:43` (`InstalledSdks`, 10 s)

Both read all the output before they start the clock, so a stuck program blocks them for as long as it is stuck. **Reproduced** for `HeadFromGit`: 15.3 seconds against a 5-second limit, returning only when the stand-in exited. `InstalledSdks` has the same pattern but was not run. `HeadFromGit` is only a fallback for unusual repositories, so the risk is low but real.

**One fix for both findings:** `RepoSetup.Run` already does this correctly, but it is private. Move it to `CodeGraph.Core`, let callers set the time limit, and use it in these three places and in `RepoSetup.GitIgnores` (line 727), which has no limit either. Add tests for a silent program and a noisy one.

### 3. Extension install fails when Git's `tar` comes first
`vscode-extension/src/install.ts:162`

Git's `tar` reads `C:\...` as a remote computer name: "Cannot connect to C: resolve failed". **Reproduced:** the extension's unit tests failed from Git Bash, and all 24 passed with the normal Windows PATH. It can affect anyone whose PATH puts Git's tools first. Use the full path to Windows' own `tar.exe`, or run it in the archive's folder with relative names, as the tests already do.

## Tidy when you are nearby

- **Wrong database in `CLAUDE.md`, line 3:** it says SQLite, but the graph is a DuckDB file. Coding agents read this first.
- **Misplaced comment in `Program.cs`:** the summary above `SameStat` describes replacing the graph file, which is a different function.
- **Same function, two names:** `GraphImport.Str` (line 149) and `ClaudeLog.String` (line 183).
- **Same function, two files:** `LspServer.Hash` (line 61) repeats `Embeddings.Hash` (line 81).
- **Repeated shutdown block:** `Program.cs:349` and `ReindexWatch.cs:224`.

**Leave these separate:** `QuestionLog.Safe` and `ObsidianExport.SafeName` look alike but follow different rules. So do the short query methods in `GraphStore`.

## Speed

| Task on this repository | Time |
|---|---|
| `codegraph callers` | about 0.4 s |
| Re-index with nothing changed | 7.1 s and 8.1 s |
| Full index | 23 to 34 s of indexing, plus loading |

**The one worth looking at is the re-index.** CodeGraph's own work takes about 0.4 seconds. Nearly all the rest is before that, mostly loading the solution. The code already notes this cost, and watch mode avoids it. A check for changed files before loading could skip it, but must also notice added files and project changes.

The full index spends most of its time in the C# compiler's analysis, one file at a time. Running files in parallel might help; this was not tested.

## Tests

The .NET tests cover **77% of source lines** (7,307 of 9,547). This was measured on Windows and misses code run in separate processes, so treat low figures as places to check.

| File | Covered |
|---|---|
| `CodeGraph.Web/WebApi.cs` | 0% |
| `CodeGraph.Mcp/LiveLauncher.cs` | 2% |
| `CodeGraph.Core/ReleaseFolder.cs` | 16% |
| `CodeGraph.Mcp/CodeGraphTools.cs` | 25% |
| `CodeGraph.Indexer/CompareCommand.cs` | 40% |

`CodeGraphTools.cs` matters most, because it holds the tools that assistants call.

The most complex function is `ScipImport.Read` (`ScipImport.cs:31`, 275 lines, complexity 116). Its file is 91% covered, so split it only when you next need to change it.

## What was not checked

Security, macOS and Linux behaviour, the Obsidian plugin, the extension's install and integration tests, and the install scripts. The two hangs were shown with a stand-in `git`, not seen in normal use.
