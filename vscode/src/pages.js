// The two pages that show results: the live view in an editor tab, and the findings in the side bar.
'use strict';
const crypto = require('node:crypto');
const fs = require('node:fs');
const path = require('node:path');
const vscode = require('vscode');
const { explain } = require('./diagnostics');
const { versus } = require('../media/map');

/** What both pages do: load, get results, and open what someone clicks. */
class Page {
  constructor(context, live, diagnostics) {
    this.live = live;
    this.diagnostics = diagnostics;
    this.media = vscode.Uri.joinPath(context.extensionUri, 'media');
  }

  /** @param {vscode.Webview} webview @param {string} name of the page's files in media/ */
  load(webview, name) {
    this.name = name;
    this.webview = webview;
    this.ready = false;
    const uri = (file) => webview.asWebviewUri(vscode.Uri.joinPath(this.media, file));
    const nonce = crypto.randomBytes(16).toString('hex');
    webview.options = { enableScripts: true, localResourceRoots: [this.media] };
    webview.html = fs.readFileSync(path.join(this.media.fsPath, `${name}.html`), 'utf8')
      .replace('<!--csp-->', `<meta http-equiv="Content-Security-Policy" content="default-src 'none'; img-src ${webview.cspSource}; style-src ${webview.cspSource}; script-src 'nonce-${nonce}'">`)
      .replace(/(href|src)="(\w+\.(css|svg))"/g, (_, attribute, file) => `${attribute}="${uri(file)}"`)
      .replace(/<script src="(\w+\.js)"/g, (_, file) => `<script nonce="${nonce}" src="${uri(file)}"`);
    webview.onDidReceiveMessage((m) => this.heard(m));
  }

  /** @param {'state' | 'progress' | 'touched' | 'active'} what */
  send(what) {
    if (!this.webview) return;
    const { touchedFile, active, steps } = this.live;
    this.webview.postMessage(what === 'state' ? this.live.view() : what === 'progress' ? { type: what, steps } : { type: what, file: what === 'touched' ? touchedFile : active });
  }

  async heard(message) {
    if (message.type === 'ready') {
      this.ready = true;
      this.send('state');
    }
    if (message.type === 'error') this.diagnostics.warn('page failed', { page: this.name, type: message.name, at: message.at });
    if (message.type === 'drawn') this.diagnostics.info('page drawn', { page: this.name, ms: Number(message.ms) });
    if (message.type === 'scan') this.live.scan(true);
    if (message.type === 'update') vscode.commands.executeCommand('imara.update');
    try {
      if (message.type === 'open') {
        const file = this.live.locate(String(message.file));
        if (!file) return;
        const at = new vscode.Position(Math.max(0, (Number(message.line) || 1) - 1), 0);
        await vscode.window.showTextDocument(vscode.Uri.file(file), { viewColumn: this.beside, selection: new vscode.Range(at, at) });
      }
      if (message.type === 'compare') {
        const [a, b] = [message.a, message.b].map((f) => ({ name: String(f.name), file: String(f.file), line: Number(f.line), uri: this.excerpt(f) }));
        if (a.uri && b.uri) await vscode.commands.executeCommand('vscode.diff', a.uri, b.uri, versus(a, b), { viewColumn: this.beside, preview: true });
      }
    } catch (error) {
      this.diagnostics.warn('could not open', { action: message.type, ...explain(error) });
      vscode.window.showWarningMessage(`Imara could not open that: ${error.message}`);
    }
  }

  get beside() {
    return vscode.ViewColumn.One;
  }

  /** An address for one function of a file, which readExcerpt turns into its text. */
  excerpt(f) {
    const file = this.live.locate(String(f.file));
    return file && vscode.Uri.file(file).with({ scheme: 'imara-function', query: `${Number(f.line)}-${Number(f.lastLine)}` });
  }
}

/** The live view. */
class Panel extends Page {
  /** @param {object} [show] what to show there, such as { view: 'hangs' } */
  open(show) {
    if (show) this.wanted = show;
    if (this.panel) {
      this.panel.reveal();
      this.sendWanted();
      return;
    }
    const panel = vscode.window.createWebviewPanel('imara.live', 'Imara Live', { viewColumn: vscode.ViewColumn.Beside, preserveFocus: true });
    this.panel = panel;
    panel.iconPath = vscode.Uri.joinPath(this.media, 'logo.svg');
    this.load(panel.webview, 'live');
    panel.onDidDispose(() => (this.panel = this.webview = undefined));
  }

  async heard(message) {
    await super.heard(message);
    if (message.type === 'ready') this.sendWanted();
  }

  sendWanted() {
    if (!this.wanted || !this.ready) return;
    this.webview.postMessage({ type: 'choose', what: this.wanted });
    this.wanted = undefined;
  }

  /** Beside the live view, not over it. */
  get beside() {
    return this.panel?.viewColumn === vscode.ViewColumn.One ? vscode.ViewColumn.Two : vscode.ViewColumn.One;
  }
}

/** The findings in the side bar. */
class Findings extends Page {
  constructor(context, live, diagnostics, panel) {
    super(context, live, diagnostics);
    this.panel = panel;
  }

  resolveWebviewView(view) {
    this.view = view;
    this.load(view.webview, 'list');
    view.onDidDispose(() => (this.view = this.webview = undefined));
  }

  async heard(message) {
    await super.heard(message);
    if (message.type === 'show') this.panel.open(message.what);
  }

  get beside() {
    return this.panel.beside;
  }
}

function readExcerpt(uri) {
  const [first, last] = uri.query.split('-').map(Number);
  return fs.readFileSync(uri.with({ scheme: 'file', query: '' }).fsPath, 'utf8').split(/\r?\n/).slice(first - 1, last).join('\n');
}

module.exports = { Panel, Findings, readExcerpt };
