// Updates the extension from Imara's releases on GitHub. Only when asked, or once a day if the setting is on.
'use strict';
const crypto = require('node:crypto');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');

const RELEASES = 'https://api.github.com/repos/nerdcules/Imara/releases?per_page=20';
const DOWNLOADS = 'https://github.com/nerdcules/Imara/releases/download/';
const INSTALL = process.platform === 'win32' ? 'irm https://raw.githubusercontent.com/nerdcules/Imara/main/install.ps1 | iex' : 'curl -fsSL https://raw.githubusercontent.com/nerdcules/Imara/main/install.sh | sh';
const DAY = 24 * 60 * 60 * 1000;

const packageName = (platform = process.platform, cpu = process.arch) => `imara-vscode-${{ win32: 'win', darwin: 'macos' }[platform] ?? platform}-${cpu}.vsix`;

const numbersOf = (version) => /^v?(\d+)\.(\d+)\.(\d+)$/.exec(version)?.slice(1).map(Number);
function compare(a, b) {
  const [x, y] = [numbersOf(a), numbersOf(b)];
  return x[0] - y[0] || x[1] - y[1] || x[2] - y[2];
}

/** The newest release after this version that has a package for this computer, or null. Imara's releases are marked as pre-releases, so those count. */
function newest(releases, current, name) {
  const fit = releases.filter((r) => !r.draft && numbersOf(r.tag_name) && [name, 'SHA256SUMS'].every((n) => r.assets.some((a) => a.name === n)));
  const [best] = fit.sort((a, b) => compare(b.tag_name, a.tag_name));
  return best && compare(best.tag_name, current) > 0 ? { version: best.tag_name.replace(/^v/, ''), tag: best.tag_name, notes: `https://github.com/nerdcules/Imara/releases/tag/${best.tag_name}` } : null;
}

/** Whether a file is the one that was released, by the list of checksums that comes with a release. */
function isReleased(bytes, sums, name) {
  const said = sums.split(/\r?\n/).map((l) => /^([0-9a-f]{64}) [ *](.+)$/i.exec(l)).find((m) => m?.[2] === name)?.[1];
  return !!said && said.toLowerCase() === crypto.createHash('sha256').update(bytes).digest('hex');
}

async function get(url, seconds) {
  const response = await fetch(url, { headers: { 'user-agent': 'imara-vscode' }, signal: AbortSignal.timeout(seconds * 1000) });
  if (!response.ok) throw new Error(`GitHub answered ${response.status}.`);
  return Buffer.from(await response.arrayBuffer());
}

class Updates {
  /** @param {typeof import('vscode')} vscode */
  constructor(vscode, context, live, log, { fetched = get, releases = RELEASES, downloads = DOWNLOADS } = {}) {
    Object.assign(this, { vscode, context, live, log, fetched, releases, downloads });
    this.current = context.extension.packageJSON.version;
    this.name = packageName();
  }

  async look() {
    const started = Date.now();
    const found = newest(JSON.parse(await this.fetched(this.releases, 20)), this.current, this.name);
    this.log.info('update looked for', { ms: Date.now() - started, newer: !!found });
    this.live.update = found?.version;
    this.live.changed.fire('state');
    return found;
  }

  /** Without being asked: at most once a day, only when the setting is on, and quiet when it fails. */
  async daily() {
    if (!this.live.setting('checkForUpdates') || Date.now() - this.context.globalState.get('updateLooked', 0) < DAY) return;
    await this.context.globalState.update('updateLooked', Date.now());
    try {
      const found = await this.look();
      if (found) await this.offer(found);
    } catch {
      this.log.info('update not looked for');
    }
  }

  async asked() {
    const { window, ProgressLocation } = this.vscode;
    try {
      const found = await window.withProgress({ location: ProgressLocation.Notification, title: 'Imara: looking for an update' }, () => this.look());
      if (found) await this.offer(found);
      else window.showInformationMessage(`Imara ${this.current} is the newest version.`);
    } catch (error) {
      this.failed(error, 'Imara could not look for an update');
    }
  }

  async offer(found) {
    const { window, env, Uri } = this.vscode;
    const answer = await window.showInformationMessage(`Imara ${found.version} is available. You have ${this.current}.`, 'Update', "What's new");
    if (answer === "What's new") await env.openExternal(Uri.parse(found.notes));
    if (answer === 'Update') await this.install(found);
  }

  async install(found) {
    const { window, commands, Uri, ProgressLocation } = this.vscode;
    const folder = fs.mkdtempSync(path.join(os.tmpdir(), 'imara-update-'));
    const started = Date.now();
    try {
      await window.withProgress({ location: ProgressLocation.Notification, title: `Imara: installing ${found.version}` }, async () => {
        const from = `${this.downloads}${found.tag}/`;
        const [bytes, sums] = await Promise.all([this.fetched(from + this.name, 300), this.fetched(`${from}SHA256SUMS`, 60)]);
        if (!isReleased(bytes, sums.toString(), this.name)) throw new Error('The download is not the file that was released, so nothing was installed.');
        const file = path.join(folder, this.name);
        fs.writeFileSync(file, bytes);
        await commands.executeCommand('workbench.extensions.installExtension', Uri.file(file));
      });
    } catch (error) {
      this.failed(error, 'Imara could not update');
      return;
    } finally {
      fs.rmSync(folder, { recursive: true, force: true });
    }
    this.log.info('updated', { ms: Date.now() - started, imara: found.version });
    this.live.update = undefined;
    // The program that a terminal and the Claude Code skill use is a separate copy.
    const own = fs.existsSync(path.join(process.env.IMARA_HOME || path.join(os.homedir(), '.imara'), 'bin'));
    const answer = await window.showInformationMessage(`Imara ${found.version} is installed. Reload the window to use it.${own ? ' The imara program for the terminal and for Claude Code is updated separately.' : ''}`, 'Reload', ...(own ? ['Update the program'] : []));
    if (answer === 'Reload') await commands.executeCommand('workbench.action.reloadWindow');
    if (answer === 'Update the program') this.program();
  }

  /** Writes the install line in a terminal. The person runs it. */
  program() {
    const terminal = this.vscode.window.createTerminal({ name: 'Update imara', ...(process.platform === 'win32' ? { shellPath: 'powershell.exe' } : {}) });
    terminal.show();
    terminal.sendText(INSTALL, false);
    this.vscode.window.showInformationMessage('Press Enter in the terminal to update the imara program.');
  }

  failed(error, what) {
    const { explain } = require('./diagnostics');
    this.log.warn('update failed', explain(error));
    const reason = error.message === 'fetch failed' || error.name === 'TimeoutError' ? 'GitHub could not be reached.' : error.message;
    this.vscode.window.showWarningMessage(`${what}: ${reason}`);
  }
}

module.exports = { Updates, newest, isReleased, packageName, compare };
