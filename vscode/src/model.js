// Turns imara's results into what the live view draws. No VS Code imports.
'use strict';
const path = require('node:path');

const SOURCE = /\.(ts|mts|cts|tsx|js|jsx|mjs|cjs|cs|py)$/i;
const SKIPPED = new Set(['node_modules', 'bin', 'obj', 'dist', 'build', '.git', '.vs', 'TestResults']);

/** Whether a change to this file (relative to the root) can change a result. */
const isSource = (file) => SOURCE.test(file) && !file.split(/[\\/]/).some((p) => SKIPPED.has(p));

/** The solution nearest the top; .slnx before .sln, then by name. */
function pickSolution(files) {
  const depth = (f) => f.split(/[\\/]/).length;
  return [...files].sort((a, b) => depth(a) - depth(b) || b.endsWith('.slnx') - a.endsWith('.slnx') || a.localeCompare(b))[0];
}

const id = (f) => `${f.file}\0${f.name}\0${f.line}`;
/** The same function after lines above it were added or removed. */
const pairKey = (m) => [m.changed.file, m.changed.name, m.missed.file, m.missed.name].join('\0');
const worthALook = (changed) => (changed?.missed ?? []).filter((m) => m.worthALook);

/** Rows (functions, under their files) and the arches that join copies. */
function buildMap(copies, changed, limit = 40) {
  const missed = worthALook(changed);
  const inMissed = new Set(missed.flatMap((m) => [id(m.changed), id(m.missed)]));
  const all = (copies?.copies ?? []).map((g, i) => ({ ...g, index: i }));
  // Groups being worked on always show; then those whose copies had to be edited together most often.
  const urgent = (g) => g.functions.some((f) => inMissed.has(id(f)));
  const shown = [...all].sort((a, b) => urgent(b) - urgent(a) || b.repeated - a.repeated || b.extraLines - a.extraLines || a.index - b.index).slice(0, limit);

  const rows = new Map();
  const add = (f, group) => {
    const row = rows.get(id(f)) ?? { id: id(f), file: f.file, line: f.line, name: f.name, groups: [], mark: null };
    if (group !== undefined) row.groups.push(group);
    rows.set(row.id, row);
    return row;
  };
  for (const g of shown) for (const f of g.functions) add(f, g.index);
  for (const m of missed) {
    add(m.changed).mark = 'changed';
    const row = add(m.missed);
    row.mark ??= 'missed';
  }

  const ordered = [...rows.values()].sort((a, b) => a.file.localeCompare(b.file) || a.line - b.line);
  const at = new Map(ordered.map((r, i) => [r.id, i]));
  const links = [];
  for (const g of shown) {
    const members = [...new Set(g.functions.map((f) => at.get(id(f))))].sort((a, b) => a - b);
    for (let i = 1; i < members.length; i++) links.push({ from: members[i - 1], to: members[i], group: g.index, repeated: g.repeated });
  }
  for (const m of missed) links.push({ from: at.get(id(m.changed)), to: at.get(id(m.missed)), missed: true });

  return {
    rows: ordered,
    links,
    groups: Object.fromEntries(shown.map((g) => [g.index, { copies: g.functions.length, extraLines: g.extraLines, repeated: g.repeated }])),
    shown: shown.length,
    total: all.length,
  };
}

/** The numbers at the top of the view. Null until the check behind a number has run. */
function numbers(copies, changed, hang) {
  const count = (verdict) => (hang ? hang.sites.filter((s) => s.verdict === verdict).length : null);
  return {
    missed: changed ? worthALook(changed).length : null,
    repeated: copies ? copies.copies.length : null,
    extraLines: copies ? copies.copies.reduce((sum, g) => sum + g.extraLines, 0) : null,
    unsafe: count('Unsafe'),
    safe: count('Safe'),
    notJudged: count('NotJudged'),
  };
}

/** What changed between two results, in words. Says only what was seen: a pair can also close by a commit or an undo. */
function events(before, after) {
  const out = [];
  if (before.changed && after.changed) {
    const was = new Map(worthALook(before.changed).map((m) => [pairKey(m), m]));
    const now = new Map(worthALook(after.changed).map((m) => [pairKey(m), m]));
    for (const [k, m] of now) if (!was.has(k)) out.push({ kind: 'missed', text: `${m.changed.name} changed. Its copy ${m.missed.name} still has the old code.`, file: m.missed.file, line: m.missed.line });
    for (const [k, m] of was) if (!now.has(k)) out.push({ kind: 'closed', text: `${m.changed.name} and ${m.missed.name} no longer differ by an uncommitted change.`, file: m.missed.file, line: m.missed.line });
  }
  if (before.copies && after.copies) {
    const a = numbers(before.copies).extraLines;
    const b = numbers(after.copies).extraLines;
    if (b > a) out.push({ kind: 'more', text: `${b - a} more ${b - a === 1 ? 'line counts' : 'lines count'} as repeated.` });
    if (b < a) out.push({ kind: 'less', text: `${a - b} fewer ${a - b === 1 ? 'line counts' : 'lines count'} as repeated: a copy was removed, or now differs more.` });
  }
  if (before.hang && after.hang) {
    const unsafe = (h) => new Map(h.sites.filter((s) => s.verdict === 'Unsafe').map((s) => [`${s.file}\0${s.method}\0${s.job}`, s]));
    const was = unsafe(before.hang);
    const now = unsafe(after.hang);
    for (const [k, s] of now) if (!was.has(k)) out.push({ kind: 'hang', text: `${s.method} can hang.`, hang: true, file: s.file, line: s.line });
    // After a project fails to load, its methods are missing, not fixed.
    if (!after.hang.notChecked.length) for (const [k, s] of was) if (!now.has(k)) out.push({ kind: 'closed', text: `${s.method} is no longer reported.`, hang: true, file: s.file, line: s.line });
  }
  return out;
}

/** The absolute path of a result's file, or null when it would leave the folder. */
function inside(root, file) {
  const full = path.resolve(root, file);
  const relative = path.relative(root, full);
  return relative && !relative.startsWith('..') && !path.isAbsolute(relative) ? full : null;
}

module.exports = { isSource, pickSolution, buildMap, numbers, events, worthALook, inside };
