'use strict';

const vscode = require('vscode');
const path = require('node:path');
const { execFile } = require('node:child_process');
const ls = require('./language-service');

function runtime(context, resource) {
    const configured = vscode.workspace.getConfiguration('geobasic', resource).get('runtimePath', '').trim();
    const target = configured || path.join(context.extensionPath, 'runtime', 'geobasic.dll');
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
    if (!document || document.languageId !== 'geobasic' || document.uri.scheme !== 'file') {
        vscode.window.showInformationMessage('Open a saved GeoBasic source file first.');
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
        constant: vscode.CompletionItemKind.Constant,
        module: vscode.CompletionItemKind.Module,
        field: vscode.CompletionItemKind.Field,
        property: vscode.CompletionItemKind.Property,
        routine: vscode.CompletionItemKind.Function,
        variable: vscode.CompletionItemKind.Variable
    })[symbol.kind] || vscode.CompletionItemKind.Text;
}

function documentation(symbol) {
    const markdown = new vscode.MarkdownString();
    markdown.appendCodeblock(ls.routineSignatures(symbol).map(ls.labelFor).join('\n'), 'geobasic');
    if (symbol.description) markdown.appendMarkdown('\n\n' + symbol.description);
    return markdown;
}


function activate(context) {
    const selector = { language: 'geobasic' };
    const diagnosticCollection = vscode.languages.createDiagnosticCollection('geobasic');
    const output = vscode.window.createOutputChannel('GeoBasic');
    const parsed = new Map();
    const compiledMetadata = new Map();
    const modulePaths = new Map();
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

    async function readCompiled(uri, importingDocument) {
        const stat = await vscode.workspace.fs.stat(uri);
        const { command, args } = runtime(context, importingDocument.uri);
        const id = uri.toString();
        const stamp = JSON.stringify([stat.mtime, stat.size, command, args]);
        const cached = compiledMetadata.get(id);
        if (cached?.stamp === stamp) return cached.result;
        const result = new Promise((resolve, reject) => execFile(command,
            [...args, 'symbols', uri.fsPath], {
                cwd: path.dirname(uri.fsPath), windowsHide: true, encoding: 'utf8',
                maxBuffer: 16 * 1024 * 1024, timeout: 15000
            }, (error, stdout) => {
                if (error) return reject(error);
                try { resolve(JSON.parse(stdout)); }
                catch (parseError) { reject(parseError); }
            }));
        compiledMetadata.set(id, { stamp, result });
        try { return await result; }
        catch (error) {
            if (compiledMetadata.get(id)?.result === result) compiledMetadata.delete(id);
            throw error;
        }
    }

    async function moduleSearchDirectories(document) {
        const { command, args } = runtime(context, document.uri);
        const key = JSON.stringify([command, args, process.env.GEOBASIC_MODULE_STORE, process.env.XDG_DATA_HOME]);
        let paths = modulePaths.get(key);
        if (!paths) {
            paths = new Promise(resolve => execFile(command, [...args, 'query-modules', '--paths'], {
                windowsHide: true, encoding: 'utf8', maxBuffer: 1024 * 1024, timeout: 10000
            }, (error, stdout) => {
                if (error) return resolve([]);
                try {
                    const result = JSON.parse(stdout).searchDirectories;
                    return resolve(Array.isArray(result) ? result.filter(directory => typeof directory === 'string') : []);
                } catch {
                    return resolve([]);
                }
            }));
            modulePaths.set(key, paths);
        }
        const result = await paths;
        if (!result.length && modulePaths.get(key) === paths) modulePaths.delete(key);
        return result;
    }

    async function directoryFiles(directory) {
        try {
            const entries = await vscode.workspace.fs.readDirectory(vscode.Uri.file(directory));
            return entries.filter(([, kind]) => kind & vscode.FileType.File).map(([name]) => name);
        } catch (error) {
            if (error.code === 'FileNotFound') return [];
            throw error;
        }
    }

    async function installedModuleNames(document) {
        const names = new Map();
        for (const directory of await moduleSearchDirectories(document)) {
            try {
                for (const file of await directoryFiles(directory)) {
                    if (!/^[\p{L}_][\p{L}\p{N}_]*\.blc$/iu.test(file)) continue;
                    const name = file.slice(0, -4);
                    if (!names.has(name.toLowerCase())) names.set(name.toLowerCase(), name);
                }
            } catch { /* Runtime reports store access failures through diagnostics. */ }
        }
        return [...names.values()];
    }

    async function resolveNamedModule(name, directory, document) {
        const entries = await directoryFiles(directory);
        const selected = ls.namedImportFile(name, entries);
        if (selected) return path.join(directory, selected);
        const matching = extension => entries.some(file => file.toLowerCase() === (name + extension).toLowerCase());
        if (matching('.blc') || matching('.bas')) throw new Error('Ambiguous local module');
        if (ls.bundledModule(name)) return undefined;
        for (const store of await moduleSearchDirectories(document)) {
            const candidates = (await directoryFiles(store)).filter(file => file.toLowerCase() === (name + '.blc').toLowerCase());
            if (candidates.length > 1) throw new Error('Ambiguous installed module');
            if (candidates.length === 1) return path.join(store, candidates[0]);
        }
        return undefined;
    }

    async function project(document) {
        // Resolved import locations belong to this traversal, not the cached index.
        const copyIndex = index => ({ ...index, imports: index.imports.map(item => ({ ...item })) });
        const current = copyIndex(parse(document));
        const pathKey = value => process.platform === 'win32' ? value.toLowerCase() : value;
        const visited = new Map([[pathKey(current.fileName), current]]);
        const sources = [current];
        // Import resolution and compiled-first priority mirror the language runtime.
        for (let i = 0; i < sources.length; i++) {
            for (const item of sources[i].imports) {
                const directory = path.dirname(sources[i].fileName);
                try {
                    let sourcePath;
                    if (item.path) sourcePath = path.resolve(directory, item.path);
                    else {
                        if (!sources[i].name && ls.bundledModule(item.name) &&
                            path.parse(sources[i].fileName).name.toLowerCase() === item.name.toLowerCase()) continue;
                        sourcePath = await resolveNamedModule(item.name, directory, document);
                        if (!sourcePath) {
                            item.unresolved = !ls.bundledModule(item.name);
                            continue;
                        }
                    }
                    const uri = vscode.Uri.file(sourcePath);
                    item.resolvedPath = uri.fsPath;
                    const id = pathKey(uri.fsPath);
                    let indexed = visited.get(id);
                    if (!indexed) {
                        if (path.extname(sourcePath).toLowerCase() === '.blc') {
                            indexed = copyIndex(await readCompiled(uri, document));
                        } else {
                            const open = vscode.workspace.textDocuments.find(doc => pathKey(doc.uri.fsPath) === id);
                            if (open) indexed = copyIndex(parse(open));
                            else {
                                const bytes = await vscode.workspace.fs.readFile(uri);
                                indexed = ls.parseDocument(Buffer.from(bytes).toString('utf8'), uri.fsPath);
                            }
                        }
                        visited.set(id, indexed);
                        sources.push(indexed);
                    }
                    if (!indexed.name || (item.name && item.name.toLowerCase() !== indexed.name.toLowerCase())) {
                        item.unresolved = true;
                    }
                }
                catch { item.unresolved = true; /* Runtime diagnostics report unreadable or invalid artifacts. */ }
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
                const installed = /^\s*Import\s+[\p{L}\p{N}_]*$/iu.test(before)
                    ? await installedModuleNames(document) : [];
                return ls.completionSymbols(current, all, position.line, before, installed).map(symbol => {
                    const item = new vscode.CompletionItem(symbol.name, completionKind(symbol));
                    item.detail = ls.labelFor(symbol);
                    if (symbol.overloads?.length) item.documentation = documentation(symbol);
                    else if (symbol.description) item.documentation = symbol.description;
                    return item;
                });
            }
        }, '.'),
        vscode.languages.registerHoverProvider(selector, {
            async provideHover(document, position) {
                const line = document.lineAt(position.line).text;
                if (inNonCode(line, position.character)) return;
                const expression = ls.expressionAt(line, position.character);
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
                const help = new vscode.SignatureHelp();
                help.signatures = (call.signatures || [call.symbol]).map(symbol => {
                    const signature = new vscode.SignatureInformation(ls.labelFor(symbol), symbol.description);
                    signature.parameters = symbol.parameters.map(parameter => new vscode.ParameterInformation(parameter));
                    return signature;
                });
                help.activeSignature = call.activeSignature ?? 0;
                const active = help.signatures[help.activeSignature];
                help.activeParameter = Math.min(call.activeParameter, Math.max(0, active.parameters.length - 1));
                return help;
            }
        }, '(', ','),
        vscode.commands.registerCommand('geobasic.run', async () => {
            const document = await activeSource();
            if (!document) return;
            const { command, args } = runtime(context, document.uri);
            const execution = new vscode.ProcessExecution(command, [...args, 'run', document.uri.fsPath], {
                cwd: workingDirectory(document)
            });
            const scope = vscode.workspace.getWorkspaceFolder(document.uri) || vscode.TaskScope.Global;
            const task = new vscode.Task({ type: 'geobasic', file: document.uri.fsPath }, scope,
                'Run ' + path.basename(document.uri.fsPath), 'GeoBasic', execution);
            await vscode.tasks.executeTask(task);
        }),
        vscode.commands.registerCommand('geobasic.check', async () => {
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
                diagnostic.source = 'GeoBasic';
                if (!diagnostics.some(item => item.message === diagnostic.message && item.range.isEqual(diagnostic.range))) {
                    diagnostics.push(diagnostic);
                }
            }
        }
        for (const entry of byFile.values()) diagnosticCollection.set(entry.uri, entry.diagnostics);
    }

    function eligible(document) {
        return document.languageId === 'geobasic' && document.uri.scheme === 'file' && !document.isDirty;
    }

    function scheduleCheck(document) {
        if (eligible(document) && vscode.workspace.getConfiguration('geobasic', document.uri).get('checkOnSave', true)) {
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
                    if (entries.length) vscode.window.showWarningMessage('GeoBasic reported an error. See the Problems panel.');
                    else if (!error) vscode.window.showInformationMessage('GeoBasic check passed.');
                    else {
                        output.appendLine(stderr || error.message);
                        output.show(true);
                        vscode.window.showErrorMessage('Could not check the GeoBasic file. See the GeoBasic output channel.');
                    }
                }
                resolve();
            }));
    }

    for (const document of vscode.workspace.textDocuments) scheduleCheck(document);

    context.subscriptions.push(
        vscode.debug.registerDebugConfigurationProvider('geobasic', {
            resolveDebugConfiguration(folder, config) {
                if (!config.type && !config.request && !config.name) {
                    const document = vscode.window.activeTextEditor?.document;
                    if (!document || document.languageId !== 'geobasic' || document.uri.scheme !== 'file') return;
                    return { type: 'geobasic', request: 'launch', name: 'Debug GeoBasic',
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
        vscode.debug.registerDebugAdapterDescriptorFactory('geobasic', {
            createDebugAdapterDescriptor(session) {
                const { command, args } = runtime(context, session.workspaceFolder?.uri);
                return new vscode.DebugAdapterExecutable(command, [...args, 'debug-adapter']);
            }
        })
    );
}

module.exports = { activate, deactivate() {} };
