'use strict';
const assert = require('node:assert/strict');
const path = require('node:path');
const { test } = require('node:test');
const { isSource, pickSolution, buildMap, numbers, events, inside } = require('../src/model');

const f = (file, name, line = 1) => ({ file, name, line, lastLine: line + 9 });
const group = (repeated, extraLines, ...functions) => ({ repeated, extraLines, functions });
const miss = (changed, missed, worthALook = true) => ({ worthALook, changed, missed, edits: [] });
const site = (method, verdict, line = 1) => ({ file: 'A.cs', line, method, job: 'Program', verdict, problems: [], reason: null });

test('only source files outside build folders count', () => {
  assert.ok(isSource('src/a.tsx') && isSource('A.cs') && isSource('jobs\\a.py'));
  assert.ok(!isSource('api/obj/A.cs') && !isSource('node_modules/x/a.js') && !isSource('a.md') && !isSource('.git/a.py'));
});
test('the solution nearest the top wins', () => {
  assert.equal(pickSolution(['x/a.slnx', 'b.sln', 'c.slnx']), 'c.slnx');
  assert.equal(pickSolution(['x/a.slnx', 'b.sln']), 'b.sln');
  assert.equal(pickSolution([]), undefined);
});
test('three copies are joined by two arches, in file order', () => {
  const map = buildMap({ copies: [group(2, 20, f('c.ts', 'c'), f('a.ts', 'a'), f('b.ts', 'b'))] }, { missed: [] });
  assert.deepEqual(map.rows.map((r) => r.name), ['a', 'b', 'c']);
  assert.deepEqual(map.links.map((l) => [l.from, l.to]), [[0, 1], [1, 2]]);
});
test('a missed copy shows even when its group is over the limit, or gone', () => {
  const copies = { copies: [group(9, 90, f('a.ts', 'a'), f('b.ts', 'b')), group(0, 5, f('c.ts', 'c'), f('d.ts', 'd'))] };
  const map = buildMap(copies, { missed: [miss(f('c.ts', 'c'), f('d.ts', 'd'))] }, 1);
  assert.deepEqual([map.shown, map.total], [1, 2]);
  assert.deepEqual(map.rows.map((r) => [r.name, r.mark]), [['c', 'changed'], ['d', 'missed']]);
  assert.equal(buildMap({ copies: [] }, { missed: [miss(f('c.ts', 'c'), f('d.ts', 'd'))] }).links.length, 1);
});
test('less certain changes are left out', () => {
  assert.equal(numbers(null, { missed: [miss(f('a', 'a'), f('b', 'b'), false)] }).missed, 0);
});
test('a number is empty until its check has run', () => {
  assert.deepEqual(numbers(null, null, null), { missed: null, repeated: null, extraLines: null, unsafe: null, safe: null, notJudged: null });
});
test('events tell what changed, and a moved line is not a change', () => {
  const none = { missed: [] };
  const open = { missed: [miss(f('a.ts', 'a', 1), f('b.ts', 'b', 1))] };
  const moved = { missed: [miss(f('a.ts', 'a', 5), f('b.ts', 'b', 9))] };
  assert.deepEqual(events({ changed: none }, { changed: open }).map((e) => e.kind), ['missed']);
  assert.deepEqual(events({ changed: open }, { changed: moved }), []);
  assert.deepEqual(events({ changed: moved }, { changed: none }).map((e) => e.kind), ['closed']);
  assert.deepEqual(events({ changed: null }, { changed: open }), []);
});
test('a method that could not be loaded is not called fixed', () => {
  const bad = { sites: [site('A.Run', 'Unsafe')], notChecked: [] };
  assert.deepEqual(events({ hang: bad }, { hang: { sites: [], notChecked: ['A'] } }), []);
  assert.equal(events({ hang: bad }, { hang: { sites: [], notChecked: [] } }).length, 1);
});
test('a result cannot point outside the project', () => {
  const root = path.resolve('/work/shop');
  assert.equal(inside(root, 'a/b.ts'), path.join(root, 'a', 'b.ts'));
  for (const bad of ['../x.ts', 'a/../../x.ts', path.resolve('/etc/passwd'), '.']) assert.equal(inside(root, bad), null);
});
