<img src="assets/logo.svg" alt="" width="96" height="96">

# Imara

Imara finds places where code does the same job in several ways and some of them are wrong. *Imara* is Swahili for strong, firm and stable.

| What it finds | C# | TypeScript | JavaScript | Python |
|---|:-:|:-:|:-:|:-:|
| **Repeated code:** functions that exist more than once | ✓ | ✓ | ✓ | ✓ |
| **Missed copies:** you changed one, and another still has the old code | ✓ | ✓ | ✓ | ✓ |
| **Methods that can hang:** they run a program or download something, and can wait for ever | ✓ | – | – | – |

Use it in a terminal, in [VS Code](vscode), or let [Claude Code](plugin) use it by itself.

## Install

You need [git](https://git-scm.com). To find C# methods that can hang, you also need the [.NET SDK](https://dotnet.microsoft.com/download), 10 or newer; repeated code and missed copies work without it. Then open a terminal and paste one line.

**Windows**, in PowerShell:

```powershell
irm https://raw.githubusercontent.com/nerdcules/Imara/main/install.ps1 | iex
```

**Linux, or a Mac with an Apple chip:**

```bash
curl -fsSL https://raw.githubusercontent.com/nerdcules/Imara/main/install.sh | sh
```

This picks the right files for your computer, checks them, and installs:

- the `imara` program, in the folder `.imara/bin` in your home folder;
- the [VS Code extension](vscode), if you have VS Code. To see it, open a project, press `Ctrl+Shift+P` (`Cmd+Shift+P` on a Mac) and choose **Imara: Open Live View**.

Run the same line again to update both. The extension can also update itself: **Imara: Check for Updates**. You can read the scripts first: [install.ps1](install.ps1), [install.sh](install.sh). To install by hand, or if something goes wrong, see [Installing by hand](#installing-by-hand).

The examples below write `imara`. For that to work, add the folder to your `PATH`, or write the full path: `~/.imara/bin/imara`.

### For Claude Code

A skill lets Claude Code use Imara by itself: after it changes a function, it looks for copies that still have the old code. It can also explain a diagnostic report from the VS Code extension. It needs the program from above. In Claude Code, type these two lines, one at a time:

```
/plugin marketplace add nerdcules/Imara
/plugin install imara@imara
```

[How the skill works](plugin), with a diagram and six scenarios. The skill itself is one file: [SKILL.md](plugin/skills/imara/SKILL.md).

## Code that exists more than once

```bash
imara copies path/to/app
```

This lists functions that are nearly the same, and how many commits had to edit more than one of them. It then lists changes in the Git history that reached only one of two similar functions. It reads TypeScript, JavaScript, C# and Python, and needs no build and no installed packages.

Imara compares the code, not the names: two functions that are both called `save` are not copies unless their code is. "The same code" means that only the functions' own names, layout, comments, text in quotes or numbers differ. Each group comes with advice, such as which values to make parameters, or when a C# method could be an extension method. Name several folders to find copies across repositories:

```bash
imara copies path/to/web path/to/api
```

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

The extension in [`vscode`](vscode) draws all of this as you work, for every project in the window: what Imara is doing, which folders and files repeat each other, which copies your last change missed, and which C# methods can hang.

[![The live view of a made-up shop with TypeScript, C# and Python projects: the steps of both checks, three missed copies, and a map of the folders that repeat each other](vscode/media/screenshot.png)](vscode)

## CodeGraph

Imara does not need CodeGraph installed. It bundles two small libraries from it, `CodeGraph.Processes` and `CodeGraph.Workspaces`, as packages in `packages/`. To update them, run this in the CodeGraph repository with a new version number, then change the version in `src/Imara/Imara.csproj`:

```bash
dotnet pack src/CodeGraph.Processes -c Release -p:Version=0.1.1 -o <imara>/packages
dotnet pack src/CodeGraph.Workspaces -c Release -p:Version=0.1.1 -o <imara>/packages
```

## Installing by hand

1. Find your system. On Windows: **Settings > System > About > System type**. "ARM-based processor" means `arm64`, anything else `x64`.
2. Download the file from the [releases page](https://github.com/nerdcules/Imara/releases), under **Assets**:

   | System | VS Code extension | Program |
   |---|---|---|
   | Windows, x64 | `imara-vscode-win-x64.vsix` | `imara-win-x64.zip` |
   | Windows, ARM | `imara-vscode-win-arm64.vsix` | `imara-win-arm64.zip` |
   | Linux, x64 | `imara-vscode-linux-x64.vsix` | `imara-linux-x64.tar.gz` |
   | Linux, ARM | `imara-vscode-linux-arm64.vsix` | `imara-linux-arm64.tar.gz` |
   | Mac with an Apple chip | `imara-vscode-macos-arm64.vsix` | `imara-macos-arm64.tar.gz` |

3. **The extension:** in VS Code, press `Ctrl+Shift+P` (`Cmd+Shift+P` on a Mac), type `vsix`, choose **Extensions: Install from VSIX...**, and pick the file you downloaded. Double-clicking the file does not install it. The extension has the program inside.
4. **The program:** unpack the file and run `imara` from the folder inside.

If something goes wrong:

| What you see | What to do |
|---|---|
| Double-clicking the `.vsix` opens Visual Studio, or shows an error | That is another program. Install it from inside VS Code, as in step 3. |
| `code` is not recognized, or not found | Use step 3, which does not need that command. |
| The file is not found | `code --install-extension` needs the full path of the file, such as `$HOME\Downloads\imara-vscode-win-x64.vsix`. |
| The live view says that .NET is missing, or shows a link that starts with `https://aka.ms/dotnet` | Only the check for methods that can hang needs it. Install the .NET SDK, 10 or newer, and restart VS Code. On an ARM computer, take the Arm64 version. |
| Nothing happens in VS Code | Open a folder that is a git repository, and trust it when VS Code asks. |
| Windows or macOS warns about the file | The files are not signed. `SHA256SUMS` on the releases page has their checksums. |

## Tests

```bash
dotnet build Imara.slnx
dotnet test --solution Imara.slnx --no-build
```

The program is in two parts. `imara` (`src/Imara`) finds repeated code and is published as native code, so that it starts fast and needs no .NET. It starts `imara-check` (`src/Imara.Check`) for `check` and `methods`, which use Roslyn and need .NET.

To make and test the packages for your own system, you need the [tools that .NET's native code needs](https://learn.microsoft.com/dotnet/core/deploying/native-aot/#prerequisites). Run `npm run package` and then `npm run test:packages` in `vscode`. The second opens a VS Code window with a throwaway profile. Pushing a tag such as `v0.1.0` builds and publishes a release.

## Licence

MIT: see `LICENSE`. The packages also contain libraries by others, listed with their licences in `THIRD-PARTY-NOTICES.txt`.
