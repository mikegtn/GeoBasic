'use strict';

// Run in a VS Code extension host with --extensionTestsPath test/host.js.
const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const os = require('node:os');
const path = require('node:path');
const vscode = require('vscode');

async function debuggerSmoke() {
    const directory = await fs.mkdtemp(path.join(os.tmpdir(), 'basiclang-host-'));
    const program = path.join(directory, 'main.bas');
    await fs.writeFile(program, 'Dim counter As Integer = 42\nPrint counter\n', 'utf8');
    let session;
    let timer;
    let resolveStopped;
    let rejectStopped;
    let resolveExited;
    const exited = new Promise(resolve => { resolveExited = resolve; });
    const stopped = new Promise((resolve, reject) => {
        resolveStopped = resolve;
        rejectStopped = reject;
        timer = setTimeout(() => reject(new Error('Timed out waiting for BasicLang debugger stop')), 20000);
    });
    // Observe the actual adapter messages arriving in VS Code.
    const tracker = vscode.debug.registerDebugAdapterTrackerFactory('basiclang', {
        createDebugAdapterTracker(debugSession) {
            session = debugSession;
            return {
                onDidSendMessage(message) {
                    if (message.type === 'event' && message.event === 'stopped') resolveStopped(message.body);
                },
                onError(error) { rejectStopped(error); },
                onExit(code) {
                    rejectStopped(new Error('Adapter exited before stop: ' + code));
                    resolveExited();
                }
            };
        }
    });
    try {
        await vscode.window.showTextDocument(await vscode.workspace.openTextDocument(program));
        const launched = await vscode.debug.startDebugging(undefined, {
            type: 'basiclang', request: 'launch', name: 'BasicLang host smoke',
            program, cwd: directory, stopOnEntry: true
        });
        assert.ok(launched, 'VS Code started BasicLang debugging');
        const event = await stopped;
        assert.equal(event.reason, 'entry');
        const stack = await session.customRequest('stackTrace', { threadId: event.threadId });
        const normalized = value => process.platform === 'win32' ? path.normalize(value).toLowerCase() : path.normalize(value);
        assert.ok(stack.stackFrames.some(frame => normalized(frame.source.path) === normalized(program) && frame.line === 1));
        const scopes = await session.customRequest('scopes', { frameId: stack.stackFrames[0].id });
        assert.ok(scopes.scopes.length > 0, 'VS Code session returned variable scopes');
    } finally {
        clearTimeout(timer);
        if (session) {
            await vscode.debug.stopDebugging(session);
            // Windows retains the debug adapter's current directory until the process exits.
            let exitTimer;
            await Promise.race([exited, new Promise(resolve => { exitTimer = setTimeout(resolve, 5000); })]);
            clearTimeout(exitTimer);
        }
        tracker.dispose();
        await fs.unlink(program);
        for (let attempt = 0; ; attempt++) {
            try { await fs.rmdir(directory); break; }
            catch (error) {
                if (attempt === 9 || !['EBUSY', 'EPERM'].includes(error.code)) throw error;
                await new Promise(resolve => setTimeout(resolve, 200));
            }
        }
    }
}

async function run() {
    const extension = vscode.extensions.getExtension('mikegtn.basiclang');
    assert.ok(extension, 'BasicLang extension is registered');
    await extension.activate();
    const doc = await vscode.workspace.openTextDocument({
        language: 'basiclang',
        content: [
            'Class Counter',
            '    Public Property Value As Integer',
            'End Class',
            'Dim visits As Counter',
            'Print visits.',
            'Print ToInt(3.5)',
            'Print MakeDate(2026, 12, 21)',
            'Print "ToInt"',
            "' ToInt"
        ].join('\n')
    });
    await vscode.window.showTextDocument(doc);
    const at = (line, character) => new vscode.Position(line, character);
    const completion = await vscode.commands.executeCommand('vscode.executeCompletionItemProvider', doc.uri, at(4, 13));
    assert.ok(completion.items.some(item => item.label === 'Value'), 'Typed member completion');
    const global = await vscode.commands.executeCommand('vscode.executeCompletionItemProvider', doc.uri, at(5, 6));
    assert.ok(global.items.some(item => item.label === 'ToInt'), 'Standard library completion');
    const hover = await vscode.commands.executeCommand('vscode.executeHoverProvider', doc.uri, at(5, 8));
    assert.ok(hover.some(item => item.contents.some(content => String(content.value || content).includes('ToInt'))), 'Built-in hover');
    const signature = await vscode.commands.executeCommand('vscode.executeSignatureHelpProvider', doc.uri, at(6, 21));
    assert.ok(signature.signatures.some(item => item.label.includes('MakeDate')), 'Signature help');
    assert.equal(signature.activeParameter, 1);
    for (const position of [at(7, 9), at(8, 4)]) {
        const hovers = await vscode.commands.executeCommand('vscode.executeHoverProvider', doc.uri, position);
        assert.equal(hovers.length, 0, 'No hover in a quoted string or comment');
        const completions = await vscode.commands.executeCommand('vscode.executeCompletionItemProvider', doc.uri, position);
        assert.ok(!completions?.items.some(item => item.label === 'MakeDate' && item.kind === vscode.CompletionItemKind.Function),
            'No BasicLang completion inside a string or comment');
    }
    console.log('BasicLang VS Code provider integration passed');
    await debuggerSmoke();
    console.log('BasicLang VS Code debugger integration passed');
}

module.exports = { run };
