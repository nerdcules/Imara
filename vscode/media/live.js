'use strict';
// Every text from the project is set with textContent, never as HTML.
const vscode = acquireVsCodeApi();
const $ = (id) => document.getElementById(id);
const ROW = 26;
const SIGN = { Unsafe: '✕', Safe: '✓', NotJudged: '?' };
let state;

function el(tag, props = {}, ...children) {
  const { data, ...rest } = props;
  const node = Object.assign(document.createElement(tag), rest);
  Object.assign(node.dataset, data);
  node.append(...children.filter((c) => c !== null && c !== undefined));
  return node;
}
function svg(tag, attributes, ...children) {
  const node = document.createElementNS('http://www.w3.org/2000/svg', tag);
  for (const [k, v] of Object.entries(attributes)) node.setAttribute(k, v);
  node.append(...children);
  return node;
}
const count = (n, one, many = `${one}s`) => `${n.toLocaleString()} ${n === 1 ? one : many}`;
const clock = (time) => new Date(time).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit', second: '2-digit' });
const open = (file, line, hang) => vscode.postMessage({ type: 'open', file, line, hang });

function drawHeader() {
  const { copies, hang } = state.status;
  $('name').textContent = state.name;
  const seconds = (s) => `${(s.took / 1000).toFixed(1)} s`;
  $('status').textContent = [
    copies.state === 'running' ? 'Looking for copies…' : hang.state === 'running' ? 'Checking for hangs…' : state.live ? 'Watching for changes' : 'Not watching (imara.live is off)',
    copies.took && `copies read at ${clock(copies.time)} in ${seconds(copies)}`,
    hang.took && `hangs checked at ${clock(hang.time)} in ${seconds(hang)}`,
  ].filter(Boolean).join(' · ');
  const failed = [['Copies', copies], ['Hangs', hang]].filter(([, s]) => s.state === 'failed');
  $('error').hidden = !failed.length;
  $('error').textContent = failed.map(([what, s]) => `${what}: ${s.error}${what === 'Copies' ? state.map ? ' What you see below is from the scan before.' : '' : state.hang ? ' What you see below is from the check before.' : ''}`).join(' ');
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
  const n = state.numbers;
  const show = (value, label, tone, extra) => {
    const box = el('div', { className: tone && value ? 'alert' : '' }, el('dt', { textContent: label }), el('dd', {}, value === null ? '–' : value.toLocaleString(), extra));
    if (tone) box.style.setProperty('--tone', `var(--${tone})`);
    return box;
  };
  $('numbers').replaceChildren(
    show(n.missed, 'copies your change may have missed', 'missed'),
    show(n.unsafe, 'C# methods can hang', 'bad'),
    show(n.repeated, 'functions exist more than once'),
    show(n.extraLines, 'extra lines', null, sparkline(state.history)));
}

function drawMap() {
  const { map } = state;
  const box = $('map');
  const focused = document.activeElement?.dataset?.id;
  box.className = '';
  $('all').hidden = true;
  $('key').textContent = '';
  if (!map) {
    box.replaceChildren(el('p', { className: 'soft', textContent: { failed: 'No result yet.', waiting: 'Not read yet. Choose Scan now.', none: state.status.copies.text ?? 'This folder is not in a git repository, or git is not installed. Imara reads the files git tracks.' }[state.status.copies.state] ?? 'Reading the code…' }));
    return;
  }
  if (!map.rows.length) {
    box.replaceChildren(el('p', { className: 'soft', textContent: 'No function of this size exists more than once. Imara reads files that git tracks, and leaves out tests and generated files.' }));
    return;
  }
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
    button.onclick = () => open(row.file, row.line);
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

  if (map.total > map.shown || state.all) {
    $('all').hidden = map.total <= 40;
    $('all').textContent = state.all ? 'Show only the first 40' : `Show all ${map.total} (now ${map.shown})`;
  }
  drawActive();
  if (focused) [...box.querySelectorAll('.row')].find((r) => r.dataset.id === focused)?.focus();
}

function about(row) {
  return row.groups.map((g) => state.map.groups[g]).map((g) => `${count(g.copies, 'copy', 'copies')}, ${count(g.extraLines, 'extra line')}, ${g.repeated ? `${count(g.repeated, 'commit')} edited more than one` : 'never edited together'}.`).join(' ');
}

function pick(row, y) {
  const box = $('map');
  $('tip')?.remove();
  box.classList.toggle('picking', !!row);
  const index = row && state.map.rows.indexOf(row);
  const names = new Set(row ? [...row.groups.map((g) => `g${g}`), `m${index}`] : []);
  for (const p of box.querySelectorAll('path')) p.classList.toggle('lit', p.dataset.groups.split(' ').some((g) => names.has(g)));
  for (const r of box.querySelectorAll('.row')) r.classList.toggle('lit', !!row && state.map.rows[r.dataset.index].groups.some((g) => row.groups.includes(g)));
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

function drawHang() {
  const box = $('hang');
  const { hang } = state;
  const status = state.status.hang;
  if (!hang) {
    const text = { running: 'Loading the solution…', waiting: 'Not checked yet. Choose Scan now.', none: 'No C# solution in this folder. This check reads only C#.', off: 'Turned off in the settings (imara.hangChecks).', failed: 'No result yet.' }[status.state];
    box.replaceChildren(el('p', { className: 'soft', textContent: text ?? '' }));
    return;
  }
  const of = (verdict) => hang.sites.filter((s) => s.verdict === verdict);
  const site = (s) => {
    const why = s.verdict === 'Unsafe' ? s.problems.join(' ') : s.reason;
    return el('button', { className: `site ${s.verdict}`, onclick: () => open(s.file, s.line, true) },
      el('b', { textContent: s.method, data: { sign: SIGN[s.verdict] } }), why ? el('span', { textContent: why }) : null, el('span', { textContent: `${s.file}:${s.line}` }));
  };
  const list = (verdict, title) => (of(verdict).length ? el('details', {}, el('summary', { textContent: `${title} (${of(verdict).length})` }), ...of(verdict).map(site)) : null);
  const labels = { Unsafe: 'can hang', NotJudged: 'not judged', Safe: 'safe' };
  const opened = [...box.querySelectorAll('details[open] summary')].map((s) => s.textContent.replace(/ \(.*/, ''));
  const parts = [];
  if (hang.sites.length) {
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
    parts.push(strip, legend, ...of('Unsafe').map(site), list('NotJudged', 'Not judged'), list('Safe', 'Safe'));
  } else {
    parts.push(el('p', { className: 'soft', textContent: 'No method here runs a program and captures its output, or downloads something as a stream.' }));
  }
  if (hang.notChecked.length) parts.unshift(el('p', { className: 'note', textContent: `Not checked, because references did not load (run dotnet restore): ${hang.notChecked.join(', ')}` }));
  parts.push(el('p', { className: 'soft', textContent: `${hang.solution}, without test projects. "Safe" is right most of the time, not always.` }));
  box.replaceChildren(...parts.filter(Boolean));
  for (const d of box.querySelectorAll('details')) d.open = opened.includes(d.firstChild.textContent.replace(/ \(.*/, ''));
}

function drawLog() {
  $('log').replaceChildren(...(state.log.length
    ? state.log.map((e) => el('li', {}, el('time', { textContent: clock(e.time).slice(0, 5) }), e.file ? el('button', { textContent: e.text, onclick: () => open(e.file, e.line, e.hang) }) : el('span', { textContent: e.text })))
    : [el('li', { className: 'soft', style: 'display:block', textContent: 'Nothing has changed yet. Save a file and this fills in.' })]));
}

addEventListener('message', ({ data }) => {
  if (data.type === 'state') {
    const before = state;
    state = data;
    drawHeader();
    drawLog();
    // Redraw only what changed, so that a scan does not disturb what someone is pointing at.
    const same = (k) => before && JSON.stringify(before[k]) === JSON.stringify(state[k]);
    if (!same('numbers') || !same('history')) drawNumbers();
    if (!same('map') || !same('all') || !state.map) drawMap();
    if (!same('hang') || !state.hang) drawHang();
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
$('all').onclick = () => vscode.postMessage({ type: 'all', on: !state.all });
vscode.postMessage({ type: 'ready' });
