'use strict';
// Every text from the project is set with textContent, never as HTML.
const vscode = acquireVsCodeApi();
addEventListener('error', (e) => vscode.postMessage({ type: 'error', text: `${e.message} (${e.filename}:${e.lineno})` }));
const $ = (id) => document.getElementById(id);
const ROW = 26;
const SIGN = { Unsafe: '✕', Safe: '✓', NotJudged: '?' };
const JOBS = { Program: 'program', Download: 'download' };
let state; // everything found
let seen; // what is left of it after the filters
const chosen = { view: 'all', place: '', text: '', verdicts: [], jobs: [], together: false, everyGroup: false, by: 'files', pair: null, ...vscode.getState() };

function el(tag, props = {}, ...children) {
  const { data, ...rest } = props;
  const node = Object.assign(document.createElement(tag), rest);
  Object.assign(node.dataset, data);
  node.append(...children.filter((c) => c !== null && c !== undefined && c !== false));
  return node;
}
function svg(tag, attributes, ...children) {
  const node = document.createElementNS('http://www.w3.org/2000/svg', tag);
  for (const [k, v] of Object.entries(attributes)) node.setAttribute(k, v);
  node.append(...children);
  return node;
}
const count = (n = 0, one, many = `${one}s`) => `${n.toLocaleString()} ${n === 1 ? one : many}`;
const clock = (time) => new Date(time).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit', second: '2-digit' });
const open = (f) => vscode.postMessage({ type: 'open', file: f.file, line: f.line });
const filtered = () => !!(chosen.place || chosen.text.trim());

function drawHeader() {
  const { copies, hang } = state.status;
  $('name').textContent = state.name;
  const seconds = (s) => `${(s.took / 1000).toFixed(1)} s`;
  $('status').textContent = [
    copies.state === 'running' ? `Reading ${copies.what}…` : hang.state === 'running' ? `Checking for hangs: ${hang.what}…` : state.live ? 'Watching for changes' : 'Not watching (imara.live is off)',
    copies.took && `copies read at ${clock(copies.time)} in ${seconds(copies)}`,
    hang.took && `hangs checked at ${clock(hang.time)} in ${seconds(hang)}`,
  ].filter(Boolean).join(' · ');
}

/** What was read and what was not, so that a missing project is never taken for a clean one. */
function drawRead() {
  const old = (p) => (p.old ? ' Results from before are still shown.' : '');
  const projects = state.projects.map((p) => [p.name, {
    waiting: 'not read yet', done: `${count(p.files, 'file')}, ${count(p.functions, 'function')} read for copies`, 'no-code': 'no C#, TypeScript, JavaScript or Python file that git tracks',
    'no-git': 'not a git repository, so not read for copies', failed: `could not be read for copies: ${p.error}${old(p)}`,
  }[p.state], p.state === 'failed' || p.state === 'no-git']);
  const targets = state.targets.map((t) => [t.name, {
    waiting: 'not checked for hangs yet', done: `${count(t.methods, 'method')} looked at for hangs${t.notChecked?.length ? `. Not checked, because references did not load (restore the packages first): ${t.notChecked.join(', ')}` : ''}`,
    failed: `could not be checked for hangs: ${t.error}${old(t)}`, skipped: 'not checked: Imara stops at 12 solutions. Choose one with the setting imara.solution',
  }[t.state], t.state === 'failed' || t.state === 'skipped' || !!t.notChecked?.length]);
  const all = [...projects, ...targets];
  const bad = all.filter(([, , wrong]) => wrong).length;
  const summary = $('read').firstElementChild;
  summary.textContent = `${count(state.projects.length, 'project')} and ${count(state.targets.length, 'C# solution')} found${bad ? `, ${bad} not fully read` : ''}`;
  summary.className = bad ? 'bad' : '';
  $('read').lastElementChild.replaceChildren(...all.map(([name, text, wrong]) => el('li', { className: wrong ? 'bad' : '' }, `${name} `, el('span', { textContent: text ?? '' }))));
}

function drawFilters() {
  for (const b of document.querySelectorAll('[data-view]')) b.setAttribute('aria-pressed', b.dataset.view === chosen.view);
  for (const b of document.querySelectorAll('[data-verdict]')) b.setAttribute('aria-pressed', chosen.verdicts.includes(b.dataset.verdict));
  for (const b of document.querySelectorAll('[data-job]')) b.setAttribute('aria-pressed', chosen.jobs.includes(b.dataset.job));
  document.querySelector('[data-together]').setAttribute('aria-pressed', chosen.together);
  const places = imara.places(state);
  if (chosen.place && !places.includes(chosen.place) && state.copies) chosen.place = '';
  $('place-label').hidden = !places.length;
  $('place-label').firstChild.data = state.projects.length > 1 ? 'Project ' : 'Folder ';
  $('place').replaceChildren(el('option', { value: '', textContent: 'All' }), ...places.map((p) => el('option', { value: p, textContent: p })));
  $('place').value = chosen.place;
  if (document.activeElement !== $('text')) $('text').value = chosen.text;

  if (chosen.by === 'projects' && state.projects.length < 2) chosen.by = 'files';
  for (const b of document.querySelectorAll('[data-by]')) {
    b.setAttribute('aria-pressed', b.dataset.by === chosen.by);
    b.hidden = b.dataset.by === 'projects' && state.projects.length < 2;
  }
  $('levels').hidden = chosen.view === 'missed';
  $('pair').hidden = !chosen.pair;
  $('pair').setAttribute('aria-pressed', 'true');
  if (chosen.pair) $('pair').textContent = `${chosen.pair.a === chosen.pair.b ? `Within ${chosen.pair.a}` : `${chosen.pair.a} and ${chosen.pair.b}`}  ×`;

  const { view } = chosen;
  $('main').className = view === 'hangs' ? 'wide' : '';
  $('copies').hidden = view === 'hangs';
  $('missed-part').hidden = view !== 'missed';
  $('groups-part').hidden = view !== 'copies';
  $('hang-part').hidden = view !== 'all' && view !== 'hangs';
  $('hang-chips').hidden = view !== 'hangs';
  $('log-part').hidden = view !== 'all';
}

function sparkline(history) {
  if (history.length < 2) return null;
  const values = history.map((h) => h.extraLines);
  const low = Math.min(...values), span = Math.max(...values) - low || 1;
  const points = values.map((v, i) => [(i / (values.length - 1)) * 66 + 2, 21 - ((v - low) / span) * 18]);
  const drawing = svg('svg', { class: 'spark', viewBox: '0 0 70 24', role: 'img', 'aria-label': `Extra lines went from ${values[0]} to ${values.at(-1)} in this window` });
  drawing.append(svg('title', {}, `From ${values[0]} to ${values.at(-1)} since ${clock(history[0].time)}`),
    svg('path', { d: `M${points.map((p) => p.map((v) => v.toFixed(1)).join(' ')).join('L')}` }), svg('circle', { cx: points.at(-1)[0], cy: points.at(-1)[1], r: 3.5 }));
  return drawing;
}

function drawNumbers() {
  const n = imara.numbers(imara.filter(state, { place: chosen.place, text: chosen.text }));
  const show = (value, label, tone, extra) => {
    const box = el('div', { className: tone && value ? 'alert' : '' }, el('dt', { textContent: label }), el('dd', {}, value === null ? '–' : value.toLocaleString(), extra));
    if (tone) box.style.setProperty('--tone', `var(--${tone})`);
    return box;
  };
  $('numbers').replaceChildren(
    show(n.missed, 'copies your change may have missed', 'missed'),
    show(n.unsafe, 'C# methods can hang', 'bad'),
    show(n.repeated, n.repeated === 1 ? 'group of copies' : 'groups of copies'),
    show(n.extraLines, 'extra lines', null, filtered() ? null : sparkline(state.history)));
}

/** Files, folders or projects against each other. */
function drawGrid() {
  const { names, cells, most, total } = imara.buildGrid(seen.copies, seen.missed, chosen.by);
  const box = $('grid');
  if (!names.length) return false;
  $('key').textContent = `Each square compares two ${chosen.by}: the stronger its colour, the more lines they repeat. On the diagonal, ${{ files: 'a file', folders: 'a folder', projects: 'a project' }[chosen.by]} repeats itself. Choose a square to list the copies.`
    + (total > names.length ? ` These are the ${names.length} that repeat most, of ${total}.` : '')
    + (cells.some((c) => c.missed) ? ' A dashed square has a copy that your change may have missed.' : '');
  const at = new Map(cells.map((c) => [`${c.a}\0${c.b}`, c]));
  const table = el('table', {}, el('tbody', {}, ...names.map((row, r) => {
    const cut = row.lastIndexOf('/') + 1;
    const head = el('th', { scope: 'row', title: row }, el('div', {}, el('span', { className: 'folder' }, el('bdi', { textContent: row.slice(0, cut) })), el('span', { textContent: row.slice(cut) }), el('i', { textContent: r + 1 })));
    return el('tr', {}, head, ...names.slice(0, r + 1).map((column, c) => {
      const found = at.get(`${column}\0${row}`) ?? at.get(`${row}\0${column}`);
      if (!found) return el('td', { className: r === c ? 'same' : '' });
      const text = `${r === c ? `Within ${row}` : `${column} and ${row}`}: ${count(found.groups, 'group')} of copies, ${count(found.lines, 'repeated line')}${found.missed ? `, ${count(found.missed, 'copy', 'copies')} your change may have missed` : ''}`;
      const button = el('button', { textContent: found.lines || '', title: text, className: found.missed ? 'missed' : '', onclick: () => choose({ view: found.lines ? 'copies' : 'missed', pair: found.lines ? { a: found.a, b: found.b, by: chosen.by } : null }) });
      button.setAttribute('aria-label', text);
      button.setAttribute('aria-pressed', !!chosen.pair && chosen.pair.a === found.a && chosen.pair.b === found.b && chosen.pair.by === chosen.by);
      button.style.setProperty('--much', `${found.lines ? Math.round(12 + 43 * Math.sqrt(found.lines / most)) : 0}%`);
      button.onmouseenter = button.onfocus = () => cross(r, c);
      button.onmouseleave = button.onblur = () => cross();
      return el('td', {}, button);
    }));
  })), el('tfoot', {}, el('tr', {}, el('th'), ...names.map((n, i) => el('td', { textContent: i + 1, title: n })))));
  const cross = (r, c) => [...table.tBodies[0].rows].forEach((line, i) => line.cells[0].classList.toggle('lit', i === r || i === c));
  box.replaceChildren(table);
  return true;
}

let map;
function drawMap() {
  const box = $('map');
  $('grid').replaceChildren();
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
  if (!only && chosen.by !== 'functions' && drawGrid()) {
    box.replaceChildren();
    return;
  }
  map = imara.buildMap(only ? [] : seen.copies, seen.missed, chosen.everyGroup ? Infinity : 40);
  if (!map.rows.length) return say(only ? 'No change of yours seems to have missed a copy.' : filtered() || chosen.together ? 'No copies match the filter.' : 'No function of this size exists more than once. Imara leaves out tests and generated files.');
  $('key').textContent = 'An arch joins copies of the same function. The thicker it is, the more commits had to edit more than one of them.'
    + (map.links.some((l) => l.missed) ? ' A moving dashed arch runs from a change you have not committed to a copy that still has the old code.' : '');

  const nodes = [], centre = [];
  let file, y = 0;
  map.rows.forEach((row, i) => {
    if (row.file !== file) {
      file = row.file;
      const cut = file.lastIndexOf('/') + 1;
      const head = el('div', { className: 'file', title: file, data: { file } }, el('span', { className: 'folder', textContent: file.slice(0, cut) }), el('span', { textContent: file.slice(cut) }));
      nodes.push(head);
      y += ROW;
    }
    const button = el('button', { className: 'row', data: { id: row.id, index: i } },
      el('span', { className: 'name', textContent: row.name }),
      row.mark && el('span', { className: `mark ${row.mark}`, textContent: row.mark === 'changed' ? 'changed' : 'old code' }),
      el('span', { className: 'line', textContent: row.line }));
    button.setAttribute('aria-label', `${row.name}, line ${row.line} of ${file}${row.mark ? `, ${row.mark === 'changed' ? 'changed' : 'still has the old code'}` : ''}. ${about(row)}`);
    button.onclick = () => open(row);
    button.onmouseenter = button.onfocus = () => pick(row, centre[i]);
    button.onmouseleave = button.onblur = () => pick(null);
    nodes.push(button);
    centre.push(y + ROW / 2);
    y += ROW;
  });

  const drawing = svg('svg', { 'aria-hidden': 'true' });
  box.replaceChildren(...nodes, drawing);
  const width = drawing.clientWidth || 200;
  const longest = Math.max(ROW, ...map.links.map((l) => Math.abs(centre[l.from] - centre[l.to])));
  for (const link of map.links) {
    const a = centre[link.from], b = centre[link.to];
    // Longer reaches stand further out, so that arches of different spans stay apart.
    const out = 16 + (width - 34) * Math.sqrt(Math.abs(b - a) / longest);
    const path = svg('path', { d: `M4 ${a}C${out * 1.33} ${a} ${out * 1.33} ${b} 4 ${b}`, 'stroke-width': link.missed ? 2.5 : 1.5 + Math.min(link.repeated, 9) * 0.5 });
    if (link.missed) path.classList.add('missed');
    path.dataset.groups = link.missed ? `m${link.from} m${link.to}` : `g${link.group}`;
    drawing.append(path);
  }
  for (const c of centre) drawing.append(svg('circle', { class: 'dot', cx: 4, cy: c, r: 3.5 }));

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

function pick(row, y) {
  const box = $('map');
  $('tip')?.remove();
  box.classList.toggle('picking', !!row);
  const index = row && map.rows.indexOf(row);
  const names = new Set(row ? [...row.groups.map((g) => `g${g}`), `m${index}`] : []);
  for (const p of box.querySelectorAll('path')) p.classList.toggle('lit', p.dataset.groups.split(' ').some((g) => names.has(g)));
  for (const r of box.querySelectorAll('.row')) r.classList.toggle('lit', !!row && map.rows[r.dataset.index].groups.some((g) => row.groups.includes(g)));
  if (row?.groups.length) {
    const tip = el('div', { id: 'tip', textContent: about(row) });
    box.append(tip);
    tip.style.top = `${Math.max(0, Math.min(y - tip.offsetHeight / 2, box.offsetHeight - tip.offsetHeight))}px`;
  }
}

function drawActive() {
  for (const f of document.querySelectorAll('.file')) f.classList.toggle('active', f.dataset.file === state.active);
}

function pulse(file) {
  const head = [...document.querySelectorAll('.file')].find((f) => f.dataset.file === file);
  if (!head) return;
  head.classList.remove('pulse');
  void head.offsetWidth; // starts the animation again
  head.classList.add('pulse');
}

const place = (f) => `${f.file}:${f.line}`;
const compare = (a, b) => el('button', { className: 'compare', textContent: 'Compare', title: `${a.name} and ${b.name} side by side`, onclick: () => vscode.postMessage({ type: 'compare', a, b }) });
const line = (f, other) => el('div', { className: 'fn' }, el('button', { onclick: () => open(f) }, `${f.name} `, el('span', { textContent: place(f) })), other && compare(other, f));

function drawMissed() {
  const pairs = seen.missed ?? [];
  $('missed').replaceChildren(...(pairs.length ? pairs.map((m) => el('div', { className: 'group' },
    el('p', {}, `${m.changed.name} was changed. ${m.missed.name} still has the old code.`),
    line(m.changed), line(m.missed, m.changed),
    ...m.edits.slice(0, 2).flatMap((e) => [e.old && el('code', { textContent: `− ${e.old}` }), e.new && el('code', { textContent: `+ ${e.new}` })])))
    : [el('p', { className: 'soft', textContent: 'None now. After you repair one copy and save, the others are listed here.' })]));
}

function drawGroups() {
  const groups = seen.copies ? (chosen.pair ? imara.between(seen.copies, chosen.pair) : seen.copies) : [];
  const shown = chosen.everyGroup ? groups : groups.slice(0, 40);
  if (!shown.length) return $('groups').replaceChildren(el('p', { className: 'soft', textContent: chosen.pair ? 'These hold no copies now.' : 'None.' }));
  $('groups').replaceChildren(...shown.map((g) => el('div', { className: 'group' },
    el('p', { textContent: `${count(g.functions.length, 'copy', 'copies')}, ${imara.alike(g)}, ${count(g.extraLines, 'extra line')}, ${g.repeated ? `${count(g.repeated, 'commit')} edited more than one` : 'never edited together'}` }),
    ...g.functions.map((f, i) => line(f, i > 0 && g.functions[0])),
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
      el('b', { textContent: s.method, data: { sign: SIGN[s.verdict] } }), why ? el('span', { textContent: why }) : null, el('span', { textContent: `${place(s)} · ${JOBS[s.job] ?? s.job}` }), s.advice && el('span', { className: 'advice', textContent: s.advice }));
  };
  const labels = { Unsafe: 'can hang', NotJudged: 'not judged', Safe: 'safe' };
  const titles = { Unsafe: 'Can hang', NotJudged: 'Not judged', Safe: 'Safe' };
  const folded = (v) => (of(v).length ? el('details', { data: { v }, open: !!box.querySelector(`details[data-v=${v}][open]`) }, el('summary', { textContent: `${titles[v]} (${of(v).length})` }), ...of(v).map(site)) : null);
  if (!seen.sites.length) {
    box.replaceChildren(el('p', { className: 'soft', textContent: state.sites.length ? 'No method matches the filter.' : 'No method here runs a program and captures its output, or downloads something as a stream.' }));
    return;
  }
  const strip = el('div', { className: 'strip' }), legend = el('div', { className: 'legend' });
  strip.setAttribute('aria-hidden', 'true');
  for (const v of Object.keys(labels)) {
    if (of(v).length) {
      const bar = el('i', { className: v, title: `${of(v).length} ${labels[v]}` });
      bar.style.flex = of(v).length;
      strip.append(bar);
    }
    legend.append(el('span', { className: v, textContent: `${of(v).length} ${labels[v]}`, data: { sign: SIGN[v] } }));
  }
  box.replaceChildren(...[strip, legend, ...of('Unsafe').map(site), ...(wide ? [...of('NotJudged'), ...of('Safe')].map(site) : [folded('NotJudged'), folded('Safe')]),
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
  seen = imara.filter(state, { place: chosen.place, text: chosen.text, together: chosen.view === 'copies' && chosen.together, ...hangs });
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
    drawRead();
    drawLog();
    // Redraw only after a new result, so that a scan does not disturb what someone is pointing at.
    const results = (s) => JSON.stringify([s.copies, s.missed, s.sites, s.history, s.projects.map((p) => p.name), ...(s.copies && s.sites ? [] : [s.status.copies.state, s.status.hang.state])]);
    if (!before || results(before) !== results(state)) draw();
    if (!before) pulse(state.touched);
  } else if (state && data.type === 'touched') {
    state.touched = data.file;
    pulse(data.file);
  } else if (state && data.type === 'active') {
    state.active = data.file;
    drawActive();
  }
});
let drawnAt = innerWidth;
addEventListener('resize', () => {
  if (state && innerWidth !== drawnAt) drawMap();
  drawnAt = innerWidth;
});
$('scan').onclick = () => vscode.postMessage({ type: 'scan' });
$('all').onclick = () => choose({ everyGroup: !chosen.everyGroup });
$('pair').onclick = () => choose({ pair: null });
for (const b of document.querySelectorAll('[data-by]')) b.onclick = () => choose({ by: b.dataset.by, pair: null });
$('place').onchange = () => choose({ place: $('place').value });
$('text').oninput = () => choose({ text: $('text').value });
const toggled = (list, value) => (list.includes(value) ? list.filter((v) => v !== value) : [...list, value]);
for (const b of document.querySelectorAll('[data-view]')) b.onclick = () => choose({ view: b.dataset.view });
for (const b of document.querySelectorAll('[data-verdict]')) b.onclick = () => choose({ verdicts: toggled(chosen.verdicts, b.dataset.verdict) });
for (const b of document.querySelectorAll('[data-job]')) b.onclick = () => choose({ jobs: toggled(chosen.jobs, b.dataset.job) });
document.querySelector('[data-together]').onclick = () => choose({ together: !chosen.together });
vscode.postMessage({ type: 'ready' });
