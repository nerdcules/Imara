'use strict';
const crypto = require('node:crypto');
const fs = require('node:fs');
const path = require('node:path');
const vscode = require('vscode');
const { Live } = require('./live');
const tree = require('./tree');
const { numbers } = require('../media/map');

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
      .replace(/<script src="(map|live)\.js"/g, (_, name) => `<script nonce="${nonce}" src="${uri(`${name}.js`)}"`);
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
    if (message.type === 'error') console.error(`Imara's live view: ${message.text}`);
    if (message.type === 'scan') this.live.scan(true);
    // Beside the live view, not over it.
    const viewColumn = this.panel?.viewColumn === vscode.ViewColumn.One ? vscode.ViewColumn.Two : vscode.ViewColumn.One;
    try {
      if (message.type === 'open') {
        const file = this.live.locate(String(message.file));
        if (!file) return;
        const at = new vscode.Position(Math.max(0, (Number(message.line) || 1) - 1), 0);
        await vscode.window.showTextDocument(vscode.Uri.file(file), { viewColumn, selection: new vscode.Range(at, at) });
      }
      if (message.type === 'compare') {
        const [a, b] = [message.a, message.b].map((f) => ({ name: String(f.name), uri: this.excerpt(f) }));
        if (a.uri && b.uri) await vscode.commands.executeCommand('vscode.diff', a.uri, b.uri, `${a.name} ↔ ${b.name}`, { viewColumn, preview: true });
      }
    } catch (error) {
      vscode.window.showWarningMessage(`Imara could not open that: ${error.message}`);
    }
  }

  /** An address for one function of a file, which readExcerpt turns into its text. */
  excerpt(f) {
    const file = this.live.locate(String(f.file));
    return file && vscode.Uri.file(file).with({ scheme: 'imara-function', query: `${Number(f.line)}-${Number(f.lastLine)}` });
  }
}

function readExcerpt(uri) {
  const [first, last] = uri.query.split('-').map(Number);
  return fs.readFileSync(uri.with({ scheme: 'file', query: '' }).fsPath, 'utf8').split(/\r?\n/).slice(first - 1, last).join('\n');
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
  const { missed, sites } = live.results;
  for (const m of missed ?? []) {
    const changed = live.locate(m.changed.file);
    add(live.locate(m.missed.file), m.edits[0]?.missedLine ?? m.missed.line, `${m.missed.name} still has the old code. Its copy ${m.changed.name} in ${m.changed.file} was changed. Should this change too?`,
      changed && new vscode.DiagnosticRelatedInformation(new vscode.Location(vscode.Uri.file(changed), new vscode.Position((m.edits[0]?.changedLine ?? m.changed.line) - 1, 0)), 'the changed copy'));
  }
  for (const s of sites ?? []) if (s.verdict === 'Unsafe') add(live.locate(s.file), s.line, `${s.method} can hang. ${s.problems.join(' ')}`);
  diagnostics.clear();
  for (const [file, list] of byFile) diagnostics.set(vscode.Uri.file(file), list);
}

function showStatus(live, item) {
  const n = numbers(live.results);
  const failed = [...live.projects, ...live.targets].filter((p) => p.state === 'failed');
  const busy = Object.values(live.status).some((s) => s.state === 'running');
  const parts = [n.missed ? `${n.missed} missed ${n.missed === 1 ? 'copy' : 'copies'}` : '', n.unsafe ? `${n.unsafe} can hang` : ''].filter(Boolean);
  item.text = `$(${busy ? 'sync~spin' : failed.length ? 'warning' : 'pulse'}) Imara${parts.length ? `: ${parts.join(', ')}` : ''}`;
  item.tooltip = failed.length ? failed.map((p) => `${p.name}: ${p.error}`).join('\n') : n.repeated === null ? 'Open the live view' : `${n.repeated} groups of copies, ${n.extraLines} extra lines. Click for the live view.`;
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
    if (!live.setting('codeLens')) return [];
    const { copies, missed } = live.results;
    const file = live.show(document.uri.fsPath);
    const lenses = [];
    const add = (line, title, others) => {
      if (line > document.lineCount) return;
      const at = new vscode.Position(line - 1, 0);
      const places = others.map((o) => [live.locate(o.file), o.line]).filter(([p]) => p).map(([p, l]) => new vscode.Location(vscode.Uri.file(p), new vscode.Position(l - 1, 0)));
      lenses.push(new vscode.CodeLens(new vscode.Range(at, at), { title, command: 'editor.action.showReferences', arguments: [document.uri, at, places] }));
    };
    const old = new Map();
    for (const m of missed ?? []) if (m.changed.file === file) old.set(m.changed.line, [...(old.get(m.changed.line) ?? []), m.missed]);
    for (const [line, those] of old) add(line, `${those.length} ${those.length === 1 ? 'copy still has' : 'copies still have'} the old code`, those);
    for (const g of copies ?? []) {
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
  const live = new Live(context);
  const panel = new Panel(context, live);
  const diagnostics = vscode.languages.createDiagnosticCollection('imara');
  const item = vscode.window.createStatusBarItem('imara.status', vscode.StatusBarAlignment.Left, 0);
  item.name = 'Imara';
  item.command = 'imara.openLive';
  const lens = new CopyLens(live);
  const list = tree.register(vscode, live);
  const follow = (editor) => {
    if (!editor || editor.document.uri.scheme !== 'file') return;
    live.active = live.show(editor.document.uri.fsPath);
    panel.send('active');
  };
  const start = async () => {
    if (live.folders.length) item.show();
    else item.hide();
    await live.start();
    follow(vscode.window.activeTextEditor);
  };
  const withFolder = (action) => () => (live.folders.length ? action() : vscode.window.showInformationMessage('Open a folder first.'));

  context.subscriptions.push(
    live, diagnostics, item, lens.stale, list,
    live.changed.event((what) => {
      panel.send(what);
      if (what !== 'state') return;
      showStatus(live, item);
      showProblems(live, diagnostics);
      list.refresh();
      lens.stale.fire();
    }),
    vscode.commands.registerCommand('imara.openLive', withFolder(() => panel.open())),
    vscode.commands.registerCommand('imara.open', (at) => panel.heard({ type: 'open', file: at.file, line: at.line })),
    vscode.commands.registerCommand('imara.scan', withFolder(() => live.scan(true))),
    vscode.window.onDidChangeActiveTextEditor(follow),
    vscode.workspace.registerTextDocumentContentProvider('imara-function', { provideTextDocumentContent: readExcerpt }),
    vscode.languages.registerCodeLensProvider(['typescript', 'typescriptreact', 'javascript', 'javascriptreact', 'csharp', 'python'].map((language) => ({ language, scheme: 'file' })), lens),
    vscode.workspace.onDidChangeWorkspaceFolders(start),
    vscode.workspace.onDidChangeConfiguration((e) => {
      if (!e.affectsConfiguration('imara')) return;
      if (live.setting('live')) live.scan(false);
      else live.changed.fire('state');
    }),
  );
  showStatus(live, item);
  start();
  return { live, panel, list };
}

module.exports = { activate };
