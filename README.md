<img src="assets/logo.svg" alt="" width="96" height="96">

# Imara

Imara finds places where code does the same job in several ways and some of them are wrong. *Imara* is Swahili for strong, firm and stable.

## Install

Imara needs git and the [.NET 10 runtime](https://dotnet.microsoft.com/download/dotnet/10.0). `imara check` needs the .NET 10 SDK.

Download the file for your system from the [releases page](https://github.com/nerdcules/Imara/releases) and unpack it. Or, on a Mac with an Apple chip or on Linux:

```bash
# linux-x64, linux-arm64 or macos-arm64
curl -fsSL https://github.com/nerdcules/Imara/releases/download/v0.1.0/imara-macos-arm64.tar.gz | tar -xz
./imara-macos-arm64/imara --version
```

In PowerShell on Windows:

```powershell
# win-x64 or win-arm64
curl.exe -fsSLO https://github.com/nerdcules/Imara/releases/download/v0.1.0/imara-win-x64.zip
tar -xf imara-win-x64.zip
.\imara-win-x64\imara --version
```

Add the folder to your `PATH` to run it as `imara`, as below. From a clone, write `dotnet run --project src/Imara --` instead of `imara`. The [VS Code extension](vscode) has the program inside.

The files are not signed, so Windows or macOS may warn you about one that you downloaded in a browser. `SHA256SUMS` on the same page has their checksums.

## Code that exists more than once

```bash
imara copies path/to/app
```

This lists functions that are nearly the same, and how many commits had to edit more than one of them. It then lists changes in the Git history that reached only one of two similar functions. It reads TypeScript, JavaScript, C# and Python, and needs no build and no installed packages.

To check your own work before you commit it, or an agent's:

```bash
imara copies path/to/app --changed
```

| Option | Meaning |
|---|---|
| `--changed` | Only changes since the last commit; `--changed=main` for those since `main` |
| `--all` | The whole list, with the less certain changes |
| `--json` | Machine-readable output |

Exit codes: **0** done, **1** with `--changed` when a copy may have been missed, **2** could not check.

The list of copies is dependable. The changes from history are not: on 40 apps it had not seen, 3 of 11 were worth raising, 3 were arguable and 5 were wrong. See `diagnostics/copies-field-test.md`. Tests, generated files and stock shadcn/ui components are left out.

## Programs and downloads that can hang

This check looks at C# methods that run another program and capture its output, or that download something as a stream. It reports the ones that can hang, and names a method in the same codebase that already does it safely.

```bash
imara check path/to/App.slnx
```

| Option | Meaning |
|---|---|
| `--json` | Machine-readable output |
| `--include-tests` | Check test projects too |
| `--methods=<file>` | Also use the methods described in this file |

Exit codes: **0** no problems, **1** problems found, **2** some code could not be checked. Restore the solution first (`dotnet restore`).

### What it reports

For a program:

- A time limit that starts only after all output has been read, so it never applies.
- No time limit at all.
- An output stream that is captured but never read, or is read only after the other one, or the program, has ended.

For a download that uses `HttpCompletionOption.ResponseHeadersRead` or `GetStreamAsync`:

- A read with no time limit of its own. `HttpClient.Timeout` and the token given to the request stop counting once the headers are in. If the server then goes silent, the read waits for good.

To fix it, give the reads a token too, from a `CancellationTokenSource` with a time. For small answers, leave out `ResponseHeadersRead` instead.

### Teaching it new methods

What Imara knows about methods that run programs or download is in `methods.json`, next to the program. It is read each time Imara runs, so a new method needs no new build. If a method changes how the check itself must reason, that still needs code.

To see what it knows, and which process methods in your code it does not know yet, most used first:

```bash
imara methods
imara methods path/to/App.slnx
```

To add your own, put a file called `imara.methods.json` next to the solution:

```json
{
  "methods": [
    { "method": "MyApp.Shell.Run", "does": "runs", "rank": 1 },
    { "method": "MyApp.Git.Read", "does": "runs", "limit": "always" }
  ]
}
```

- `does` says what the method does. `methods.json` explains every word it can be.
- `limit` is `always` for a method with its own time limit. Otherwise a call needs a time or a token.
- `rank` decides which method Imara suggests first, 1 being the best, when no method in the code does the job safely.

An entry replaces an earlier one for the same method. Imara takes these files at their word, so a wrong entry gives wrong verdicts. It names each file that it uses.

### Limits

- C# only.
- It reads one method at a time. If the program or its time limit is up to other code, the method is listed as "not judged". Each comes with the reason. If the callers decide on the time limit, the calls in all the projects of the solution are looked at too. A download is also followed into the methods it is handed to.
- Generated files are left out of the report. It says how many methods in them can hang.
- "Safe" is right most of the time, not always. In the latest trial, on 100 open-source projects it had not seen, 70 of 72 "safe" verdicts were right, and 39 of 40 "unsafe" ones in a random sample. The mistakes found are fixed. About one in three methods could not be judged. In the trial before that, on 150 projects, all 173 "safe" ones were right: see `diagnostics/field-test.md`.
- A method that handles several programs is never called safe.
- .NET 11's `SafeProcessHandle` methods are not checked.
- It does not check for a program that stops reading its input.
- For downloads, it knows only `HttpClient`. In the latest trial, on 86 open-source projects it had not seen, all 86 "unsafe" and all 13 "safe" verdicts were right. It could not judge 109 others. In the trial before that, on 150 projects, 124 of 129 and 24 of 25 were right: see `diagnostics/download-field-test.md`.
- On .NET Framework, downloads are not judged.

## How it works

![How Imara works: "imara copies" reads functions and the git history to find copies and changes that missed one; "imara check" loads a C# solution and judges each method, following its callers; both give text or JSON](assets/architecture.svg)

The two checks work separately:

- **`imara copies`** ([src/Imara/Copies](src/Imara/Copies)) parses files without building them. It compares functions by the short runs of code they share, then replays the git history, or your uncommitted work, to see which copies a change did not reach.
- **`imara check`** ([src/Imara](src/Imara)) needs the compiler's view of the code, so it loads the whole solution. One rule judges programs and one judges downloads. When a time limit comes from outside a method, it looks at the callers.

## In VS Code

The extension in [`vscode`](vscode) draws all of this as you work: which functions are copies, which copies your last change missed, and which methods can hang.

[![The live view of a made-up C# shop](vscode/media/screenshot.png)](vscode)

## CodeGraph

Imara does not need CodeGraph installed. It bundles two small libraries from it, `CodeGraph.Processes` and `CodeGraph.Workspaces`, as packages in `packages/`. To update them, run this in the CodeGraph repository with a new version number, then change the version in `src/Imara/Imara.csproj`:

```bash
dotnet pack src/CodeGraph.Processes -c Release -p:Version=0.1.1 -o <imara>/packages
dotnet pack src/CodeGraph.Workspaces -c Release -p:Version=0.1.1 -o <imara>/packages
```

## Tests

```bash
dotnet build Imara.slnx
dotnet test --solution Imara.slnx --no-build
```

To make and test the packages for your own system, run `npm run package` and then `npm run test:packages` in `vscode`. The second opens a VS Code window with a throwaway profile. Pushing a tag such as `v0.1.0` builds and publishes a release.

## Licence

MIT: see `LICENSE`. The packages also contain libraries by others, listed with their licences in `THIRD-PARTY-NOTICES.txt`.
