// Unpacks what package.js left in dist/ and tests exactly that: the program alone, then the extension inside VS Code.
//   node scripts/test-packages.js [path of the VS Code program]
'use strict';
const { execFileSync } = require('node:child_process');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');

const extension = path.join(__dirname, '..');
const dist = path.join(extension, '..', 'dist');
const windows = process.platform === 'win32';
const name = `${{ win32: 'win', darwin: 'macos' }[process.platform] ?? process.platform}-${process.arch}`;
const work = fs.mkdtempSync(path.join(os.tmpdir(), 'imara-packages-'));
const run = (file, args, env = {}) => execFileSync(file, args, { cwd: extension, stdio: 'inherit', env: { ...process.env, ...env } });
const tar = windows ? path.join(process.env.SystemRoot, 'System32', 'tar.exe') : 'tar';
try {
  run(tar, ['-xf', path.join(dist, `imara-${name}.${windows ? 'zip' : 'tar.gz'}`), '-C', work]);
  const imara = path.join(work, `imara-${name}`, windows ? 'imara.exe' : 'imara');
  const version = execFileSync(imara, ['--version'], { encoding: 'utf8' }).trim();
  const expected = require('../package.json').version;
  if (version !== expected) throw new Error(`imara says ${version}, the extension ${expected}`);
  run(process.execPath, ['--test', 'test/model.test.js', 'test/run.test.js'], { IMARA: imara });

  const vsix = path.join(dist, `imara-vscode-${name}.vsix`);
  const unpacked = path.join(work, 'vsix');
  fs.mkdirSync(unpacked);
  if (process.platform === 'linux') run('unzip', ['-q', vsix, '-d', unpacked]);
  else run(tar, ['-xf', vsix, '-C', unpacked]);
  run(process.execPath, ['test/vscode/run.js', ...process.argv.slice(2)], { IMARA_EXTENSION: path.join(unpacked, 'extension') });
  console.log(`Both packages for ${name} work.`);
} finally {
  fs.rmSync(work, { recursive: true, force: true, maxRetries: 5, retryDelay: 300 });
}
