# Imara

Imara finds places where code does the same job in several ways and some of them are wrong. *Imara* is Swahili for strong, firm and stable.

## Code that exists more than once

```bash
dotnet run --project src/Imara -- copies path/to/app
```

This lists functions that are nearly the same, and how many commits had to edit more than one of them. It then lists changes in the Git history that reached only one of two similar functions. It reads TypeScript, JavaScript, C# and Python, and needs no build and no installed packages.

To check your own work before you commit it, or an agent's:

```bash
dotnet run --project src/Imara -- copies path/to/app --changed
```

| Option | Meaning |
|---|---|
| `--changed` | Only changes since the last commit; `--changed=main` for those since `main` |
| `--all` | The whole list, with the less certain changes |
| `--json` | Machine-readable output |

Exit codes: **0** done, **1** with `--changed` when a copy may have been missed, **2** could not check.

The list of copies is dependable. The changes from history are not: on 40 apps it had not seen, 3 of 11 were worth raising, 3 were arguable and 5 were wrong. See `diagnostics/copies-field-test.md`. Tests, generated files and stock shadcn/ui components are left out.

## Programs that can hang

This check looks at C# methods that run another program and capture its output. It reports the ones that can hang, and names a method in the same codebase that already does it safely.

```bash
dotnet run --project src/Imara -- check path/to/App.slnx
```

| Option | Meaning |
|---|---|
| `--json` | Machine-readable output |
| `--include-tests` | Check test projects too |

Exit codes: **0** no problems, **1** problems found, **2** some code could not be checked. Restore the solution first (`dotnet restore`).

### What it reports

- A time limit that starts only after all output has been read, so it never applies.
- No time limit at all.
- An output stream that is captured but never read, or is read only after the other one, or the program, has ended.

### Limits

- C# only.
- It reads one method at a time. If the program or its time limit is up to other code, the method is listed as "not judged". Each comes with the reason.
- "Safe" is right most of the time, not always. On 229 open-source projects it had not seen, 45 of its 49 "safe" verdicts were right, and so were all 40 "unsafe" ones in a random sample from the last 131. The four mistakes are fixed, but the fixed rule has not met new code yet: see `diagnostics/field-test.md`.
- A method that handles several programs is never called safe.
- It does not check for a program that stops reading its input.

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

## Licence

MIT: see `LICENSE`.
