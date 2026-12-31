// Builds imara for this computer and packs it twice into dist/: on its own, and inside the VS Code extension.
'use strict';
const { execFileSync } = require('node:child_process');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');

const extension = path.join(__dirname, '..');
const root = path.join(extension, '..');
const server = path.join(extension, 'server');
const dist = path.join(root, 'dist');
const windows = process.platform === 'win32';
const name = `${{ win32: 'win', darwin: 'macos' }[process.platform] ?? process.platform}-${process.arch}`;
const run = (file, args, options) => execFileSync(file, args, { stdio: 'inherit', ...options });

fs.rmSync(server, { recursive: true, force: true });
fs.mkdirSync(dist, { recursive: true });
// The native build of imara asks vswhere, which Visual Studio leaves off the PATH, for the linker.
if (windows) process.env.PATH += path.delimiter + path.join(process.env['ProgramFiles(x86)'], 'Microsoft Visual Studio', 'Installer');
for (const part of ['Imara.Check', 'Imara']) run('dotnet', ['publish', path.join(root, 'src', part), '-c', 'Release', '-o', server, '-p:DebugType=none', '--nologo', '-v', 'q']);

// Whoever passes on a library must pass on its licence, so a new one may not slip in.
const notices = fs.readFileSync(path.join(server, 'THIRD-PARTY-NOTICES.txt'), 'utf8');
const covered = new Set([...notices.matchAll(/^Packages: (.*)$/gm)].flatMap((m) => m[1].trim().split(', ')));
const check = JSON.parse(fs.readFileSync(path.join(server, 'imara-check.deps.json'), 'utf8')).libraries;
// Native code has no such file beside it: what went into it is what the build restored, with .NET itself.
const assets = JSON.parse(fs.readFileSync(path.join(root, 'src', 'Imara', 'obj', 'project.assets.json'), 'utf8'));
const missing = Object.entries({ ...check, ...assets.libraries }).filter(([id, l]) => l.type === 'package' && !covered.has(id.split('/')[0].replace(/^runtime\.[\w-]+\./, ''))).map(([id]) => id);
// .NET lists what it holds itself, and that list changes with its version.
const compiler = Object.entries(assets.libraries).find(([id]) => /^runtime\..*\.ILCompiler\//.test(id))[1].path;
const theirs = Object.keys(assets.packageFolders).map((f) => path.join(f, compiler, 'THIRD-PARTY-NOTICES.TXT')).find((f) => fs.existsSync(f));
if (!theirs) throw new Error("Did not find .NET's own notices");
fs.copyFileSync(theirs, path.join(server, 'DOTNET-THIRD-PARTY-NOTICES.txt'));
const parsers = fs.readdirSync(server).filter((f) => /^(lib)?tree-sitter-/.test(f)).map((f) => path.parse(f).name.replace(/^(lib)?tree-sitter-/, '')).sort().join();
if (missing.length) throw new Error(`THIRD-PARTY-NOTICES.txt does not cover ${missing.join(', ')}`);
if (parsers !== 'c-sharp,python,tsx,typescript') throw new Error(`Unexpected parsers: ${parsers}`);

const top = `imara-${name}`;
const work = fs.mkdtempSync(path.join(os.tmpdir(), 'imara-pack-'));
fs.cpSync(server, path.join(work, top), { recursive: true });
const archive = path.join(dist, `${top}.${windows ? 'zip' : 'tar.gz'}`);
fs.rmSync(archive, { force: true });
// Windows' own tar writes zip files; another tar may come first on the PATH.
if (windows) run(path.join(process.env.SystemRoot, 'System32', 'tar.exe'), ['-a', '-cf', archive, '-C', work, top]);
else run('tar', ['-czf', archive, '-C', work, top]);
fs.rmSync(work, { recursive: true, force: true });

run('npx', ['--yes', '@vscode/vsce@4.1.1', 'package', '--no-dependencies', '--target', `${process.platform}-${process.arch}`, '--out', `"${path.join(dist, `imara-vscode-${name}.vsix`)}"`.slice(...(windows ? [] : [1, -1]))], { cwd: extension, shell: windows });
