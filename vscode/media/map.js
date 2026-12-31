// What the live view shows and counts. Loaded by the page and by the extension, so it uses neither VS Code nor Node.
'use strict';
(function (exports) {
  /** What Imara finds, most urgent first, and what each kind means. */
  exports.KINDS = {
    missed: { title: 'Missed copies', about: 'You changed a function, and a copy of it still has the old code. Check whether the copy needs the same change.' },
    hangs: { title: 'Can hang', about: 'C# methods that run a program or download something, and can wait for it for ever.' },
    copies: { title: 'Repeated code', about: 'Functions with the same or nearly the same code in more than one place. A repair in one is easily forgotten in the others.' },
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
  const lines = (functions) => functions.map((f) => f.lastLine - f.line + 1);

  /**
   * Which files, folders or projects repeat each other: a cell for each pair, and for a place that repeats itself.
   * A cell counts, for each group of copies, the lines that the place with fewer of them holds.
   */
  exports.buildGrid = function buildGrid(groups, missed, by, limit = 24) {
    const cells = new Map();
    const cell = (a, b) => {
      const [x, y] = a < b ? [a, b] : [b, a];
      const key = `${x}\0${y}`;
      if (!cells.has(key)) cells.set(key, { a: x, b: y, lines: 0, groups: 0, missed: 0 });
      return cells.get(key);
    };
    const add = (a, b, count) => {
      const c = cell(a, b);
      c.lines += count;
      c.groups++;
    };
    for (const g of groups) {
      const held = Object.entries(Object.groupBy(g.functions, (f) => placeOf(f.file, by))).map(([name, functions]) => [name, lines(functions)]);
      const sum = (l) => l.reduce((x, y) => x + y, 0);
      held.forEach(([a, mine], i) => {
        if (mine.length > 1) add(a, a, sum(mine) - Math.max(...mine));
        for (const [b, theirs] of held.slice(i + 1)) add(a, b, Math.min(sum(mine), sum(theirs)));
      });
    }
    for (const m of missed) cell(placeOf(m.changed.file, by), placeOf(m.missed.file, by)).missed++;

    const weight = new Map();
    // A place with a missed copy always shows.
    for (const c of cells.values()) for (const p of new Set([c.a, c.b])) weight.set(p, (weight.get(p) ?? 0) + c.lines + c.missed * 1e6);
    const names = [...weight].sort((x, y) => y[1] - x[1] || x[0].localeCompare(y[0])).slice(0, limit).map(([p]) => p).sort((x, y) => x.localeCompare(y));
    const shown = [...cells.values()].filter((c) => names.includes(c.a) && names.includes(c.b));
    return { names, cells: shown, most: Math.max(1, ...shown.map((c) => c.lines)), total: weight.size };
  };

  /** The groups behind one cell of the grid. */
  exports.between = (groups, { a, b, by }) => groups.filter((g) => {
    const held = g.functions.map((f) => placeOf(f.file, by));
    return a === b ? held.filter((p) => p === a).length > 1 : held.includes(a) && held.includes(b);
  });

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

  /** Whether a function is in the chosen place and has the text in its path or name. */
  const fits = ({ place = '', text = '' }) => {
    const wanted = text.trim().toLowerCase();
    return (f, name) => (!place || f.file.startsWith(`${place}/`)) && (!wanted || `${f.file} ${name}`.toLowerCase().includes(wanted));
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
