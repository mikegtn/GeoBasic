'use strict';

// Run in a VS Code extension host with --extensionTestsPath test/host.js.
const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const os = require('node:os');
const path = require('node:path');
const { execFileSync } = require('node:child_process');
const vscode = require('vscode');

async function debuggerSmoke() {
    const directory = await fs.mkdtemp(path.join(os.tmpdir(), 'geobasic-host-'));
    const program = path.join(directory, 'main.bas');
    await fs.writeFile(program, 'Try\n    Throw "debug exception"\nCatch err\n    Print err.Message\nFinally\n    Print "cleanup"\nEnd Try\n', 'utf8');
    let session;
    let timer;
    let resolveStopped;
    let rejectStopped;
    let resolveExited;
    let resolveException;
    const exception = new Promise(resolve => { resolveException = resolve; });
    const exited = new Promise(resolve => { resolveExited = resolve; });
    const stopped = new Promise((resolve, reject) => {
        resolveStopped = resolve;
        rejectStopped = reject;
        timer = setTimeout(() => reject(new Error('Timed out waiting for GeoBasic debugger stop')), 20000);
    });
    // Observe the actual adapter messages arriving in VS Code.
    const tracker = vscode.debug.registerDebugAdapterTrackerFactory('geobasic', {
        createDebugAdapterTracker(debugSession) {
            session = debugSession;
            return {
                onDidSendMessage(message) {
                    if (message.type === 'event' && message.event === 'stopped') {
                        if (message.body.reason === 'exception') resolveException(message.body);
                        else resolveStopped(message.body);
                    }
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
            type: 'geobasic', request: 'launch', name: 'GeoBasic host smoke',
            program, cwd: directory, stopOnEntry: true
        });
        assert.ok(launched, 'VS Code started GeoBasic debugging');
        const event = await stopped;
        assert.equal(event.reason, 'entry');
        const stack = await session.customRequest('stackTrace', { threadId: event.threadId });
        const normalized = value => process.platform === 'win32' ? path.normalize(value).toLowerCase() : path.normalize(value);
        assert.ok(stack.stackFrames.some(frame => normalized(frame.source.path) === normalized(program) && frame.line === 1));
        const scopes = await session.customRequest('scopes', { frameId: stack.stackFrames[0].id });
        assert.ok(scopes.scopes.length > 0, 'VS Code session returned variable scopes');
        await session.customRequest('setExceptionBreakpoints', { filters: ['all'] });
        await session.customRequest('continue', { threadId: event.threadId });
        const exceptionEvent = await Promise.race([exception, new Promise((_, reject) => {
            setTimeout(() => reject(new Error('Timed out waiting for exception breakpoint')), 10000).unref();
        })]);
        const info = await session.customRequest('exceptionInfo', { threadId: exceptionEvent.threadId });
        assert.equal(info.description, 'debug exception');
        const exceptionStack = await session.customRequest('stackTrace', { threadId: exceptionEvent.threadId });
        assert.equal(exceptionStack.stackFrames[0].line, 2);
        console.log('GeoBasic VS Code exception breakpoint and exception details passed');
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

async function workerDebuggerSmoke() {
    const directory = await fs.mkdtemp(path.join(os.tmpdir(), 'geobasic-worker-'));
    const program = path.join(directory, 'worker.bas');
    await fs.writeFile(program, [
        'Class Worker',
        '    Public Function Fetch(value As Integer) As Integer',
        '        Dim doubled = value * 2',
        '        Return doubled',
        '    End Function',
        'End Class',
        'Sub Handler(value As Integer)',
        '    Print value',
        'End Sub',
        'Dim task = New Worker()',
        'Async(task.Fetch(21) As Integer, Handler)'
    ].join('\n'));
    let session;
    const stops = [];
    let resolveStop;
    let resolveExited;
    const exited = new Promise(resolve => { resolveExited = resolve; });
    const nextStop = async () => {
        if (stops.length) return stops.shift();
        let timer;
        try {
            return await Promise.race([
                new Promise(resolve => { resolveStop = resolve; }),
                new Promise((_, reject) => { timer = setTimeout(() => reject(new Error('Timed out waiting for worker breakpoint')), 15000); })
            ]);
        } finally { clearTimeout(timer); }
    };
    const tracker = vscode.debug.registerDebugAdapterTrackerFactory('geobasic', {
        createDebugAdapterTracker(debugSession) {
            session = debugSession;
            return {
                onDidSendMessage(message) {
                    if (message.type !== 'event' || message.event !== 'stopped') return;
                    if (resolveStop) {
                        const resolve = resolveStop;
                        resolveStop = undefined;
                        resolve(message.body);
                    } else stops.push(message.body);
                },
                onExit() { resolveExited(); }
            };
        }
    });
    const document = await vscode.workspace.openTextDocument(program);
    const breakpoint = new vscode.SourceBreakpoint(new vscode.Location(document.uri, new vscode.Position(2, 0)));
    try {
        await vscode.window.showTextDocument(document);
        vscode.debug.addBreakpoints([breakpoint]);
        assert.ok(await vscode.debug.startDebugging(undefined, {
            type: 'geobasic', request: 'launch', name: 'GeoBasic worker debugger smoke', program, cwd: directory
        }));
        const hit = await nextStop();
        assert.equal(hit.reason, 'breakpoint');
        const threads = await session.customRequest('threads', {});
        assert.ok(threads.threads.length >= 2);
        const workerStack = await session.customRequest('stackTrace', { threadId: hit.threadId });
        assert.equal(workerStack.stackFrames[0].line, 3);
        const scope = await session.customRequest('scopes', { frameId: workerStack.stackFrames[0].id });
        const variables = await session.customRequest('variables', { variablesReference: scope.scopes[0].variablesReference });
        assert.ok(variables.variables.some(variable => variable.name === 'value' && variable.value === '21'));
        await session.customRequest('next', { threadId: hit.threadId });
        const stepped = await nextStop();
        assert.equal(stepped.threadId, hit.threadId);
        const stack = await session.customRequest('stackTrace', { threadId: hit.threadId });
        assert.equal(stack.stackFrames[0].line, 4);
        console.log('GeoBasic VS Code worker breakpoint, parameters and stepping passed');
    } finally {
        vscode.debug.removeBreakpoints([breakpoint]);
        if (session) {
            await vscode.debug.stopDebugging(session).catch(() => {});
            let timer;
            await Promise.race([exited, new Promise(resolve => { timer = setTimeout(resolve, 5000); })]);
            clearTimeout(timer);
        }
        tracker.dispose();
        await fs.rm(program, { force: true });
        for (let attempt = 0; ; attempt++) {
            try { await fs.rmdir(directory); break; }
            catch (error) {
                if (attempt === 9 || !['EBUSY', 'EPERM'].includes(error.code)) throw error;
                await new Promise(resolve => setTimeout(resolve, 200));
            }
        }
    }
}

async function optionalLibrariesSmoke(extension) {
    const directory = await fs.mkdtemp(path.join(os.tmpdir(), 'geobasic-optional-'));
    const program = path.join(directory, 'main.bas');
    const compiled = path.join(directory, 'main.blc');
    const runtime = path.join(extension.extensionPath, 'runtime', 'geobasic.dll');
    const lines = [
        'Import Math',
        'Import Inference',
        'Class Service Inherits API',
        '    Public Function Status() As HttpResponse',
        '        Return Me.Get("status")',
        '    End Function',
        'End Class',
        'Function Generate(token As String) As String',
        '    Return Inference.Query("OpenAIResponses", "model", token, "Hello")',
        'End Function',
        'Dim service = New Service()',
        'service.Endpoint = "https://example.invalid/api/"',
        'Print service.Endpoint',
        'Print Math.Pow(3, 2)',
        'Print Math.Hypot(3, 4)',
        'Dim conversation As InferenceConversation = Inference.Conversation("Ollama", "model", "")',
        'Print conversation.TurnCount',
        'Function StreamExample(chat As InferenceConversation) As String?',
        '    Dim streamed = chat.Stream("Question")',
        '    Try',
        '        Return streamed.Read()',
        '    Finally',
        '        streamed.Close()',
        '    End Try',
        'End Function',
        'Function Models(token As String) As JsonValue',
        '    Return Inference.Models("OpenAI", token)',
        'End Function',
        'Function LocalCatalog() As JsonValue',
        '    Return Inference.LocalModels()',
        'End Function',
        'Function LocalPrompt(model As String) As String',
        '    Return Inference.LocalQuery(model, "Hello", "Auto")',
        'End Function',
        'Function LocalAnswer(model As String, messages As JsonValue) As JsonValue',
        '    Return Inference.LocalChat(model, messages, "NPU", 64)',
        'End Function',
        'Function CacheLocalModel(model As String) As JsonValue',
        '    Return Inference.LocalDownload(model, "CPU")',
        'End Function',
        'Function LocalStreaming(model As String, messages As JsonValue) As String?',
        '    Dim streamed = Inference.LocalStream(model, messages, "GPU", 64)',
        '    Try',
        '        Return streamed.Read()',
        '    Finally',
        '        streamed.Close()',
        '    End Try',
        'End Function',
        'Function LocalHardwareStatus() As JsonValue',
        '    Return Inference.LocalHardware()',
        'End Function',
        'Function LocalPrepareProvider(provider As String) As JsonValue',
        '    Return Inference.LocalPrepare(provider)',
        'End Function'
    ];
    try {
        await fs.writeFile(program, lines.join('\n'));
        const doc = await vscode.workspace.openTextDocument(program);
        await vscode.window.showTextDocument(doc);
        const at = (line, fragment) => new vscode.Position(line, lines[line].indexOf(fragment) + fragment.length);
        const math = await vscode.commands.executeCommand('vscode.executeCompletionItemProvider', doc.uri, at(14, 'Math.'));
        assert.ok(math.items.some(item => item.label === 'LinearRegression'));
        const inference = await vscode.commands.executeCommand('vscode.executeSignatureHelpProvider', doc.uri, at(8, 'Inference.Query('));
        assert.ok(inference.signatures.some(signature => signature.label.includes('provider As String')));
        const api = await vscode.commands.executeCommand('vscode.executeCompletionItemProvider', doc.uri, at(11, 'service.'));
        assert.ok(api.items.some(item => item.label === 'ConnectMCP'));
        assert.ok(!api.items.some(item => item.label === 'Call'));
        const conversation = await vscode.commands.executeCommand('vscode.executeCompletionItemProvider', doc.uri, at(16, 'conversation.'));
        assert.ok(conversation.items.some(item => item.label === 'History'));
        assert.ok(conversation.items.some(item => item.label === 'AskJson'));
        const stream = await vscode.commands.executeCommand('vscode.executeCompletionItemProvider', doc.uri, at(20, 'streamed.'));
        assert.ok(stream.items.some(item => item.label === 'Result'));
        const modelDiscovery = await vscode.commands.executeCommand('vscode.executeSignatureHelpProvider', doc.uri, at(26, 'Inference.Models('));
        assert.ok(modelDiscovery.signatures.some(signature => signature.label.includes('token As String')));
        const localCompletion = await vscode.commands.executeCommand('vscode.executeCompletionItemProvider', doc.uri, at(29, 'Inference.'));
        for (const routine of ['LocalHardware', 'LocalPrepare', 'LocalModels', 'LocalDownload', 'LocalQuery', 'LocalChat', 'LocalStream'])
            assert.ok(localCompletion.items.some(item => item.label === routine), routine);
        const localChat = await vscode.commands.executeCommand('vscode.executeSignatureHelpProvider', doc.uri,
            at(35, 'Inference.LocalChat(model, messages, "NPU", '));
        assert.ok(localChat.signatures.some(signature => signature.label.includes('device As String, maxTokens As Integer')));
        const localStream = await vscode.commands.executeCommand('vscode.executeCompletionItemProvider', doc.uri,
            at(43, 'streamed.'));
        assert.ok(localStream.items.some(item => item.label === 'Result'));
        execFileSync('dotnet', [runtime, 'compile', program, compiled], { cwd: directory, windowsHide: true });
        for (const entry of [program, compiled]) {
            const result = execFileSync('dotnet', [runtime, 'run', entry], { cwd: directory, windowsHide: true, encoding: 'utf8' });
            assert.deepEqual(result.trim().split(/\r?\n/), ['https://example.invalid/api/', '9', '5', '0']);
        }
        console.log('GeoBasic VS Code local inference completion and compiled signatures passed');
        console.log('GeoBasic VS Code bundled libraries and inherited API integration passed');
    } finally { await fs.rm(directory, { recursive: true, force: true }); }
}

async function installedModulesSmoke(extension) {
    const directory = await fs.mkdtemp(path.join(os.tmpdir(), 'geobasic-installed-'));
    const previous = process.env.GEOBASIC_MODULE_STORE;
    const store = path.join(directory, 'modules');
    const source = path.join(directory, 'Central.bas');
    const artifact = path.join(directory, 'Central.blc');
    const program = path.join(directory, 'app', 'main.bas');
    const runtime = (...args) => execFileSync('dotnet',
        [path.join(extension.extensionPath, 'runtime', 'geobasic.dll'), ...args],
        { cwd: directory, windowsHide: true, encoding: 'utf8' });
    process.env.GEOBASIC_MODULE_STORE = store;
    try {
        await fs.mkdir(path.dirname(program));
        const compile = async (extra = '') => {
            await fs.writeFile(source, [
                'Module Central',
                'Function DoubleIt(value As Integer) As Integer',
                'Return value * 2',
                'End Function',
                extra,
                'End Module'
            ].join('\n'));
            runtime('compile', source, artifact);
        };
        await compile();
        runtime('install-module', artifact);
        await fs.unlink(source);
        await fs.unlink(artifact);
        const inventory = JSON.parse(runtime('query-modules', '--json'));
        assert.ok(inventory.modules.some(module => module.name === 'Central' && module.kind === 'installed'));
        await fs.writeFile(program, 'Import Central\nPrint Central.DoubleIt(21)\n');
        const doc = await vscode.workspace.openTextDocument(program);
        await vscode.window.showTextDocument(doc);
        const at = (line, text) => new vscode.Position(line, text.length);
        const completion = async (line, text) => (await vscode.commands.executeCommand(
            'vscode.executeCompletionItemProvider', doc.uri, at(line, text))).items;
        assert.ok((await completion(0, 'Import ')).some(item => item.label === 'Central'));
        assert.ok((await completion(1, 'Print Central.')).some(item => item.label === 'DoubleIt'));
        const signature = await vscode.commands.executeCommand('vscode.executeSignatureHelpProvider', doc.uri,
            at(1, 'Print Central.DoubleIt('));
        assert.match(signature.signatures[0].label, /value As Integer.*As Integer/);
        assert.equal(runtime('run', program).trim(), '42');
        await compile('Function NewRoutine() As String\nReturn "updated"\nEnd Function');
        runtime('update-module', artifact);
        assert.ok((await completion(1, 'Print Central.')).some(item => item.label === 'NewRoutine'));
        runtime('remove-module', 'Central');
        assert.ok(!(await completion(0, 'Import ')).some(item => item.label === 'Central'));
        console.log('GeoBasic VS Code installed module discovery, metadata, update and removal passed');
    } finally {
        if (previous === undefined) delete process.env.GEOBASIC_MODULE_STORE;
        else process.env.GEOBASIC_MODULE_STORE = previous;
        await fs.rm(directory, { recursive: true, force: true });
    }
}

async function compiledModulesSmoke(extension) {
    const directory = await fs.mkdtemp(path.join(os.tmpdir(), 'geobasic-symbols-'));
    const here = name => path.join(directory, name);
    const compile = name => execFileSync('dotnet', [
        path.join(extension.extensionPath, 'runtime', 'geobasic.dll'), 'compile', here(name + '.bas'), here(name + '.blc')
    ], { cwd: directory, windowsHide: true });
    try {
        await fs.writeFile(here('Stops.bas'), [
            'Module Stops',
            '    Class Place',
            '        Public Property Name As String',
            '        Public Sub New(name As String)',
            '            Me.Name = name',
            '        End Sub',
            '    End Class',
            'End Module'
        ].join('\n'));
        compile('Stops');
        await fs.unlink(here('Stops.bas'));
        await fs.writeFile(here('Routes.bas'), [
            'Module Routes',
            '    Import Stops',
            '    Function CreatePlace(name As String) As Stops.Place',
            '        Return New Stops.Place(name)',
            '    End Function',
            'End Module'
        ].join('\n'));
        compile('Routes');
        await fs.unlink(here('Routes.bas'));
        await fs.writeFile(here('main.bas'), [
            'Import Routes',
            'Dim place = Routes.CreatePlace("Bath")',
            'Print place.Name',
            'Dim label = "Bath"',
            'Print label.Len()',
            'Dim values = New Integer[2]',
            'Dim expanded = values.Append(4)',
            'Print expanded.Length'
        ].join('\n'));
        const doc = await vscode.workspace.openTextDocument(here('main.bas'));
        await vscode.window.showTextDocument(doc);
        const position = (line, character) => new vscode.Position(line, character);
        const complete = async (line, character) => (await vscode.commands.executeCommand(
            'vscode.executeCompletionItemProvider', doc.uri, position(line, character))).items;
        const hover = async (line, character) => (await vscode.commands.executeCommand(
            'vscode.executeHoverProvider', doc.uri, position(line, character)))
            .flatMap(item => item.contents.map(content => String(content.value || content))).join('\n');
        const signature = (line, character) => vscode.commands.executeCommand(
            'vscode.executeSignatureHelpProvider', doc.uri, position(line, character));
        assert.ok((await complete(1, 19)).some(item => item.label === 'CreatePlace' && item.kind === vscode.CompletionItemKind.Function));
        assert.ok((await complete(2, 12)).some(item => item.label === 'Name' && item.kind === vscode.CompletionItemKind.Property));
        assert.match(await hover(2, 14), /Name As String/);
        assert.ok((await signature(1, 31)).signatures[0].label.includes('name As String'));
        assert.ok((await complete(4, 12)).some(item => item.label === 'Len' && item.kind === vscode.CompletionItemKind.Function));
        assert.match(await hover(4, 14), /Len\(\) As Integer/);
        assert.ok((await complete(6, 22)).some(item => item.label === 'Append' && item.kind === vscode.CompletionItemKind.Function));
        assert.match(await hover(6, 24), /ArrayAppend/);
        assert.ok((await signature(6, 29)).signatures[0].label.includes('value As Integer'));
        assert.ok((await complete(7, 15)).some(item => item.label === 'Concat' && item.kind === vscode.CompletionItemKind.Function));

        // A newly created source file must not silently override the compiled import.
        await fs.writeFile(here('Routes.bas'), 'Module Routes\nFunction SourceOnly() As Integer\nReturn 1\nEnd Function\nEnd Module');
        const compiledMembers = await complete(1, 19);
        assert.ok(compiledMembers.some(item => item.label === 'CreatePlace'));
        assert.ok(!compiledMembers.some(item => item.label === 'SourceOnly' && item.kind === vscode.CompletionItemKind.Function));
        const edit = new vscode.WorkspaceEdit();
        edit.replace(doc.uri, doc.lineAt(0).range, 'Import "Routes.bas"');
        assert.ok(await vscode.workspace.applyEdit(edit));
        const sourceMembers = await complete(1, 19);
        assert.ok(sourceMembers.some(item => item.label === 'SourceOnly' && item.kind === vscode.CompletionItemKind.Function));
        assert.ok(!sourceMembers.some(item => item.label === 'CreatePlace' && item.kind === vscode.CompletionItemKind.Function));
        await vscode.workspace.saveAll(false);
    } finally {
        for (const name of ['Stops.bas', 'Stops.blc', 'Routes.bas', 'Routes.blc', 'main.bas']) {
            await fs.rm(here(name), { force: true });
        }
        for (let attempt = 0; ; attempt++) {
            try { await fs.rmdir(directory); break; }
            catch (error) {
                if (attempt === 9 || !['EBUSY', 'EPERM'].includes(error.code)) throw error;
                await new Promise(resolve => setTimeout(resolve, 200));
            }
        }
    }
}

async function genericModuleSmoke(extension) {
    const directory = await fs.mkdtemp(path.join(os.tmpdir(), 'geobasic-generics-'));
    const modulePath = path.join(directory, 'Boxes.bas');
    const artifact = path.join(directory, 'Boxes.blc');
    const program = path.join(directory, 'main.bas');
    try {
        await fs.writeFile(modulePath, [
            'Module Boxes',
            'Class Box(Of T)',
            '    Public Property Value As T',
            '    Public Sub New(value As T)',
            '        Me.Value = value',
            '    End Sub',
            '    Public Function Convert(Of U)(value As U) As U',
            '        Return value',
            '    End Function',
            'End Class',
            'Function Identity(Of T)(value As T) As T',
            '    Return value',
            'End Function',
            'End Module'
        ].join('\n'));
        execFileSync('dotnet', [path.join(extension.extensionPath, 'runtime', 'geobasic.dll'),
            'compile', modulePath, artifact], { cwd: directory, windowsHide: true });
        await fs.unlink(modulePath);
        await fs.writeFile(program, [
            'Import Boxes',
            'Dim boxed = New Boxes.Box(Of String)("Bath")',
            'Print boxed.Value',
            'Dim selected = Boxes.Identity(Of Integer)(42)',
            'Dim list = New List(Of String)()',
            'list.Add(boxed.Value)',
            'Dim map = New Dictionary(Of String,Integer)()',
            'map.Add("Bath", selected)',
            'Dim empty = New Integer[0]',
            'Print empty.Len',
            'Dim converted = boxed.Convert(42)',
            'Print converted.Abs()',
            'Dim another = New Boxes.Box(42)',
            'Print another.Value',
            'For Each word In list',
            '    Print word.Len()',
            'Next word',
            'For Each pair In map',
            '    Print pair.Key',
            '    Print pair.Value',
            'Next pair',
            'Dim inferred = Boxes.Identity("Bath")',
            'Print inferred.Len()'
        ].join('\n'));
        const doc = await vscode.workspace.openTextDocument(program);
        await vscode.window.showTextDocument(doc);
        const at = (line, character) => new vscode.Position(line, character);
        const hover = async (line, character) => (await vscode.commands.executeCommand(
            'vscode.executeHoverProvider', doc.uri, at(line, character)))
            .flatMap(item => item.contents.map(content => String(content.value || content))).join('\n');
        const completion = await vscode.commands.executeCommand('vscode.executeCompletionItemProvider', doc.uri, at(2, 12));
        assert.ok(completion.items.some(item => item.label === 'Value' && item.kind === vscode.CompletionItemKind.Property));
        assert.match(await hover(2, 14), /Value As String/);
        const genericSignature = await vscode.commands.executeCommand('vscode.executeSignatureHelpProvider', doc.uri,
            at(3, doc.lineAt(3).text.indexOf('(42)') + 1));
        assert.ok(genericSignature.signatures[0].label.includes('value As Integer'));
        const dictionarySignature = await vscode.commands.executeCommand('vscode.executeSignatureHelpProvider', doc.uri, at(7, 8));
        assert.ok(dictionarySignature.signatures[0].label.includes('key As String, value As Integer'));
        assert.match(await hover(9, 13), /Len As Integer\?/);
        const inferredMethod = await vscode.commands.executeCommand('vscode.executeSignatureHelpProvider', doc.uri,
            at(10, doc.lineAt(10).text.indexOf('(42)') + 3));
        assert.match(inferredMethod.signatures[0].label, /Convert\(Of Integer\)\(value As Integer\) As Integer/);
        assert.match(await hover(10, doc.lineAt(10).text.indexOf('Convert') + 1), /Convert\(Of Integer\)/);
        assert.match(await hover(11, doc.lineAt(11).text.indexOf('converted') + 2), /converted As Integer/);
        const inferredConstructor = await vscode.commands.executeCommand('vscode.executeSignatureHelpProvider', doc.uri,
            at(12, doc.lineAt(12).text.indexOf('(42)') + 3));
        assert.match(inferredConstructor.signatures[0].label, /New Box\(Of Integer\)\(value As Integer\)/);
        assert.match(await hover(13, doc.lineAt(13).text.indexOf('Value') + 1), /Value As Integer/);
        const loopCompletion = await vscode.commands.executeCommand('vscode.executeCompletionItemProvider', doc.uri,
            at(15, doc.lineAt(15).text.indexOf('Len')));
        assert.ok(loopCompletion.items.some(item => item.label === 'Len' && item.kind === vscode.CompletionItemKind.Function));
        assert.match(await hover(18, doc.lineAt(18).text.indexOf('Key') + 1), /Key As String/);
        assert.match(await hover(19, doc.lineAt(19).text.indexOf('Value') + 1), /Value As Integer/);
        assert.match(await hover(22, doc.lineAt(22).text.indexOf('inferred') + 1), /inferred As String/);
    } finally {
        for (const file of [modulePath, artifact, program]) await fs.unlink(file).catch(() => {});
        await fs.rmdir(directory).catch(() => {});
    }
}

async function constrainedDispatchSmoke(extension) {
    const directory = await fs.mkdtemp(path.join(os.tmpdir(), 'geobasic-constraints-'));
    const modulePath = path.join(directory, 'Contracts.bas');
    const artifact = path.join(directory, 'Contracts.blc');
    const program = path.join(directory, 'main.bas');
    const runtime = path.join(extension.extensionPath, 'runtime', 'geobasic.dll');
    try {
        await fs.writeFile(modulePath, [
            'Module Contracts',
            'Interface INamed',
            '    Function Name() As String',
            'End Interface',
            'Interface IReader(Of T)',
            '    Function Read() As T',
            '    Function Echo(Of U As Class)(value As U) As U',
            'End Interface',
            'Interface IExtended(Of T) Inherits IReader(Of T)',
            'End Interface',
            'Class Named Implements INamed',
            '    Public Function Name() As String',
            '        Return "compiled"',
            '    End Function',
            'End Class',
            'Abstract Class Base(Of T)',
            '    Protected payload As T',
            '    Protected Sub New(value As T)',
            '        Me.payload = value',
            '    End Sub',
            '    Public Function Read() As T',
            '        Return Me.payload',
            '    End Function',
            '    Public Abstract Function Echo(Of U As Class)(value As U) As U',
            'End Class',
            'Class Reader Inherits Base(Of Integer) Implements IExtended(Of Integer)',
            '    Public Sub New()',
            '        MyBase.New(7)',
            '    End Sub',
            '    Public Overrides Function Echo(Of V As Class)(value As V) As V',
            '        Return value',
            '    End Function',
            'End Class',
            'Function Caption(Of S As INamed)(value As S) As String',
            '    Return value.Name()',
            'End Function',
            'End Module'
        ].join('\n'));
        execFileSync('dotnet', [runtime, 'compile', modulePath, artifact], { cwd: directory, windowsHide: true });
        await fs.unlink(modulePath);
        const lines = [
            'Import Contracts',
            'Dim named = New Contracts.Named()',
            'Dim proxy As Contracts.IExtended(Of Integer) = New Contracts.Reader()',
            'Dim result = proxy.Echo(named)',
            'Print result.Name()',
            'Print proxy.Read()',
            'Print Contracts.Caption(named)',
            'Dim viaBase As Contracts.Base(Of Integer) = New Contracts.Reader()',
            'Dim mirrored = viaBase.Echo(named)',
            'Print mirrored.Name()',
            'Function Local(Of T As Contracts.INamed)(value As T) As String',
            '    Return value.Name()',
            'End Function'
        ];
        await fs.writeFile(program, lines.join('\n'));
        const result = execFileSync('dotnet', [runtime, 'run', program], { cwd: directory, windowsHide: true, encoding: 'utf8' });
        assert.deepEqual(result.trim().split(/\r?\n/), ['compiled', '7', 'compiled', 'compiled']);
        const doc = await vscode.workspace.openTextDocument(program);
        await vscode.window.showTextDocument(doc);
        const at = (line, text, offset = 0) => new vscode.Position(line, lines[line].indexOf(text) + offset);
        const complete = async (line, text) => (await vscode.commands.executeCommand(
            'vscode.executeCompletionItemProvider', doc.uri, at(line, text))).items;
        const hover = async (line, text) => (await vscode.commands.executeCommand(
            'vscode.executeHoverProvider', doc.uri, at(line, text, 1)))
            .flatMap(item => item.contents.map(content => String(content.value || content))).join('\n');
        const signature = async (line, text, offset = 0) => (await vscode.commands.executeCommand(
            'vscode.executeSignatureHelpProvider', doc.uri, at(line, text, offset))).signatures[0].label;
        const members = await complete(3, 'Echo');
        assert.ok(members.some(item => item.label === 'Read' && item.kind === vscode.CompletionItemKind.Function));
        assert.ok(members.some(item => item.label === 'Echo' && item.kind === vscode.CompletionItemKind.Function));
        assert.match(await signature(3, '(named)', 1), /Echo\(Of U As Class\)/);
        assert.match(await signature(3, '(named)', 6), /Echo\(Of Contracts.Named\)/);
        assert.match(await hover(4, 'Name'), /Name\(\) As String/);
        assert.match(await hover(5, 'Read'), /Read\(\) As Integer/);
        assert.match(await signature(6, '(named)', 1), /Caption\(Of S As INamed\)/);
        assert.match(await hover(8, 'Echo'), /Abstract Echo\(Of Contracts.Named\)/);
        assert.ok((await complete(11, 'Name')).some(item => item.label === 'Name' && item.kind === vscode.CompletionItemKind.Function));
    } finally {
        for (const file of [modulePath, artifact, program]) await fs.unlink(file).catch(() => {});
        await fs.rmdir(directory).catch(() => {});
    }
}

async function asyncSmoke(extension) {
    const directory = await fs.mkdtemp(path.join(os.tmpdir(), 'geobasic-async-'));
    const modulePath = path.join(directory, 'Workers.bas');
    const artifact = path.join(directory, 'Workers.blc');
    const program = path.join(directory, 'main.bas');
    const runtime = path.join(extension.extensionPath, 'runtime', 'geobasic.dll');
    try {
        await fs.writeFile(modulePath, [
            'Module Workers',
            'Function Fetch(value As Integer) As Integer',
            '    Return value',
            'End Function',
            'Class Worker',
            '    Public Function Fetch(value As Integer) As Integer',
            '        Return value * 2',
            '    End Function',
            'End Class',
            'End Module'
        ].join('\n'));
        execFileSync('dotnet', [runtime, 'compile', modulePath, artifact], { cwd: directory, windowsHide: true });
        await fs.unlink(modulePath);
        await fs.writeFile(program, [
            'Import Workers',
            'Class Receiver',
            '    Public Sub Done(value As Integer?)',
            '        Print value',
            '    End Sub',
            'End Class',
            'Dim target = New Receiver()',
            'Dim worker = New Workers.Worker()',
            'Async(Workers.Fetch(42) As Integer?, target.Done)',
            'Wait(worker.Fetch(21) As Integer?, target.Done, Seconds(5))'
        ].join('\n'));
        const doc = await vscode.workspace.openTextDocument(program);
        await vscode.window.showTextDocument(doc);
        const line = doc.lineAt(8).text;
        const at = character => new vscode.Position(8, character);
        const sender = await vscode.commands.executeCommand('vscode.executeCompletionItemProvider', doc.uri, at(line.indexOf('Fetch')));
        assert.ok(sender.items.some(item => item.label === 'Fetch' && item.kind === vscode.CompletionItemKind.Function));
        const memberLine = doc.lineAt(9).text;
        const instanceSender = await vscode.commands.executeCommand('vscode.executeCompletionItemProvider', doc.uri,
            new vscode.Position(9, memberLine.indexOf('Fetch')));
        assert.ok(instanceSender.items.some(item => item.label === 'Fetch' && item.kind === vscode.CompletionItemKind.Function));
        const senderSignature = await vscode.commands.executeCommand('vscode.executeSignatureHelpProvider', doc.uri,
            new vscode.Position(9, memberLine.indexOf('21')));
        assert.ok(senderSignature.signatures[0].label.includes('Fetch(value As Integer)'));
        const waitSignature = await vscode.commands.executeCommand('vscode.executeSignatureHelpProvider', doc.uri,
            new vscode.Position(9, memberLine.indexOf('Seconds')));
        assert.ok(waitSignature.signatures[0].label.includes('timeout As Duration'));
        assert.equal(waitSignature.activeParameter, 2);
        const handler = await vscode.commands.executeCommand('vscode.executeCompletionItemProvider', doc.uri, at(line.indexOf('Done')));
        assert.ok(handler.items.some(item => item.label === 'Done' && item.kind === vscode.CompletionItemKind.Function));
        const signature = await vscode.commands.executeCommand('vscode.executeSignatureHelpProvider', doc.uri, at(line.indexOf(',') + 2));
        assert.ok(signature.signatures[0].label.includes('Async('));
        assert.equal(signature.activeParameter, 1);
        const hover = await vscode.commands.executeCommand('vscode.executeHoverProvider', doc.uri, at(2));
        assert.ok(hover.some(item => item.contents.some(content => String(content.value || content).includes('completion handler'))));
        const output = execFileSync('dotnet', [runtime, 'run', program], { cwd: directory, windowsHide: true, encoding: 'utf8' });
        assert.equal(output.replace(/\r\n/g, '\n'), '42\n42\n');
    } finally {
        for (const file of [modulePath, artifact, program]) await fs.unlink(file).catch(() => {});
        await fs.rmdir(directory).catch(() => {});
    }
}

async function typedJsonSmoke(extension) {
    const directory = await fs.mkdtemp(path.join(os.tmpdir(), 'geobasic-typed-json-'));
    const modulePath = path.join(directory, 'Models.bas');
    const artifact = path.join(directory, 'Models.blc');
    const program = path.join(directory, 'main.bas');
    const runtime = path.join(extension.extensionPath, 'runtime', 'geobasic.dll');
    try {
        await fs.writeFile(modulePath, [
            'Module Models',
            'Class Place',
            '    Public Property Name As String',
            '    Public Property Scores As List(Of Integer)',
            'End Class',
            'End Module'
        ].join('\n'));
        execFileSync('dotnet', [runtime, 'compile', modulePath, artifact], { cwd: directory, windowsHide: true });
        await fs.unlink(modulePath);
        await fs.writeFile(program, [
            'Import Models',
            'Sub Completed(value As Models.Place)',
            '    Print value.Name',
            'End Sub',
            'Dim raw = "{""Name"":""Bath"",""Scores"":[7,9]}"',
            'Dim item = JsonDeserialize(Of Models.Place)(raw)',
            'Print item.Name',
            'Dim second = raw.JsonDeserialize(Of Models.Place)()',
            'Print second.Scores[1]',
            'Print JsonDeserialize(Of Models.Place)(item.JsonSerialize()).Name',
            'Async(JsonDeserialize(Of Models.Place)(raw) As Models.Place, Completed)'
        ].join('\n'));
        const doc = await vscode.workspace.openTextDocument(program);
        await vscode.window.showTextDocument(doc);
        const at = (line, token, offset = 0) => new vscode.Position(line, doc.lineAt(line).text.indexOf(token) + offset);
        const completion = async (line, token, offset = 0) => (await vscode.commands.executeCommand(
            'vscode.executeCompletionItemProvider', doc.uri, at(line, token, offset))).items;
        assert.ok((await completion(5, 'Models.', 'Models.'.length)).some(item => item.label === 'Place'));
        assert.ok((await completion(6, 'Name')).some(item => item.label === 'Name' && item.kind === vscode.CompletionItemKind.Property));
        assert.ok((await completion(7, 'JsonDeserialize')).some(item => item.label === 'JsonDeserialize' && item.kind === vscode.CompletionItemKind.Function));
        assert.ok((await completion(10, 'Completed')).some(item => item.label === 'Completed'));
        const signature = await vscode.commands.executeCommand('vscode.executeSignatureHelpProvider', doc.uri, at(5, '(raw)', 1));
        assert.match(signature.signatures[0].label, /JsonDeserialize\(Of Models\.Place\).* As Models\.Place/);
        const hover = await vscode.commands.executeCommand('vscode.executeHoverProvider', doc.uri, at(6, 'item', 1));
        assert.ok(hover.some(item => item.contents.some(content => String(content.value || content).includes('item As Models.Place'))));
        const output = execFileSync('dotnet', [runtime, 'run', program], { cwd: directory, windowsHide: true, encoding: 'utf8' });
        assert.equal(output.replace(/\r\n/g, '\n'), 'Bath\n9\nBath\nBath\n');
    } finally {
        for (const file of [modulePath, artifact, program]) await fs.unlink(file).catch(() => {});
        await fs.rmdir(directory).catch(() => {});
    }
}

async function transactionSmoke(extension) {
    const directory = await fs.mkdtemp(path.join(os.tmpdir(), 'geobasic-transaction-'));
    const program = path.join(directory, 'transaction.bas');
    const compiled = path.join(directory, 'transaction.blc');
    const runtime = path.join(extension.extensionPath, 'runtime', 'geobasic.dll');
    const lines = [
        'Dim value = 1',
        'Transaction',
        '    Dim pending = 2',
        '    value = pending',
        '    Print pending',
        'End Transaction',
        'Print value'
    ];
    try {
        await fs.writeFile(program, lines.join('\n'));
        const doc = await vscode.workspace.openTextDocument(program);
        await vscode.window.showTextDocument(doc);
        const hover = await vscode.commands.executeCommand('vscode.executeHoverProvider', doc.uri,
            new vscode.Position(1, 3));
        assert.ok(hover.some(item => item.contents.some(content => String(content.value || content).includes('buffered Print output'))));
        const inside = await vscode.commands.executeCommand('vscode.executeCompletionItemProvider', doc.uri,
            new vscode.Position(4, '    Print '.length));
        assert.ok(inside.items.some(item => item.label === 'pending'));
        const outside = await vscode.commands.executeCommand('vscode.executeCompletionItemProvider', doc.uri,
            new vscode.Position(6, 'Print '.length));
        assert.ok(!outside.items.some(item => item.label === 'pending'));
        execFileSync('dotnet', [runtime, 'compile', program, compiled], { cwd: directory, windowsHide: true });
        for (const entry of [program, compiled]) {
            const result = execFileSync('dotnet', [runtime, 'run', entry], { cwd: directory, windowsHide: true, encoding: 'utf8' });
            assert.deepEqual(result.trim().split(/\r?\n/), ['2', '2']);
        }
        console.log('GeoBasic VS Code transaction scope, contextual help and bytecode integration passed');
    } finally {
        await fs.unlink(compiled).catch(() => {});
        await fs.unlink(program).catch(() => {});
        await fs.rmdir(directory).catch(() => {});
    }
}

async function databaseSmoke(extension) {
    const directory = await fs.mkdtemp(path.join(os.tmpdir(), 'geobasic-database-'));
    const program = path.join(directory, 'database.bas');
    const compiled = path.join(directory, 'database.blc');
    const runtime = path.join(extension.extensionPath, 'runtime', 'geobasic.dll');
    const lines = [
        'Class Station',
        '    Public Code As String',
        '    Public Name As String?',
        'End Class',
        'Dim db = New Database("SQLite", "Data Source=:memory:")',
        'db.Open()',
        'db.ExecuteSql("CREATE TABLE stations (code TEXT, name TEXT)")',
        'Dim station = New Station()',
        'station.Code = "BRI"',
        'Transaction',
        '    db.Insert("stations", station)',
        'End Transaction',
        'Dim query = New DBQuery("stations")',
        'Dim rows = db.Select(Of Station[])(query)',
        'Print rows[0].Code',
        'Print rows[0].Name = Nothing',
        'Dim code = New DBExpr("code")',
        'Dim predicate = code.Compare("=", New DBValue("BRI")).And(New DBExpr("name").IsNull())',
        'Dim grouped = query.Where(predicate).GroupBy("code").Aggregate("COUNT", "*", "Total")',
        'Print db.SelectOne(Of Integer)(grouped)',
        'Dim ordering = New DBWindow().OrderBy("code")',
        'Dim ranked = query.ProjectAs("code", "Code").Window("ROW_NUMBER", "*", "Place", ordering)',
        'Dim report = New DBQuery("ranked").With("ranked", ranked).ProjectAs("Code", "Code")',
        'Print db.Count(report.Union(query.ProjectAs("code", "Code")))',
        'Dim window = New UIWindow("Report", "Headless")',
        'Dim grid = New UIElement("DataGrid")',
        'window.Add(grid)',
        'grid.BindQuery(db, report, Seconds(1))',
        'window.Show()',
        'Print CsvRows(grid.Data)',
        'window.Close()',
        'db.Close()'
    ];
    try {
        await fs.writeFile(program, lines.join('\n'));
        const doc = await vscode.workspace.openTextDocument(program);
        await vscode.window.showTextDocument(doc);
        const completion = await vscode.commands.executeCommand('vscode.executeCompletionItemProvider', doc.uri,
            new vscode.Position(14, 'Print rows[0].'.length));
        assert.ok(completion.items.some(item => item.label === 'Code'));
        assert.ok(completion.items.some(item => item.label === 'Name'));
        const help = await vscode.commands.executeCommand('vscode.executeHoverProvider', doc.uri,
            new vscode.Position(13, 'Dim rows = db.Sel'.length));
        assert.ok(help.some(item => item.contents.some(content => String(content.value || content).includes('Select'))));
        const expressionCompletion = await vscode.commands.executeCommand('vscode.executeCompletionItemProvider', doc.uri,
            new vscode.Position(17, 'Dim predicate = code.'.length));
        assert.ok(expressionCompletion.items.some(item => item.label === 'Compare'));
        assert.ok(expressionCompletion.items.some(item => item.label === 'And'));
        const groupedCompletion = await vscode.commands.executeCommand('vscode.executeCompletionItemProvider', doc.uri,
            new vscode.Position(18, 'Dim grouped = query.'.length));
        assert.ok(groupedCompletion.items.some(item => item.label === 'GroupBy'));
        assert.ok(groupedCompletion.items.some(item => item.label === 'Aggregate'));
        assert.ok(groupedCompletion.items.some(item => item.label === 'With'));
        assert.ok(groupedCompletion.items.some(item => item.label === 'Union'));
        const windowCompletion = await vscode.commands.executeCommand('vscode.executeCompletionItemProvider', doc.uri,
            new vscode.Position(20, 'Dim ordering = New DBWindow().'.length));
        assert.ok(windowCompletion.items.some(item => item.label === 'RowsBetween'));
        const bindLine = lines.findIndex(line => line.startsWith('grid.BindQuery'));
        const binding = await vscode.commands.executeCommand('vscode.executeSignatureHelpProvider', doc.uri,
            new vscode.Position(bindLine, lines[bindLine].indexOf('report') + 'report'.length));
        assert.ok(binding.signatures.some(signature => signature.label.includes('query As DBQuery')));
        execFileSync('dotnet', [runtime, 'compile', program, compiled], { cwd: directory, windowsHide: true });
        for (const entry of [program, compiled]) {
            const result = execFileSync('dotnet', [runtime, 'run', entry], { cwd: directory, windowsHide: true, encoding: 'utf8' });
            assert.deepEqual(result.trim().split(/\r?\n/), ['BRI', 'True', '1', '1', '1']);
        }
        console.log('GeoBasic VS Code SQLite expressions, analytical queries, UI query binding and bytecode integration passed');
    } finally {
        await fs.unlink(compiled).catch(() => {});
        await fs.unlink(program).catch(() => {});
        await fs.rmdir(directory).catch(() => {});
    }
}

async function editableDatabaseSmoke(extension) {
    const directory = await fs.mkdtemp(path.join(os.tmpdir(), 'geobasic-editable-grid-'));
    const program = path.join(directory, 'editable.bas');
    const compiled = path.join(directory, 'editable.blc');
    const runtime = path.join(extension.extensionPath, 'runtime', 'geobasic.dll');
    const lines = [
        'Dim db = New Database("SQLite", "Data Source=:memory:")',
        'db.Open()',
        'Dim schema = New DBTable("stations").Column("code", "String", False, 3).Column("platforms", "Integer").PrimaryKey("code")',
        'db.CreateTable(schema)',
        'Dim values = New Dictionary(Of String,DBValue)()',
        'values.Add("code", New DBValue("BRI"))',
        'values.Add("platforms", New DBValue(3))',
        'db.Insert("stations", values)',
        'Dim query = New DBQuery("stations").ProjectAs("code", "Code").ProjectAs("platforms", "Platforms").OrderBy("code")',
        'Dim window = New UIWindow("Stations", "Headless")',
        'Dim grid = New UIElement("DataGrid", "stations")',
        'window.Add(grid)',
        'grid.BindEditableQuery(db, query, schema, Split("Platforms", ","), Seconds(1))',
        'window.Show()',
        'Print grid.Editable',
        'Dim edit = grid.ProposeEdit(0, 1, "5")',
        'Print edit.ColumnName',
        'Print edit.OldValue.ToInt()',
        'Transaction',
        '    Print grid.CommitEdit(edit)',
        'End Transaction',
        'window.Refresh()',
        'Print CsvCell(grid.Data, 0, 1)',
        'Dim rolledBack = grid.ProposeEdit(0, 1, "9")',
        'Try',
        '    Transaction',
        '        grid.CommitEdit(rolledBack)',
        '        Throw "rollback"',
        '    End Transaction',
        'Catch err',
        '    Print err.Message',
        'End Try',
        'window.Refresh()',
        'Print CsvCell(grid.Data, 0, 1)',
        'Dim form = New UIElement("StackPanel", "form")',
        'Dim input = New UIElement("TextBox", "platforms")',
        'form.Add(input)',
        'window.Add(form)',
        'Dim fields = New Dictionary(Of String,String)()',
        'fields.Add("platforms", "Platforms")',
        'grid.SelectedIndex = 0',
        'form.BindForm(grid, fields)',
        'window.Refresh()',
        'Print form.FormMode',
        'input.Text = "7"',
        'Print form.FormDirty',
        'Transaction',
        '    Print form.CommitForm()',
        'End Transaction',
        'window.Refresh()',
        'form.ReloadForm()',
        'Print input.Text',
        'Dim addition = grid.ProposeInsert()',
        'values["code"] = New DBValue("BTH")',
        'values["platforms"] = New DBValue(2)',
        'Print grid.InsertRecord(addition, values)',
        'window.Refresh()',
        'Print CsvRows(grid.Data)',
        'Dim deletion = grid.ProposeDelete(1)',
        'Print grid.DeleteRecord(deletion)',
        'window.Refresh()',
        'Print CsvRows(grid.Data)',
        'window.Close()',
        'Print db.SupportsFormulaEvaluation',
        'If db.SupportsFormulaEvaluation Then',
        '    db.Recalculate()',
        '    db.CreateWorksheet("Stations", Split("Name,Platforms", ","))',
        '    db.SetArrayFormula("Stations", "C2:C4", "=B2:B4*2")',
        'End If',
        'db.Close()'
    ];
    try {
        await fs.writeFile(program, lines.join('\n'));
        const doc = await vscode.workspace.openTextDocument(program);
        await vscode.window.showTextDocument(doc);
        const at = (prefix, fragment) => {
            const index = lines.findIndex(line => line.startsWith(prefix));
            assert.ok(index >= 0);
            return new vscode.Position(index, lines[index].indexOf(fragment) + fragment.length);
        };
        const completion = await vscode.commands.executeCommand('vscode.executeCompletionItemProvider', doc.uri,
            at('Print grid.Editable', 'grid.'));
        for (const member of ['Editable', 'EditableColumns', 'BindEditableQuery', 'ProposeEdit', 'CommitEdit',
            'ProposeInsert', 'ProposeDelete', 'InsertRecord', 'DeleteRecord', 'BindForm', 'BindDetail']) {
            assert.ok(completion.items.some(item => item.label === member), member);
        }
        const editCompletion = await vscode.commands.executeCommand('vscode.executeCompletionItemProvider', doc.uri,
            at('Print edit.ColumnName', 'edit.'));
        for (const member of ['RowIndex', 'ColumnIndex', 'ColumnName', 'OldText', 'OldValue']) {
            assert.ok(editCompletion.items.some(item => item.label === member), member);
        }
        const binding = await vscode.commands.executeCommand('vscode.executeSignatureHelpProvider', doc.uri,
            at('grid.BindEditableQuery', 'schema, '));
        assert.ok(binding.signatures.some(signature => signature.label.includes('editableColumns As String[]')));
        const commit = await vscode.commands.executeCommand('vscode.executeSignatureHelpProvider', doc.uri,
            at('    Print grid.CommitEdit', 'grid.CommitEdit('));
        assert.ok(commit.signatures.some(signature => signature.label.includes('edit As UIEvent')));
        const hover = await vscode.commands.executeCommand('vscode.executeHoverProvider', doc.uri,
            at('Print edit.OldValue', 'OldV'));
        assert.ok(hover.some(item => item.contents.some(content => String(content.value || content).includes('DBValue'))));
        const formBinding = await vscode.commands.executeCommand('vscode.executeSignatureHelpProvider', doc.uri,
            at('form.BindForm', 'grid, '));
        assert.ok(formBinding.signatures.some(signature => signature.label.includes('fields As Dictionary(Of String,String)')));
        const formCompletion = await vscode.commands.executeCommand('vscode.executeCompletionItemProvider', doc.uri,
            at('Print form.FormMode', 'form.'));
        assert.ok(formCompletion.items.some(item => item.label === 'FormDirty'));
        const calculation = await vscode.commands.executeCommand('vscode.executeSignatureHelpProvider', doc.uri,
            at('    db.Recalculate', 'db.Recalculate('));
        assert.ok(calculation.signatures.some(signature => signature.label.includes('Recalculate()')));
        const capabilities = await vscode.commands.executeCommand('vscode.executeCompletionItemProvider', doc.uri,
            at('Print db.SupportsFormulaEvaluation', 'db.'));
        assert.ok(capabilities.items.some(item => item.label === 'SupportsFormulaEvaluation' && item.kind === vscode.CompletionItemKind.Property));
        for (const method of ['CreateWorksheet', 'FormatRange', 'SetSharedFormula', 'SetArrayFormula', 'ClearArrayFormula']) {
            assert.ok(capabilities.items.some(item => item.label === method), method);
        }
        const arrayFormula = await vscode.commands.executeCommand('vscode.executeSignatureHelpProvider', doc.uri,
            at('    db.SetArrayFormula', 'db.SetArrayFormula('));
        assert.ok(arrayFormula.signatures.some(signature => signature.label.includes('range As String, formula As String')));
        execFileSync('dotnet', [runtime, 'compile', program, compiled], { cwd: directory, windowsHide: true });
        for (const entry of [program, compiled]) {
            const result = execFileSync('dotnet', [runtime, 'run', entry], { cwd: directory, windowsHide: true, encoding: 'utf8' });
            assert.deepEqual(result.trim().split(/\r?\n/), ['True', 'Platforms', '3', 'True', '5', 'rollback', '5',
                'Edit', 'True', 'True', '7', 'True', '2', 'True', '1', 'False']);
        }
        console.log('GeoBasic VS Code database forms, record operations, transaction and bytecode integration passed');
    } finally {
        await fs.unlink(compiled).catch(() => {});
        await fs.unlink(program).catch(() => {});
        await fs.rmdir(directory).catch(() => {});
    }
}

async function canvasSmoke(extension) {
    const directory = await fs.mkdtemp(path.join(os.tmpdir(), 'geobasic-canvas-'));
    const program = path.join(directory, 'main.bas');
    const compiled = path.join(directory, 'main.blc');
    const runtime = path.join(extension.extensionPath, 'runtime', 'geobasic.dll');
    const lines = [
        'Dim window = New UIWindow("Picture", "Headless")',
        'Dim canvas = New UICanvas(64, 32)',
        'canvas.Clear("#FFFFFF")',
        'canvas.DrawRectangle(2, 2, 10, 10, "#FF0000", True)',
        'Dim control = New UIElement("Canvas", "picture")',
        'control.Canvas = canvas',
        'window.Add(control)',
        'window.Show()',
        'Print control.Canvas.GetPixel(4, 4)',
        'Dim secret = window.ShowSecret("Code", "Enter code", "######", True, False)',
        'Print secret = Nothing',
        'window.Close()'
    ];
    try {
        await fs.writeFile(program, lines.join('\n'));
        const doc = await vscode.workspace.openTextDocument(program);
        await vscode.window.showTextDocument(doc);
        const at = (line, fragment) => new vscode.Position(line, lines[line].indexOf(fragment) + fragment.length);
        const members = await vscode.commands.executeCommand('vscode.executeCompletionItemProvider', doc.uri, at(8, 'control.Canvas.'));
        for (const method of ['DrawPolygon', 'DrawImage', 'Resize', 'PushTransform', 'Save', 'LoadWebPage', 'LoadHtml', 'CloseWebPage'])
            assert.ok(members.items.some(item => item.label === method), method);
        const constructor = await vscode.commands.executeCommand('vscode.executeSignatureHelpProvider', doc.uri, at(1, 'UICanvas('));
        assert.ok(constructor.signatures.some(signature => signature.label.includes('width As Integer')));
        const dialog = await vscode.commands.executeCommand('vscode.executeSignatureHelpProvider', doc.uri, at(9, 'window.ShowSecret('));
        assert.ok(dialog.signatures.some(signature => signature.label.includes('individualCells As Boolean')));
        execFileSync('dotnet', [runtime, 'compile', program, compiled], { cwd: directory, windowsHide: true });
        for (const entry of [program, compiled]) {
            const result = execFileSync('dotnet', [runtime, 'run', entry], { cwd: directory, windowsHide: true, encoding: 'utf8' });
            assert.deepEqual(result.trim().split(/\r?\n/), ['#FFFF0000', 'True']);
        }
        console.log('GeoBasic VS Code canvas, secret dialog and bytecode integration passed');
    } finally { await fs.rm(directory, { recursive: true, force: true }); }
}

async function mapDebuggerSmoke(doc, directory, program, compiled) {
    const breakpoint = new vscode.SourceBreakpoint(new vscode.Location(doc.uri, new vscode.Position(9, 0)));
    vscode.debug.addBreakpoints([breakpoint]);
    try {
        for (const entry of [program, compiled]) {
            let session, timer, resolveStop, resolveExit;
            const stop = new Promise(resolve => { resolveStop = resolve; });
            const exit = new Promise(resolve => { resolveExit = resolve; });
            const tracker = vscode.debug.registerDebugAdapterTrackerFactory('geobasic', {
                createDebugAdapterTracker(debugSession) {
                    session = debugSession;
                    return {
                        onDidSendMessage(message) {
                            if (message.type === 'event' && message.event === 'stopped') resolveStop(message.body);
                        },
                        onExit() { resolveExit(); }
                    };
                }
            });
            try {
                assert.ok(await vscode.debug.startDebugging(undefined, {
                    type: 'geobasic', request: 'launch', name: 'GeoBasic map debugger smoke',
                    program: entry, cwd: directory, stopOnEntry: false
                }));
                const hit = await Promise.race([stop, new Promise((_, reject) => {
                    timer = setTimeout(() => reject(new Error('Timed out waiting for map breakpoint')), 15000);
                })]);
                assert.equal(hit.reason, 'breakpoint');
                const stack = await session.customRequest('stackTrace', { threadId: hit.threadId });
                assert.equal(stack.stackFrames[0].line, 10);
                const scopes = await session.customRequest('scopes', { frameId: stack.stackFrames[0].id });
                const variables = await session.customRequest('variables', { variablesReference: scopes.scopes[0].variablesReference });
                const view = variables.variables.find(variable => variable.name === 'view');
                const layer = variables.variables.find(variable => variable.name === 'layer');
                assert.equal(view.type, 'MapView');
                assert.equal(layer.type, 'MapLayer');
                const viewFields = await session.customRequest('variables', { variablesReference: view.variablesReference });
                const layerFields = await session.customRequest('variables', { variablesReference: layer.variablesReference });
                assert.ok(viewFields.variables.some(field => field.name === 'LayerCount' && field.value === '1'));
                assert.ok(layerFields.variables.some(field => field.name === 'FeatureCount' && field.value === '1'));
            } finally {
                clearTimeout(timer);
                if (session) {
                    await vscode.debug.stopDebugging(session).catch(() => {});
                    let timeout;
                    await Promise.race([exit, new Promise(resolve => { timeout = setTimeout(resolve, 5000); })]);
                    clearTimeout(timeout);
                }
                tracker.dispose();
            }
        }
    } finally { vscode.debug.removeBreakpoints([breakpoint]); }
}

async function mapSmoke(extension) {
    const directory = await fs.mkdtemp(path.join(os.tmpdir(), 'geobasic-map-'));
    const program = path.join(directory, 'main.bas');
    const compiled = path.join(directory, 'main.blc');
    const html = path.join(directory, 'map.html');
    const runtime = path.join(extension.extensionPath, 'runtime', 'geobasic.dll');
    const lines = [
        'Import Map',
        'Dim view = Map.Create(640, 480)',
        'Dim projected = Map.Project(0, 0, "EPSG:4326", "EPSG:3857")',
        'Dim layer = view.AddGeoJson("Stations", ParseJson("{""type"":""Point"",""coordinates"":[-2.58,51.45]}"))',
        'layer.SetStyle("#FF8040", "#102030", 2, 8)',
        'view.SetView(-2.58, 51.45, 12)',
        'Dim picked = view.Select(320, 240)',
        'view.Render()',
        'view.SaveLeaflet("map.html")',
        'Print layer.FeatureCount',
        'Print picked <> Nothing',
        'Print view.Canvas.Width'
    ];
    try {
        await fs.writeFile(program, lines.join('\n'));
        const doc = await vscode.workspace.openTextDocument(program);
        await vscode.window.showTextDocument(doc);
        const at = (line, fragment) => new vscode.Position(line, lines[line].indexOf(fragment) + fragment.length);
        const imports = await vscode.commands.executeCommand('vscode.executeCompletionItemProvider', doc.uri, at(0, 'Import '));
        assert.ok(imports.items.some(item => item.label === 'Map'));
        const module = await vscode.commands.executeCommand('vscode.executeCompletionItemProvider', doc.uri, at(1, 'Map.'));
        assert.ok(module.items.some(item => item.label === 'Create'));
        const projection = await vscode.commands.executeCommand('vscode.executeSignatureHelpProvider', doc.uri, at(2, 'Map.Project('));
        assert.ok(projection.signatures.some(signature => signature.label.includes('targetCRS As String')));
        const layers = await vscode.commands.executeCommand('vscode.executeCompletionItemProvider', doc.uri, at(9, 'layer.'));
        assert.ok(layers.items.some(item => item.label === 'FeatureCount' && item.kind === vscode.CompletionItemKind.Property));
        assert.ok(layers.items.some(item => item.label === 'SetFeatureStyle' && item.kind === vscode.CompletionItemKind.Function));
        const selection = await vscode.commands.executeCommand('vscode.executeSignatureHelpProvider', doc.uri, at(6, 'view.Select('));
        assert.ok(selection.signatures.some(signature => signature.label.includes('tolerance As Number')));
        const hover = await vscode.commands.executeCommand('vscode.executeHoverProvider', doc.uri, at(8, 'view.SaveL'));
        assert.ok(hover.some(item => item.contents.some(content => String(content.value || content).includes('Leaflet'))));
        execFileSync('dotnet', [runtime, 'compile', program, compiled], { cwd: directory, windowsHide: true });
        for (const entry of [program, compiled]) {
            const result = execFileSync('dotnet', [runtime, 'run', entry], { cwd: directory, windowsHide: true, encoding: 'utf8' });
            assert.deepEqual(result.trim().split(/\r?\n/), ['1', 'True', '640']);
            assert.match(await fs.readFile(html, 'utf8'), /Leaflet 1\.9\.4/);
        }
        await mapDebuggerSmoke(doc, directory, program, compiled);
        console.log('GeoBasic VS Code Map completion, signatures, Leaflet export and source/bytecode debugger integration passed');
    } finally { await fs.rm(directory, { recursive: true, force: true }); }
}

async function uiSmoke(extension) {
    const directory = await fs.mkdtemp(path.join(os.tmpdir(), 'geobasic-ui-'));
    const program = path.join(directory, 'form.bas');
    const runtime = path.join(extension.extensionPath, 'runtime', 'geobasic.dll');
    const lines = [
        'Class Model',
        '    Public Property Name As String',
        'End Class',
        'Dim data = New Model()',
        'data.Name = "Bath"',
        'Dim window = New UIWindow("Test", "Headless")',
        'window.LoadXml("<StackPanel><TextBox Name=""station""/></StackPanel>")',
        'Dim field = window.Find("station")',
        'field.Bind(data, "Name", "Text", True)',
        'window.Show()',
        'Print field.Text',
        'Print window.IsOpen',
        'Dim event = window.NextEvent(0)',
        'Print event = Nothing',
        'Dim choices = New UIElement("ListBox")',
        'Dim items = New String[2]',
        'items[0] = "Bath"',
        'items[1] = "Bristol"',
        'choices.Items = items',
        'window.Add(choices)',
        'choices.SelectedIndex = 1',
        'Print choices.SelectedText',
        'Print window.ShowDialog("Confirm", "Exit", "Close?")',
        'window.Close()',
        'Print window.IsOpen'
    ];
    try {
        await fs.writeFile(program, lines.join('\n'));
        const doc = await vscode.workspace.openTextDocument(program);
        await vscode.window.showTextDocument(doc);
        const completion = await vscode.commands.executeCommand('vscode.executeCompletionItemProvider', doc.uri,
            new vscode.Position(10, 'Print field.'.length));
        assert.ok(completion.items.some(item => item.label === 'Text' && item.kind === vscode.CompletionItemKind.Property));
        assert.ok(completion.items.some(item => item.label === 'SelectedIndex' && item.kind === vscode.CompletionItemKind.Property));
        assert.ok(completion.items.some(item => item.label === 'BindRows' && item.kind === vscode.CompletionItemKind.Function));
        const binding = await vscode.commands.executeCommand('vscode.executeSignatureHelpProvider', doc.uri,
            new vscode.Position(8, lines[8].indexOf('True')));
        assert.ok(binding.signatures[binding.activeSignature].label.includes('twoWay As Boolean'));
        const windowCompletion = await vscode.commands.executeCommand('vscode.executeCompletionItemProvider', doc.uri,
            new vscode.Position(12, 'Dim event = window.'.length));
        assert.ok(windowCompletion.items.some(item => item.label === 'NextEvent' && item.kind === vscode.CompletionItemKind.Function));
        assert.ok(windowCompletion.items.some(item => item.label === 'ShowDialog' && item.kind === vscode.CompletionItemKind.Function));
        const result = execFileSync('dotnet', [runtime, 'run', program], { cwd: directory, windowsHide: true, encoding: 'utf8' });
        assert.deepEqual(result.trim().split(/\r?\n/), ['Bath', 'True', 'True', 'Bristol', 'Cancel', 'False']);
        console.log('GeoBasic VS Code UI model, binding and editor integration passed');
    } finally {
        await fs.unlink(program).catch(() => {});
        await fs.rmdir(directory).catch(() => {});
    }
}

async function dataSmoke() {
    const directory = await fs.mkdtemp(path.join(os.tmpdir(), 'geobasic-data-'));
    const program = path.join(directory, 'main.bas');
    const source = [
        'Import Data',
        'Dim table = Data.ReadCsv("small.csv")',
        'Dim groups = table.ConvertColumn("Amount", Data.ColumnKind.Decimal).Accepted.GroupBy("Key")',
        'Dim preview = groups.Members(0)',
        'Dim amount = Round(0.30D, 2)',
        'Print amount + 0.5'
    ];
    try {
        await fs.writeFile(program, source.join('\n'));
        const doc = await vscode.workspace.openTextDocument(program);
        await vscode.window.showTextDocument(doc);
        const at = (line, token) => new vscode.Position(line, source[line].indexOf(token) + token.length);
        const items = await vscode.commands.executeCommand('vscode.executeCompletionItemProvider', doc.uri, at(3, 'groups.'));
        assert.ok(items.items.some(item => item.label === 'Members'), 'Compiled Data group completion');
        const help = await vscode.commands.executeCommand('vscode.executeSignatureHelpProvider', doc.uri, at(4, '0.30D, '));
        assert.ok(help.signatures[help.activeSignature].label.endsWith(' As Decimal'), 'Round overload');
        const hover = await vscode.commands.executeCommand('vscode.executeHoverProvider', doc.uri, at(5, 'amo'));
        assert.ok(hover.some(item => item.contents.some(content => String(content.value || content).includes('amount As Decimal'))));
        await vscode.commands.executeCommand('geobasic.check');
        assert.ok(vscode.languages.getDiagnostics(doc.uri).some(item =>
            item.source === 'GeoBasic' && item.range.start.line === 5 && /Decimal/i.test(item.message)), 'Mixed Double diagnostic');
        console.log('GeoBasic VS Code Data completion, Decimal signature, hover and diagnostic passed');
    } finally {
        await fs.unlink(program);
        await fs.rmdir(directory);
    }
}

async function run() {
    const extension = vscode.extensions.getExtension('mikegtn.geobasic');
    assert.ok(extension, 'GeoBasic extension is registered');
    await extension.activate();
    await dataSmoke();
    const doc = await vscode.workspace.openTextDocument({
        language: 'geobasic',
        content: [
            'Class Counter',
            '    Public Property Value As Integer',
            'End Class',
            'Dim visits As Counter',
            'Print visits.',
            'Print ToInt(3.5)',
            'Print MakeDate(2026, 12, 21)',
            'Print "ToInt"',
            "' ToInt",
            'Try',
            '    Throw New Exception("oops")',
            'Catch err As Exception',
            '    Print err.Message',
            'Finally',
            '    Print "cleanup"',
            'End Try'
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
            'No GeoBasic completion inside a string or comment');
    }
    const catchCompletion = await vscode.commands.executeCommand('vscode.executeCompletionItemProvider', doc.uri, at(12, 14));
    assert.ok(catchCompletion.items.some(item => item.label === 'Message'), 'Exception property completion');
    const catchHover = await vscode.commands.executeCommand('vscode.executeHoverProvider', doc.uri, at(12, 16));
    assert.ok(catchHover.some(item => item.contents.some(content => String(content.value || content).includes('Message As String'))), 'Exception property contextual help');
    console.log('GeoBasic VS Code provider integration passed');
    const httpDoc = await vscode.workspace.openTextDocument({
        language: 'geobasic',
        content: [
            'Dim url As String',
            'Dim body As String',
            'Dim headers = New Dictionary(Of String,String)()',
            'Dim response = HttpRequest("GET", url, headers)',
            'Print response.StatusCode',
            'Print HttpPost(url, body, headers)',
            'Sub Completed(value As HttpResponse)',
            '    Print value.Body',
            'End Sub',
            'Async(HttpRequest("GET", url, headers) As HttpResponse, Completed)'
        ].join('\n')
    });
    await vscode.window.showTextDocument(httpDoc);
    const responseCompletion = await vscode.commands.executeCommand('vscode.executeCompletionItemProvider', httpDoc.uri,
        at(4, 'Print response.'.length));
    assert.ok(responseCompletion.items.some(item => item.label === 'HeaderValues' && item.kind === vscode.CompletionItemKind.Function));
    assert.ok(responseCompletion.items.some(item => item.label === 'StatusCode' && item.kind === vscode.CompletionItemKind.Property));
    assert.ok(responseCompletion.items.some(item => item.label === 'Headers'));
    const responseHover = await vscode.commands.executeCommand('vscode.executeHoverProvider', httpDoc.uri,
        at(4, 'Print response.St'.length));
    assert.ok(responseHover.some(item => item.contents.some(content => String(content.value || content).includes('StatusCode As Integer'))));
    const httpSignature = await vscode.commands.executeCommand('vscode.executeSignatureHelpProvider', httpDoc.uri,
        at(5, httpDoc.lineAt(5).text.indexOf('headers') + 'headers'.length));
    assert.equal(httpSignature.signatures.filter(item => item.label.includes('body As String')).length, 4);
    assert.equal(httpSignature.signatures.filter(item => item.label.includes('body As BinaryData')).length, 2);
    assert.equal(httpSignature.activeParameter, 2);
    assert.match(httpSignature.signatures[httpSignature.activeSignature].label, /headers As Dictionary\(Of String,String\)/);
    const handlerCompletion = await vscode.commands.executeCommand('vscode.executeCompletionItemProvider', httpDoc.uri,
        at(9, httpDoc.lineAt(9).text.indexOf('Completed')));
    assert.ok(handlerCompletion.items.some(item => item.label === 'Completed' && item.kind === vscode.CompletionItemKind.Function));
    console.log('GeoBasic VS Code HTTP response and overload integration passed');
    const mcpDoc = await vscode.workspace.openTextDocument({
        language: 'geobasic',
        content: [
            'Dim headers = New Dictionary(Of String,String)()',
            'Dim railinfo = New MCPServer("https://example.invalid/mcp", headers)',
            'Dim tools = railinfo.ListTools()',
            'Print tools[0].Name',
            'Dim result = railinfo.getStationData("BRI")',
            'Print result.Len()'
        ].join('\n')
    });
    await vscode.window.showTextDocument(mcpDoc);
    const mcpCompletion = await vscode.commands.executeCommand('vscode.executeCompletionItemProvider', mcpDoc.uri,
        at(2, 'Dim tools = railinfo.'.length));
    assert.ok(mcpCompletion.items.some(item => item.label === 'ListTools' && item.kind === vscode.CompletionItemKind.Function));
    assert.ok(mcpCompletion.items.some(item => item.label === 'CallBinary' && item.kind === vscode.CompletionItemKind.Function));
    const toolCompletion = await vscode.commands.executeCommand('vscode.executeCompletionItemProvider', mcpDoc.uri,
        at(3, 'Print tools[0].'.length));
    assert.ok(toolCompletion.items.some(item => item.label === 'InputSchema' && item.kind === vscode.CompletionItemKind.Property));
    const mcpHover = await vscode.commands.executeCommand('vscode.executeHoverProvider', mcpDoc.uri,
        at(4, 'Dim result = railinfo.get'.length));
    assert.ok(mcpHover.some(item => item.contents.some(content => String(content.value || content).includes('Dynamic MCP tool call'))));
    console.log('GeoBasic VS Code MCP descriptor and named tool integration passed');
    await optionalLibrariesSmoke(extension);
    await installedModulesSmoke(extension);
    await compiledModulesSmoke(extension);
    console.log('GeoBasic VS Code compiled module and receiver routine integration passed');
    await genericModuleSmoke(extension);
    console.log('GeoBasic VS Code generic compiled-module and collection integration passed');
    await typedJsonSmoke(extension);
    console.log('GeoBasic VS Code typed JSON and compiled-module integration passed');
    await uiSmoke(extension);
    await canvasSmoke(extension);
    await mapSmoke(extension);
    await transactionSmoke(extension);
    await databaseSmoke(extension);
    await editableDatabaseSmoke(extension);
    await constrainedDispatchSmoke(extension);
    console.log('GeoBasic VS Code constrained generic interface and dispatch integration passed');
    await asyncSmoke(extension);
    console.log('GeoBasic VS Code asynchronous sender and handler integration passed');
    await debuggerSmoke();
    console.log('GeoBasic VS Code debugger integration passed');
    await workerDebuggerSmoke();
}

module.exports = { run };
