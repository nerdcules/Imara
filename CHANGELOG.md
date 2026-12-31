# Changes

## 0.1.4

- `imara copies` starts faster and is about a third quicker, as native code. It no longer needs .NET, and neither do repeated code and missed copies in VS Code.
- `imara check` answers sooner: about a fifth on a small solution. It also runs on a computer that has only a newer .NET than 10.
- Fixed: a C# check that was stopped while it started could leave a `dotnet` process running.

To update from 0.1.3, choose **Imara: Check for Updates** in VS Code. Otherwise run the install line again, then reload VS Code. [How to install](https://github.com/nerdcules/Imara#install)

## 0.1.3

- **Imara: Check for Updates** finds, checks and installs a newer version. It can also look by itself once a day, if you turn that on.
- The live view shows what Imara is doing, step by step, with the number of files read and the solution being checked.
- A map of the folders, files or projects that repeat each other, with the longest pairs in a list beside it. A folder that was copied whole is one pair.
- The languages that were read, C#, TypeScript, JavaScript and Python, are shown and can be filtered. It says which check covers which language.
- Names and paths are never cut off, and the page has no empty half. Point at anything for an explanation.
- The Claude Code skill has a page that explains how it works, with a diagram and scenarios.
- `imara copies` says how many functions it read in each language.
- Copies say where they are: "the same code in portal and portal-us". What differs between their paths is in bold, and the title above two copies side by side names it too.
- The advice says when files have the same path in two folders, so that one folder may be a copy of the other.
- Fixed: the advice for copies in two projects of one repository was to share a class, which the other project could not use. It now looks for the project file that each copy belongs to.

To update, run the install line again, then reload VS Code. From this version on, **Imara: Check for Updates** does it. [How to install](https://github.com/nerdcules/Imara#install)

## 0.1.2

- The findings in the side bar are sorted by folder, file or project. Filter them by text, kind or project.
- Each kind of finding says what it means, in the side bar and in the live view.
- A second list in the side bar, "What was read", names every project and solution, and what could not be read.
- A diagnostic log of times, sizes and problems, with a report you can read and share. It holds no code and no names from your projects, and is not sent anywhere.
- `--json` also says how long each part took, and the most memory used.
- Fixed: files in the top folder of a project had a cut-off name when the grid compared folders.

To update, run the same install line again, then reload VS Code. [How to install](https://github.com/nerdcules/Imara#install)

## 0.1.1

- The live view covers every project in the window, not only the first folder and one solution. It names each one it could not read.
- .NET Framework 4.8 projects that are in no solution are checked for hangs too.
- `imara copies` takes several folders and finds copies across repositories.
- A grid shows which files, folders or projects repeat each other. Choose a square to list the copies, and compare two side by side.
- Filters: missed copies, repeated code or hangs; by project, file or function; and hangs by verdict and kind.
- Advice for each group of copies: where to put the one that stays, which values to make parameters, and when a C# method could be an extension method. Methods that can hang get advice too.
- An Imara icon in the activity bar opens a list of what was found, with a count.
- Each group of copies says whether its functions are the same code, or how alike they are.
- The live view says plainly when .NET 10 is missing.

To update, run the same install line again. [How to install](https://github.com/nerdcules/Imara#install)

## 0.1.0

The first release. Imara is young, so this is a pre-release.

**What it does**

- `imara copies` finds functions that exist more than once, and changes that reached only one of the copies. It reads C#, TypeScript, JavaScript and Python.
- `imara check` finds C# methods that run a program or download something in a way that can hang. C# only.
- The VS Code extension draws both as you work.

**Which file**

| System | Program | VS Code extension |
|---|---|---|
| Windows, x64 | `imara-win-x64.zip` | `imara-vscode-win-x64.vsix` |
| Windows, ARM | `imara-win-arm64.zip` | `imara-vscode-win-arm64.vsix` |
| Linux, x64 | `imara-linux-x64.tar.gz` | `imara-vscode-linux-x64.vsix` |
| Linux, ARM | `imara-linux-arm64.tar.gz` | `imara-vscode-linux-arm64.vsix` |
| Mac with an Apple chip | `imara-macos-arm64.tar.gz` | `imara-vscode-macos-arm64.vsix` |

The extension has the program inside, so you need only one of the two. Both need git and the .NET 10 runtime; `imara check` needs the .NET 10 SDK. [How to install](https://github.com/nerdcules/Imara#install)

**How often it is right**

Measured on open-source projects it had not seen:

- Programs that can hang: 70 of 72 "safe" verdicts were right, and 39 of 40 "unsafe" ones in a random sample. The mistakes found are fixed. About one in three methods could not be judged.
- Downloads that can hang: all 86 "unsafe" and all 13 "safe" verdicts were right. 109 others could not be judged.
- Changes in the git history that missed a copy: of 11 reported, 3 were worth raising, 3 were arguable and 5 were wrong. Read both functions before you change anything.

The AI agent that wrote the checks also read these results. Nobody else has reviewed them.

**Good to know**

- `imara check` loads your project with MSBuild, which can run code from it. Use it only on code you trust.
- The files are not signed, so Windows or macOS may warn you. `SHA256SUMS` has their checksums.
