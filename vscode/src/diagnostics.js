// The diagnostic log: how long things take, how much there is, and what goes wrong. No VS Code imports.
// It never holds anything from the projects: no code, and no names of files, folders, projects or functions. That is not left to
// care at each call: a text that is not one of the words below is refused, so a message with a path in it cannot get through.
'use strict';

const WORDS = new Set([
  // where and when
  'copies', 'hangs', 'live', 'list', 'open', 'compare',
  // settings
  'onSave', 'manual', 'off',
  // kinds of solution
  'sln', 'slnx', 'csproj',
  // systems
  'win32', 'linux', 'darwin', 'x64', 'arm64', 'arm', 'ia32',
  // causes, see CAUSES
  'timeout', 'needs-dotnet-10', 'no-imara-program', 'wrong-setting', 'not-in-git', 'owned-by-another-account', 'no-commit', 'no-code', 'nothing-loaded', 'no-access', 'not-found', 'out-of-memory',
  'no-network', 'net-framework-pack-missing', 'packages-missing', 'not-restored', 'import-missing', 'sdk-missing', 'architecture-mismatch', 'other',
]);
/** Shapes that hold nothing of a project: versions, Imara's own C# methods, its own script files, and built-in kinds of errors. */
const SHAPES = [/^v?\d+(\.\d+){1,3}(-[a-z]+(\.\d+)?)?$/, /^(System|Microsoft|Imara)(\.[A-Za-z]+)*\.[A-Za-z]+Exception$/, /^(diagnostics|extension|list|live|map|model|page|pages|run|update)\.js:\d+(:\d+)?$/, /^(Type|Range|Reference|Syntax|Eval|URI|Aggregate)?Error$/];

/** The known reasons, by what the messages of git, .NET and Imara say. */
const CAUSES = [
  [/^Stopped after \d+ seconds/, 'timeout'],
  [/needs \.NET 10|must install (or update )?\.NET/, 'needs-dotnet-10'],
  [/no imara program inside/, 'no-imara-program'],
  [/^imara\.(path|solution) /, 'wrong-setting'],
  [/not a git repository/, 'not-in-git'],
  [/dubious ownership/, 'owned-by-another-account'],
  [/has no commit/, 'no-commit'],
  [/^no TypeScript/, 'no-code'],
  [/reference assemblies for \.NETFramework/, 'net-framework-pack-missing'],
  [/references NuGet package\(s\) that are missing/, 'packages-missing'],
  [/project\.assets\.json|run a NuGet package restore/i, 'not-restored'],
  [/imported project .* was not found/, 'import-missing'],
  [/The SDK '.*' specified could not be found|Unable to locate the \.NET SDK|compatible \.NET SDK was not found/, 'sdk-missing'],
  [/mismatch between the processor architecture/, 'architecture-mismatch'],
  [/no C# project was loaded/, 'nothing-loaded'],
  [/OutOfMemoryException/, 'out-of-memory'],
  [/EACCES|EPERM|UnauthorizedAccessException/, 'no-access'],
  [/ENOENT/, 'not-found'],
  [/^fetch failed|^GitHub answered|aborted due to timeout/, 'no-network'],
];

/** The causes that a text names, without the text. */
const causes = (text) => [...new Set(String(text).split('\n').filter((l) => l.trim()).map((l) => CAUSES.find(([pattern]) => pattern.test(l))?.[1]).filter(Boolean))];

/** What may be written about an error: its cause, its kind and where in Imara it arose. Never its message. */
function explain(error) {
  const text = `${error?.message ?? ''}\n${error?.output ?? ''}`;
  const type = /Unhandled exception\. ([\w.]+)/.exec(text)?.[1] ?? error?.name;
  const inside = /([a-z]+\.js:\d+(?::\d+)?)\)?$/m.exec(error?.stack ?? '')?.[1];
  return { cause: causes(text).length ? causes(text) : ['other'], type, exit: error?.exit, at: inside };
}

/** A value as it may be written, or undefined for one that may not. */
function allowed(value) {
  if (typeof value === 'number') return Number.isFinite(value) ? String(Math.round(value * 10) / 10) : undefined;
  if (typeof value === 'boolean') return value ? 'yes' : 'no';
  if (typeof value === 'string') return WORDS.has(value) || SHAPES.some((s) => s.test(value)) ? value : undefined;
  if (Array.isArray(value)) return value.length ? value.map((v) => allowed(v) ?? '(left out)').join('+') : undefined;
  return undefined;
}

const pad = (n) => String(n).padStart(2, '0');
const clock = (time) => ((d) => `${pad(d.getHours())}:${pad(d.getMinutes())}:${pad(d.getSeconds())}`)(new Date(time));

class Diagnostics {
  /** @param {{ info(text: string): void, warn(text: string): void }} [out] where each line goes as it happens */
  constructor(out) {
    this.out = out;
    this.lines = [];
    this.times = new Map();
  }

  /** @param {string} what a fixed text, never one that is put together */
  info(what, fields) {
    this.#write('info', what, fields);
  }

  warn(what, fields) {
    this.#write('warn', what, fields);
  }

  #write(level, what, fields = {}) {
    const said = Object.entries(fields).filter(([, v]) => v !== undefined && v !== null && !(Array.isArray(v) && !v.length)).map(([k, v]) => `${k}=${allowed(v) ?? '(left out)'}`);
    const text = [what, ...said].join(' ');
    // The first lines tell how it all began, so when there are too many the middle goes.
    if (this.lines.length >= 500) this.lines.splice(100, 1);
    this.lines.push({ time: Date.now(), level, text });
    this.out?.[level](text);
    if (typeof fields.ms === 'number') this.times.set(what, [...(this.times.get(what) ?? []), fields.ms].slice(-1000));
  }

  /** A text to read, and to send to someone if you choose to. */
  report() {
    const rows = [...this.times].map(([what, all]) => {
      const sorted = [...all].sort((a, b) => a - b);
      return `| ${what} | ${all.length} | ${Math.round(sorted[Math.floor((all.length - 1) / 2)])} | ${Math.round(sorted.at(-1))} |`;
    });
    const wrong = this.lines.filter((l) => l.level === 'warn');
    const list = (lines) => ['```text', ...lines.map((l) => `${clock(l.time)} ${l.level === 'warn' ? 'WARN ' : ''}${l.text}`), '```'];
    return [
      '# Imara diagnostic report', '',
      'Times, sizes and problems since this window opened. It holds no code, and no names of files, folders, projects or functions. A repository or solution is only a number: its place among those in the list "What was read" in the Imara side bar.', '',
      'Imara has not sent this anywhere. Read it before you share it.', '',
      '## Times', '',
      ...(rows.length ? ['| What | Times run | Middle, ms | Longest, ms |', '|---|---|---|---|', ...rows] : ['Nothing has run yet.']), '',
      `## Problems: ${wrong.length}`, '',
      ...(wrong.length ? list(wrong) : ['None.']), '',
      '## Everything, in order', '',
      ...list(this.lines), '',
    ].join('\n');
  }
}

module.exports = { Diagnostics, explain, causes };
