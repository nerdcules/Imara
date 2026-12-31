// Opens VS Code with a throwaway profile on the made-up shop, and runs index.js inside it.
//   node test/vscode/run.js [path of the VS Code program]
// Set IMARA_EXTENSION to an unpacked .vsix to test that, with the imara program inside it.
'use strict';
const { spawn } = require('node:child_process');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { makeShop, makeLegacy, imaraPath } = require('../fixture');

const packed = process.env.IMARA_EXTENSION && path.resolve(process.env.IMARA_EXTENSION);
const root = packed ?? path.join(__dirname, '..', '..');
const code = [process.argv[2], path.join(process.env.LOCALAPPDATA ?? '', 'Programs', 'Microsoft VS Code', 'Code.exe'), 'C:\\Program Files\\Microsoft VS Code\\Code.exe',
  '/Applications/Visual Studio Code.app/Contents/MacOS/Electron', '/usr/share/code/code'].find((c) => c && fs.existsSync(c));
if (!code) throw new Error('VS Code was not found. Give its path as the first argument.');

const folder = fs.mkdtempSync(path.join(os.tmpdir(), 'imara-vscode-'));
// Three projects in one window: a repository, and a folder that is no repository but holds one, beside an old project that is not in git.
makeShop(path.join(folder, 'shop'));
makeShop(path.join(folder, 'office', 'intranet'));
makeLegacy(path.join(folder, 'office', 'legacy'));
const workspace = path.join(folder, 'all.code-workspace');
fs.writeFileSync(workspace, JSON.stringify({ folders: [{ path: 'shop' }, { path: 'office' }] }));
const settings = path.join(folder, 'data', 'User');
fs.mkdirSync(settings, { recursive: true });
fs.writeFileSync(path.join(settings, 'settings.json'), JSON.stringify({ ...(packed ? {} : { 'imara.path': imaraPath() }), 'git.openRepositoryInParentFolders': 'never', 'telemetry.telemetryLevel': 'off' }));
const log = path.join(folder, 'test.log');
fs.writeFileSync(log, '');
const env = { ...process.env, IMARA_TEST_LOG: log };
// Set inside a VS Code terminal, these would make the new window act as part of the old one.
for (const name of Object.keys(env)) if (name === 'ELECTRON_RUN_AS_NODE' || name.startsWith('VSCODE_')) delete env[name];

const child = spawn(code, [workspace, `--extensionDevelopmentPath=${root}`, `--extensionTestsPath=${path.join(__dirname, 'index.js')}`, `--user-data-dir=${path.join(folder, 'data')}`,
  `--extensions-dir=${path.join(folder, 'extensions')}`, '--disable-workspace-trust', '--skip-welcome', '--skip-release-notes', '--disable-gpu', '--new-window', ...(process.env.CI && process.platform === 'linux' ? ['--no-sandbox'] : [])], { env, stdio: 'ignore' });
const limit = setTimeout(() => child.kill(), 110_000);
child.on('exit', (exit) => {
  clearTimeout(limit);
  console.log(fs.readFileSync(log, 'utf8').trim());
  console.log(exit === 0 ? 'Passed in VS Code.' : `Failed in VS Code (exit code ${exit}).`);
  try {
    fs.rmSync(folder, { recursive: true, force: true, maxRetries: 5, retryDelay: 300 });
  } catch { /* VS Code may still hold a file */ }
  process.exitCode = exit === 0 ? 0 : 1;
});
