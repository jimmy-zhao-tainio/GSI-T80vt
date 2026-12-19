'use strict';

const vscode = require('vscode');
const path = require('node:path');
const fs = require('node:fs');
const { spawn } = require('node:child_process');
const { randomBytes } = require('node:crypto');
const { packets, modeFor } = require('./transport');

function html() {
    // No document text, file names or workspace resources enter the page.
    const nonce = randomBytes(18).toString('base64');
    const script = fs.readFileSync(path.join(__dirname, 'tab.js'), 'utf8');
    return '<!doctype html><html><head><meta charset="UTF-8">' +
        '<meta http-equiv="Content-Security-Policy" content="default-src \'none\'; ' +
        'script-src \'nonce-' + nonce + '\'; style-src \'nonce-' + nonce + '\';">' +
        '<style nonce="' + nonce + '">html,body,canvas{width:100%;height:100%;margin:0;padding:0;' +
        'overflow:hidden;background:black;display:block;outline:none;image-rendering:pixelated;' +
        'touch-action:none;user-select:none;}</style></head>' +
        '<body data-vscode-context=\'{"preventDefaultContextMenuItems":true}\'>' +
        '<canvas tabindex="0" aria-label="GSI-T80vt"></canvas>' +
        '<script nonce="' + nonce + '">' + script + '</script></body></html>';
}

const options = { enableScripts: true, localResourceRoots: [], enableForms: false };
const tabs = new Set();

function attach(panel, cwd, args) {
    const view = panel.webview;
    view.options = options;
    panel.iconPath = new vscode.ThemeIcon('terminal');
    const exe = path.join(__dirname, 'native', 't80.exe');
    if (!fs.existsSync(exe)) throw new Error('Build the T80 extension with vscode/build.ps1 first.');
    const child = spawn(exe, ['-Tab', ...args], {
        cwd, windowsHide: true, shell: false, stdio: ['pipe', 'pipe', 'pipe']
    });
    let disposed = false;
    let errors = '';
    function end() {
        if (disposed) return;
        disposed = true;
        tabs.delete(end);
        // EOF asks the native session to close or retain unsaved buffers.
        child.stdin.end();
    }
    function fail(message) {
        if (disposed) return;
        end();
        panel.dispose();
        vscode.window.showErrorMessage('T80: ' + message);
    }
    tabs.add(end);
    panel.onDidDispose(end);
    child.on('error', e => fail(e.message));
    child.stderr.on('data', data => { errors = (errors + data).slice(-2000); });
    child.stdin.on('error', e => { if (e.code !== 'EPIPE') fail(e.message); });
    child.on('close', code => {
        if (disposed) return;
        if (code !== 0) return fail(errors.trim() || 'The session ended unexpectedly.');
        panel.dispose();
    });
    const send = msg => {
        if (!disposed && child.stdin.writable) child.stdin.write(JSON.stringify(msg) + '\n');
    };
    const receive = packets(frame => {
        if (disposed) return;
        view.postMessage(frame).then(sent => {
            if (!sent) send({type: 'ack'});
        }, e => fail(e.message));
    });
    child.stdout.on('data', data => {
        if (disposed) return;
        try { receive(data); } catch (e) { fail(e.message); }
    });
    panel.onDidChangeViewState(() => {
        if (!panel.visible) send({type: 'hide'});
        else view.postMessage({type: 'show', focus: panel.active});
    });
    view.onDidReceiveMessage(message => {
        if (!message || typeof message.type !== 'string' || disposed) return;
        if (message.type === 'error') return fail('Could not display the native frame.');
        if (JSON.stringify(message).length <= 4096) send(message);
    });
    view.html = html();
}

function currentUri() {
    return vscode.window.activeTextEditor?.document.uri ||
        vscode.window.tabGroups.activeTabGroup.activeTab?.input?.uri;
}

function activeFile(uri) {
    const editor = vscode.window.activeTextEditor;
    const target = uri || currentUri();
    if (!target || target.scheme !== 'file') throw new Error('Select a local file first.');
    const doc = vscode.workspace.textDocuments.find(d => d.uri.toString() === target.toString());
    const pos = editor && editor.document === doc ? editor.selection.active : undefined;
    return { target, doc, pos };
}

function checkHost() {
    if (process.platform !== 'win32' || !vscode.workspace.isTrusted)
        throw new Error('T80 requires a trusted local workspace on Windows.');
}

function fileArgs(mode, target, pos) {
    const file = target.fsPath;
    return mode === 'inspect' ? [mode, file] :
        [mode, file, String(pos?.line ?? 0), String(pos?.character ?? 0)];
}

async function open(mode, uri) {
    checkHost();
    let cwd, args, title;
    if (mode === 'shell') {
        const active = currentUri();
        const root = uri || (active && vscode.workspace.getWorkspaceFolder(active)?.uri) ||
            vscode.workspace.workspaceFolders?.[0]?.uri;
        if (root && root.scheme !== 'file') throw new Error('Select a local folder.');
        cwd = root?.fsPath || (active?.scheme === 'file' ? path.dirname(active.fsPath) : require('node:os').homedir());
        title = 'T80';
        args = ['shell'];
    } else {
        const { target, doc, pos } = activeFile(uri);
        if (doc?.isDirty) {
            const save = await vscode.window.showWarningMessage('T80 opens the file on disk. Save the changes in VS Code first?',
                {modal: true}, 'Save and Open');
            if (!save || !await doc.save() || doc.isDirty) return;
        }
        cwd = path.dirname(target.fsPath);
        title = 'T80 · ' + path.basename(target.fsPath);
        args = fileArgs(mode || modeFor(target.fsPath), target, pos);
    }
    const panel = vscode.window.createWebviewPanel('gsi.t80.session', title, vscode.ViewColumn.Active,
        {...options, retainContextWhenHidden: true});
    try { attach(panel, cwd, args); }
    catch (e) { panel.dispose(); throw e; }
}

function activate(context) {
    for (const [command, mode] of Object.entries({open: null, edit: 'vi', split: 'split', shell: 'shell'})) {
        context.subscriptions.push(vscode.commands.registerCommand('t80.' + command, uri =>
            open(mode, uri).catch(e => vscode.window.showErrorMessage('T80: ' + e.message))));
    }
    // Optional Open With entry. T80 owns the buffer and writes through its
    // normal conflict checks. The webview is not a second text document.
    context.subscriptions.push(vscode.window.registerCustomEditorProvider('gsi.t80', {
        openCustomDocument(uri) {
            checkHost();
            const { target, doc, pos } = activeFile(uri);
            if (doc?.isDirty) throw new Error('Save the changes in VS Code before opening in T80.');
            return {uri, args: fileArgs(modeFor(target.fsPath), target, pos), dispose() {}};
        },
        resolveCustomEditor(document, panel) {
            attach(panel, path.dirname(document.uri.fsPath), document.args);
        },
    }, {webviewOptions: {retainContextWhenHidden: true}}));
}

function deactivate() { for (const end of tabs) end(); }
module.exports = { activate, deactivate };
