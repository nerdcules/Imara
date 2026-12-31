// Finds what there is to check in a workspace, and puts the results of several projects together. No VS Code imports.
'use strict';
const fs = require('node:fs');
const path = require('node:path');
const { numbers } = require('../media/map');

const SOURCE = /\.(ts|mts|cts|tsx|js|jsx|mjs|cjs|cs|py)$/i;
const SKIPPED = new Set(['node_modules', 'bin', 'obj', 'dist', 'build', 'packages', '.git', '.vs', 'TestResults']);

/** Whether a change to this file (relative to its project) can change a result. */
const isSource = (file) => SOURCE.test(file) && !file.split(/[\\/]/).some((p) => SKIPPED.has(p));

/** Git repositories inside a folder that is not in one itself, such as a folder with a clone of each project. */
function findRepositories(folder, depth = 3) {
  let entries;
  try {
    entries = fs.readdirSync(folder, { withFileTypes: true });
  } catch {
    return []; // Not ours to read.
  }
  if (entries.some((e) => e.name === '.git')) return [folder];
  if (depth === 0) return [];
  return entries.filter((e) => e.isDirectory() && !e.name.startsWith('.') && !SKIPPED.has(e.name)).flatMap((e) => findRepositories(path.join(folder, e.name), depth - 1));
}

/** Whether a folder holds source files, a few levels down. */
function hasSource(folder, depth = 4) {
  let entries;
  try {
    entries = fs.readdirSync(folder, { withFileTypes: true });
  } catch {
    return false;
  }
  return entries.some((e) => e.isFile() && SOURCE.test(e.name)) || (depth > 0 && entries.some((e) => e.isDirectory() && !e.name.startsWith('.') && !SKIPPED.has(e.name) && hasSource(path.join(folder, e.name), depth - 1)));
}

/** Folders with source beside those repositories, in none of them. Shown as not read, so that nobody takes them for clean. */
function findLoose(folder, repositories) {
  return fs.readdirSync(folder, { withFileTypes: true }).filter((e) => e.isDirectory() && !e.name.startsWith('.') && !SKIPPED.has(e.name)).map((e) => path.join(folder, e.name))
    .filter((f) => !repositories.some((r) => within(f, r)) && hasSource(f));
}

const key = (file) => (process.platform === 'win32' ? file.toLowerCase() : file);
const within = (folder, file) => {
  const relative = path.relative(folder, file);
  return !relative.startsWith('..') && !path.isAbsolute(relative);
};

/** Gives every project a name of its own, which starts the paths shown when there are several. */
function named(found) {
  const projects = [];
  for (const { root, name, git } of found) {
    if (projects.some((p) => key(p.root) === key(root))) continue;
    let unique = name;
    for (let i = 2; projects.some((p) => p.name === unique); i++) unique = `${name} (${i})`;
    projects.push({ root, name: unique, git });
  }
  for (const p of projects) p.prefix = projects.length > 1 ? `${p.name}/` : '';
  return projects;
}

/** The path to show for a file: relative to its project, after the project's name when there are several. */
function shownPath(projects, file) {
  const project = projects.filter((p) => within(p.root, file)).sort((a, b) => b.root.length - a.root.length)[0];
  return (project ? project.prefix + path.relative(project.root, file) : file).replaceAll('\\', '/');
}

/** The file on disk behind a shown path. Results are data from a project, so one that points outside every project gives null. */
function locate(projects, shown) {
  const project = projects.find((p) => p.prefix && shown.startsWith(p.prefix)) ?? projects.find((p) => !p.prefix);
  if (!project) return null;
  const full = path.resolve(project.root, shown.slice(project.prefix.length));
  return full !== path.resolve(project.root) && within(project.root, full) ? full : null;
}

/** The C# projects that a solution names, as folders. A .csproj stands for itself. */
function projectFolders(solution) {
  if (/\.csproj$/i.test(solution)) return [path.dirname(solution)];
  const text = fs.readFileSync(solution, 'utf8');
  return [...text.matchAll(/"([^"]+\.csproj)"/gi)].map((m) => path.dirname(path.resolve(path.dirname(solution), m[1].replaceAll('\\', '/'))));
}

/**
 * What to check for hangs: every solution, except one whose projects are all in another, and then the projects that are in none.
 * @param {string[]} solutions @param {string[]} projects full paths
 */
function pickTargets(solutions, projects, read = projectFolders) {
  const depth = (f) => f.split(/[\\/]/).length;
  const order = (a, b) => depth(a) - depth(b) || b.endsWith('.slnx') - a.endsWith('.slnx') || a.localeCompare(b);
  const found = [...solutions].sort(order).map((file) => ({ file, folders: read(file) })).filter((s) => s.folders.length);
  const all = (s) => new Set(s.folders.map(key));
  const covers = (a, b) => [...all(b)].every((f) => all(a).has(f));
  const kept = found.filter((s, i) => !found.some((o, j) => j !== i && covers(o, s) && (!covers(s, o) || j < i)));
  const covered = new Set(kept.flatMap((s) => [...all(s)]));
  for (const file of [...projects].sort(order)) if (!covered.has(key(path.dirname(file)))) kept.push({ file, folders: [path.dirname(file)] });
  return kept;
}

/** The same function after lines above it were added or removed. */
const pairKey = (m) => [m.changed.file, m.changed.name, m.missed.file, m.missed.name].join('\0');
const siteKey = (s) => `${s.file}\0${s.method}\0${s.job}`;

/** The results with paths as they are shown, given the projects in the order in which the program got them. Leaves out the missed changes that Imara itself is less sure of. */
function readable(copies, inCopies, changed, inChanged = inCopies) {
  const placed = (projects) => (f) => ({ ...f, file: projects[f.folder].prefix + f.file });
  const [place, placeChanged] = [placed(inCopies), placed(inChanged)];
  return {
    copies: copies.copies.map((g) => ({ ...g, functions: g.functions.map(place) })),
    missed: changed.missed.filter((m) => m.worthALook).map((m) => ({ ...m, changed: placeChanged(m.changed), missed: placeChanged(m.missed) })),
  };
}

/** All methods, once: a project can be in several solutions. */
function mergeSites(lists) {
  const sites = new Map();
  for (const s of lists.flat()) if (!sites.has(`${siteKey(s)}\0${s.line}`)) sites.set(`${siteKey(s)}\0${s.line}`, s);
  return [...sites.values()].sort((a, b) => a.file.localeCompare(b.file) || a.line - b.line);
}

/** What changed between two results, in words. Says only what was seen: a pair can also close by a commit or an undo. */
function events(before, after) {
  const out = [];
  if (before.missed && after.missed) {
    const was = new Map(before.missed.map((m) => [pairKey(m), m]));
    const now = new Map(after.missed.map((m) => [pairKey(m), m]));
    for (const [k, m] of now) if (!was.has(k)) out.push({ kind: 'missed', text: `${m.changed.name} changed. Its copy ${m.missed.name} still has the old code.`, file: m.missed.file, line: m.missed.line });
    for (const [k, m] of was) if (!now.has(k)) out.push({ kind: 'closed', text: `${m.changed.name} and ${m.missed.name} no longer differ by an uncommitted change.`, file: m.missed.file, line: m.missed.line });
  }
  if (before.copies && after.copies) {
    const a = numbers(before).extraLines;
    const b = numbers(after).extraLines;
    if (b > a) out.push({ kind: 'more', text: `${b - a} more ${b - a === 1 ? 'line counts' : 'lines count'} as repeated.` });
    if (b < a) out.push({ kind: 'less', text: `${a - b} fewer ${a - b === 1 ? 'line counts' : 'lines count'} as repeated: a copy was removed, or now differs more.` });
  }
  if (before.sites && after.sites) {
    const unsafe = (r) => new Map(r.sites.filter((s) => s.verdict === 'Unsafe').map((s) => [siteKey(s), s]));
    const was = unsafe(before);
    const now = unsafe(after);
    for (const [k, s] of now) if (!was.has(k)) out.push({ kind: 'hang', text: `${s.method} can hang.`, file: s.file, line: s.line });
    // After a project fails to load, its methods are missing, not fixed.
    if (!after.notChecked?.length) for (const [k, s] of was) if (!now.has(k)) out.push({ kind: 'closed', text: `${s.method} is no longer reported.`, file: s.file, line: s.line });
  }
  return out;
}

module.exports = { isSource, findRepositories, findLoose, named, shownPath, locate, projectFolders, pickTargets, readable, mergeSites, events, within };
