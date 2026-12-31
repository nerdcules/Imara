'use strict';
const crypto = require('node:crypto');
const fs = require('node:fs');
const path = require('node:path');
const vscode = require('vscode');
const { findImara, run, runImara, Job } = require('./run');
const { isSource, pickSolution, buildMap, numbers, events, worthALook, inside } = require('./model');

const COPIES_SECONDS = 120;
const HANG_SECONDS = 300;

/** Watches one folder and keeps the latest results. */
class Live {
  constructor(context, folder) {
    this.context = context;
    this.folder = folder;
    this.root = folder.uri.fsPath;
    this.children = new Set();
    this.results = { copies: null, changed: null, hang: null };
    this.status = { copies: { state: 'waiting' }, hang: { state: 'waiting' } };
    this.log = [];
    this.history = [];
    this.limit = 40;
    this.changed = new vscode.EventEmitter();
    this.copiesJob = new Job(() => this.scanCopies(), 300);
    this.hangJob = new Job(() => this.scanHang(), 2000);
  }

  setting(name) {
    return vscode.workspace.getConfiguration('imara', this.folder.uri).get(name);
  }

  options(seconds) {
    return { seconds, cwd: this.context.extensionPath, running: this.children };
  }

  imara() {
    return findImara(this.setting('path'), this.context.extensionPath);
  }

  async start() {
    try {
      const { code, stdout } = await run('git', ['-C', this.root, 'rev-parse', '--show-cdup'], this.options(20));
      // The way up, not the full path: git resolves links, and the files VS Code names would then seem to be elsewhere.
      this.gitRoot = code === 0 ? path.resolve(this.root, stdout.trim()) : null;
    } catch {
      this.gitRoot = null;
    }
    this.watch();
    if (this.setting('live')) this.scan(false);
  }

  watch() {
    const root = this.gitRoot ?? this.root;
    const watcher = (pattern, heard) => {
      const w = vscode.workspace.createFileSystemWatcher(new vscode.RelativePattern(vscode.Uri.file(root), pattern));
      w.onDidChange(heard);
      w.onDidCreate(heard);
      w.onDidDelete(heard);
      this.context.subscriptions.push(w);
    };
    // The watcher also hears an AI agent, or git, changing files outside the editor.
    watcher('**/*.{ts,mts,cts,tsx,js,jsx,mjs,cjs,cs,py}', (uri) => this.touched(uri.fsPath));
    // A commit, or a file git starts to track, changes what counts as uncommitted.
    watcher('.git/{index,logs/HEAD}', () => this.setting('live') && this.copiesJob.ask());
    this.context.subscriptions.push(vscode.workspace.onDidSaveTextDocument((d) => d.uri.scheme === 'file' && this.touched(d.uri.fsPath)));
  }

  touched(file) {
    const relative = path.relative(this.gitRoot ?? this.root, file);
    if (relative.startsWith('..') || path.isAbsolute(relative) || !isSource(relative) || !this.setting('live')) return;
    this.touchedFile = relative.replaceAll('\\', '/');
    this.changed.fire('touched');
    this.copiesJob.ask();
    if (/\.cs$/i.test(file) && this.setting('hangChecks') === 'onSave') this.hangJob.ask();
  }

  /** @param {boolean} byHand Whether the user asked, which also runs checks set to "manual". */
  scan(byHand) {
    this.copiesJob.ask(true);
    const when = this.setting('hangChecks');
    if (when === 'onSave' || (byHand && when === 'manual')) this.hangJob.ask(true);
    else if (when === 'off') this.set('hang', { state: 'off' });
  }

  set(check, status) {
    this.status[check] = status;
    this.changed.fire('state');
  }

  async measured(check, work) {
    const started = Date.now();
    this.set(check, { ...this.status[check], state: 'running' });
    try {
      const update = await work();
      if (!update) return;
      const next = { ...this.results, ...update };
      const time = Date.now();
      this.log = [...events(this.results, next).map((e) => ({ ...e, time })), ...this.log].slice(0, 50);
      this.results = next;
      this.set(check, { state: 'done', time, took: time - started });
    } catch (error) {
      if (/^no TypeScript/.test(error.message)) {
        this.set(check, { state: 'none', text: 'No TypeScript, JavaScript, C# or Python file is tracked by git here.' });
        return;
      }
      // The old result stays on screen, marked as old.
      this.set(check, { state: 'failed', error: error.message, time: Date.now() });
    }
  }

  scanCopies() {
    return this.measured('copies', async () => {
      if (!this.gitRoot) {
        this.set('copies', { state: 'none' });
        return null;
      }
      const imara = this.imara();
      const [copies, changed] = await Promise.all([
        runImara(imara, ['copies', this.gitRoot], this.options(COPIES_SECONDS)),
        this.changedSince(imara),
      ]);
      const last = this.history.at(-1);
      const extraLines = numbers(copies).extraLines;
      if (last?.extraLines !== extraLines) this.history = [...this.history, { time: Date.now(), extraLines }].slice(-100);
      return { copies, changed };
    });
  }

  async changedSince(imara) {
    // A repository without a commit has nothing to compare with.
    const { code } = await run('git', ['-C', this.gitRoot, 'rev-parse', '--verify', '--quiet', 'HEAD'], this.options(20));
    return code === 0 ? runImara(imara, ['copies', this.gitRoot, '--changed'], this.options(COPIES_SECONDS)) : { missed: [] };
  }

  scanHang() {
    return this.measured('hang', async () => {
      const solution = await this.findSolution();
      if (!solution) {
        this.set('hang', { state: 'none' });
        return null;
      }
      this.solution = path.relative(this.root, solution).replaceAll('\\', '/');
      const hang = await runImara(this.imara(), ['check', solution], this.options(HANG_SECONDS));
      this.hangRoot = path.dirname(solution);
      return { hang };
    });
  }

  async findSolution() {
    const set = this.setting('solution');
    if (set) {
      const full = path.resolve(this.root, set);
      if (!fs.existsSync(full)) throw new Error(`imara.solution does not exist: ${set}`);
      return full;
    }
    const found = await vscode.workspace.findFiles(new vscode.RelativePattern(this.folder, '**/*.{sln,slnx}'), '**/{node_modules,bin,obj}/**', 100);
    const first = pickSolution(found.map((u) => path.relative(this.root, u.fsPath)));
    return first && path.join(this.root, first);
  }

  /** The file on disk behind a result. Results are data from the project, so they may not point outside it. */
  locate(file, hang) {
    const root = hang ? this.hangRoot : this.gitRoot;
    if (!root) return null;
    const full = inside(root, file);
    // A solution can include projects beside its own folder.
    return full ?? (hang && this.gitRoot ? inside(this.gitRoot, path.resolve(root, file)) : null);
  }

  view() {
    const { copies, changed, hang } = this.results;
    return {
      type: 'state',
      name: this.folder.name,
      status: this.status,
      live: this.setting('live'),
      numbers: numbers(copies, changed, hang),
      map: copies && buildMap(copies, changed, this.limit),
      all: this.limit === Infinity,
      hang: hang && { sites: hang.sites.filter((s) => s.verdict !== 'NotApplicable'), notChecked: hang.notChecked, solution: this.solution },
      history: this.history,
      log: this.log,
      touched: this.touchedFile,
      active: this.active,
    };
  }

  dispose() {
    this.copiesJob.stop();
    this.hangJob.stop();
    for (const child of this.children) child.kill('SIGKILL');
    this.changed.dispose();
  }
}

/** The live view, in an editor tab. */
class Panel {
  constructor(context, live) {
    this.context = context;
    this.live = live;
  }

  open() {
    if (this.panel) {
      this.panel.reveal();
      return;
    }
    const media = vscode.Uri.joinPath(this.context.extensionUri, 'media');
    const panel = vscode.window.createWebviewPanel('imara.live', 'Imara Live', { viewColumn: vscode.ViewColumn.Beside, preserveFocus: true }, { enableScripts: true, localResourceRoots: [media] });
    this.panel = panel;
    panel.iconPath = vscode.Uri.joinPath(media, 'logo.svg');
    const uri = (file) => panel.webview.asWebviewUri(vscode.Uri.joinPath(media, file));
    const nonce = crypto.randomBytes(16).toString('hex');
    panel.webview.html = fs.readFileSync(path.join(media.fsPath, 'live.html'), 'utf8')
      .replace('<!--csp-->', `<meta http-equiv="Content-Security-Policy" content="default-src 'none'; img-src ${panel.webview.cspSource}; style-src ${panel.webview.cspSource}; script-src 'nonce-${nonce}'">`)
      .replace('live.css', uri('live.css')).replace('logo.svg', uri('logo.svg'))
      .replace('<script src="live.js"', `<script nonce="${nonce}" src="${uri('live.js')}"`);
    panel.webview.onDidReceiveMessage((m) => this.heard(m));
    panel.onDidDispose(() => (this.panel = undefined));
  }

  /** @param {'state' | 'touched' | 'active'} what */
  send(what) {
    if (!this.panel) return;
    const { touchedFile, active } = this.live;
    this.panel.webview.postMessage(what === 'state' ? this.live.view() : { type: what, file: what === 'touched' ? touchedFile : active });
  }

  async heard(message) {
    if (message.type === 'ready') this.send('state');
    if (message.type === 'scan') this.live.scan(true);
    if (message.type === 'all') {
      this.live.limit = message.on ? Infinity : 40;
      this.send('state');
    }
    if (message.type === 'open') {
      const file = this.live.locate(String(message.file), message.hang === true);
      if (!file) return;
      const at = new vscode.Position(Math.max(0, (Number(message.line) || 1) - 1), 0);
      // Beside the live view, not over it.
      const column = this.panel?.viewColumn === vscode.ViewColumn.One ? vscode.ViewColumn.Two : vscode.ViewColumn.One;
      try {
        await vscode.window.showTextDocument(vscode.Uri.file(file), { viewColumn: column, selection: new vscode.Range(at, at) });
      } catch (error) {
        vscode.window.showWarningMessage(`Imara could not open ${message.file}: ${error.message}`);
      }
    }
  }
}

function showProblems(live, diagnostics) {
  const byFile = new Map();
  const add = (file, line, text, related) => {
    if (!file) return;
    const d = new vscode.Diagnostic(new vscode.Range(line - 1, 0, line - 1, 1000), text, vscode.DiagnosticSeverity.Warning);
    d.source = 'Imara';
    if (related) d.relatedInformation = [related];
    byFile.set(file, [...(byFile.get(file) ?? []), d]);
  };
  for (const m of worthALook(live.results.changed)) {
    const changed = live.locate(m.changed.file);
    const line = m.edits[0]?.missedLine ?? m.missed.line;
    add(live.locate(m.missed.file), line, `${m.missed.name} still has the old code. Its copy ${m.changed.name} in ${m.changed.file} was changed. Should this change too?`,
      changed && new vscode.DiagnosticRelatedInformation(new vscode.Location(vscode.Uri.file(changed), new vscode.Position((m.edits[0]?.changedLine ?? m.changed.line) - 1, 0)), 'the changed copy'));
  }
  for (const s of live.results.hang?.sites ?? []) if (s.verdict === 'Unsafe') add(live.locate(s.file, true), s.line, `${s.method} can hang. ${s.problems.join(' ')}`);
  diagnostics.clear();
  for (const [file, list] of byFile) diagnostics.set(vscode.Uri.file(file), list);
}

function showStatus(live, item) {
  const n = numbers(live.results.copies, live.results.changed, live.results.hang);
  const failed = Object.values(live.status).find((s) => s.state === 'failed');
  const busy = Object.values(live.status).some((s) => s.state === 'running');
  const parts = [n.missed ? `${n.missed} missed ${n.missed === 1 ? 'copy' : 'copies'}` : '', n.unsafe ? `${n.unsafe} can hang` : ''].filter(Boolean);
  item.text = `$(${failed ? 'warning' : busy ? 'sync~spin' : 'pulse'}) Imara${parts.length ? `: ${parts.join(', ')}` : ''}`;
  item.tooltip = failed ? failed.error : n.repeated === null ? 'Open the live view' : `${n.repeated} functions exist more than once, ${n.extraLines} extra lines. Click for the live view.`;
  item.backgroundColor = n.missed ? new vscode.ThemeColor('statusBarItem.warningBackground') : undefined;
}

class CopyLens {
  constructor(live) {
    this.live = live;
    this.stale = new vscode.EventEmitter();
    this.onDidChangeCodeLenses = this.stale.event;
  }

  provideCodeLenses(document) {
    const { live } = this;
    if (!live.gitRoot || !live.setting('codeLens')) return [];
    const file = path.relative(live.gitRoot, document.uri.fsPath).replaceAll('\\', '/');
    const lenses = [];
    const add = (line, title, others) => {
      if (line > document.lineCount) return;
      const at = new vscode.Position(line - 1, 0);
      const places = others.map((o) => [live.locate(o.file), o.line]).filter(([p]) => p).map(([p, l]) => new vscode.Location(vscode.Uri.file(p), new vscode.Position(l - 1, 0)));
      lenses.push(new vscode.CodeLens(new vscode.Range(at, at), { title, command: 'editor.action.showReferences', arguments: [document.uri, at, places] }));
    };
    const old = new Map();
    for (const m of worthALook(live.results.changed)) if (m.changed.file === file) old.set(m.changed.line, [...(old.get(m.changed.line) ?? []), m.missed]);
    for (const [line, missed] of old) add(line, `${missed.length} ${missed.length === 1 ? 'copy still has' : 'copies still have'} the old code`, missed);
    for (const g of live.results.copies?.copies ?? []) {
      for (const f of g.functions) {
        if (f.file !== file) continue;
        const others = g.functions.filter((o) => o !== f);
        const edited = g.repeated ? `, edited together in ${g.repeated} ${g.repeated === 1 ? 'commit' : 'commits'}` : '';
        add(f.line, `${others.length} other ${others.length === 1 ? 'copy' : 'copies'}${edited}`, others);
      }
    }
    return lenses;
  }
}

function activate(context) {
  const folder = vscode.workspace.workspaceFolders?.find((f) => f.uri.scheme === 'file');
  if (!folder) {
    const none = () => vscode.window.showInformationMessage('Open a folder first. Imara looks at the first folder of the window.');
    context.subscriptions.push(vscode.commands.registerCommand('imara.openLive', none), vscode.commands.registerCommand('imara.scan', none));
    return undefined;
  }

  const live = new Live(context, folder);
  const panel = new Panel(context, live);
  const diagnostics = vscode.languages.createDiagnosticCollection('imara');
  const item = vscode.window.createStatusBarItem('imara.status', vscode.StatusBarAlignment.Left, 0);
  item.name = 'Imara';
  item.command = 'imara.openLive';
  item.show();
  const lens = new CopyLens(live);
  const follow = (editor) => {
    if (!editor || editor.document.uri.scheme !== 'file') return;
    live.active = path.relative(live.gitRoot ?? live.root, editor.document.uri.fsPath).replaceAll('\\', '/');
    panel.send('active');
  };

  context.subscriptions.push(
    live, diagnostics, item, lens.stale,
    live.changed.event((what) => {
      panel.send(what);
      if (what !== 'state') return;
      showStatus(live, item);
      showProblems(live, diagnostics);
      lens.stale.fire();
    }),
    vscode.commands.registerCommand('imara.openLive', () => panel.open()),
    vscode.commands.registerCommand('imara.scan', () => live.scan(true)),
    vscode.window.onDidChangeActiveTextEditor(follow),
    vscode.languages.registerCodeLensProvider(['typescript', 'typescriptreact', 'javascript', 'javascriptreact', 'csharp', 'python'].map((language) => ({ language, scheme: 'file' })), lens),
    vscode.workspace.onDidChangeConfiguration((e) => {
      if (!e.affectsConfiguration('imara', folder.uri)) return;
      if (live.setting('live')) live.scan(false);
      else live.changed.fire('state');
    }),
  );
  showStatus(live, item);
  live.start().then(() => follow(vscode.window.activeTextEditor));
  return { live, panel };
}

module.exports = { activate };
