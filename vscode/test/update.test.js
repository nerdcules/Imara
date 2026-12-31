'use strict';
const assert = require('node:assert/strict');
const crypto = require('node:crypto');
const fs = require('node:fs');
const { test } = require('node:test');
const { Updates, newest, isReleased, packageName, compare } = require('../src/update');
const { Diagnostics } = require('../src/diagnostics');

const name = packageName();
const release = (tag, more = {}) => ({ tag_name: tag, draft: false, prerelease: true, assets: [{ name }, { name: 'SHA256SUMS' }], ...more });
const sha = (b) => crypto.createHash('sha256').update(b).digest('hex');

test('the newest release for this computer is found, whatever the order', () => {
  assert.equal(newest([release('v0.1.9'), release('v0.1.10'), release('v0.1.2')], '0.1.2', name).version, '0.1.10');
  assert.equal(newest([release('v0.1.2')], '0.1.2', name), null);
  assert.equal(newest([release('v0.1.1')], '0.1.2', name), null);
  assert.equal(newest([], '0.1.2', name), null);
  // A draft, one still being published, and a tag that is no version.
  assert.equal(newest([release('v9.0.0', { draft: true }), release('v8.0.0', { assets: [{ name }] }), release('nightly')], '0.1.2', name), null);
  assert.ok(compare('1.0.0', '0.9.9') > 0);
});
test('packages are named as in a release', () => {
  assert.deepEqual([['win32', 'x64'], ['win32', 'arm64'], ['linux', 'arm64'], ['darwin', 'arm64']].map((p) => packageName(...p)), ['imara-vscode-win-x64.vsix', 'imara-vscode-win-arm64.vsix', 'imara-vscode-linux-arm64.vsix', 'imara-vscode-macos-arm64.vsix']);
});
test('only the file that was released counts', () => {
  const bytes = Buffer.from('package');
  assert.equal(isReleased(bytes, `${sha('x')}  other.vsix\n${sha(bytes)}  ${name}\n`, name), true);
  assert.equal(isReleased(bytes, `${sha(bytes)}  other.vsix\n${sha('x')}  ${name}\n`, name), false);
  assert.equal(isReleased(bytes, '', name), false);
});

/** Stands in for VS Code: answers each question in turn, and remembers what it was told to do. */
function made(files, answers = [], setting = true) {
  const did = [];
  const say = (kind) => async (text) => { did.push(`${kind}: ${text}`); return kind === 'info' ? answers.shift() : undefined; };
  const vscode = {
    ProgressLocation: {}, Uri: { file: (f) => f, parse: (u) => u }, env: { openExternal: async (u) => did.push(`open ${u}`) },
    window: { showInformationMessage: say('info'), showWarningMessage: say('warning'), withProgress: (_, work) => work() },
    commands: { executeCommand: async (command, file) => did.push(file ? `${command} ${fs.readFileSync(file)}` : command) },
  };
  const kept = new Map();
  const context = { extension: { packageJSON: { version: '0.1.2' } }, globalState: { get: (k, d) => kept.get(k) ?? d, update: async (k, v) => kept.set(k, v) } };
  const log = new Diagnostics();
  const asked = [];
  const fetched = async (url) => {
    asked.push(url);
    const file = files[url.split('/').at(-1).split('?')[0]];
    if (!file) throw new TypeError('fetch failed');
    return Buffer.from(file);
  };
  return { did, asked, log, updates: new Updates(vscode, context, { changed: { fire() {} }, setting: () => setting }, log, { fetched }) };
}
const files = { releases: JSON.stringify([release('v0.1.3')]), [name]: 'package', SHA256SUMS: `${sha('package')}  ${name}\n` };

test('an update is downloaded, checked and installed, and the window reloads only when asked', async () => {
  const { updates, did, asked, log } = made(files, ['Update', 'Reload']);
  await updates.asked();
  assert.ok(did.includes('workbench.extensions.installExtension package'));
  assert.equal(did.at(-1), 'workbench.action.reloadWindow');
  assert.ok(asked.every((u) => /^https:\/\/(api\.)?github\.com\/(repos\/)?nerdcules\/Imara\//.test(u)));
  assert.ok(log.lines.every((l) => !l.text.includes('left out')));
});
test('a file that is not the released one is never installed', async () => {
  const { updates, did } = made({ ...files, [name]: 'something else' }, ['Update']);
  await updates.asked();
  assert.ok(!did.some((d) => d.startsWith('workbench')));
  assert.match(did.at(-1), /^warning: .*nothing was installed/);
});
test('without a network it says so, and nothing is asked of GitHub unless the setting is on', async () => {
  const off = made({}, [], false);
  await off.updates.daily();
  assert.deepEqual(off.asked, []);
  await off.updates.asked();
  assert.match(off.did.at(-1), /GitHub could not be reached/);
  const on = made(files);
  await on.updates.daily();
  await on.updates.daily();
  assert.equal(on.asked.length, 1);
  assert.match(on.did[0], /0\.1\.3 is available\. You have 0\.1\.2/);
});
