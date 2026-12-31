// What the live view shows and counts. Loaded by the page and by the extension, so it uses neither VS Code nor Node.
'use strict';
(function (exports) {
  /** The languages, and what Imara looks for in each. */
  exports.LANGUAGES = {
    'C#': { files: /\.cs$/i, tone: 'purple', about: 'Repeated code, missed copies, and methods that can hang.' },
    TypeScript: { files: /\.([mc]?ts|tsx)$/i, tone: 'blue', about: 'Repeated code and missed copies.' },
    JavaScript: { files: /\.([mc]?js|jsx)$/i, tone: 'yellow', about: 'Repeated code and missed copies.' },
    Python: { files: /\.py$/i, tone: 'green', about: 'Repeated code and missed copies.' },
  };
  exports.languageOf = (file) => Object.keys(exports.LANGUAGES).find((l) => exports.LANGUAGES[l].files.test(file));

  const ALL = 'C#, TypeScript, JavaScript, Python';
  /** What Imara finds, most urgent first, what each kind means, and in which languages. */
  exports.KINDS = {
    missed: { title: 'Missed copies', languages: ALL, about: 'You changed a function, and a copy of it still has the old code. Check whether the copy needs the same change.' },
    hangs: { title: 'Can hang', languages: 'C# only', about: 'Methods that run a program or download something, and can wait for it for ever.' },
    copies: { title: 'Repeated code', languages: ALL, about: 'Functions with the same or nearly the same code in more than one place. A repair in one is easily forgotten in the others.' },
  };
  exports.count = (n = 0, one, many = `${one}s`) => `${n.toLocaleString()} ${n === 1 ? one : many}`;
  const { count } = exports;

  const id = (f) => `${f.file}\0${f.name}\0${f.line}`;

  /** Rows (functions, under their files) and the arches that join copies. */
  exports.buildMap = function buildMap(groups, missed, limit = 40) {
    const inMissed = new Set(missed.flatMap((m) => [id(m.changed), id(m.missed)]));
    const all = groups.map((g, i) => ({ ...g, index: i }));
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
    return { rows: ordered, links, groups: Object.fromEntries(shown.map((g) => [g.index, g])), shown: shown.length, total: all.length };
  };

  const placeOf = (file, by) => (by === 'files' ? file : by === 'projects' ? file.slice(0, file.indexOf('/')) : file.slice(0, Math.max(0, file.lastIndexOf('/'))) || '(top folder)');
  const sum = (functions) => functions.reduce((all, f) => all + f.lastLine - f.line + 1, 0);

  /** The places of two functions. When a whole folder was copied, those are the two folders, not each folder below them. */
  function places2(a, b, by) {
    if (by === 'folders' && a !== b) {
      const [x, y] = exports.apart([a, b]);
      if (x[2].split('/').length > 2) return [x[0] + x[1], y[0] + y[1]];
    }
    return [placeOf(a, by), placeOf(b, by)];
  }

  /**
   * Each two places that repeat each other, and each place that repeats itself. It counts, for each group of copies, the lines
   * that the place with fewer of them holds.
   */
  function cellsOf(groups, missed, by) {
    const cells = new Map();
    const cell = ([a, b]) => {
      const [x, y] = a < b ? [a, b] : [b, a];
      const key = `${x}\0${y}`;
      if (!cells.has(key)) cells.set(key, { a: x, b: y, lines: 0, groups: [], missed: 0 });
      return cells.get(key);
    };
    for (const g of groups) {
      const held = new Map();
      // Looking for copied folders takes each two functions, so not in a group of hundreds.
      const how = by === 'folders' && g.functions.length > 150 ? (a, b) => [placeOf(a, by), placeOf(b, by)] : (a, b) => places2(a, b, by);
      g.functions.forEach((f, i) => {
        for (const o of g.functions.slice(i + 1)) {
          const at = how(f.file, o.file);
          const c = cell(at);
          if (!held.has(c)) held.set(c, [new Set(), new Set()]);
          const [mine, theirs] = held.get(c);
          (at[0] === c.a ? mine : theirs).add(f);
          (at[1] === c.b ? theirs : mine).add(o);
        }
      });
      for (const [c, [mine, theirs]] of held) {
        const all = [...new Set([...mine, ...theirs])];
        c.lines += c.a === c.b ? sum(all) - Math.max(...all.map((f) => sum([f]))) : Math.min(sum([...mine]), sum([...theirs]));
        c.groups.push(g);
      }
    }
    for (const m of missed) cell(places2(m.changed.file, m.missed.file, by)).missed++;
    return [...cells.values()];
  }

  /** The places that repeat most, those that belong together next to each other, and what each two have in common. */
  exports.buildGrid = function buildGrid(groups, missed, by, limit = 24) {
    const cells = cellsOf(groups, missed, by);
    const nodes = new Map();
    const node = (name) => {
      if (!nodes.has(name)) nodes.set(name, { name, weight: 0, lines: 0, missed: 0, found: new Map(), with: new Set() });
      return nodes.get(name);
    };
    const tongue = (n, f) => {
      if (f.file !== n.name && !f.file.startsWith(`${n.name}/`) && n.name !== '(top folder)') return;
      const language = exports.languageOf(f.file);
      n.found.set(language, (n.found.get(language) ?? 0) + 1);
    };
    for (const c of cells) {
      for (const n of new Set([node(c.a), node(c.b)])) {
        n.lines += c.lines;
        n.missed += c.missed;
        n.weight += c.lines + c.missed * 1e6; // A place with a missed copy always shows.
        for (const g of c.groups) for (const f of g.functions) tongue(n, f);
      }
      node(c.a).with.add(c.b);
      node(c.b).with.add(c.a);
    }
    // A place with only a missed copy is in no group.
    for (const m of missed) for (const [i, name] of places2(m.changed.file, m.missed.file, by).entries()) tongue(nodes.get(name), [m.changed, m.missed][i]);
    const kept = new Set([...nodes.values()].sort((x, y) => y.weight - x.weight || x.name.localeCompare(y.name)).slice(0, limit).map((n) => n.name));
    const families = [];
    const seen = new Set();
    for (const name of [...kept].sort((x, y) => x.localeCompare(y))) {
      if (seen.has(name)) continue;
      const family = [];
      const next = [name];
      seen.add(name);
      while (next.length) {
        const one = next.pop();
        family.push(one);
        for (const other of nodes.get(one).with) if (kept.has(other) && !seen.has(other)) { seen.add(other); next.push(other); }
      }
      families.push(family.sort((x, y) => x.localeCompare(y)));
    }
    const heavy = (family) => Math.max(...family.map((n) => nodes.get(n).weight));
    const names = families.sort((x, y) => heavy(y) - heavy(x)).flat();
    const shown = cells.filter((c) => kept.has(c.a) && kept.has(c.b));
    return {
      names, cells: shown, most: Math.max(1, ...shown.map((c) => c.lines)), total: nodes.size,
      nodes: names.map((n) => nodes.get(n)).map(({ name, lines, missed: old, found }) => ({ name, lines, missed: old, language: [...found].sort((x, y) => y[1] - x[1])[0]?.[0], languages: [...found.keys()].filter(Boolean) })),
    };
  };

  /** The groups behind one cell of the grid. */
  exports.between = (groups, { a, b, by }) => cellsOf(groups, [], by).find((c) => c.a === a && c.b === b)?.groups ?? [];

  /** Names as short as they can be while no two are the same: the end of each path. */
  exports.short = function short(names) {
    const parts = names.map((n) => n.split('/'));
    const long = parts.map(() => 1);
    const said = () => parts.map((p, i) => p.slice(-long[i]).join('/'));
    for (;;) {
      const now = said();
      const twice = now.map((n, i) => now.indexOf(n) !== now.lastIndexOf(n) && long[i] < parts[i].length);
      if (!twice.includes(true)) return now;
      twice.forEach((more, i) => more && long[i]++);
    }
  };

  /** The numbers at the top of the view. Null until the check behind a number has run. */
  exports.numbers = function numbers({ copies, missed, sites }) {
    const count = (verdict) => (sites ? sites.filter((s) => s.verdict === verdict).length : null);
    return {
      missed: missed ? missed.length : null,
      repeated: copies ? copies.length : null,
      extraLines: copies ? copies.reduce((sum, g) => sum + g.extraLines, 0) : null,
      unsafe: count('Unsafe'),
      safe: count('Safe'),
      notJudged: count('NotJudged'),
    };
  };

  /** The names to filter by: the projects, or in a single one its top folders. */
  exports.places = function places(state) {
    if (state.projects.length > 1) return state.projects.map((p) => p.name);
    const files = [...(state.copies ?? []).flatMap((g) => g.functions), ...(state.missed ?? []).flatMap((m) => [m.changed, m.missed]), ...(state.sites ?? [])].map((f) => f.file);
    const top = [...new Set(files.filter((f) => f.includes('/')).map((f) => f.slice(0, f.indexOf('/'))))].sort((a, b) => a.localeCompare(b));
    return top.length > 1 ? top : [];
  };

  /** Whether a function is in the chosen place and language, and has the text in its path or name. */
  const fits = ({ place = '', text = '', languages = [] }) => {
    const wanted = text.trim().toLowerCase();
    return (f, name) => (!place || f.file.startsWith(`${place}/`)) && (!languages.length || languages.includes(exports.languageOf(f.file))) && (!wanted || `${f.file} ${name}`.toLowerCase().includes(wanted));
  };

  /** Keeps what has something to do with the chosen place and text. A family of copies stays whole. */
  exports.filter = function filter(state, { verdicts = [], jobs = [], together = false, ...where } = {}) {
    const fit = fits(where);
    return {
      copies: state.copies && state.copies.filter((g) => (!together || g.repeated > 0) && g.functions.some((f) => fit(f, f.name))),
      missed: state.missed && state.missed.filter((m) => fit(m.changed, m.changed.name) || fit(m.missed, m.missed.name)),
      sites: state.sites && state.sites.filter((s) => fit(s, s.method) && (!verdicts.length || verdicts.includes(s.verdict)) && (!jobs.length || jobs.includes(s.job))),
    };
  };

  /** How alike the copies of a group are, in words. "The same" allows for other function names, layout, comments, text in quotes and numbers. */
  exports.alike = (g) => (g.alike === undefined ? 'nearly the same code' : g.alike >= 1 ? 'the same code' : `at least ${Math.round(g.alike * 100)}% alike`);

  /**
   * What tells paths apart: each as [before, part, after], where only the part is not the same in all of them.
   * The part is never empty unless all paths are the same.
   */
  exports.apart = function apart(files) {
    const paths = files.map((f) => f.split('/'));
    if (paths.every((p) => p.join('/') === files[0])) return files.map((f) => [f, '', '']);
    const least = Math.min(...paths.map((p) => p.length));
    const same = (at) => paths.every((p) => p.at(at) === paths[0].at(at));
    let head = 0;
    while (head < least - 1 && same(head)) head++;
    let tail = 0;
    while (tail < least - head - 1 && same(-1 - tail)) tail++;
    return paths.map((p) => {
      const end = p.length - tail;
      return [p.slice(0, head).map((s) => `${s}/`).join(''), p.slice(head, end).join('/'), p.slice(end).map((s) => `/${s}`).join('')];
    });
  };

  /** Where the copies of a group are, in a few words: "in portal and portal-us". */
  exports.spread = function spread(functions) {
    const files = [...new Set(functions.map((f) => f.file))];
    if (files.length === 1) return 'in one file';
    if (files.length > 3) return `in ${files.length} files`;
    const parts = exports.apart(files).map(([, part]) => part);
    return `in ${parts.slice(0, -1).join(', ')} and ${parts.at(-1)}`;
  };

  /** The title above two copies side by side. */
  exports.versus = function versus(a, b) {
    const [x, y] = a.file === b.file ? [`line ${a.line}`, `line ${b.line}`] : exports.apart([a.file, b.file]).map(([, part]) => part);
    return a.name === b.name ? `${a.name}: ${x} ↔ ${y}` : `${a.name} (${x}) ↔ ${b.name} (${y})`;
  };

  /** Every finding once, by kind: where it is, and the functions behind it. Only the places that fit the filter count as its places. */
  exports.list = function list(state, where = {}) {
    const { copies, missed, sites } = exports.filter(state, { ...where, verdicts: ['Unsafe'] });
    const fit = fits(where);
    const here = (functions) => functions.filter((f) => fit(f, f.name));
    return {
      missed: missed && missed.map((m) => ({ kind: 'missed', functions: here([m.missed]).length ? [m.missed] : [m.changed], of: m })),
      hangs: sites && sites.map((s) => ({ kind: 'hangs', functions: [{ file: s.file, line: s.line, name: s.method }], of: s })),
      copies: copies && copies.map((g) => ({ kind: 'copies', functions: here(g.functions), of: g })),
    };
  };

  /**
   * Findings in a tree of folders, or under their files or projects. One with copies in two folders is under both, because
   * someone who looks at either should see it; a count says how many different ones there are below.
   * @param {'folders' | 'files' | 'projects' | 'none'} by
   */
  exports.arrange = function arrange(findings, by) {
    const top = { name: '', path: '', below: new Map(), all: new Set(), own: new Map() };
    for (const finding of findings) {
      top.all.add(finding);
      for (const f of finding.functions) {
        const at = by === 'none' ? '' : placeOf(f.file, by);
        let node = top;
        for (const part of by === 'folders' ? at.split('/') : at ? [at] : []) {
          if (!node.below.has(part)) node.below.set(part, { name: part, path: node.path ? `${node.path}/${part}` : part, below: new Map(), all: new Set(), own: new Map() });
          node = node.below.get(part);
          node.all.add(finding);
        }
        node.own.set(finding, [...(node.own.get(finding) ?? []), f]);
      }
    }
    const finish = (node) => {
      let children = [...node.below.values()].map(finish).sort((a, b) => a.name.localeCompare(b.name));
      const own = [...node.own].map(([finding, functions]) => ({ ...finding, functions }));
      // A folder that only holds one other folder is not worth a click.
      if (node !== top && !own.length && children.length === 1) return { ...children[0], name: `${node.name}/${children[0].name}` };
      return { name: node.name, path: node.path, count: node.all.size, children, own };
    };
    return finish(top);
  };

  const STEPS = {
    copies: [['files', 'Your files'], ['read', 'Read functions'], ['compare', 'Compare them'], ['history', 'Read git history'], ['result', 'Result']],
    hang: [['files', 'C# solutions'], ['load', 'Load'], ['compile', 'Compile'], ['judge', 'Judge methods'], ['result', 'Result']],
  };
  /**
   * The steps of a check, for the picture of what is going on: each done, running, waiting, or off when there is nothing to check.
   * A step runs when the one before it is done, which the imara program tells as it goes.
   */
  exports.steps = function steps(state, check) {
    const { state: how, what, at, of } = state.status[check];
    const { done = [], now } = state.steps?.[check] ?? {};
    const all = STEPS[check];
    const running = how === 'running';
    const active = check === 'hang' && !at ? 0 : Math.max(1, all.findIndex(([id], i) => i > 0 && !done.includes(id)));
    const n = exports.numbers(state);
    const files = state.projects.reduce((all, p) => all + (p.files ?? 0), 0);
    const functions = state.projects.reduce((all, p) => all + (p.functions ?? 0), 0);
    const solutions = state.targets.length;
    const say = check === 'copies' ? {
      files: files ? `${count(files, 'file')} in ${count(state.projects.length, 'project')}` : count(state.projects.length, 'project'),
      read: functions ? count(functions, 'function') : '', compare: n.repeated === null ? '' : count(n.repeated, 'group of copies', 'groups of copies'),
      history: n.missed === null ? '' : n.missed ? 'and your changes' : 'nothing missed', result: n.missed === null ? '' : `${count(n.missed, 'missed copy', 'missed copies')}`,
    } : { files: solutions ? count(solutions, 'solution') : '', load: '', compile: '', judge: n.unsafe === null ? '' : count(n.unsafe + n.safe + n.notJudged, 'method'), result: n.unsafe === null ? '' : `${n.unsafe.toLocaleString()} can hang` };
    return all.map(([id, title], i) => {
      if (how === 'none' || how === 'off') return { id, title, state: 'off', text: i ? '' : how === 'off' ? 'turned off' : 'none found' };
      if (!running) return { id, title, state: how === 'done' ? 'done' : 'waiting', text: say[id] };
      const text = i === 0 && check === 'hang' && at ? `${at} of ${of}: ${what}` : i === active ? (now ? `${now.done.toLocaleString()} of ${now.of.toLocaleString()} files` : 'working…') : i < active ? say[id] : '';
      return { id, title, state: i < active ? 'done' : i === active ? 'running' : 'waiting', text };
    });
  };

  /** What was read and what was not, so that a missing project is never taken for a clean one. */
  exports.wasRead = function wasRead(state) {
    const old = (p) => (p.old ? ' Results from before are still shown.' : '');
    const row = (p, texts, wrong) => ({ name: p.name, text: texts[p.state] ?? '', wrong, busy: p.state === 'waiting' });
    return [
      ...state.projects.map((p) => row(p, {
        waiting: 'not read yet', done: `${count(p.files, 'file')}, ${count(p.functions, 'function')} read for copies`, 'no-code': 'no C#, TypeScript, JavaScript or Python file that git tracks',
        'no-git': 'not a git repository, so not read for copies', failed: `could not be read for copies: ${p.error}${old(p)}`,
      }, p.state === 'failed' || p.state === 'no-git')),
      ...state.targets.map((t) => row(t, {
        waiting: 'not checked for hangs yet', done: `${count(t.methods, 'method')} looked at for hangs${t.notChecked?.length ? `. Not checked, because references did not load (restore the packages first): ${t.notChecked.join(', ')}` : ''}`,
        failed: `could not be checked for hangs: ${t.error}${old(t)}`, skipped: 'not checked: Imara stops at 12 solutions. Choose one with the setting imara.solution',
      }, t.state === 'failed' || t.state === 'skipped' || !!t.notChecked?.length)),
    ];
  };
})(typeof module === 'undefined' ? (globalThis.imara = {}) : module.exports);
