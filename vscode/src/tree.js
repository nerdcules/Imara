// The list behind the Imara icon in the activity bar. findings() has no VS Code in it, so that it can be tested alone.
'use strict';
const { alike } = require('../media/map');

const place = (f) => `${f.file}:${f.line}`;

/** What to list: sections with their findings, and under a group its functions. */
function findings({ copies, missed, sites }, projects, targets) {
  const sections = [];
  const add = (label, icon, children, open = false) => children?.length && sections.push({ label, icon, count: children.length, children, open });
  add('Copies your change may have missed', 'warning', missed?.map((m) => ({ label: m.missed.name, about: place(m.missed), tip: `Its copy ${m.changed.name} (${place(m.changed)}) was changed.`, at: m.missed })), true);
  add('C# methods that can hang', 'error', sites?.filter((s) => s.verdict === 'Unsafe').map((s) => ({ label: s.method, about: place(s), tip: [...s.problems, s.advice].filter(Boolean).join('\n\n'), at: s })), true);
  add('Repeated code', 'copy', copies?.map((g) => ({
    label: g.functions[0].name, about: `${g.functions.length} copies, ${alike(g)}`, tip: g.advice,
    children: g.functions.map((f) => ({ label: f.name, about: place(f), at: f })),
  })));
  add('Not read', 'info', [...projects, ...targets].filter((p) => ['failed', 'no-git', 'skipped'].includes(p.state) || p.notChecked?.length)
    .map((p) => ({ label: p.name, about: p.error ?? { 'no-git': 'not in git, so not read for copies', skipped: 'more than 12 solutions' }[p.state] ?? `references missing: ${p.notChecked.join(', ')}` })));
  return sections;
}

/** @param {typeof import('vscode')} vscode */
function register(vscode, live) {
  const changed = new vscode.EventEmitter();
  let sections = [];
  const { None, Collapsed, Expanded } = vscode.TreeItemCollapsibleState;
  const provider = {
    onDidChangeTreeData: changed.event,
    getChildren: (item) => (item ? item.children : sections),
    getTreeItem(item) {
      const node = new vscode.TreeItem(item.label, !item.children ? None : item.open ? Expanded : Collapsed);
      node.description = item.count ? String(item.count) : item.about;
      if (item.tip) node.tooltip = item.tip;
      if (item.icon) node.iconPath = new vscode.ThemeIcon(item.icon);
      if (item.at) node.command = { command: 'imara.open', title: 'Open', arguments: [item.at] };
      return node;
    },
  };
  const view = vscode.window.createTreeView('imara.findings', { treeDataProvider: provider });
  const refresh = () => {
    if (!live.folders.length) return;
    const { results } = live;
    sections = findings(results, live.projects, live.targets);
    const busy = Object.values(live.status).some((s) => s.state === 'running' || s.state === 'waiting');
    view.message = sections.length ? undefined : busy ? 'Reading the code…' : 'Nothing found.';
    const urgent = (results.missed?.length ?? 0) + (results.sites?.filter((s) => s.verdict === 'Unsafe').length ?? 0);
    view.badge = urgent ? { value: urgent, tooltip: `${urgent} to look at` } : undefined;
    changed.fire();
  };
  return { view, provider, refresh, dispose: () => { view.dispose(); changed.dispose(); } };
}

module.exports = { findings, register };
