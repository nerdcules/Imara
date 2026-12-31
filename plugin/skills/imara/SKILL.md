---
name: imara
description: Checks code with the imara program. Use it after changing a function in a C#, TypeScript, JavaScript or Python git repository, before committing or calling the work done, to find copies of that function that still have the old code. Use it when asked about duplicated, repeated or copy-pasted code, or about cleaning up AI-written code. In C#, also use it after writing or changing code that runs another program (Process.Start) or downloads a stream (HttpClient), and when asked why something hangs.
---

# Imara

`imara` finds functions that exist more than once, changes that reached only one of the copies, and C# methods that can wait forever.

## Find the program

Run `imara --version`, as a command of its own. If it is not found, use `~/.imara/bin/imara` in its place (`~/.imara/bin/imara.exe` on Windows). If that is missing too, say so and point the user to https://github.com/nerdcules/Imara#install. Do not install it without asking.

## After changing a function: was a copy missed?

Run this before you commit or say that you are done. It needs no build, and takes about a second in a small project:

```bash
imara copies <repository> --changed
```

`--changed` means everything not yet committed; `--changed=main` means everything since `main`. Exit code 0: nothing found. 1: a copy may have been missed. 2: could not check, and the reason is on stderr; do not report that as a pass.

For each copy listed as "not here", read both functions, then:

- The same reason applies there: change it too, if that is within what the user asked for. Otherwise tell the user where it is.
- The copies differ on purpose: leave it, and say so in a few words.

Run it again after a fix. It does not report edits that change only a number or a text, and it sees a new file only after `git add`. For those, look at the copies yourself with the list below.

## Which functions exist more than once?

```bash
imara copies <repository>
```

Name several repositories to find copies across them too. The groups at the top come first because commits had to edit several of their copies together: those are the ones most worth merging. Before you write a helper, search the code for one that already does the job.

"The same code" means that only the functions' own names, layout, comments, strings or numbers differ. Otherwise the report says how alike they are: read what differs before you call them duplicates.

Do not merge copies unless the user asks for it. When they do, use the "Advice" line as a start, and check it against the code. Take one group at a time, keep what each caller gets the same, and run the tests after each.

The part called "CHANGES THAT MAY HAVE MISSED A COPY" comes from old commits and is often wrong: in a trial, 5 of 11 were. Read both functions first, and present what is left as questions.

## Can this C# hang?

This loads the solution with MSBuild, which can run code from the project. Run it only on code that the user already builds or trusts. Restore first (`dotnet restore`):

```bash
imara check <file.slnx, file.sln or file.csproj>
```

Exit code 0: nothing found. 1: methods that can hang. 2: some projects were not checked; name them.

- **Can hang**: read the method. If the report names a method in this code that already does the job safely, use that instead of writing another. Otherwise do what the report advises.
- **Not judged**: Imara could not tell, and gives the reason. Read the code yourself. This is not a pass.
- **Safe**: right most of the time, not always.

It covers only programs whose output is captured, and `HttpClient` downloads read as a stream. "No problems found" says nothing about other ways to hang.

## Tell the user

Say what you ran, what it found, what you changed and what you left alone. `--json` gives results to process; `imara --help` lists the rest.
