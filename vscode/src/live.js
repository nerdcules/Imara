// Watches every project in the window and keeps the latest results.
'use strict';
const fs = require('node:fs');
const path = require('node:path');
const vscode = require('vscode');
const { findImara, run, runImara, Job } = require('./run');
const { isSource, findRepositories, findLoose, named, shownPath, locate, projectFolders, pickTargets, readable, mergeSites, events, within } = require('./model');
const { numbers } = require('../media/map');

const COPIES_SECONDS = 120;
const HANG_SECONDS = 300;
const MOST_TARGETS = 12;

class Live {
  constructor(context) {
    this.context = context;
    this.children = new Set();
    this.watchers = [];
    this.projects = [];
    this.targets = [];
    this.found = { copies: null, missed: null };
    this.status = { copies: { state: 'waiting' }, hang: { state: 'waiting' } };
    this.log = [];
    this.history = [];
    this.changed = new vscode.EventEmitter();
    this.copiesJob = new Job(() => this.scanCopies(), 300);
    this.hangJob = new Job(() => this.scanHang(), 2000);
  }

  get folders() {
    return (vscode.workspace.workspaceFolders ?? []).filter((f) => f.uri.scheme === 'file');
  }

  setting(name, folder) {
    return vscode.workspace.getConfiguration('imara', folder?.uri).get(name);
  }

  options(seconds) {
    return { seconds, cwd: this.context.extensionPath, running: this.children };
  }

  imara() {
    return findImara(this.setting('path'), this.context.extensionPath);
  }

  async start() {
    const found = [];
    for (const folder of this.folders) {
      const root = folder.uri.fsPath;
      const top = await this.gitRoot(root);
      const inner = top ? [] : findRepositories(root);
      if (top) found.push({ root: top, name: top === path.resolve(root) ? folder.name : path.basename(top), git: true });
      else if (inner.length) {
        found.push(...inner.map((r) => ({ root: r, name: path.basename(r), git: true })), ...findLoose(root, inner).map((r) => ({ root: r, name: path.basename(r), git: false })));
      }
      else found.push({ root: path.resolve(root), name: folder.name, git: false });
    }
    const before = this.projects;
    this.projects = named(found).map((p) => ({ ...p, state: p.git ? 'waiting' : 'no-git' }));
    if (before.length && before.map((p) => p.name).join() !== this.projects.map((p) => p.name).join()) {
      // The shown paths depend on the projects.
      this.history = [];
      this.found = { copies: null, missed: null };
      this.checked = [];
    }
    this.targets = [];
    this.watch();
    if (this.setting('live')) this.scan(false);
    else this.changed.fire('state');
  }

  async gitRoot(folder) {
    try {
      const { code, stdout } = await run('git', ['-C', folder, 'rev-parse', '--show-cdup'], this.options(20));
      // The way up, not the full path: git resolves links, and the files VS Code names would then seem to be elsewhere.
      return code === 0 ? path.resolve(folder, stdout.trim()) : null;
    } catch {
      return null;
    }
  }

  watch() {
    for (const w of this.watchers) w.dispose();
    this.watchers = [vscode.workspace.onDidSaveTextDocument((d) => d.uri.scheme === 'file' && this.touched(d.uri.fsPath))];
    const watcher = (root, pattern, heard) => {
      const w = vscode.workspace.createFileSystemWatcher(new vscode.RelativePattern(vscode.Uri.file(root), pattern));
      this.watchers.push(w, w.onDidChange(heard), w.onDidCreate(heard), w.onDidDelete(heard));
    };
    for (const project of this.projects) {
      // The watcher also hears an AI agent, or git, changing files outside the editor.
      watcher(project.root, '**/*.{ts,mts,cts,tsx,js,jsx,mjs,cjs,cs,py}', (uri) => this.touched(uri.fsPath));
      // A commit, or a file git starts to track, changes what counts as uncommitted.
      watcher(project.root, '.git/{index,logs/HEAD}', () => {
        if (this.setting('live') && project.git) this.copiesJob.ask();
      });
    }
  }

  touched(file) {
    const project = this.projects.filter((p) => within(p.root, file)).sort((a, b) => b.root.length - a.root.length)[0];
    if (!project || !isSource(path.relative(project.root, file)) || !this.setting('live')) return;
    this.touchedFile = this.show(file);
    this.changed.fire('touched');
    if (project.git) this.copiesJob.ask();
    if (/\.cs$/i.test(file) && this.setting('hangChecks') === 'onSave') {
      const mine = this.targets.filter((t) => t.folders.some((f) => within(f, file)));
      for (const t of mine) t.due = true;
      if (mine.length) this.hangJob.ask();
    }
  }

  /** @param {boolean} byHand Whether the user asked, which also runs checks set to "manual". */
  scan(byHand) {
    this.copiesJob.ask(true);
    const when = this.setting('hangChecks');
    if (when === 'onSave' || (byHand && when === 'manual')) {
      this.targets = []; // Look again for solutions too.
      this.hangJob.ask(true);
    } else if (when === 'off') {
      this.set('hang', { state: 'off' });
    }
  }

  set(check, status) {
    this.status[check] = status;
    this.changed.fire('state');
  }

  /** Takes in a new result: the copies, or the methods of one solution. */
  take(of, result) {
    const time = Date.now();
    this.log = [...events(of, { ...of, ...result }).map((e) => ({ ...e, time })), ...this.log].slice(0, 50);
    Object.assign(of, result);
    this.changed.fire('state');
  }

  /** Reads all repositories at once, because a function can have a copy in another one. */
  async scanCopies() {
    const started = Date.now();
    const projects = this.projects.filter((p) => p.git);
    if (!projects.length) return this.set('copies', { state: 'none' });
    this.set('copies', { ...this.status.copies, state: 'running', what: projects.length === 1 ? projects[0].name : `${projects.length} projects` });
    const done = () => this.set('copies', { state: 'done', time: Date.now(), took: Date.now() - started });
    try {
      const imara = this.imara();
      const committed = await this.withCommit(projects);
      const roots = (list) => ['copies', ...list.map((p) => p.root)];
      const [copies, changed] = await Promise.all([
        runImara(imara, roots(projects), this.options(COPIES_SECONDS)),
        // A repository without a commit has nothing to compare with.
        committed.length ? runImara(imara, [...roots(committed), '--changed'], this.options(COPIES_SECONDS)) : { missed: [] },
      ]);
      projects.forEach((p, i) => {
        const { files, functions, error } = copies.folders[i];
        Object.assign(p, { files, functions, error, state: error ? 'failed' : files ? 'done' : 'no-code' });
      });
      this.take(this.found, readable(copies, projects, changed, committed));
    } catch (error) {
      if (/^no TypeScript/.test(error.message)) {
        for (const p of projects) p.state = 'no-code';
        this.take(this.found, { copies: [], missed: [] });
      } else {
        // An old result stays on screen, marked as old.
        for (const p of projects) Object.assign(p, { state: 'failed', error: error.message });
      }
      return done();
    }
    const { extraLines } = numbers(this.results);
    if (this.history.at(-1)?.extraLines !== extraLines) this.history = [...this.history, { time: Date.now(), extraLines }].slice(-100);
    done();
  }

  async withCommit(projects) {
    const codes = await Promise.all(projects.map((p) => run('git', ['-C', p.root, 'rev-parse', '--verify', '--quiet', 'HEAD'], this.options(20))));
    return projects.filter((_, i) => codes[i].code === 0);
  }

  async scanHang() {
    const started = Date.now();
    if (!this.targets.length) {
      this.set('hang', { ...this.status.hang, state: 'running', what: 'looking for solutions' });
      const before = this.checked ?? [];
      const targets = await this.findTargets();
      this.targets = targets.map((t) => ({ ...before.find((b) => b.file === t.file), ...t, name: this.show(t.file), state: 'waiting', due: true }));
      for (const t of this.targets.slice(MOST_TARGETS)) Object.assign(t, { state: 'skipped', due: false });
      this.checked = this.targets;
    }
    const { targets } = this;
    for (const target of targets.filter((t) => t.due)) {
      target.due = false;
      if (target.error && !target.folders.length) continue;
      this.set('hang', { ...this.status.hang, state: 'running', what: target.name });
      try {
        const result = await runImara(this.imara(), ['check', target.file], this.options(HANG_SECONDS));
        const sites = result.sites.filter((s) => s.verdict !== 'NotApplicable').map((s) => ({ ...s, file: this.show(path.resolve(path.dirname(target.file), s.file)) }));
        this.take(target, { sites, notChecked: result.notChecked, state: 'done', error: null });
      } catch (error) {
        this.take(target, { state: 'failed', error: error.message });
      }
    }
    this.set('hang', { state: targets.length ? 'done' : 'none', time: Date.now(), took: Date.now() - started });
  }

  async findTargets() {
    const solutions = [];
    const projects = [];
    const wrong = [];
    for (const folder of this.folders) {
      const set = this.setting('solution', folder);
      if (set) {
        const file = path.resolve(folder.uri.fsPath, set);
        if (fs.existsSync(file)) solutions.push(file);
        else wrong.push({ file, folders: [], state: 'failed', error: `imara.solution does not exist: ${set}` });
        continue;
      }
      const found = await vscode.workspace.findFiles(new vscode.RelativePattern(folder, '**/*.{sln,slnx,csproj}'), '**/{node_modules,bin,obj,packages}/**', 500);
      for (const { fsPath } of found) (/\.csproj$/i.test(fsPath) ? projects : solutions).push(fsPath);
    }
    const read = (file) => {
      try {
        return projectFolders(file);
      } catch {
        return [];
      }
    };
    return [...wrong, ...pickTargets([...new Set(solutions)], [...new Set(projects)], read)];
  }

  show(file) {
    return shownPath(this.projects, file);
  }

  locate(shown) {
    return locate(this.projects, shown);
  }

  /** Everything found so far. A part is null until its first check is done. */
  get results() {
    const checked = this.targets.filter((t) => t.sites);
    return {
      ...this.found,
      sites: checked.length ? mergeSites(checked.map((t) => t.sites)) : null,
    };
  }

  view() {
    return {
      type: 'state',
      name: vscode.workspace.name ?? this.projects[0]?.name ?? 'Imara',
      status: this.status,
      live: this.setting('live'),
      projects: this.projects.map(({ name, state, error, files, functions }) => ({ name, state, error, files, functions, old: !!this.found.copies })),
      targets: this.targets.map(({ name, state, error, notChecked, sites }) => ({ name, state, error, notChecked, methods: sites?.length, old: !!sites })),
      ...this.results,
      history: this.history,
      log: this.log,
      touched: this.touchedFile,
      active: this.active,
    };
  }

  dispose() {
    this.copiesJob.stop();
    this.hangJob.stop();
    for (const w of this.watchers) w.dispose();
    for (const child of this.children) child.kill('SIGKILL');
    this.changed.dispose();
  }
}

module.exports = { Live };
