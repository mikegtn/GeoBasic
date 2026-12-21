'use strict';

const vscode = require('vscode');
const path = require('node:path');
const { execFile } = require('node:child_process');
const ls = require('./language-service');

function runtime(context, resource) {
    const configured = vscode.workspace.getConfiguration('basiclang', resource).get('runtimePath', '').trim();
    const target = configured || path.join(context.extensionPath, 'runtime', 'basic.dll');
    return /\.dll$/i.test(target) ? { command: 'dotnet', args: [target] } : { command: target, args: [] };
}

function workingDirectory(document) {
    return path.dirname(document.uri.fsPath);
}

function inNonCode(line, column) {
    let inString = false;
    for (let index = 0; index < column; index++) {
        if (line[index] === "'" && !inString) return true;
        if (line[index] !== '"') continue;
        if (inString && line[index + 1] === '"' && index + 1 < column) index++;
        else inString = !inString;
    }
    return inString;
}

async function activeSource() {
    const document = vscode.window.activeTextEditor?.document;
    if (!document || document.languageId !== 'basiclang' || document.uri.scheme !== 'file') {
        vscode.window.showInformationMessage('Open a saved BasicLang source file first.');
        return;
    }
    if (document.isDirty && !await document.save()) return;
    return document;
}

function completionKind(symbol) {
    return ({
        keyword: vscode.CompletionItemKind.Keyword,
        type: vscode.CompletionItemKind.Struct,
        class: vscode.CompletionItemKind.Class,
        interface: vscode.CompletionItemKind.Interface,
        enum: vscode.CompletionItemKind.Enum,
        enumMember: vscode.CompletionItemKind.EnumMember,
        module: vscode.CompletionItemKind.Module,
        field: vscode.CompletionItemKind.Field,
        property: vscode.CompletionItemKind.Property,
        routine: vscode.CompletionItemKind.Function,
        variable: vscode.CompletionItemKind.Variable
    })[symbol.kind] || vscode.CompletionItemKind.Text;
}

function documentation(symbol) {
    const markdown = new vscode.MarkdownString();
    markdown.appendCodeblock(ls.labelFor(symbol), 'basiclang');
    if (symbol.description) markdown.appendMarkdown('\n\n' + symbol.description);
    return markdown;
}

function expressionAt(line, column) {
    const chain = /[\p{L}_][\p{L}\p{N}_]*(?:\s*\[[^\]]*\])?(?:\s*\.\s*[\p{L}_][\p{L}\p{N}_]*(?:\s*\[[^\]]*\])?)*/gu;
    const code = ls.codeLine(line);
    for (const match of code.matchAll(chain)) {
        if (column < match.index || column > match.index + match[0].length) continue;
        const words = [...match[0].matchAll(/[\p{L}_][\p{L}\p{N}_]*(?:\s*\[[^\]]*\])?/gu)];
        const selected = words.find(word => column >= match.index + word.index
            && column <= match.index + word.index + word[0].length);
        if (selected) return match[0].slice(0, selected.index + selected[0].length);
    }
}

function activate(context) {
    const selector = { language: 'basiclang' };
    const diagnosticCollection = vscode.languages.createDiagnosticCollection('basiclang');
    const output = vscode.window.createOutputChannel('BasicLang');
    const parsed = new Map();
    const checks = new Map();
    const generations = new Map();
    let sequence = 0;

    function parse(document) {
        const id = document.uri.toString();
        const previous = parsed.get(id);
        if (previous?.version === document.version) return previous.index;
        const index = ls.parseDocument(document.getText(), document.uri.fsPath);
        parsed.set(id, { version: document.version, index });
        return index;
    }

    async function project(document) {
        const current = parse(document);
        const pathKey = value => process.platform === 'win32' ? value.toLowerCase() : value;
        const visited = new Set([pathKey(current.fileName)]);
        const sources = [current];
        // Import resolution is relative to the importing source, not the workspace.
        // Only reachable modules are indexed; files are read without opening editors.
        for (let i = 0; i < sources.length; i++) {
            for (const item of sources[i].imports) {
                const directory = path.dirname(sources[i].fileName);
                try {
                    let sourcePath;
                    if (item.path) sourcePath = path.resolve(directory, item.path.replace(/\.blc$/i, '.bas'));
                    else {
                        const entries = await vscode.workspace.fs.readDirectory(vscode.Uri.file(directory));
                        const names = entries.filter(([name, kind]) => (kind & vscode.FileType.File) &&
                            name.toLowerCase() === (item.name + '.bas').toLowerCase());
                        if (names.length !== 1) continue;
                        sourcePath = path.join(directory, names[0][0]);
                    }
                    const uri = vscode.Uri.file(sourcePath);
                    if (visited.has(pathKey(uri.fsPath))) continue;
                    visited.add(pathKey(uri.fsPath));
                    const open = vscode.workspace.textDocuments.find(doc => pathKey(doc.uri.fsPath) === pathKey(uri.fsPath));
                    if (open) sources.push(parse(open));
                    else {
                        const bytes = await vscode.workspace.fs.readFile(uri);
                        sources.push(ls.parseDocument(Buffer.from(bytes).toString('utf8'), uri.fsPath));
                    }
                }
                catch { /* The imported module may only exist as bytecode. */ }
            }
        }
        return { current, all: sources };
    }

    context.subscriptions.push(
        diagnosticCollection, output,
        vscode.workspace.onDidCloseTextDocument(document => {
            const id = document.uri.toString();
            parsed.delete(id);
            generations.delete(id);
            if (checks.delete(id)) publishDiagnostics();
        }),
        vscode.languages.registerCompletionItemProvider(selector, {
            async provideCompletionItems(document, position) {
                const before = document.lineAt(position.line).text.slice(0, position.character);
                if (inNonCode(before, before.length)) return [];
                const { current, all } = await project(document);
                return ls.completionSymbols(current, all, position.line, before).map(symbol => {
                    const item = new vscode.CompletionItem(symbol.name, completionKind(symbol));
                    item.detail = ls.labelFor(symbol);
                    if (symbol.description) item.documentation = symbol.description;
                    return item;
                });
            }
        }, '.'),
        vscode.languages.registerHoverProvider(selector, {
            async provideHover(document, position) {
                const line = document.lineAt(position.line).text;
                if (inNonCode(line, position.character)) return;
                const expression = expressionAt(line, position.character);
                if (!expression) return;
                const { current, all } = await project(document);
                const symbol = ls.hoverSymbol(current, all, position.line, expression);
                if (symbol) return new vscode.Hover(documentation(symbol));
            }
        }),
        vscode.languages.registerSignatureHelpProvider(selector, {
            async provideSignatureHelp(document, position) {
                const line = document.lineAt(position.line).text;
                if (inNonCode(line, position.character)) return;
                const { current, all } = await project(document);
                const call = ls.signatureAt(current, all, position.line, line.slice(0, position.character));
                if (!call) return;
                const signature = new vscode.SignatureInformation(ls.labelFor(call.symbol), call.symbol.description);
                signature.parameters = call.symbol.parameters.map(parameter => new vscode.ParameterInformation(parameter));
                const help = new vscode.SignatureHelp();
                help.signatures = [signature];
                help.activeSignature = 0;
                help.activeParameter = Math.min(call.activeParameter, Math.max(0, signature.parameters.length - 1));
                return help;
            }
        }, '(', ','),
        vscode.commands.registerCommand('basiclang.run', async () => {
            const document = await activeSource();
            if (!document) return;
            const { command, args } = runtime(context, document.uri);
            const execution = new vscode.ProcessExecution(command, [...args, 'run', document.uri.fsPath], {
                cwd: workingDirectory(document)
            });
            const scope = vscode.workspace.getWorkspaceFolder(document.uri) || vscode.TaskScope.Global;
            const task = new vscode.Task({ type: 'basiclang', file: document.uri.fsPath }, scope,
                'Run ' + path.basename(document.uri.fsPath), 'BasicLang', execution);
            await vscode.tasks.executeTask(task);
        }),
        vscode.commands.registerCommand('basiclang.check', async () => {
            const document = await activeSource();
            if (document) await check(document, true);
        }),
        vscode.workspace.onDidSaveTextDocument(document => {
            scheduleCheck(document);
            // A diagnostic can belong to an imported file rather than its entry program.
            // Recheck open entry files which previously reported an error in this file.
            const id = document.uri.toString();
            for (const [entry, diagnostics] of checks) {
                if (entry === id || !diagnostics.some(diagnostic => vscode.Uri.file(diagnostic.file).toString() === id)) continue;
                const entryDocument = vscode.workspace.textDocuments.find(open => open.uri.toString() === entry);
                if (entryDocument) scheduleCheck(entryDocument);
            }
        }),
        vscode.workspace.onDidOpenTextDocument(document => scheduleCheck(document))
    );

    function publishDiagnostics() {
        diagnosticCollection.clear();
        const byFile = new Map();
        for (const entries of checks.values()) {
            for (const entry of entries) {
                const uri = vscode.Uri.file(entry.file);
                const id = uri.toString();
                if (!byFile.has(id)) byFile.set(id, { uri, diagnostics: [] });
                const { diagnostics } = byFile.get(id);
                const start = new vscode.Position(Math.max(0, entry.line - 1), Math.max(0, entry.column - 1));
                const end = start.translate(0, 1);
                const diagnostic = new vscode.Diagnostic(new vscode.Range(start, end), entry.message, vscode.DiagnosticSeverity.Error);
                diagnostic.source = 'BasicLang';
                if (!diagnostics.some(item => item.message === diagnostic.message && item.range.isEqual(diagnostic.range))) {
                    diagnostics.push(diagnostic);
                }
            }
        }
        for (const entry of byFile.values()) diagnosticCollection.set(entry.uri, entry.diagnostics);
    }

    function eligible(document) {
        return document.languageId === 'basiclang' && document.uri.scheme === 'file' && !document.isDirty;
    }

    function scheduleCheck(document) {
        if (eligible(document) && vscode.workspace.getConfiguration('basiclang', document.uri).get('checkOnSave', true)) {
            void check(document, false);
        }
    }

    function check(document, interactive) {
        if (!eligible(document)) return Promise.resolve();
        const id = document.uri.toString();
        const generation = ++sequence;
        generations.set(id, generation);
        const { command, args } = runtime(context, document.uri);
        return new Promise(resolve => execFile(command, [...args, 'check', document.uri.fsPath],
            { cwd: workingDirectory(document), windowsHide: true, encoding: 'utf8' },
            (error, stdout, stderr) => {
                if (generations.get(id) !== generation) { resolve(); return; }
                const entries = ls.parseDiagnostics(stderr);
                checks.set(id, entries);
                publishDiagnostics();
                if (interactive) {
                    if (entries.length) vscode.window.showWarningMessage('BasicLang reported an error. See the Problems panel.');
                    else if (!error) vscode.window.showInformationMessage('BasicLang check passed.');
                    else {
                        output.appendLine(stderr || error.message);
                        output.show(true);
                        vscode.window.showErrorMessage('Could not check the BasicLang file. See the BasicLang output channel.');
                    }
                }
                resolve();
            }));
    }

    for (const document of vscode.workspace.textDocuments) scheduleCheck(document);

    context.subscriptions.push(
        vscode.debug.registerDebugConfigurationProvider('basiclang', {
            resolveDebugConfiguration(folder, config) {
                if (!config.type && !config.request && !config.name) {
                    const document = vscode.window.activeTextEditor?.document;
                    if (!document || document.languageId !== 'basiclang' || document.uri.scheme !== 'file') return;
                    return { type: 'basiclang', request: 'launch', name: 'Debug BasicLang',
                        program: document.uri.fsPath, cwd: path.dirname(document.uri.fsPath), stopOnEntry: true };
                }
                return config;
            },
            async resolveDebugConfigurationWithSubstitutedVariables(folder, config) {
                if (typeof config.program !== 'string') return config;
                const sourcePath = path.resolve(config.cwd || folder?.uri.fsPath || process.cwd(), config.program);
                const document = vscode.workspace.textDocuments.find(doc => doc.uri.fsPath === sourcePath);
                if (document?.isDirty && !await document.save()) return;
                return config;
            }
        }),
        vscode.debug.registerDebugAdapterDescriptorFactory('basiclang', {
            createDebugAdapterDescriptor(session) {
                const { command, args } = runtime(context, session.workspaceFolder?.uri);
                return new vscode.DebugAdapterExecutable(command, [...args, 'debug-adapter']);
            }
        })
    );
}

module.exports = { activate, deactivate() {} };
