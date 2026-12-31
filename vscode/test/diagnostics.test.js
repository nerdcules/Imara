'use strict';
const assert = require('node:assert/strict');
const { test } = require('node:test');
const { Diagnostics, explain, causes } = require('../src/diagnostics');
const { runImara } = require('../src/run');

const made = () => {
  const out = [];
  return { out, log: new Diagnostics({ info: (t) => out.push(t), warn: (t) => out.push(`WARN ${t}`) }) };
};

test('only numbers, yes or no, and known words are written', () => {
  const { out, log } = made();
  log.info('copies read', { ms: 12.34, live: true, kind: 'slnx', file: 'src/Secret.cs', name: 'PayInvoice', code: 'var x = 1;', causes: ['timeout', 'C:\\work\\Secret'], none: null, list: [], object: { a: 'Secret' }, not: NaN });
  assert.deepEqual(out, ['copies read ms=12.3 live=yes kind=slnx file=(left out) name=(left out) code=(left out) causes=timeout+(left out) object=(left out) not=(left out)']);
});
test('a name that looks like code of Imara, or holds a known word, does not get through', () => {
  const { out, log } = made();
  for (const text of ['Imara.Secret.Pay', 'live.js', 'src/live.js:12', 'live.js:12\nSecret', 'timeout Secret', '1.2.3 Secret', 'SecretException', 'Secret.PayException', 'System.Exception: Secret']) log.info('x', { text });
  assert.deepEqual([...new Set(out)], ['x text=(left out)']);
});
test('an error gives its cause and place, never its message', () => {
  const { out, log } = made();
  log.warn('copies failed', explain(new TypeError("Cannot read 'SecretInvoice' of C:\\work\\Secret")));
  log.warn('copies failed', explain(Object.assign(new Error('at Secret.Main()'), { output: 'Unhandled exception. System.InvalidOperationException: Secret\n   at Secret.Main()', exit: 3762504530 })));
  assert.match(out[0], /^WARN copies failed cause=other type=TypeError/);
  assert.match(out[1], /^WARN copies failed cause=other type=System\.InvalidOperationException exit=3762504530/);
  assert.doesNotMatch(out.join() + log.report(), /Secret/);
});
test('an error in one of our own files names its line', () => {
  const error = Object.assign(new Error('Secret'), { stack: 'Error: Secret\n    at C:\\Users\\someone\\secret\\src\\live.js:12:3\n    at other (x)' });
  const { out, log } = made();
  log.warn('unexpected error', explain(error));
  assert.deepEqual(out, ['WARN unexpected error cause=other type=Error at=live.js:12:3']);
});
test('why a .NET Framework project did not load is told apart', () => {
  const said = (text) => `workspace: Msbuild failed when processing the file 'C:\\work\\Secret.csproj' with message: ${text}`;
  assert.deepEqual(causes([
    said('The reference assemblies for .NETFramework,Version=v4.8 were not found.'),
    said('This project references NuGet package(s) that are missing on this computer.'),
    said('The imported project "C:\\x.targets" was not found.'),
    said('Something about Secret.'),
  ].join('\n')), ['net-framework-pack-missing', 'packages-missing', 'import-missing']);
});
test('the messages of the program reach the log only as causes', async () => {
  const program = { file: process.execPath, args: ['-e', 'console.error("not a git repository, or git is not installed: C:/work/Secret"); process.exitCode = 2', '--'] };
  const error = await runImara(program, [], { seconds: 20, cwd: __dirname }).catch((e) => e);
  const { out, log } = made();
  log.warn('copies failed', explain(error));
  assert.match(out[0], /cause=not-in-git type=Error exit=2/);
  assert.doesNotMatch(out[0], /Secret/);
});
test('the report sums up times, and a long log keeps its start and its end', () => {
  const { log } = made();
  log.info('started');
  for (let i = 1; i <= 900; i++) log.info('copies read', { ms: i });
  log.warn('hangs failed', { solution: 2, cause: 'timeout' });
  const report = log.report();
  assert.match(report, /\| copies read \| 900 \| 450 \| 900 \|/);
  assert.match(report, /## Problems: 1/);
  assert.equal(log.lines.length, 500);
  assert.equal(log.lines[0].text, 'started');
  assert.match(log.lines.at(-1).text, /timeout/);
});
