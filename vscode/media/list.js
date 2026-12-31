'use strict';
// The findings in the side bar: by kind, and within a kind by folder, file or project.
const KINDS = Object.keys(imara.KINDS);
const FIRST = 50; // rows in one place before "Show more"
let state;
const chosen = { kind: '', place: '', text: '', by: 'folders', ...vscode.getState() };
// What someone opened or closed by hand. Everything else opens by itself when there is little of it.
const turned = new Map(chosen.turned);

const filtered = () => !!(chosen.place || chosen.text.trim());
function choose(what) {
  Object.assign(chosen, what);
  vscode.setState({ ...chosen, turned: [...turned].slice(-200) });
  if (state) timed(draw);
}

/** A part that opens. What is in it is made only then: a large project has thousands of rows. */
function folding(key, opens, summary, fill) {
  const box = el('div', { className: 'inside' });
  const node = el('details', { data: { key } }, summary, box);
  const show = () => node.open && !box.childElementCount && box.append(...fill());
  node.open = turned.get(key) ?? opens;
  show();
  // A click, not the event "toggle", which also comes after the line above.
  summary.onclick = () => {
    turned.set(key, !node.open);
    vscode.setState({ ...chosen, turned: [...turned].slice(-200) });
  };
  node.ontoggle = show;
  return node;
}

const where = (f) => (chosen.by === 'files' ? `line ${f.line}` : place(f));

const ROWS = {
  missed: ({ of: m }) => el('button', { className: 'item', onclick: () => open(m.missed) }, el('b', { textContent: m.missed.name }),
    el('span', { textContent: `Still has the old code. Its copy ${m.changed.name} was changed.` }), el('span', { className: 'soft', textContent: where(m.missed) })),
  hangs: ({ of: s }) => el('button', { className: 'item', onclick: () => open(s) }, el('b', { textContent: s.method }),
    el('span', { textContent: s.problems.join(' ') }), el('span', { className: 'soft', textContent: `${where(s)} · ${JOBS[s.job] ?? s.job}` }), s.advice && el('span', { className: 'advice', textContent: s.advice })),
  copies: ({ of: g, functions }, key) => folding(`${key}\0${functions[0].name}:${functions[0].line}`, false,
    el('summary', {}, el('b', { textContent: functions[0].name }), ' ', el('span', { className: 'soft', textContent: `${count(g.functions.length, 'copy', 'copies')}, ${imara.alike(g)}, ${count(g.extraLines, 'extra line')}${g.repeated ? `, ${count(g.repeated, 'commit')} edited more than one` : ''}` })),
    () => [...g.functions.map((f, i) => line(f, i > 0 && g.functions[0])), g.advice && el('p', { className: 'advice', textContent: g.advice })].filter(Boolean)),
};

function rows(findings, kind, key) {
  const make = (list) => list.map((f) => ROWS[kind](f, key));
  if (findings.length <= FIRST) return make(findings);
  const more = el('button', { className: 'quiet', textContent: `Show ${(findings.length - FIRST).toLocaleString()} more`, onclick: () => more.replaceWith(...make(findings.slice(FIRST))) });
  return [...make(findings.slice(0, FIRST)), more];
}

function branch(node, kind, opens) {
  return [
    ...node.children.map((child) => folding(`${kind}\0${chosen.by}\0${child.path}`, opens, el('summary', { title: child.path }, `${child.name} `, el('span', { className: 'number', textContent: child.count.toLocaleString() })), () => branch(child, kind, opens))),
    ...rows(node.own, kind, `${kind}\0${chosen.by}\0${node.path}`),
  ];
}

/** Why a kind has nothing to show. "None" is only said after a check. */
function nothing(kind, found) {
  if (found) return filtered() ? 'None match the filter.' : 'None found.';
  const how = state.status[kind === 'hangs' ? 'hang' : 'copies'].state;
  return { off: 'Turned off in the settings (imara.hangChecks).', none: kind === 'hangs' ? 'No C# solution or project was found.' : 'No git repository was found. Imara reads the files that git tracks.', done: 'Could not be checked. The list below says why.' }[how] ?? 'Not checked yet.';
}

let shown = 0;
/** One line under the filters: what they leave, or that a scan runs. */
function drawShown(total = shown) {
  shown = total;
  const all = Object.values(imara.list(state)).reduce((sum, l) => sum + (l?.length ?? 0), 0);
  const busy = Object.values(state.status).some((s) => s.state === 'running');
  $('shown').replaceChildren(...(filtered() ? [`Showing ${total.toLocaleString()} of ${all.toLocaleString()}`, el('button', { className: 'quiet', textContent: 'Clear filter', onclick: () => {
    $('text').value = '';
    choose({ place: '', text: '' });
  } })] : busy ? ['Checking…'] : []));
}

function draw() {
  chosen.place = fillPlaces(state, chosen.place);
  const many = state.projects.length > 1;
  $('by').querySelector('[value=projects]').hidden = !many;
  if (!many && chosen.by === 'projects') chosen.by = 'folders';
  $('by').value = chosen.by;
  if (document.activeElement !== $('text')) $('text').value = chosen.text;

  const found = imara.list(state, chosen);
  const size = (k) => found[k]?.length ?? 0;
  const total = KINDS.reduce((sum, k) => sum + size(k), 0);
  const chip = (kind, title, number) => {
    const button = el('button', { textContent: `${title} ${number.toLocaleString()}`, title: imara.KINDS[kind]?.about ?? 'Every kind', data: { kind }, onclick: () => choose({ kind }) });
    button.setAttribute('aria-pressed', chosen.kind === kind);
    return button;
  };
  const held = document.activeElement?.dataset?.kind;
  $('kinds').replaceChildren(chip('', 'All', total), ...KINDS.map((k) => chip(k, imara.KINDS[k].title, size(k))));
  if (held !== undefined) $('kinds').querySelector(`[data-kind="${held}"]`)?.focus();

  drawShown(total);
  $('findings').replaceChildren(...KINDS.filter((k) => !chosen.kind || chosen.kind === k).map((kind) => {
    const { title, about } = imara.KINDS[kind];
    const list = found[kind];
    const unsure = kind === 'hangs' && state.sites ? imara.filter(state, { ...chosen, verdicts: ['NotJudged'] }).sites.length : 0;
    return el('section', { className: kind },
      el('h2', {}, title, el('span', { className: 'number', textContent: list ? list.length.toLocaleString() : '–' }),
        el('button', { className: 'quiet', textContent: 'Live view', title: `Show ${title.toLowerCase()} in the live view`, onclick: () => vscode.postMessage({ type: 'show', what: { view: kind, place: chosen.place, text: chosen.text } }) })),
      el('p', { className: 'soft', textContent: about }),
      ...(list?.length ? branch(imara.arrange(list, chosen.by), kind, list.length <= (chosen.text.trim() ? 30 : 8)) : [el('p', { textContent: nothing(kind, list) })]),
      unsure > 0 && el('p', { className: 'soft', textContent: `Imara could not judge ${count(unsure, 'other method')}. The live view lists ${unsure === 1 ? 'it' : 'them'}.` }));
  }));
}

addEventListener('message', ({ data }) => {
  if (data.type !== 'state') return;
  const before = state;
  state = data;
  // Not on every message, so that a scan does not close or move what someone is reading.
  const results = (s) => JSON.stringify([s.copies, s.missed, s.sites, s.projects.map((p) => p.name), ...(s.copies && s.sites ? [] : [s.status.copies.state, s.status.hang.state])]);
  if (!before || results(before) !== results(state)) timed(draw);
  else drawShown();
});
$('text').oninput = () => choose({ text: $('text').value });
$('place').onchange = () => choose({ place: $('place').value });
$('by').onchange = () => choose({ by: $('by').value });
vscode.postMessage({ type: 'ready' });
