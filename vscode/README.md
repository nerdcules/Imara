# Imara for VS Code

A live picture of three things in your project:

- **Repeated code.** An arch joins copies of the same function. The thicker the arch, the more commits had to edit more than one of them.
- **Changes that missed a copy.** You repair one copy and save. A moving dashed arch runs to each copy that still has the old code, and that copy gets a warning in the editor.
- **C# methods that can hang**, because they run a program or download something with no working time limit.

![The live view of a made-up C# shop: arches join repeated functions, and a dashed arch runs from a changed function to two copies with the old code](media/screenshot.png)

*The project is made up; the results are Imara's own.*

Run **Imara: Open Live View**, or click *Imara* in the status bar. The view updates when you save, and also when an AI agent or git changes files on disk. Above a function, a line says how many copies it has; click it to see them.

## Install

You need git and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). Then paste one line in a terminal.

Windows, in PowerShell:

```powershell
irm https://raw.githubusercontent.com/nerdcules/Imara/main/install.ps1 | iex
```

Linux, or a Mac with an Apple chip:

```bash
curl -fsSL https://raw.githubusercontent.com/nerdcules/Imara/main/install.sh | sh
```

Open a project, press `Ctrl+Shift+P` (`Cmd+Shift+P` on a Mac) and choose **Imara: Open Live View**.

With a `.vsix` file from the [releases page](https://github.com/nerdcules/Imara/releases): press `Ctrl+Shift+P`, choose **Extensions: Install from VSIX...** and pick the file. More help: [Installing by hand](https://github.com/nerdcules/Imara#installing-by-hand).

## Settings

| Setting | Meaning |
|---|---|
| `imara.live` | Scan again when a source file changes. On by default. |
| `imara.hangChecks` | `onSave` (default), `manual` or `off`. This check loads the whole solution, so it is the slower one. |
| `imara.solution` | The solution to check. When empty, Imara takes the one nearest the top. |
| `imara.codeLens` | The line above functions that have copies. |
| `imara.path` | Another `imara` program to use instead of the one inside the extension. |

## Limits

- It reads files as they are on disk, so it sees your typing only once you save.
- A small project updates in about a second. Two with about 9,000 source files took 7 and 9 seconds.
- It reads the files git tracks. A new file counts after `git add`.
- An edit that changes only a number or a text is not reported as missed: copies often differ there on purpose.
- Copies that differ in more than about a tenth of their code are no longer listed as repeated.
- Copies: TypeScript, JavaScript, C# and Python. Hangs: C# only, without test projects, and the solution must be restored.
- In a window with several folders, it looks at the first.
- It does not run in Restricted Mode: checking C# loads the project with MSBuild, which can run code from it.

How often Imara is right is in the [main README](https://github.com/nerdcules/Imara#limits).

Nothing leaves your computer.

## Tests

```bash
npm test              # needs a built Imara: dotnet build Imara.slnx
npm run test:vscode   # opens a VS Code window with a throwaway profile
```
