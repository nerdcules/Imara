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
const calm = matchMedia('(prefers-reduced-motion: reduce)');

/** A path or name that may break where a reader would break it, so that nothing needs to be cut off. */
const breaking = (text) => text.split(/(?<=[/._-])|(?<=[a-z])(?=[A-Z])/).flatMap((part, i) => (i ? [el('wbr'), part] : [part]));

// One tooltip for the page, for whatever has data-tip. The browser's own is slow, and never shows for the keyboard.
const tooltip = el('div', { id: 'tooltip', role: 'tooltip', hidden: true });
let tipped, tipTimer;
document.body.append(tooltip);
function hideTip() {
  clearTimeout(tipTimer);
  tooltip.hidden = true;
  tipped?.removeAttribute('aria-describedby');
  tipped = undefined;
}
function showTip(target, wait) {
  if (target === tipped) return;
  hideTip();
  if (!target) return;
  tipped = target;
  tipTimer = setTimeout(() => {
    if (!target.isConnected) return;
    tooltip.textContent = target.dataset.tip;
    tooltip.hidden = false;
    target.setAttribute('aria-describedby', 'tooltip');
    const box = target.getBoundingClientRect();
    const below = box.bottom + 6;
    tooltip.style.top = `${below + tooltip.offsetHeight > innerHeight ? Math.max(4, box.top - tooltip.offsetHeight - 6) : below}px`;
    tooltip.style.left = `${Math.max(8, Math.min(box.left, innerWidth - tooltip.offsetWidth - 8))}px`;
  }, wait);
}
addEventListener('pointerover', (e) => showTip(e.target.closest?.('[data-tip]'), 300));
addEventListener('focusin', (e) => e.target.matches(':focus-visible') && showTip(e.target.closest('[data-tip]'), 0));
addEventListener('focusout', hideTip);
addEventListener('pointerdown', hideTip);
addEventListener('scroll', hideTip, true);
addEventListener('keydown', (e) => e.key === 'Escape' && hideTip());
document.documentElement.addEventListener('pointerleave', hideTip);
const open = (f) => vscode.postMessage({ type: 'open', file: f.file, line: f.line });
const place = (f) => `${f.file}:${f.line}`;
const compare = (a, b) => el('button', { className: 'compare', textContent: 'Compare', data: { tip: `${a.name} and ${b.name} side by side` }, onclick: () => vscode.postMessage({ type: 'compare', a, b }) });
const line = (f, other, [before, part, after] = [f.file, '', '']) => el('div', { className: 'fn' },
  el('button', { onclick: () => open(f) }, ...breaking(f.name), ' ', el('span', {}, ...breaking(before), part && el('strong', {}, ...breaking(part)), ...breaking(`${after}:${f.line}`))), other && compare(other, f));
/** The copies of a group, with what differs between their paths in bold. */
function lines(functions) {
  const parts = imara.apart(functions.map((f) => f.file));
  return functions.map((f, i) => line(f, i > 0 && functions[0], parts[i]));
}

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
  if (tipped && !tipped.isConnected) hideTip();
  void document.body.offsetHeight;
  const ms = performance.now() - started;
  if (ms >= 50) vscode.postMessage({ type: 'drawn', ms });
}
