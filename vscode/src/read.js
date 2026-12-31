// The list "What was read" in the side bar, and the number on Imara's icon.
'use strict';
const { numbers, wasRead } = require('../media/map');

/** @param {typeof import('vscode')} vscode */
function register(vscode, live) {
  const changed = new vscode.EventEmitter();
  let rows = [];
  const provider = {
    onDidChangeTreeData: changed.event,
    getChildren: (row) => (row ? [] : rows),
    getTreeItem(row) {
      const node = new vscode.TreeItem(row.name);
      node.description = row.text;
      node.tooltip = `${row.name}: ${row.text}`;
      node.iconPath = new vscode.ThemeIcon(row.wrong ? 'warning' : row.busy ? 'clock' : 'check');
      return node;
    },
  };
  const view = vscode.window.createTreeView('imara.read', { treeDataProvider: provider });
  const refresh = () => {
    if (!live.folders.length) return;
    rows = wasRead(live.view());
    const { missed, unsafe } = numbers(live.results);
    // The page above cannot set a number before someone opens it; a list can.
    const urgent = missed + unsafe;
    view.badge = urgent ? { value: urgent, tooltip: `${urgent} to look at` } : undefined;
    changed.fire();
  };
  return { view, provider, refresh, dispose: () => { view.dispose(); changed.dispose(); } };
}

module.exports = { register };
