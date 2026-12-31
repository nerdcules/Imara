// Runs inside VS Code (see run.js).
'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vscode = require('vscode');

const log = (text) => fs.appendFileSync(process.env.IMARA_TEST_LOG, `${text}\n`);
async function until(what, test, seconds = 40) {
  const started = Date.now();
  for (;;) {
    const value = test();
    if (value) {
      log(`ok   ${what} (${((Date.now() - started) / 1000).toFixed(1)} s)`);
      return value;
    }
    if (Date.now() - started > seconds * 1000) throw new Error(`not in ${seconds} s: ${what}`);
    await new Promise((r) => setTimeout(r, 50));
  }
}

exports.run = async () => {
  try {
    const { live, panel, findings, list, log: diagnostics, updates } = await vscode.extensions.getExtension('nerdcules.imara').activate();
    const root = vscode.workspace.workspaceFolders[0].uri.fsPath;
    const office = vscode.workspace.workspaceFolders[1].uri.fsPath;
    const problems = (file) => vscode.languages.getDiagnostics(vscode.Uri.file(path.join(root, file))).filter((d) => d.source === 'Imara');

    const steps = [];
    live.changed.event((what) => what === 'progress' && steps.push(...live.steps.copies.done, ...live.steps.hang.done));
    await vscode.commands.executeCommand('imara.openLive');
    let ready = false;
    const wrong = [];
    panel.panel.webview.onDidReceiveMessage((m) => {
      ready ||= m.type === 'ready';
      if (m.type === 'error') wrong.push(m.text);
    });
    await until('the page inside the live view starts', () => ready);
    await until('copies are read at the start', () => live.status.copies.state === 'done' && live.results.copies?.length === 3);
    // Both repositories hold the same code, so every function has copies in the other one.
    assert.deepEqual(live.results.copies.map((g) => new Set(g.functions.map((f) => f.file.split('/')[0])).size), [2, 2, 2]);
    assert.deepEqual(live.projects.map((p) => [p.name, p.state]), [['shop', 'done'], ['intranet', 'done'], ['legacy', 'no-git']]);
    assert.deepEqual(live.view().languages.map((l) => l.name).sort(), ['C#', 'Python', 'TypeScript']);
    assert.equal(problems('web/checkout/summary.ts').length, 0);

    const uri = vscode.Uri.file(path.join(root, 'web/cart/total.ts'));
    const document = await vscode.workspace.openTextDocument(uri);
    const editor = await vscode.window.showTextDocument(document);
    const at = document.getText().indexOf(' <= 0') + 5;
    await editor.edit((e) => e.replace(new vscode.Range(document.positionAt(at), document.positionAt(at)), ' || item.price < 0'));
    await document.save();
    const [problem] = await until('after a save, the missed copy is marked in its file', () => problems('web/checkout/summary.ts').length && problems('web/checkout/summary.ts'));
    log(`     ${problem.message}`);
    assert.match(vscode.workspace.textDocuments.length ? (await vscode.workspace.openTextDocument(vscode.Uri.file(path.join(root, 'web/checkout/summary.ts')))).lineAt(problem.range.start.line).text : '', /item.quantity <= 0/);

    const lenses = async (file) => (await vscode.commands.executeCommand('vscode.executeCodeLensProvider', vscode.Uri.file(path.join(root, file)), 10)).map((l) => l.command?.title);
    assert.deepEqual(await lenses('web/cart/total.ts'), ['5 copies still have the old code']);
    assert.match((await lenses('web/checkout/summary.ts')).join(), /4 other copies, edited together in \d commits/);
    log('ok   the functions show their copies above them');

    // As an AI agent does: straight to disk, not through the editor.
    const all = ['web/cart/total.ts', 'web/checkout/summary.ts', 'web/admin/invoices.ts'].flatMap((file) => [path.join(root, file), path.join(office, 'intranet', file)]);
    for (const full of all.slice(1)) {
      fs.writeFileSync(full, fs.readFileSync(full, 'utf8').replace('item.quantity <= 0', 'item.quantity <= 0 || item.price < 0'));
    }
    await until('after the copies are changed on disk, the mark goes', () => !problems('web/checkout/summary.ts').length);
    assert.ok(live.log.some((e) => e.kind === 'closed'));

    // The shop is not restored, so its references may be missing: either a verdict or a plain "not checked".
    await until('the C# check ends', () => ['done', 'failed'].includes(live.status.hang.state), 60);
    log(`     ${JSON.stringify({ status: live.status.hang, targets: live.view().targets })}`);
    assert.equal(live.status.hang.state, 'done');
    assert.deepEqual(live.targets.map((t) => t.name).sort(), ['intranet/Shop.slnx', 'legacy/Legacy.csproj', 'shop/Shop.slnx']);
    for (const t of live.targets) assert.ok(t.sites?.some((s) => s.verdict === 'Unsafe') || t.notChecked?.length, t.name);
    log('ok   every project is checked for hangs, or named as not checked');
    assert.deepEqual([...new Set(steps)].sort(), ['compare', 'compile', 'group', 'history', 'judge', 'load', 'read']);
    log('ok   the program tells its steps as it goes');

    await panel.heard({ type: 'open', file: '../../outside.ts', line: 1 });
    await panel.heard({ type: 'open', file: 'shop/jobs/feed.py', line: 1 });
    assert.equal(path.basename(vscode.window.activeTextEditor.document.fileName), 'feed.py');
    log('ok   a click opens the file');

    const [a, b] = live.results.copies.find((g) => g.functions[0].file.startsWith('shop/jobs')).functions.filter((x) => x.file.startsWith('intranet/'));
    await panel.heard({ type: 'compare', a, b });
    const tab = await until('two copies open side by side', () => vscode.window.tabGroups.all.flatMap((g) => g.tabs).find((t) => t.input instanceof vscode.TabInputTextDiff));
    const [left, right] = await Promise.all([tab.input.original, tab.input.modified].map((u) => vscode.workspace.openTextDocument(u)));
    assert.match(left.getText(), /^def product_slug[^]*untitled"$/);
    assert.match(right.getText(), /^def page_slug[^]*untitled"$/);
    await vscode.commands.executeCommand('workbench.view.extension.imara');
    await until('the icon at the side opens the findings, and its page starts', () => findings.view?.visible && findings.ready);
    assert.deepEqual(list.provider.getChildren().filter((r) => r.wrong).map((r) => r.name).includes('legacy'), true);
    const [first] = live.results.copies[0].functions;
    await findings.heard({ type: 'open', file: first.file, line: first.line });
    assert.equal(vscode.window.activeTextEditor.document.fileName, live.locate(first.file));
    panel.panel.dispose();
    await findings.heard({ type: 'show', what: { view: 'hangs' } });
    await until('the findings open the live view at the same kind', () => panel.ready && !panel.wanted);
    assert.deepEqual(wrong, []);
    assert.deepEqual(diagnostics.lines.filter((l) => /page failed|unexpected|left out/.test(l.text)), []);
    log('ok   the pages had no errors');

    // Uses the network and the latest release, so only when asked: it acts as an old version and installs the new one here.
    if (process.env.IMARA_TEST_UPDATE) {
      const said = [];
      const window = { withProgress: vscode.window.withProgress, showInformationMessage: async (text, ...answers) => (said.push(text), answers.find((a) => a === 'Update')), showWarningMessage: async (text) => said.push(text) };
      Object.assign(updates, { current: '0.1.0', vscode: { ...vscode, window, commands: vscode.commands, env: vscode.env, Uri: vscode.Uri, ProgressLocation: vscode.ProgressLocation } });
      await updates.asked();
      log(`     ${said.join(' | ')}`);
      assert.match(said.at(-1), /is installed\. Reload/);
      log('ok   an update is found on GitHub, checked and installed');
    }

    await vscode.commands.executeCommand('imara.report');
    const report = vscode.window.activeTextEditor.document.getText();
    log(report.split('\n').map((l) => `     ${l}`).join('\n'));
    for (const what of ['copies read', 'hangs checked', 'window read']) assert.ok(report.includes(what), what);
    // Nothing of the projects: no path, and no name of a project, folder, file or function.
    const { copies, sites } = live.results;
    const found = [...copies.flatMap((g) => g.functions), ...sites.map((s) => ({ ...s, name: s.method }))];
    const names = [root, office, ...live.projects.map((p) => p.name), ...live.targets.map((t) => t.name), ...found.flatMap((x) => [x.name, ...x.name.split('.'), x.file, ...x.file.split('/')])];
    const words = new Set(report.split(/[^\w./\\:-]+/));
    assert.deepEqual([...new Set(names)].filter((n) => n.length > 2 && (words.has(n) || (/[/\\]/.test(n) && report.includes(n)))), []);
    log('ok   the report names nothing from the projects');
  } catch (error) {
    log(`FAIL ${error.stack}`);
    throw error;
  }
};
