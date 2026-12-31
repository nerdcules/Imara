'use strict';
let state; // everything found
let seen; // what is left of it after the filters
const chosen = { view: 'all', place: '', text: '', verdicts: [], jobs: [], together: false, everyGroup: false, shape: 'map', by: 'folders', languages: [], pair: null, ...vscode.getState() };

function svg(tag, attributes, ...children) {
  const node = document.createElementNS('http://www.w3.org/2000/svg', tag);
  for (const [k, v] of Object.entries(attributes)) node.setAttribute(k, v);
  node.append(...children);
  return node;
}
const clock = (time) => new Date(time).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit', second: '2-digit' });
const filtered = () => !!(chosen.place || chosen.text.trim() || chosen.languages.length);
const where = () => ({ place: chosen.place, text: chosen.text, languages: chosen.languages });

function drawHeader() {
  const { copies, hang } = state.status;
  $('name').textContent = state.name;
  const seconds = (s) => `${(s.took / 1000).toFixed(1)} s`;
  const busy = [copies, hang].filter((s) => s.state === 'running');
  const since = (s) => (s.started ? ` for ${Math.max(0, Math.round((Date.now() - s.started) / 1000))} s` : '');
  $('status').textContent = busy.length ? [copies.state === 'running' && `Reading ${copies.what}${since(copies)}`, hang.state === 'running' && `Checking C# for hangs${since(hang)}`].filter(Boolean).join(' · ') : [
    state.live ? 'Watching: save a file and this updates' : 'Not watching (imara.live is off)',
    copies.took && `copies read at ${clock(copies.time)} in ${seconds(copies)}`,
    hang.took && `hangs checked at ${clock(hang.time)} in ${seconds(hang)}`,
  ].filter(Boolean).join(' · ');
  $('status').className = state.live && !busy.length ? 'soft live' : 'soft';
  $('update').hidden = !state.update;
  if (state.update) $('update').textContent = `Update to ${state.update}`;
}

const LANES = {
  copies: { title: 'Repeated code and missed copies', languages: Object.keys(imara.LANGUAGES).join(', '), steps: {
    files: 'The source files that git tracks, in every project of the window. Tests and generated files are left out.',
    read: 'Imara reads the functions of each file with a parser for its language. Your code is not built or run.',
    compare: 'Every function against every other, by the code they share. Names do not matter.',
    history: 'Which copies did commits have to edit together, and which did your changes since the last commit not reach?',
    result: 'Copies that still have the old code after you changed another one.',
  } },
  hang: { title: 'Methods that can hang', languages: 'C# only', steps: {
    files: 'The .slnx, .sln and .csproj files in the window, one after the other.',
    load: 'MSBuild loads the solution with its references. This is often the slowest part.',
    compile: 'The C# compiler (Roslyn) works out what each name and call means.',
    judge: 'Each method that runs a program or downloads a stream: does a time limit end every wait? Its callers are looked at too.',
    result: 'Methods that can wait for ever.',
  } },
};
/** The steps of both checks. The parts stay, so that their movement does not start again with each message. */
function drawFlow() {
  const flow = $('flow');
  if (!flow.childElementCount) {
    flow.append(...Object.entries(LANES).map(([check, lane]) => el('div', { className: 'lane' }, el('div', {}, el('b', { textContent: lane.title }), el('span', { className: 'soft', textContent: lane.languages })),
      el('ol', { className: 'steps' }, ...imara.steps(state, check).map((s) => el('li', { className: 'step', data: { step: `${check}-${s.id}`, tip: lane.steps[s.id] } }, el('b', { textContent: s.title }), el('span')))))));
  }
  for (const check of Object.keys(LANES)) {
    for (const s of imara.steps(state, check)) {
      const node = flow.querySelector(`[data-step=${check}-${s.id}]`);
      if (node.className !== `step ${s.state}`) node.className = `step ${s.state}`;
      node.lastElementChild.textContent = s.text;
    }
  }
}

/** What was read and what was not, so that a missing project is never taken for a clean one. */
function drawRead() {
  const all = imara.wasRead(state);
  const bad = all.filter((p) => p.wrong).length;
  const summary = $('read').firstElementChild;
  summary.textContent = `${count(state.projects.length, 'project')} and ${count(state.targets.length, 'C# solution')} found${bad ? `, ${bad} not fully read` : ''}`;
  summary.className = bad ? 'bad' : '';
  $('read').lastElementChild.replaceChildren(...all.map((p) => el('li', { className: p.wrong ? 'bad' : '' }, ...breaking(p.name), ' ', el('span', { textContent: p.text }))));
}

function drawFilters() {
  for (const b of document.querySelectorAll('[data-view]')) b.setAttribute('aria-pressed', b.dataset.view === chosen.view);
  for (const b of document.querySelectorAll('[data-verdict]')) b.setAttribute('aria-pressed', chosen.verdicts.includes(b.dataset.verdict));
  for (const b of document.querySelectorAll('[data-job]')) b.setAttribute('aria-pressed', chosen.jobs.includes(b.dataset.job));
  document.querySelector('[data-together]').setAttribute('aria-pressed', chosen.together);
  chosen.place = fillPlaces(state, chosen.place);
  if (document.activeElement !== $('text')) $('text').value = chosen.text;

  drawLanguages();
  if (chosen.by === 'functions') Object.assign(chosen, { by: 'folders', shape: 'functions' }); // as an earlier version kept it
  if (chosen.by === 'projects' && state.projects.length < 2) chosen.by = 'folders';
  for (const b of document.querySelectorAll('[data-shape]')) b.setAttribute('aria-pressed', b.dataset.shape === chosen.shape);
  for (const b of document.querySelectorAll('[data-by]')) {
    b.setAttribute('aria-pressed', b.dataset.by === chosen.by);
    b.hidden = b.dataset.by === 'projects' && state.projects.length < 2;
  }
  $('controls').hidden = chosen.view === 'missed';
  $('levels').hidden = chosen.shape === 'functions';
  $('pair').hidden = !chosen.pair;
  $('pair').setAttribute('aria-pressed', 'true');
  if (chosen.pair) $('pair').textContent = `${chosen.pair.a === chosen.pair.b ? `Within ${chosen.pair.a}` : `${chosen.pair.a} and ${chosen.pair.b}`}  ×`;

  const { view } = chosen;
  const none = !imara.filter(state, where()).missed?.length;
  $('copies').hidden = view === 'hangs' || (view === 'missed' && none);
  $('copies-title').textContent = view === 'missed' ? 'Where they are' : 'Repeated code';
  $('missed-part').hidden = view !== 'missed' && (view !== 'all' || none);
  $('groups-part').hidden = view !== 'copies';
  $('hang-part').hidden = view !== 'all' && view !== 'hangs';
  $('hang-chips').hidden = view !== 'hangs';
  $('log-part').hidden = view !== 'all';
}

/** The languages that were read. An older imara program does not count them. */
function drawLanguages() {
  const read = state.languages ?? [];
  chosen.languages = chosen.languages.filter((l) => read.some((r) => r.name === l));
  $('languages').hidden = !read.length;
  const held = document.activeElement?.dataset?.language;
  $('languages').replaceChildren(...read.map((l) => {
    const { tone, about } = imara.LANGUAGES[l.name];
    const chip = el('button', { data: { language: l.name, tip: `${l.name}: ${count(l.functions, 'function')} in ${count(l.files, 'file')} read.\nImara looks for: ${about}` }, onclick: () => choose({ languages: toggled(chosen.languages, l.name), pair: null }) }, el('span', { className: 'dot' }), l.name);
    chip.firstChild.style.setProperty('--tone', `var(--${tone})`);
    chip.setAttribute('aria-pressed', chosen.languages.includes(l.name));
    return chip;
  }));
  if (held) $('languages').querySelector(`[data-language="${held}"]`)?.focus();
}

function sparkline(history) {
  if (history.length < 2) return null;
  const values = history.map((h) => h.extraLines);
  const low = Math.min(...values), span = Math.max(...values) - low || 1;
  const points = values.map((v, i) => [(i / (values.length - 1)) * 66 + 2, 21 - ((v - low) / span) * 18]);
  const drawing = svg('svg', { class: 'spark', viewBox: '0 0 70 24', role: 'img', 'aria-label': `Extra lines went from ${values[0]} to ${values.at(-1)} in this window` });
  drawing.append(svg('path', { d: `M${points.map((p) => p.map((v) => v.toFixed(1)).join(' ')).join('L')}` }), svg('circle', { cx: points.at(-1)[0], cy: points.at(-1)[1], r: 3.5 }));
  return drawing;
}

const counted = {};
/** Counts from the number that stood there to the new one. */
function countTo(node, name, value) {
  const from = counted[name];
  counted[name] = value;
  node.data = value === null ? '–' : value.toLocaleString();
  if (from === undefined || from === null || value === null || from === value || calm.matches) return;
  const started = performance.now();
  const step = (now) => {
    const t = Math.min(1, (now - started) / 500);
    if (counted[name] !== value || !node.isConnected) return;
    node.data = Math.round(from + (value - from) * (1 - (1 - t) ** 3)).toLocaleString();
    if (t < 1) requestAnimationFrame(step);
  };
  requestAnimationFrame(step);
}

function drawNumbers() {
  const n = imara.numbers(imara.filter(state, where()));
  const later = [];
  const show = (name, label, tone, tip, extra) => {
    const number = document.createTextNode('');
    const box = el('div', { className: tone && n[name] ? 'alert' : '', tabIndex: 0, data: { tip } }, el('dt', { textContent: label }), el('dd', {}, number, extra));
    if (tone) box.style.setProperty('--tone', `var(--${tone})`);
    later.push(() => countTo(number, name, n[name]));
    return box;
  };
  const { history } = state;
  $('numbers').replaceChildren(
    show('missed', n.missed === 1 ? 'missed copy' : 'missed copies', 'missed', 'You changed a function since the last commit, and these copies of it still have the old code.'),
    show('unsafe', n.unsafe === 1 ? 'C# method can hang' : 'C# methods can hang', 'bad', n.unsafe === null ? 'Not checked yet, or there is no C# solution here. This check reads only C#.' : `${count(n.safe, 'other method')} looked safe, and Imara could not judge ${n.notJudged.toLocaleString()}. This check reads only C#.`),
    show('repeated', n.repeated === 1 ? 'group of copies' : 'groups of copies', null, 'A group is one function and all its copies, in C#, TypeScript, JavaScript or Python.'),
    show('extraLines', 'extra lines', null, `The lines that would go if each group kept only one copy.${history.length > 1 && !filtered() ? `\nFrom ${history[0].extraLines.toLocaleString()} to ${history.at(-1).extraLines.toLocaleString()} since ${clock(history[0].time)}.` : ''}`, filtered() ? null : sparkline(history)));
  for (const start of later) start();
}

const ofPair = (c) => (c.a === c.b ? `Within ${c.a}` : `${c.a}\nand ${c.b}`);
const aboutPair = (c) => `${ofPair(c)}\n${c.lines ? `${count(c.groups.length, 'function')} with copies, ${count(c.lines, 'repeated line')}` : ''}${c.missed ? `${c.lines ? '\n' : ''}${count(c.missed, 'copy', 'copies')} your change may have missed` : ''}`;
const openPair = (c) => choose({ view: c.lines ? 'copies' : 'missed', pair: c.lines ? { a: c.a, b: c.b, by: chosen.by } : null });
const isChosen = (c) => !!chosen.pair && chosen.pair.a === c.a && chosen.pair.b === c.b && chosen.pair.by === chosen.by;
const limited = ({ names, total }) => (total > names.length ? ` These are the ${names.length} that repeat most, of ${total.toLocaleString()}.` : '');

/** Files, folders or projects against each other. */
function drawGrid() {
  const found = imara.buildGrid(seen.copies, seen.missed, chosen.by);
  const { names, cells, most } = found;
  if (!names.length) return false;
  $('key').textContent = `Each square compares two ${chosen.by}: the stronger its colour, the more lines they repeat. On the diagonal, ${{ files: 'a file', folders: 'a folder', projects: 'a project' }[chosen.by]} repeats itself. Choose a square to list the copies.${limited(found)}`
    + (cells.some((c) => c.missed) ? ' A dashed square has a copy that your change may have missed.' : '');
  const at = new Map(cells.map((c) => [`${c.a}\0${c.b}`, c]));
  const short = imara.short(names);
  const table = el('table', {}, el('tbody', {}, ...names.map((row, r) => {
    const head = el('th', { scope: 'row', data: { tip: row } }, el('div', {}, el('span', {}, ...breaking(short[r])), el('i', { textContent: r + 1 })));
    return el('tr', {}, head, ...names.slice(0, r + 1).map((column, c) => {
      const cell = at.get(`${column}\0${row}`) ?? at.get(`${row}\0${column}`);
      if (!cell) return el('td', { className: r === c ? 'same' : '' });
      const button = el('button', { textContent: cell.lines || '', className: cell.missed ? 'missed' : '', data: { tip: aboutPair(cell) }, onclick: () => openPair(cell) });
      button.setAttribute('aria-label', aboutPair(cell));
      button.setAttribute('aria-pressed', isChosen(cell));
      button.style.setProperty('--much', `${cell.lines ? Math.round(12 + 43 * Math.sqrt(cell.lines / most)) : 0}%`);
      button.onmouseenter = button.onfocus = () => cross(r, c);
      button.onmouseleave = button.onblur = () => cross();
      return el('td', {}, button);
    }));
  })), el('tfoot', {}, el('tr', {}, el('th'), ...names.map((n, i) => el('td', { textContent: i + 1, data: { tip: n } })))));
  const cross = (r, c) => [...table.tBodies[0].rows].forEach((line, i) => line.cells[0].classList.toggle('lit', i === r || i === c));
  $('grid').replaceChildren(table);
  return true;
}

const PAIRS = 10;
let web; // what the map shows, for pointing at a part of it
/** The places down both sides with lines between those that repeat each other, and the same pairs as a list, most lines first. */
function drawWeb() {
  const found = imara.buildGrid(seen.copies, seen.missed, chosen.by);
  const { names, nodes, cells, most } = found;
  if (!names.length) return false;
  const one = { files: 'file', folders: 'folder', projects: 'project' }[chosen.by];
  $('key').textContent = `A line joins two ${chosen.by} that repeat each other: the thicker, the more lines. A ring is a ${one} that repeats itself. The colour of a dot is its language.${cells.some((c) => c.missed) ? ' A moving dashed line leads to a copy that your change may have missed.' : ''}${limited(found)}`;
  const short = imara.short(names);
  const box = $('nodes');
  const drawing = svg('svg', { 'aria-hidden': 'true' });
  const labels = names.map((name, i) => {
    const n = nodes[i];
    const label = el('button', { className: 'node', data: { name, tip: `${name}\n${[n.lines && count(n.lines, 'repeated line'), n.missed && `${count(n.missed, 'missed copy', 'missed copies')}`, n.languages.join(', ')].filter(Boolean).join(' · ')}\nChoose it to see only this ${one}.` }, onclick: () => choose({ text: chosen.text === name ? '' : name }) }, ...breaking(short[i]));
    label.onmouseenter = label.onfocus = () => light((c) => c.a === name || c.b === name);
    label.onmouseleave = label.onblur = () => light();
    return label;
  });
  box.replaceChildren(drawing, ...labels);

  // Down the right side and up the left one, as around a circle. In a narrow view all on one side.
  const width = box.clientWidth || 600;
  const sides = width < 430 || names.length < 5 ? 1 : 2;
  const half = sides === 2 ? Math.ceil(names.length / 2) : names.length;
  // As wide as the names leave room for, but at least a third for the lines.
  const most2 = sides === 2 ? width / 2 : width;
  for (const l of labels) l.style.maxWidth = `${most2 * 0.66 - 14}px`;
  const reach = Math.max(most2 * 0.34, Math.min(most2 - Math.max(...labels.map((l) => l.offsetWidth)) - 16, sides === 2 ? 300 : 220));
  const tall = labels.map((l) => l.offsetHeight);
  const needed = (side) => side.reduce((sum, h) => sum + h, 0);
  // Few places get more air, so that the map is about as high as the list beside it.
  const gap = Math.max(6, Math.min(34, (520 - Math.max(needed(tall.slice(0, half)), needed(tall.slice(half)))) / half));
  const heights = [tall.slice(0, half), tall.slice(half)].map((side) => needed(side) + side.length * gap);
  const height = Math.max(...heights, 60) + 10;
  box.style.height = `${height}px`;
  drawing.setAttribute('viewBox', `0 0 ${width} ${height}`);
  const middle = sides === 2 ? width / 2 : 0;
  const at = [];
  let y = (height - heights[0]) / 2;
  labels.forEach((label, i) => {
    const right = i < half;
    if (i === half) y = (height + heights[1]) / 2;
    if (!right) y -= tall[i] + gap;
    const centre = y + (gap + tall[i]) / 2;
    // The sides bulge, so that lines between neighbours stay apart.
    const bulge = Math.sqrt(Math.max(0, 1 - ((centre - height / 2) / (height / 2)) ** 2));
    const x = sides === 2 ? middle + (right ? 1 : -1) * reach * (0.7 + 0.3 * bulge) : reach;
    at.push([x, centre]);
    label.classList.add(right ? 'right' : 'left');
    label.style.top = `${y + gap / 2}px`;
    if (right) label.style.left = `${x + 12}px`;
    else label.style.right = `${width - x + 12}px`;
    if (right) y += tall[i] + gap;
  });
  const index = new Map(names.map((n, i) => [n, i]));
  const paths = cells.filter((c) => c.a !== c.b).flatMap((c, i) => {
    const [[x1, y1], [x2, y2]] = [at[index.get(c.a)], at[index.get(c.b)]];
    const pull = sides === 1 ? reach - Math.min(reach - 6, 26 + Math.abs(y1 - y2) * 0.5) : Math.sign(x1 - middle) === Math.sign(x2 - middle) ? x1 - (x1 - middle) * Math.min(1.6, 0.5 + Math.abs(y1 - y2) / 150) : middle;
    const line = `M${x1} ${y1}C${pull} ${y1} ${pull} ${y2} ${x2} ${y2}`;
    const make = (missed) => {
      const path = svg('path', { d: line, pathLength: missed ? '' : 1, 'stroke-width': missed ? 2.5 : 1.5 + 8 * Math.sqrt(c.lines / most) });
      if (missed) path.removeAttribute('pathLength');
      path.classList.add(missed ? 'missed' : 'draw');
      path.style.animationDelay = missed ? '' : `${Math.min(i * 25, 500)}ms`;
      path.cell = c;
      return path;
    };
    return [c.lines && make(false), c.missed && make(true)].filter(Boolean);
  });
  drawing.append(...paths);
  const own = new Map(cells.filter((c) => c.a === c.b).map((c) => [c.a, c]));
  names.forEach((name, i) => {
    const [cx, cy] = at[i];
    const dot = svg('circle', { cx, cy, r: 5 });
    dot.style.setProperty('--tone', `var(--${imara.LANGUAGES[nodes[i].language]?.tone ?? 'soft'})`);
    drawing.append(dot);
    if (own.get(name)?.lines) drawing.append(svg('circle', { class: 'self', cx, cy, r: 9 }));
    if (own.get(name)?.missed) drawing.append(svg('circle', { class: 'old', cx, cy, r: 11 }));
  });

  const ranked = [...cells].sort((a, b) => !!b.missed - !!a.missed || b.lines - a.lines);
  const shown = chosen.everyPair ? ranked : ranked.slice(0, PAIRS);
  const rows = shown.map((c) => {
    const [a, b] = [short[index.get(c.a)], short[index.get(c.b)]];
    const what = [c.missed && count(c.missed, 'missed copy', 'missed copies'), c.lines && `${count(c.groups.length, 'function')}, ${count(c.lines, 'repeated line')}`].filter(Boolean).join(' · ');
    const row = el('button', { className: c.missed ? 'missed' : '', data: { tip: `${aboutPair(c)}\nChoose it to list the copies.` }, onclick: () => openPair(c) },
      ...(c.a === c.b ? [el('i', { className: 'first', textContent: 'within' }), el('b', {}, ...breaking(a))] : [el('b', {}, ...breaking(a)), el('i', { textContent: '⇄' }), el('b', {}, ...breaking(b))]), el('span', { textContent: what }), el('u'));
    row.style.setProperty('--much', `${(c.lines / most) * 100}%`);
    row.onmouseenter = row.onfocus = () => light((o) => o === c);
    row.onmouseleave = row.onblur = () => light();
    row.cell = c;
    return row;
  });
  $('pairs').replaceChildren(...rows.map((r) => el('li', {}, r)), ...(ranked.length > PAIRS ? [el('li', {}, el('button', { className: 'quiet', textContent: chosen.everyPair ? `Show only the first ${PAIRS}` : `Show all ${ranked.length} pairs`, onclick: () => choose({ everyPair: !chosen.everyPair }) }))] : []));
  web = { paths, labels, rows, at };
  return true;
}

/** Lights up the pairs that fit, with their two ends, and dims the others. */
function light(fits) {
  $('nodes').classList.toggle('picking', !!fits);
  const lit = new Set();
  for (const p of web.paths) {
    const on = !!fits && fits(p.cell);
    p.classList.toggle('lit', on);
  }
  if (fits) for (const p of [...web.paths, ...web.rows]) if (fits(p.cell)) lit.add(p.cell.a).add(p.cell.b);
  for (const l of web.labels) l.classList.toggle('lit', lit.has(l.dataset.name));
  for (const r of web.rows) r.classList.toggle('lit', !!fits && fits(r.cell));
}

let map;
function drawMap() {
  const box = $('map');
  $('grid').replaceChildren();
  $('web').hidden = true;
  const focused = document.activeElement?.dataset?.id;
  box.className = '';
  $('all').hidden = true;
  $('key').textContent = '';
  const say = (text) => box.replaceChildren(el('p', { className: 'soft', textContent: text }));
  if (!seen.copies) {
    const { state: how } = state.status.copies;
    return say(how === 'none' ? 'No git repository was found here. Imara reads the files that git tracks.' : how === 'waiting' ? 'Not read yet. Choose Scan now.' : how === 'done' ? 'Nothing could be read. The list at the top says why.' : 'Reading the code…');
  }
  const only = chosen.view === 'missed';
  if (!only && chosen.shape === 'map') $('web').hidden = false; // before drawing, which measures it
  if (!only && chosen.shape !== 'functions' && (chosen.shape === 'grid' ? drawGrid() : drawWeb())) {
    box.replaceChildren();
    return;
  }
  $('web').hidden = true;
  map = imara.buildMap(only ? [] : seen.copies, seen.missed, chosen.everyGroup ? Infinity : 40);
  if (!map.rows.length) return say(only ? 'No change of yours seems to have missed a copy.' : filtered() || chosen.together ? 'No copies match the filter.' : 'No function of this size exists more than once. Imara leaves out tests and generated files.');
  $('key').textContent = 'An arch joins copies of the same function. The thicker it is, the more commits had to edit more than one of them.'
    + (map.links.some((l) => l.missed) ? ' A moving dashed arch runs from a change you have not committed to a copy that still has the old code.' : '');

  const nodes = [], centre = [];
  let file;
  map.rows.forEach((row, i) => {
    if (row.file !== file) {
      file = row.file;
      const cut = file.lastIndexOf('/') + 1;
      const head = el('div', { className: 'file', data: { file } }, el('span', {}, el('span', { className: 'folder' }, ...breaking(file.slice(0, cut))), ...breaking(file.slice(cut))));
      nodes.push(head);
    }
    const button = el('button', { className: 'row', data: { id: row.id, index: i, tip: about(row) || (row.mark === 'changed' ? 'You changed this one.' : 'This one still has the old code.') } },
      el('span', { className: 'name' }, ...breaking(row.name)),
      row.mark && el('span', { className: `mark ${row.mark}`, textContent: row.mark === 'changed' ? 'changed' : 'old code' }),
      el('span', { className: 'line', textContent: row.line }));
    button.setAttribute('aria-label', `${row.name}, line ${row.line} of ${file}${row.mark ? `, ${row.mark === 'changed' ? 'changed' : 'still has the old code'}` : ''}. ${about(row)}`);
    button.onclick = () => open(row);
    button.onmouseenter = button.onfocus = () => pick(row);
    button.onmouseleave = button.onblur = () => pick(null);
    nodes.push(button);
  });

  const drawing = svg('svg', { 'aria-hidden': 'true' });
  box.style.removeProperty('--wide');
  box.replaceChildren(...nodes, drawing);
  // The arches start where the longest name ends.
  box.style.setProperty('--wide', `${Math.min(box.clientWidth * 0.62, Math.max(...nodes.map((n) => n.offsetWidth)) + 24)}px`);
  for (const n of nodes) if (n.dataset.index) centre.push(n.offsetTop + n.offsetHeight / 2);
  const width = drawing.clientWidth || 200;
  const longest = Math.max(26, ...map.links.map((l) => Math.abs(centre[l.from] - centre[l.to])));
  for (const link of map.links) {
    const a = centre[link.from], b = centre[link.to];
    // Longer reaches stand further out, so that arches of different spans stay apart.
    const out = 16 + (width - 34) * Math.sqrt(Math.abs(b - a) / longest);
    const path = svg('path', { d: `M4 ${a}C${out * 1.33} ${a} ${out * 1.33} ${b} 4 ${b}`, 'stroke-width': link.missed ? 2.5 : 1.5 + Math.min(link.repeated, 9) * 0.5 });
    if (link.missed) path.classList.add('missed');
    path.dataset.groups = link.missed ? `m${link.from} m${link.to}` : `g${link.group}`;
    drawing.append(path);
  }
  for (const c of centre) drawing.append(svg('circle', { class: 'end', cx: 4, cy: c, r: 3.5 }));

  if (map.total > 40) {
    $('all').hidden = false;
    $('all').textContent = chosen.everyGroup ? 'Show only the first 40' : `Show all ${map.total} (now ${map.shown})`;
  }
  drawActive();
  if (focused) [...box.querySelectorAll('.row')].find((r) => r.dataset.id === focused)?.focus();
}

function about(row) {
  return row.groups.map((g) => map.groups[g]).map((g) => `${count(g.functions.length, 'copy', 'copies')}, ${imara.alike(g)}, ${count(g.extraLines, 'extra line')}, ${g.repeated ? `${count(g.repeated, 'commit')} edited more than one` : 'never edited together'}.`).join(' ');
}

function pick(row) {
  const box = $('map');
  box.classList.toggle('picking', !!row);
  const index = row && map.rows.indexOf(row);
  const names = new Set(row ? [...row.groups.map((g) => `g${g}`), `m${index}`] : []);
  for (const p of box.querySelectorAll('path')) p.classList.toggle('lit', p.dataset.groups.split(' ').some((g) => names.has(g)));
  for (const r of box.querySelectorAll('.row')) r.classList.toggle('lit', !!row && map.rows[r.dataset.index].groups.some((g) => row.groups.includes(g)));
}

function drawActive() {
  for (const f of document.querySelectorAll('.file')) f.classList.toggle('active', f.dataset.file === state.active);
  for (const n of document.querySelectorAll('.node')) n.classList.toggle('active', holds(n.dataset.name, state.active));
}
const holds = (place, file) => !!file && (place === file || file.startsWith(`${place}/`));

/** Shows where a file that was just saved is. */
function pulse(file) {
  if (file && !$('web').hidden && !calm.matches) {
    web.labels.forEach((l, i) => {
      if (!holds(l.dataset.name, file)) return;
      const [cx, cy] = web.at[i];
      const ripple = svg('circle', { class: 'ripple', cx, cy, r: 5 });
      ripple.onanimationend = () => ripple.remove();
      $('nodes').firstChild.append(ripple);
    });
  }
  const head = [...document.querySelectorAll('.file')].find((f) => f.dataset.file === file);
  if (!head) return;
  head.classList.remove('pulse');
  void head.offsetWidth; // starts the animation again
  head.classList.add('pulse');
}

/** Which one changed and which did not, by name, or by where they are when both have the same name. */
function sentence({ changed, missed }) {
  if (changed.name !== missed.name) return `${changed.name} was changed. ${missed.name} still has the old code.`;
  const [a, b] = changed.file === missed.file ? [`on line ${changed.line}`, `on line ${missed.line}`] : imara.apart([changed.file, missed.file]).map(([, part]) => `in ${part}`);
  return `${changed.name} was changed ${a}. The copy ${b} still has the old code.`;
}

let known; // the missed copies that were there before, so that a new one stands out
function drawMissed() {
  const pairs = seen.missed ?? [];
  const key = (m) => `${m.changed.file}\0${m.changed.name}\0${m.missed.file}\0${m.missed.name}`;
  $('missed').replaceChildren(...(pairs.length ? pairs.map((m) => el('div', { className: `group${known && !known.has(key(m)) ? ' fresh' : ''}` },
    el('p', { textContent: sentence(m) }),
    ...lines([m.changed, m.missed]),
    ...m.edits.slice(0, 2).flatMap((e) => [e.old && el('code', { textContent: `− ${e.old}` }), e.new && el('code', { textContent: `+ ${e.new}` })])))
    : [el('p', { className: 'soft', textContent: 'None now. After you repair one copy and save, the others are listed here.' })]));
  if (state.missed) known = new Set(state.missed.map(key));
}

function drawGroups() {
  const groups = seen.copies ? (chosen.pair ? imara.between(seen.copies, chosen.pair) : seen.copies) : [];
  const shown = chosen.everyGroup ? groups : groups.slice(0, 40);
  $('more').hidden = groups.length <= 40;
  $('more').textContent = chosen.everyGroup ? 'Show only the first 40' : `Show all ${groups.length.toLocaleString()} groups`;
  if (!shown.length) return $('groups').replaceChildren(el('p', { className: 'soft', textContent: chosen.pair ? 'These hold no copies now.' : 'None.' }));
  $('groups').replaceChildren(...shown.map((g) => el('div', { className: 'group' },
    el('p', { textContent: `${count(g.functions.length, 'copy', 'copies')}, ${imara.alike(g)} ${imara.spread(g.functions)}, ${count(g.extraLines, 'extra line')}, ${g.repeated ? `${count(g.repeated, 'commit')} edited more than one` : 'never edited together'}` }),
    ...lines(g.functions),
    g.advice && el('p', { className: 'advice', textContent: g.advice }))));
}

function drawHang() {
  const box = $('hang');
  if (!seen.sites) {
    const text = { waiting: 'Not checked yet. Choose Scan now.', none: 'No C# solution or project was found. This check reads only C#.', off: 'Turned off in the settings (imara.hangChecks).', done: 'Nothing could be checked. The list at the top says why.' }[state.status.hang.state];
    box.replaceChildren(el('p', { className: 'soft', textContent: text ?? 'Loading the solution…' }));
    return;
  }
  const wide = chosen.view === 'hangs';
  const of = (verdict) => seen.sites.filter((s) => s.verdict === verdict);
  const site = (s) => {
    const why = s.verdict === 'Unsafe' ? s.problems.join(' ') : s.reason;
    return el('button', { className: `site ${s.verdict}`, onclick: () => open(s) },
      el('b', { data: { sign: SIGN[s.verdict] } }, ...breaking(s.method)), why ? el('span', { textContent: why }) : null, el('span', {}, ...breaking(place(s)), ` · ${JOBS[s.job] ?? s.job}`), s.advice && el('span', { className: 'advice', textContent: s.advice }));
  };
  const labels = { Unsafe: 'can hang', NotJudged: 'not judged', Safe: 'safe' };
  const titles = { Unsafe: 'Can hang', NotJudged: 'Not judged', Safe: 'Safe' };
  const folded = (v) => (of(v).length ? el('details', { data: { v }, open: !!box.querySelector(`details[data-v=${v}][open]`) }, el('summary', { textContent: `${titles[v]} (${of(v).length})` }), el('div', { className: 'cards' }, ...of(v).map(site))) : null);
  if (!seen.sites.length) {
    box.replaceChildren(el('p', { className: 'soft', textContent: state.sites.length ? `No method matches the filter.${chosen.languages.length && !chosen.languages.includes('C#') ? ' This check reads only C#.' : ''}` : 'No method here runs a program and captures its output, or downloads something as a stream.' }));
    return;
  }
  const strip = el('div', { className: 'strip' }), legend = el('div', { className: 'legend' });
  strip.setAttribute('aria-hidden', 'true');
  for (const v of Object.keys(labels)) {
    if (of(v).length) {
      const bar = el('i', { className: v, data: { tip: `${of(v).length} ${labels[v]}` } });
      bar.style.flex = of(v).length;
      strip.append(bar);
    }
    legend.append(el('span', { className: v, textContent: `${of(v).length} ${labels[v]}`, data: { sign: SIGN[v] } }));
  }
  box.replaceChildren(...[strip, legend, el('div', { className: 'cards' }, ...of('Unsafe').map(site), ...(wide ? [...of('NotJudged'), ...of('Safe')].map(site) : [])), ...(wide ? [] : [folded('NotJudged'), folded('Safe')]),
    el('p', { className: 'soft', textContent: 'Test projects are left out. "Safe" is right most of the time, not always.' })].filter(Boolean));
}

function drawLog() {
  $('log').replaceChildren(...(state.log.length
    ? state.log.map((e) => el('li', {}, el('time', { textContent: clock(e.time).slice(0, 5) }), e.file ? el('button', { textContent: e.text, onclick: () => open(e) }) : el('span', { textContent: e.text })))
    : [el('li', { className: 'soft', style: 'display:block', textContent: 'Nothing has changed yet. Save a file and this fills in.' })]));
}

/** Draws all that depends on the filters. */
function draw() {
  drawFilters();
  const hangs = chosen.view === 'hangs' ? { verdicts: chosen.verdicts, jobs: chosen.jobs } : {};
  seen = imara.filter(state, { ...where(), together: chosen.view === 'copies' && chosen.together, ...hangs });
  drawNumbers();
  drawMissed();
  drawGroups();
  drawHang();
  drawMap();
}

function choose(what) {
  Object.assign(chosen, what);
  vscode.setState(chosen);
  if (state) draw();
}

addEventListener('message', ({ data }) => {
  if (data.type === 'state') {
    const before = state;
    state = data;
    drawHeader();
    drawFlow();
    drawRead();
    drawLog();
    // Redraw only after a new result, so that a scan does not disturb what someone is pointing at.
    const results = (s) => JSON.stringify([s.copies, s.missed, s.sites, s.history, s.languages, s.projects.map((p) => p.name), ...(s.copies && s.sites ? [] : [s.status.copies.state, s.status.hang.state])]);
    if (!before || results(before) !== results(state)) timed(draw);
    if (!before) pulse(state.touched);
  } else if (data.type === 'choose') {
    choose({ place: '', text: '', pair: null, verdicts: [], jobs: [], languages: [], together: false, ...data.what });
  } else if (state && data.type === 'progress') {
    state.steps = data.steps;
    drawFlow();
  } else if (state && data.type === 'touched') {
    state.touched = data.file;
    $('status').textContent = `${data.file.split('/').at(-1)} changed`;
    pulse(data.file);
  } else if (state && data.type === 'active') {
    state.active = data.file;
    drawActive();
  }
});
// The seconds of a run.
setInterval(() => state && Object.values(state.status).some((s) => s.state === 'running') && drawHeader(), 1000);
let drawnAt = innerWidth;
addEventListener('resize', () => {
  if (state && innerWidth !== drawnAt) drawMap();
  drawnAt = innerWidth;
});
$('scan').onclick = () => vscode.postMessage({ type: 'scan' });
$('update').onclick = () => vscode.postMessage({ type: 'update' });
$('more').onclick = () => choose({ everyGroup: !chosen.everyGroup });
$('all').onclick = () => choose({ everyGroup: !chosen.everyGroup });
$('pair').onclick = () => choose({ pair: null });
for (const b of document.querySelectorAll('[data-shape]')) b.onclick = () => choose({ shape: b.dataset.shape });
for (const b of document.querySelectorAll('[data-by]')) b.onclick = () => choose({ by: b.dataset.by, pair: null });
$('place').onchange = () => choose({ place: $('place').value });
$('text').oninput = () => choose({ text: $('text').value });
const toggled = (list, value) => (list.includes(value) ? list.filter((v) => v !== value) : [...list, value]);
for (const b of document.querySelectorAll('[data-view]')) b.onclick = () => choose({ view: b.dataset.view });
for (const b of document.querySelectorAll('[data-verdict]')) b.onclick = () => choose({ verdicts: toggled(chosen.verdicts, b.dataset.verdict) });
for (const b of document.querySelectorAll('[data-job]')) b.onclick = () => choose({ jobs: toggled(chosen.jobs, b.dataset.job) });
document.querySelector('[data-together]').onclick = () => choose({ together: !chosen.together });
for (const p of document.querySelectorAll('[data-about]')) p.textContent = imara.KINDS[p.dataset.about].about;
for (const s of document.querySelectorAll('[data-languages]')) s.textContent = imara.KINDS[s.dataset.languages].languages;
for (const b of document.querySelectorAll('[data-view]')) if (imara.KINDS[b.dataset.view]) b.dataset.tip = `${imara.KINDS[b.dataset.view].about}\nIn ${imara.KINDS[b.dataset.view].languages}.`;
vscode.postMessage({ type: 'ready' });
