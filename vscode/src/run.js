// Runs the imara program and reads its JSON. No VS Code imports.
'use strict';
const { execFile } = require('node:child_process');
const fs = require('node:fs');
const path = require('node:path');

/** The program to run: the one from the settings, else the one packed with the extension. */
function findImara(setting, extensionFolder) {
  const own = path.join(extensionFolder, 'server', process.platform === 'win32' ? 'imara.exe' : 'imara');
  const file = setting || own;
  if (setting && !path.isAbsolute(setting)) throw new Error(`imara.path must be a full path: ${setting}`);
  if (!fs.existsSync(file)) {
    throw new Error(setting ? `imara.path does not exist: ${setting}` : 'This build of the extension has no imara program inside. Set imara.path to one you built.');
  }
  // Unpacking can lose the mark that makes a file a program.
  if (!setting && process.platform !== 'win32') fs.chmodSync(file, 0o755);
  return file.toLowerCase().endsWith('.dll') ? { file: 'dotnet', args: [file] } : { file, args: [] };
}

/**
 * Runs a program to its end, or stops it when the time is up. Resolves with its output and exit code.
 * The working folder is never the opened project: on Windows a program there could be run in place of git.
 */
function run(file, args, { seconds, cwd, running, progress }) {
  return new Promise((resolve, reject) => {
    const env = progress ? { ...process.env, IMARA_PROGRESS: '1' } : process.env;
    const child = execFile(file, args, { cwd, env, timeout: seconds * 1000, killSignal: 'SIGKILL', maxBuffer: 64 * 1024 * 1024, windowsHide: true, encoding: 'utf8' }, (error, stdout, stderr) => {
      running?.delete(child);
      if (error?.killed) reject(new Error(`Stopped after ${seconds} seconds without an answer.`));
      else if (error && typeof error.code !== 'number') reject(error);
      else resolve({ code: error ? error.code : 0, stdout, stderr });
    });
    running?.add(child);
    if (progress) follow(child.stderr, progress);
  });
}

const PROGRESS = /^imara-progress (\w+)(?: (\d+) (\d+))?\s*$/;
/** Tells how far the program is: a part that is done, or how much of one. An older program says nothing. */
function follow(stream, progress) {
  let rest = '';
  stream.on('data', (text) => {
    const lines = (rest + text).split('\n');
    rest = lines.pop();
    for (const line of lines) {
      const [, part, done, of] = PROGRESS.exec(line) ?? [];
      if (part) progress(of ? { part, done: Number(done), of: Number(of) } : { part });
    }
  });
}

/** Runs imara with --json, and tells options.heard what came with the result. Its exit code 1 means "found something"; 2 can still come with results. */
async function runImara(imara, args, options) {
  const { code, stdout, stderr: said } = await run(imara.file, [...imara.args, ...args, '--json'], options);
  const stderr = said.split('\n').filter((l) => !PROGRESS.test(l)).join('\n');
  const text = stdout.trim();
  // What the program said stays with an error, so that its cause can be told apart.
  const failed = (message) => Object.assign(new Error(message), { output: stderr, exit: code });
  // .NET's own message ends in a link, which says little by itself.
  if (/must install (or update )?\.NET/.test(stderr)) throw failed(`The check for methods that can hang needs .NET 10 or newer for this computer (${process.arch}). Install the SDK from https://dotnet.microsoft.com/download and restart VS Code.`);
  if (!text.startsWith('{')) throw failed(stderr.trim().split('\n').at(-1) || `imara ended with code ${code} and no result.`);
  options.heard?.({ stderr, kb: Math.round(text.length / 1024) });
  return JSON.parse(text);
}

/** Does work once things are quiet, one run at a time. Asking during a run gives exactly one more run after it. */
class Job {
  #timer;
  #running = false;
  #again = false;
  #stopped = false;
  /** @param {(error: Error) => void} [broken] hears an error that the work did not expect */
  constructor(work, quietMs, broken) {
    this.work = work;
    this.quietMs = quietMs;
    this.broken = broken ?? ((error) => { throw error; });
  }

  ask(now = false) {
    if (this.#stopped) return;
    if (this.#running) {
      this.#again = true;
      return;
    }
    clearTimeout(this.#timer);
    this.#timer = setTimeout(() => this.#go(), now ? 0 : this.quietMs);
  }

  async #go() {
    this.#running = true;
    try {
      await this.work();
    } catch (error) {
      this.broken(error);
    } finally {
      this.#running = false;
      if (this.#again) {
        this.#again = false;
        this.ask();
      }
    }
  }

  stop() {
    this.#stopped = true;
    clearTimeout(this.#timer);
  }
}

module.exports = { findImara, run, runImara, Job };
