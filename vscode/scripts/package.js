// Builds imara for this computer, puts it inside the extension and makes a .vsix.
'use strict';
const { execFileSync } = require('node:child_process');
const fs = require('node:fs');
const path = require('node:path');

const root = path.join(__dirname, '..');
const server = path.join(root, 'server');
fs.rmSync(server, { recursive: true, force: true });
execFileSync('dotnet', ['publish', path.join(root, '..', 'src', 'Imara'), '-c', 'Release', '-o', server, '-p:DebugType=none', '--nologo', '-v', 'q'], { stdio: 'inherit' });
const target = `${process.platform}-${process.arch}`;
execFileSync('npx', ['--yes', '@vscode/vsce', 'package', '--no-dependencies', '--target', target], { cwd: root, stdio: 'inherit', shell: process.platform === 'win32' });
