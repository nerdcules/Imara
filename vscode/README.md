# Imara for VS Code

A live picture of three things in all the projects of your window:

| | C# | TypeScript | JavaScript | Python |
|---|:-:|:-:|:-:|:-:|
| Repeated code | ✓ | ✓ | ✓ | ✓ |
| Changes that missed a copy | ✓ | ✓ | ✓ | ✓ |
| Methods that can hang | ✓ | – | – | – |

- **Repeated code.** A map joins the folders, files or projects that repeat each other: the thicker a line, the more code. The list beside it has the same pairs, most lines first. Choose one to list the copies, and **Compare** to see two side by side. **Grid** shows every place against every other, and **Functions** joins each function to its copies.
- **Changes that missed a copy.** You repair one copy and save. Each copy that still has the old code is marked with a dashed line, and gets a warning in the editor.
- **C# methods that can hang**, because they run a program or download something with no working time limit.

![The live view of a made-up shop with TypeScript, C# and Python: the steps of both checks at the top, three missed copies, and a map of the folders that repeat each other with the longest pairs in a list](media/screenshot.png)

*The project is made up; the results are Imara's own.*

Run **Imara: Open Live View**, or click *Imara* in the status bar. The two lines of steps at the top show what Imara is doing: which step runs, how many files it has read, and which solution it is checking. Point at anything to see what it means. If your system is set to reduce motion, nothing moves. The view updates when you save, and also when an AI agent or git changes files on disk. Above a function, a line says how many copies it has; click it to see them.

The Imara icon in the bar at the side opens the same findings as a list. Its number counts missed copies and methods that can hang.

![The findings in the side bar: a filter box, a choice of kind and project, and under Missed copies, Can hang and Repeated code the findings by folder, each with a short explanation](media/findings.png)

- **Filter** by file or function, by kind, by language and by project.
- **Group by** folder, file or project. Code with copies in two folders is listed under both, and counts once.
- Click a missed copy or a method to open it. Open a group of copies to see where they are, compare them and read the advice.
- **What was read**, below it, lists every project and solution, and what could not be read.

Each group of copies comes with **advice**: where to put the one that stays, which values to make parameters, and when a C# method could be an extension method. It follows fixed rules from what the code shows, so treat it as a start, not a decision.

Filter by language, project, file or function, or show only missed copies, repeated code or hangs. The line under the title lists every project and solution, and says which could not be read and why.

**Are copies the same, or only the same in name?** Imara compares the code. Two functions that are both called `save` are not copies unless their code is. "The same code" means that only the functions' own names, layout, comments, text in quotes or numbers differ. Otherwise the view says how alike they are, from 90%.

## Install

You need git and, only to find C# methods that can hang, the [.NET SDK](https://dotnet.microsoft.com/download), 10 or newer. Then paste one line in a terminal.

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

## Update

Press `Ctrl+Shift+P` and choose **Imara: Check for Updates**. It is also in the "..." menu of the Findings list. Imara asks GitHub for the newest release, and installs it if you say so, after checking that the file is the one that was released. Set `imara.checkForUpdates` to be told by itself, once a day at most.

The `imara` program that a terminal and the Claude Code skill use is a separate copy. After an update, Imara offers to write its install line in a terminal for you to run.

Versions before 0.1.3 do not have this command: run the install line above once more.

## Settings

| Setting | Meaning |
|---|---|
| `imara.live` | Scan again when a source file changes. On by default. |
| `imara.hangChecks` | `onSave` (default), `manual` or `off`. This check loads the whole solution, so it is the slower one. |
| `imara.solution` | The solution to check, for each folder. When empty, Imara checks every solution it finds, and the projects that are in none. |
| `imara.codeLens` | The line above functions that have copies. |
| `imara.checkForUpdates` | Look for a newer version once a day. Off by default. |
| `imara.path` | Another `imara` program to use instead of the one inside the extension. |

## Limits

- It reads files as they are on disk, so it sees your typing only once you save.
- A small project updates in about a second. Two with about 9,000 source files took 7 and 9 seconds.
- It reads the files git tracks. A new file counts after `git add`.
- An edit that changes only a number or a text is not reported as missed: copies often differ there on purpose.
- Copies that differ in more than about a tenth of their code are no longer listed as repeated.
- Copies: TypeScript, JavaScript, C# and Python. Hangs: C# only, without test projects, and the solution must be restored. .NET Framework 4.8 projects work too, in the old format as well as the new.
- A project that git does not track is checked for hangs, but not read for copies. The view names it.
- It checks at most 12 solutions.
- It does not run in Restricted Mode: checking C# loads the project with MSBuild, which can run code from it.

How often Imara is right is in the [main README](https://github.com/nerdcules/Imara#limits).

Nothing from your code leaves your computer. Imara goes online only to look for an update and download it, when you ask for that or turn on `imara.checkForUpdates`. GitHub then sees your address, as with any visit.

## When something is slow or wrong

Imara keeps a diagnostic log: how long each part of a scan took, how much there was to read, how much memory it used, and what went wrong.

- **Imara: Show Diagnostic Log** shows it as it is written. VS Code also keeps it as a file in its own log folder.
- **Imara: Create Diagnostic Report** sums it up in a text that you can read, and send to someone if you want to. Imara itself sends nothing.

**It holds nothing from your code.** No code, and no names of files, folders, projects or functions: a solution is only a number. Imara can write only numbers and a fixed list of its own words there, so an error message with a path in it is replaced by its known cause, such as `packages-missing`, or by `other`. This is what a line looks like:

```text
hangs checked solution=3 kind=csproj projects=1 ms=3129 loadMs=2478 compileMs=159 judgeMs=295 memoryMb=114 unsafe=1 notChecked=0 causes=net-framework-pack-missing
```

## Tests

```bash
npm test              # needs a built Imara: dotnet build Imara.slnx
npm run test:vscode   # opens a VS Code window with a throwaway profile
```
