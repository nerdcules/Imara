'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { test } = require('node:test');
const { setTimeout: wait } = require('node:timers/promises');
const { findImara, run, runImara, Job } = require('../src/run');
const { readable } = require('../src/model');
const { buildMap, numbers } = require('../media/map');
const { makeShop, imaraPath } = require('./fixture');

const options = (seconds = 60) => ({ seconds, cwd: os.tmpdir(), running: new Set() });
const node = (code) => ({ file: process.execPath, args: ['-e', code, '--'] });

test('a program that never ends is stopped', async () => {
  const o = options(1);
  await assert.rejects(run(process.execPath, ['-e', 'setInterval(() => {}, 1000)'], o), /Stopped after 1 seconds/);
  assert.equal(o.running.size, 0);
});
test('results come through with exit code 1 and 2', async () => {
  assert.deepEqual(await runImara(node('console.log("{}"); process.exitCode = 1'), [], options()), {});
  assert.deepEqual(await runImara(node('console.log("{}"); process.exitCode = 2'), [], options()), {});
});
test('without a result, the error is what the program said', async () => {
  await assert.rejects(runImara(node('console.error("no commit"); process.exitCode = 2'), [], options()), /^Error: no commit$/);
});
test('a missing .NET is explained', async () => {
  for (const text of ['You must install or update .NET to run this application.', 'You must install .NET to run this application.']) {
    await assert.rejects(runImara(node(`console.error("${text}\\n\\nhttps://aka.ms/dotnet-core-applaunch"); process.exitCode = 131`), [], options()), /needs \.NET 10/);
  }
});
test('stopping imara also stops all that it started, whatever it was doing', async () => {
  const folder = path.join(fs.mkdtempSync(path.join(os.tmpdir(), 'imara-')), 'shop');
  makeShop(folder);
  await Promise.all([200, 400, 700, 1000, 1500].map(async (ms) => {
    const running = new Set();
    const check = run(imaraPath(), ['check', path.join(folder, 'Shop.slnx')], { seconds: 60, cwd: os.tmpdir(), running, progress: () => {} }).catch(() => {});
    await wait(ms);
    const stopped = Date.now();
    for (const child of running) child.kill('SIGKILL');
    // The output stays open for as long as anything that imara started still runs.
    await check;
    assert.ok(Date.now() - stopped < 20_000, `stopped at ${ms} ms, ended ${Date.now() - stopped} ms later`);
  }));
});
test('a missing program is named, and a relative path refused', () => {
  assert.throws(() => findImara('', os.tmpdir()), /no imara program inside/);
  assert.throws(() => findImara(path.join(os.tmpdir(), 'nope'), ''), /does not exist/);
  assert.throws(() => findImara('imara', ''), /full path/);
});
test('asking during a run gives exactly one more run', async () => {
  let runs = 0, together = 0, most = 0;
  const job = new Job(async () => {
    runs++;
    most = Math.max(most, ++together);
    await wait(60);
    together--;
  }, 5);
  job.ask();
  await wait(30);
  job.ask();
  job.ask();
  job.ask();
  await wait(250);
  assert.deepEqual([runs, most], [2, 1]);
  job.stop();
  job.ask();
  await wait(30);
  assert.equal(runs, 2);
});
test('an error in the work is heard, and the next run still comes', async () => {
  let heard = 0, runs = 0;
  const job = new Job(async () => {
    if (++runs === 1) throw new Error('no');
  }, 1, () => heard++);
  job.ask();
  await wait(40);
  job.ask();
  await wait(40);
  assert.deepEqual([runs, heard], [2, 1]);
});
test('the real program finds the method that can hang', async (t) => {
  const folder = fs.mkdtempSync(path.join(os.tmpdir(), 'imara-shop-'));
  t.after(() => fs.rmSync(folder, { recursive: true, force: true, maxRetries: 5 }));
  makeShop(folder);
  const hang = await runImara(findImara(imaraPath(), ''), ['check', path.join(folder, 'Shop.slnx')], options(100));
  assert.deepEqual(hang.notChecked, []);
  assert.deepEqual(Object.keys(hang.performance.milliseconds), ['load', 'compile', 'judge']);
  assert.deepEqual(hang.sites.map((s) => [s.method, s.verdict]), [['Thumbnails.Resize', 'Unsafe']]);
});
test('the real program tells how far it is, and in which languages it read', async () => {
  const folder = path.join(fs.mkdtempSync(path.join(os.tmpdir(), 'imara-')), 'shop');
  makeShop(folder);
  const heard = [];
  let said;
  const result = await runImara({ file: imaraPath(), args: [] }, ['copies', folder], { seconds: 60, cwd: os.tmpdir(), progress: (p) => heard.push(p.part), heard: (h) => (said = h) });
  assert.deepEqual(heard, ['read', 'compare', 'history', 'group']);
  assert.equal(said.stderr.trim(), '');
  assert.deepEqual(result.languages.map((l) => l.name).sort(), ['C#', 'Python', 'TypeScript']);
});
test('the real program finds the copy that a change missed', async (t) => {
  const folder = fs.mkdtempSync(path.join(os.tmpdir(), 'imara-shop-'));
  t.after(() => fs.rmSync(folder, { recursive: true, force: true, maxRetries: 5 }));
  const shop = makeShop(folder);
  shop.edit();
  const imara = findImara(imaraPath(), '');
  const [copies, changed] = await Promise.all([runImara(imara, ['copies', folder], options()), runImara(imara, ['copies', folder, '--changed'], options())]);
  const { copies: read, missed } = readable(copies, [{ prefix: '' }], changed);
  assert.deepEqual([...new Set(missed.map((m) => m.missed.name))].sort(), ['invoiceTotal', 'orderTotal']);
  assert.equal(read.length, 3);
  assert.deepEqual(Object.keys(copies.performance.milliseconds), ['read', 'compare', 'history', 'group']);
  const map = buildMap(read, missed);
  assert.equal(map.rows.find((r) => r.name === 'cartTotal').mark, 'changed');
  assert.equal(map.rows.length, 7);
});
