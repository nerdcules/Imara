'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { test } = require('node:test');
const { isSource, findRepositories, findLoose, named, shownPath, locate, projectFolders, pickTargets, readable, mergeSites, events } = require('../src/model');
const { buildMap, buildGrid, between, numbers, places, filter, alike, list, arrange, wasRead } = require('../media/map');

const f = (file, name, line = 1) => ({ file, name, line, lastLine: line + 9 });
const group = (repeated, extraLines, ...functions) => ({ repeated, extraLines, functions });
const miss = (changed, missed, worthALook = true) => ({ worthALook, changed, missed, edits: [] });
const site = (method, verdict, line = 1, file = 'A.cs', job = 'Program') => ({ file, line, method, job, verdict, problems: [], reason: null });
const nothing = { copies: null, missed: null, sites: null };
const folder = (t, files) => {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'imara-model-'));
  t.after(() => fs.rmSync(root, { recursive: true, force: true }));
  for (const [file, text] of Object.entries(files)) {
    fs.mkdirSync(path.dirname(path.join(root, file)), { recursive: true });
    fs.writeFileSync(path.join(root, file), text);
  }
  return root;
};

test('only source files outside build folders count', () => {
  assert.ok(isSource('src/a.tsx') && isSource('A.cs') && isSource('jobs\\a.py'));
  assert.ok(!isSource('api/obj/A.cs') && !isSource('node_modules/x/a.js') && !isSource('a.md') && !isSource('.git/a.py'));
});
test('each repository in a folder is found, and code beside them in none is named', (t) => {
  const root = folder(t, { 'ui/.git/HEAD': '', 'ui/a.ts': '', 'net/api/.git/HEAD': '', 'old/src/A.cs': '', 'docs/a.md': '', 'node_modules/x/.git/HEAD': '' });
  const found = findRepositories(root);
  assert.deepEqual(found.map((r) => path.relative(root, r)).sort(), [path.join('net', 'api'), 'ui']);
  assert.deepEqual(findLoose(root, found), [path.join(root, 'old')]);
});
test('a file is shown under its project and found again, and nothing points outside', () => {
  const at = (...p) => path.resolve('/work', ...p);
  const two = named([{ root: at('ui'), name: 'app' }, { root: at('api'), name: 'app' }, { root: at('ui'), name: 'again' }]);
  assert.deepEqual(two.map((p) => p.name), ['app', 'app (2)']);
  assert.equal(shownPath(two, at('api', 'a', 'B.cs')), 'app (2)/a/B.cs');
  assert.equal(locate(two, 'app (2)/a/B.cs'), at('api', 'a', 'B.cs'));
  const one = named([{ root: at('ui'), name: 'app' }]);
  assert.equal(shownPath(one, at('ui', 'a.ts')), 'a.ts');
  assert.equal(locate(one, 'a.ts'), at('ui', 'a.ts'));
  for (const bad of ['../x.ts', 'a/../../x.ts', path.resolve('/etc/passwd'), '.']) assert.equal(locate(one, bad), null);
  for (const bad of ['app/../x.ts', 'other/x.ts', path.resolve('/etc/passwd')]) assert.equal(locate(two, bad), null);
});
test('both kinds of solution name their projects', (t) => {
  const root = folder(t, { 'a.slnx': '<Solution><Project Path="api/Api.csproj" /><Project Path="x.vbproj" /></Solution>', 'b.sln': 'Project("{FAE0}") = "Api", "api\\Api.csproj", "{1}"\nEndProject' });
  for (const s of ['a.slnx', 'b.sln']) assert.deepEqual(projectFolders(path.join(root, s)), [path.join(root, 'api')]);
});
test('every project is checked, once where possible', () => {
  const solutions = { 'w/All.sln': ['w/a', 'w/b'], 'w/a/A.sln': ['w/a'], 'w/All.slnx': ['w/a', 'w/b'], 'old/Old.sln': ['old/x'], 'w/Web.sln': [] };
  const picked = pickTargets(Object.keys(solutions), ['w/a/A.csproj', 'lone/L.csproj'], (s) => solutions[s]);
  assert.deepEqual(picked.map((p) => p.file).sort(), ['lone/L.csproj', 'old/Old.sln', 'w/All.slnx']);
});
test('results carry the name of their project, and less certain changes are left out', () => {
  const at = (folder, file) => ({ ...f(file, 'x'), folder });
  const r = readable({ copies: [group(1, 9, at(0, 'a.ts'), at(1, 'a.ts'))] }, [{ prefix: 'ui/' }, { prefix: 'api/' }],
    { missed: [miss(at(0, 'a.ts'), at(0, 'b.ts')), miss(at(0, 'a.ts'), at(0, 'c.ts'), false)] }, [{ prefix: 'api/' }]);
  assert.deepEqual(r.copies[0].functions.map((x) => x.file), ['ui/a.ts', 'api/a.ts']);
  assert.deepEqual(r.missed.map((m) => m.missed.file), ['api/b.ts']);
});
test('a method in two solutions counts once', () => {
  assert.equal(mergeSites([[site('A.Run', 'Unsafe')], [site('A.Run', 'Unsafe'), site('A.Run', 'Safe', 9)]]).length, 2);
});
test('three copies are joined by two arches, in file order', () => {
  const map = buildMap([group(2, 20, f('c.ts', 'c'), f('a.ts', 'a'), f('b.ts', 'b'))], []);
  assert.deepEqual(map.rows.map((r) => r.name), ['a', 'b', 'c']);
  assert.deepEqual(map.links.map((l) => [l.from, l.to]), [[0, 1], [1, 2]]);
});
test('a missed copy shows even when its group is over the limit, or gone', () => {
  const copies = [group(9, 90, f('a.ts', 'a'), f('b.ts', 'b')), group(0, 5, f('c.ts', 'c'), f('d.ts', 'd'))];
  const map = buildMap(copies, [miss(f('c.ts', 'c'), f('d.ts', 'd'))], 1);
  assert.deepEqual([map.shown, map.total], [1, 2]);
  assert.deepEqual(map.rows.map((r) => [r.name, r.mark]), [['c', 'changed'], ['d', 'missed']]);
  assert.equal(buildMap([], [miss(f('c.ts', 'c'), f('d.ts', 'd'))]).links.length, 1);
});
test('a number is empty until its check has run', () => {
  assert.deepEqual(numbers(nothing), { missed: null, repeated: null, extraLines: null, unsafe: null, safe: null, notJudged: null });
  assert.deepEqual(filter(nothing, { place: 'ui' }), nothing);
});
test('filters keep what fits, and a family of copies stays whole', () => {
  const state = {
    projects: [{ name: 'ui' }, { name: 'api' }],
    copies: [group(2, 20, f('ui/a.ts', 'a'), f('api/B.cs', 'B')), group(0, 9, f('ui/c.ts', 'c'), f('ui/d.ts', 'd'))],
    missed: [miss(f('ui/a.ts', 'a'), f('api/B.cs', 'B'))],
    sites: [site('X.Run', 'Unsafe', 1, 'api/X.cs'), site('X.Get', 'Safe', 5, 'api/X.cs', 'Download')],
  };
  const sizes = (o) => Object.values(filter(state, o)).map((l) => l.length);
  assert.deepEqual(sizes({}), [2, 1, 2]);
  assert.deepEqual(sizes({ place: 'api' }), [1, 1, 2]);
  assert.equal(filter(state, { place: 'api' }).copies[0].functions.length, 2);
  assert.deepEqual(sizes({ text: ' RUN ' }), [0, 0, 1]);
  assert.deepEqual(sizes({ together: true }), [1, 1, 2]);
  assert.deepEqual(sizes({ verdicts: ['Unsafe', 'NotJudged'] }), [2, 1, 1]);
  assert.deepEqual(sizes({ verdicts: ['Unsafe'], jobs: ['Download'] }), [2, 1, 0]);
  assert.deepEqual(places(state), ['ui', 'api']);
  assert.deepEqual(places({ ...state, projects: [{ name: 'all' }] }), ['api', 'ui']);
  assert.deepEqual(places({ projects: [{ name: 'all' }], ...nothing }), []);
});
test('copies are called the same only when the program says so', () => {
  assert.deepEqual([1, 0.93, undefined].map((a) => alike({ alike: a })), ['the same code', 'at least 93% alike', 'nearly the same code']);
});
test('events tell what changed, and a moved line is not a change', () => {
  const none = { missed: [] };
  const open = { missed: [miss(f('a.ts', 'a', 1), f('b.ts', 'b', 1))] };
  const moved = { missed: [miss(f('a.ts', 'a', 5), f('b.ts', 'b', 9))] };
  assert.deepEqual(events(none, open).map((e) => e.kind), ['missed']);
  assert.deepEqual(events(open, moved), []);
  assert.deepEqual(events(moved, none).map((e) => e.kind), ['closed']);
  assert.deepEqual(events({}, open), []);
});
test('a method that could not be loaded is not called fixed', () => {
  const bad = { sites: [site('A.Run', 'Unsafe')], notChecked: [] };
  assert.deepEqual(events(bad, { sites: [], notChecked: ['A'] }), []);
  assert.equal(events(bad, { sites: [], notChecked: [] }).length, 1);
});
test('the grid counts the lines that two files repeat, and those a file repeats itself', () => {
  const groups = [group(0, 20, f('ui/a.ts', 'a'), f('ui/b.ts', 'b'), f('ui/b.ts', 'c', 20)), group(0, 10, f('api/A.cs', 'A'), f('api/B.cs', 'B'))];
  const missed = [miss(f('ui/a.ts', 'x'), f('api/A.cs', 'y'))];
  const cells = (by, limit) => buildGrid(groups, missed, by, limit).cells.map((c) => [c.a, c.b, c.lines, c.missed]);
  assert.deepEqual(cells('files'), [['ui/a.ts', 'ui/b.ts', 10, 0], ['ui/b.ts', 'ui/b.ts', 10, 0], ['api/A.cs', 'api/B.cs', 10, 0], ['api/A.cs', 'ui/a.ts', 0, 1]]);
  assert.deepEqual(cells('projects'), [['ui', 'ui', 20, 0], ['api', 'api', 10, 0], ['api', 'ui', 0, 1]]);
  // Over the limit, the pair with a missed copy stays.
  assert.deepEqual(buildGrid(groups, missed, 'files', 2).names, ['api/A.cs', 'ui/a.ts']);
  assert.deepEqual([['ui/a.ts', 'ui/b.ts'], ['ui/b.ts', 'ui/b.ts'], ['ui/a.ts', 'ui/a.ts']].map(([a, b]) => between(groups, { a, b, by: 'files' }).length), [1, 1, 0]);
});
test('a finding is under every folder that holds a copy, and counts once', () => {
  const copies = [group(0, 9, f('ui/src/orders/a.ts', 'a'), f('ui/src/users/b.ts', 'b')), group(0, 5, f('ui/src/orders/a.ts', 'c', 30), f('api/C.cs', 'd'))];
  const found = list({ copies, missed: null, sites: [] });
  assert.deepEqual([found.missed, found.hangs], [null, []]);
  const shape = (n) => [n.name, n.count, n.own.map((o) => o.functions.map((x) => x.name).join()), n.children.map(shape)];
  assert.deepEqual(shape(arrange(found.copies, 'folders')), ['', 2, [], [
    ['api', 1, ['d'], []],
    ['ui/src', 2, [], [['orders', 2, ['a', 'c'], []], ['users', 1, ['b'], []]]],
  ]]);
  assert.deepEqual(arrange(found.copies, 'files').children.map((c) => [c.name, c.count]), [['api/C.cs', 1], ['ui/src/orders/a.ts', 2], ['ui/src/users/b.ts', 1]]);
  assert.deepEqual(arrange(found.copies, 'projects').children.map((c) => [c.name, c.count]), [['api', 1], ['ui', 2]]);
  assert.equal(arrange(found.copies, 'none').own.length, 2);
});
test('a filtered list shows only the places that fit', () => {
  const state = {
    copies: [group(0, 9, f('ui/a.ts', 'a'), f('api/B.cs', 'b'))],
    missed: [miss(f('ui/a.ts', 'a'), f('api/B.cs', 'b'))],
    sites: [site('X.Run', 'Unsafe', 1, 'api/X.cs'), site('X.Get', 'Safe', 5, 'api/X.cs')],
  };
  const files = (where) => Object.values(list(state, where)).map((l) => l.map((x) => x.functions.map((y) => y.file).join()));
  assert.deepEqual(files({}), [['api/B.cs'], ['api/X.cs'], ['ui/a.ts,api/B.cs']]);
  assert.deepEqual(files({ place: 'ui' }), [['ui/a.ts'], [], ['ui/a.ts']]);
  assert.equal(list(state, { place: 'ui' }).copies[0].of.functions.length, 2);
  assert.deepEqual(files({ text: 'x.run' }), [[], ['api/X.cs'], []]);
});
test('a file in the top folder has a place too', () => {
  assert.deepEqual(arrange(list({ sites: [site('A.Run', 'Unsafe')] }).hangs, 'folders').children.map((c) => c.name), ['(top folder)']);
});
test('what was not read is named with its reason', () => {
  const rows = wasRead({ projects: [{ name: 'ui', state: 'done', files: 1, functions: 2 }, { name: 'old', state: 'no-git' }], targets: [{ name: 'A.sln', state: 'done', methods: 0, notChecked: ['A'] }, { name: 'B.sln', state: 'failed', error: 'No.', old: true }] });
  assert.deepEqual(rows.map((r) => r.wrong), [false, true, true, true]);
  assert.equal(rows[0].text, '1 file, 2 functions read for copies');
  assert.match(rows[2].text, /restore the packages first\): A$/);
  assert.match(rows[3].text, /No\. Results from before are still shown\.$/);
});
test('a folder that was copied whole is one pair, not one for each folder below it', () => {
  const twins = (path, name) => group(0, 10, f(`core/portal/${path}`, name), f(`core/portal-us/${path}`, name));
  const groups = [twins('Web/A.cs', 'a'), twins('Web/Api/B.cs', 'b'), group(0, 10, f('core/portal/Web/A.cs', 'c'), f('core/tools/C.cs', 'd'))];
  const { cells, names, nodes } = buildGrid(groups, [], 'folders');
  assert.deepEqual(cells.map((c) => [c.a, c.b, c.lines, c.groups.length]), [['core/portal', 'core/portal-us', 20, 2], ['core/portal/Web', 'core/tools', 10, 1]]);
  assert.equal(names[0], 'core/portal');
  assert.equal(nodes[0].language, 'C#');
  assert.equal(between(groups, { a: 'core/portal', b: 'core/portal-us', by: 'folders' }).length, 2);
});
test('names are as short as they can be, and never the same', () => {
  const { short } = require('../media/map');
  assert.deepEqual(short(['ui/a/index.ts', 'ui/b/index.ts', 'ui/b/total.ts', 'x']), ['a/index.ts', 'b/index.ts', 'total.ts', 'x']);
  assert.deepEqual(short(['a', 'b/a', 'c/b/a']), ['a', 'b/a', 'c/b/a']);
});
test('a language can be chosen, and each file has one', () => {
  const { languageOf } = require('../media/map');
  assert.deepEqual(['a.cs', 'a.tsx', 'a.mts', 'a.js', 'a.cjs', 'a.jsx', 'a.py', 'a.go'].map(languageOf), ['C#', 'TypeScript', 'TypeScript', 'JavaScript', 'JavaScript', 'JavaScript', 'Python', undefined]);
  const state = { copies: [group(0, 9, f('a.py', 'a'), f('b.py', 'b')), group(0, 9, f('a.ts', 'a'), f('b.ts', 'b'))], missed: [], sites: [site('A.Run', 'Unsafe')] };
  assert.deepEqual(Object.values(filter(state, { languages: ['Python', 'C#'] })).map((l) => l.length), [1, 0, 1]);
});
test('the steps show what is done, running and still to come', () => {
  const { steps } = require('../media/map');
  const state = { status: { copies: { state: 'running' }, hang: { state: 'running', what: 'A.sln', at: 2, of: 3 } }, steps: { copies: { done: [], now: { done: 100, of: 700 } }, hang: { done: ['load'] } }, projects: [{ name: 'ui' }], targets: [{}, {}, {}], ...nothing };
  const how = (check) => steps(state, check).map((s) => s.state).join();
  assert.equal(how('copies'), 'done,running,waiting,waiting,waiting');
  assert.equal(steps(state, 'copies')[1].text, '100 of 700 files');
  assert.equal(how('hang'), 'done,done,running,waiting,waiting');
  assert.equal(steps(state, 'hang')[0].text, '2 of 3: A.sln');
  state.steps.copies = { done: ['read', 'compare', 'history', 'group'] };
  assert.equal(how('copies'), 'done,done,done,done,running');
  state.status = { copies: { state: 'done' }, hang: { state: 'none' } };
  assert.equal(how('copies'), 'done,done,done,done,done');
  assert.equal(how('hang'), 'off,off,off,off,off');
});
test('copies say in which folders or files they are', () => {
  const { apart, spread, versus } = require('../media/map');
  const [us, uk] = [f('core/portal-us/Web/A.cs', 'Get', 130), f('core/portal/Web/A.cs', 'Get', 130)];
  assert.deepEqual(apart([us.file, uk.file]), [['core/', 'portal-us', '/Web/A.cs'], ['core/', 'portal', '/Web/A.cs']]);
  assert.equal(spread([us, uk]), 'in portal-us and portal');
  assert.equal(versus(us, uk), 'Get: portal-us ↔ portal');
  // One path inside the other, a file in the top folder, and one file.
  assert.equal(spread([f('x/A.cs', 'a'), f('x/y/A.cs', 'b')]), 'in A.cs and y/A.cs');
  assert.equal(versus(f('A.cs', 'a'), f('x/B.cs', 'b')), 'a (A.cs) ↔ b (x/B.cs)');
  assert.equal(versus(f('A.cs', 'a', 1), f('A.cs', 'a', 9)), 'a: line 1 ↔ line 9');
  assert.equal(spread([f('A.cs', 'a'), f('A.cs', 'b')]), 'in one file');
  assert.equal(spread(['a', 'b', 'c', 'd'].map((n) => f(`${n}.ts`, n))), 'in 4 files');
  for (const files of [['a/b.ts', 'a/b/b.ts'], ['a/a/a.ts', 'a/a.ts'], ['a.ts', 'b/a.ts']]) assert.deepEqual(apart(files).map((p) => p.join('')), files);
});
