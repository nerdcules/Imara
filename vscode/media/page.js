'use strict';
// What both pages share. Every text from the project is set with textContent, never as HTML.
const vscode = acquireVsCodeApi();
// The message itself can hold a name from the project, so the log gets only the kind and the place.
addEventListener('error', (e) => vscode.postMessage({ type: 'error', text: e.message, name: e.error?.name ?? 'Error', at: `${(e.filename ?? '').split('/').at(-1)}:${e.lineno}` }));
const $ = (id) => document.getElementById(id);
const SIGN = { Unsafe: '✕', Safe: '✓', NotJudged: '?' };
const JOBS = { Program: 'program', Download: 'download' };

function el(tag, props = {}, ...children) {
  const { data, ...rest } = props;
  const node = Object.assign(document.createElement(tag), rest);
  Object.assign(node.dataset, data);
  node.append(...children.filter((c) => c !== null && c !== undefined && c !== false));
  return node;
}
const { count } = imara;
const open = (f) => vscode.postMessage({ type: 'open', file: f.file, line: f.line });
const place = (f) => `${f.file}:${f.line}`;
const compare = (a, b) => el('button', { className: 'compare', textContent: 'Compare', title: `${a.name} and ${b.name} side by side`, onclick: () => vscode.postMessage({ type: 'compare', a, b }) });
const line = (f, other) => el('div', { className: 'fn' }, el('button', { onclick: () => open(f) }, `${f.name} `, el('span', { textContent: place(f) })), other && compare(other, f));

/** Fills a choice of projects, or of top folders in a single one. Gives back the choice that still exists. */
function fillPlaces(state, chosen) {
  const places = imara.places(state);
  const kept = chosen && !places.includes(chosen) && state.copies ? '' : chosen;
  $('place-label').hidden = !places.length;
  $('place-label').firstChild.data = state.projects.length > 1 ? 'Project ' : 'Folder ';
  $('place').replaceChildren(el('option', { value: '', textContent: 'All' }), ...places.map((p) => el('option', { value: p, textContent: p })));
  $('place').value = kept;
  return kept;
}

/** Times a drawing, until the browser has laid it out, and tells the log about a slow one. */
function timed(draw) {
  const started = performance.now();
  draw();
  void document.body.offsetHeight;
  const ms = performance.now() - started;
  if (ms >= 50) vscode.postMessage({ type: 'drawn', ms });
}
