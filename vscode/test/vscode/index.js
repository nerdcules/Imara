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
    const { live, panel } = await vscode.extensions.getExtension('nerdcules.imara').activate();
    const root = vscode.workspace.workspaceFolders[0].uri.fsPath;
    const problems = (file) => vscode.languages.getDiagnostics(vscode.Uri.file(path.join(root, file))).filter((d) => d.source === 'Imara');

    await vscode.commands.executeCommand('imara.openLive');
    let ready = false;
    panel.panel.webview.onDidReceiveMessage((m) => (ready ||= m.type === 'ready'));
    await until('the page inside the live view starts', () => ready);
    await until('copies are read at the start', () => live.results.copies?.copies.length === 3);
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
    assert.deepEqual(await lenses('web/cart/total.ts'), ['2 copies still have the old code']);
    assert.ok((await lenses('web/checkout/summary.ts')).includes('1 other copy, edited together in 3 commits'));
    log('ok   the functions show their copies above them');

    // As an AI agent does: straight to disk, not through the editor.
    for (const file of ['web/checkout/summary.ts', 'web/admin/invoices.ts']) {
      const full = path.join(root, file);
      fs.writeFileSync(full, fs.readFileSync(full, 'utf8').replace('item.quantity <= 0', 'item.quantity <= 0 || item.price < 0'));
    }
    await until('after the copies are changed on disk, the mark goes', () => !problems('web/checkout/summary.ts').length);
    assert.ok(live.log.some((e) => e.kind === 'closed'));

    // The shop is not restored, so its references may be missing: either a verdict or a plain "not checked".
    await until('the C# check ends', () => ['done', 'failed'].includes(live.status.hang.state), 60);
    log(`     ${JSON.stringify({ status: live.status.hang, hang: live.results.hang })}`);
    assert.equal(live.status.hang.state, 'done');
    assert.ok(live.results.hang.sites.some((s) => s.verdict === 'Unsafe') || live.results.hang.notChecked.length);

    await panel.heard({ type: 'open', file: '../../outside.ts', line: 1 });
    await panel.heard({ type: 'open', file: 'jobs/feed.py', line: 1 });
    assert.equal(path.basename(vscode.window.activeTextEditor.document.fileName), 'feed.py');
    log('ok   a click opens the file');
  } catch (error) {
    log(`FAIL ${error.stack}`);
    throw error;
  }
};
