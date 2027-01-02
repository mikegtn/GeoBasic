'use strict';

const assert = require('node:assert/strict');
const test = require('node:test');
const path = require('node:path');
const ls = require('../language-service');

const modulePath = path.resolve('Vehicles.bas');
const entryPath = path.resolve('main.bas');
const moduleSource = [
    'Module Vehicles',
    'Enum Status',
    '    Scheduled',
    '    Delayed',
    'End Enum',
    'Type Location',
    '    Latitude As Double',
    'End Type',
    'Interface ITrack',
    '    Function Gauge() As Integer',
    'End Interface',
    'Abstract Class Vehicle',
    '    Private hidden As Integer',
    '    Public Abstract Function Describe() As String',
    '    Protected name As String',
    'End Class',
    'Class Train Inherits Vehicle Implements ITrack',
    '    Public Property Destination As String',
    '    Public Property Position As Location',
    '    Public Sub New(destination As String)',
    '       Me.Destination = destination',
    '    End Sub',
    '    Public Overrides Function Describe() As String',
    '        Return Me.Destination',
    '    End Function',
    '    Public Function Gauge() As Integer',
    '        Return 1435',
    '    End Function',
    'End Class',
    'Function CreateTrain(destination As String) As Train',
    '    Return New Train(destination)',
    'End Function',
    'End Module'
].join('\n');

const entry = [
    'import VEHICLES',
    'Dim train As Vehicles.Train',
    'Dim copy = Vehicles.CreateTrain("Bath")',
    'Dim fleet = New Vehicles.Train[3]',
    'Dim numbers As Integer[]',
    'Dim status As Vehicles.Status',
    'Function Example(parameter As Vehicles.Train) As String',
    '    Dim loc As Vehicles.Location',
    '    Return parameter.Destination',
    'End Function',
    'Print train.Destination'
].join('\n');
const doc = ls.parseDocument(entry, entryPath);
const moduleDoc = ls.parseDocument(moduleSource, modulePath);
const docs = [doc, moduleDoc];
const names = (result) => result.map(item => item.name);
const complete = (before, line = 10) => names(ls.completionSymbols(doc, docs, line, before));

test('catalog contains every standard library routine plus all dialect keywords and types', () => {
    const builtinList = ls.library.filter(item => item.kind === 'routine');
    assert.equal(builtinList.length, 195);
    for (const name of ['ToDecimal', 'ArrayMap', 'ArrayAny', 'ArrayAll', 'ArrayFilter',
        'ToInt', 'ToBool', 'UtcNow', 'ArraySlice', 'WriteCsv', 'JsonAppend', 'MakeDateTime', 'HttpGet', 'HttpPut',
        'HttpPost', 'HttpDelete', 'HttpRequest', 'HttpBasicAuth', 'HttpBearerAuth', 'JsonSerialize', 'JsonDeserialize', 'ReadBinary', 'MCPBinaryCount', 'MCPBinary',
        'XmlParseEvents', 'XmlReadEvents', 'XmlEventsText',
        'CheckFile', 'CompileFile', 'CharCode', 'CharFromCode', 'CharIsLetter', 'CharIsDigit', 'CharIsWhitespace', 'FullPath',
        'BinaryByte', 'BinaryInt32', 'BinaryInt64', 'BinaryDouble', 'BinaryUtf8', 'BinaryConcat', 'BinaryPack', 'BinarySha256',
        'BinaryByteAt', 'BinaryInt32At', 'BinarySlice', 'BinaryUtf8Text', 'BinaryEquals', 'InStrAny', 'InStrNotAny', 'URLEncode', 'URLDecode', 'ModuleFile', 'Environment', 'SetEnvironment',
        'RegexMatch', 'RegexReplace', 'GlobMatch', 'Arguments', 'SetExitCode', 'RandomInteger', 'RandomDouble', 'RandomBytes', 'FormatNumber', 'ValueOr', 'ToTimeZone', 'FromTimeZone', 'LocalTimeZone',
        'ListDirectories', 'CopyFile', 'CopyDirectory', 'MoveFile', 'MoveDirectory', 'RenameFile', 'RenameDirectory', 'ReplaceFile', 'DeleteFile',
        'DeleteDirectory', 'CreateTempFile', 'CreateTempDirectory', 'DateCreated', 'DateModified', 'Readable', 'Writable', 'JoinPath', 'FileName',
        'FileExtension', 'ParentDirectory', 'CurrentDirectory', 'HomeDirectory', 'DocumentsDirectory', 'AppDataDirectory', 'TempDirectory', 'Watch', 'StopWatching']) {
        assert.ok(builtinList.some(item => item.name === name && item.description && Array.isArray(item.parameters)));
    }
    assert.ok(complete('Print ').includes('TryCast'));
    assert.ok(complete('Dim x As ').includes('CsvTable'));
    assert.ok(complete('Dim x As ').includes('HttpResponse'));
    assert.ok(complete('Dim x As ').includes('RegexMatchResult'));
    assert.ok(complete('Dim x As ').includes('Vehicles'));
});

test('named function references expose Invoke for local and module delegate signatures', () => {
    const actions = ls.parseDocument([
        'Module Actions',
        'Delegate Function Label(text As String, n As Integer) As String',
        'Function Describe(name As String, count As Integer) As String',
        '    Return name & ToStr(count)',
        'End Function',
        'End Module'
    ].join('\n'), path.resolve('Actions.bas'));
    const source = ls.parseDocument([
        'Import Actions',
        'Delegate Function Reader() As Integer',
        'Dim read As Reader',
        "Dim format = AddressOf Actions.Describe As Actions.Label ' deferred",
        'Dim text = format.Invoke("ticket", 2)',
        'Print text'
    ].join('\n'), entryPath);
    const all = [source, actions];
    const complete = before => names(ls.completionSymbols(source, all, 5, before));
    assert.ok(complete('Dim x As ').includes('Reader'));
    assert.ok(complete('Print read.').includes('Invoke'));
    assert.ok(complete('Print format.').includes('Invoke'));
    assert.equal(ls.hoverSymbol(source, all, 5, 'text').type, 'String');
    assert.deepEqual(ls.signatureAt(source, all, 5, 'format.Invoke(').symbol.parameters, ['text As String', 'n As Integer']);
    const { patterns } = require('../syntaxes/geobasic.tmLanguage.json');
    const binding = patterns.find(pattern => pattern.name === 'keyword.operator.addressof.geobasic');
    const operator = new RegExp(binding.match.slice(4), 'iu');
    assert.ok(operator.test('AddressOf Actions.Describe As Actions.Label'));
    assert.ok(!operator.test('Print AddressOf And True'));
});

test('closures infer Invoke and isolate parameters, captures and locals from the enclosing routine', () => {
    const source = ls.parseDocument([
        'Delegate Function Calculator(x As Integer, y As Integer) As Integer',
        'Function Run(rate As Integer, outside As String) As Integer',
        '    Dim label = "fare"',
        "    Dim fn = Function(amount, other) Captures(rate As Integer, label As String) As Calculator ' deferred",
        '        Dim total = amount + other',
        '        Print label',
        '        Return total * rate',
        '    End Function',
        '    Dim result = fn.Invoke(1, 2)',
        '    Print outside',
        '    Return result',
        'End Function',
        'Print Run(3, "sample")'
    ].join('\n'), entryPath);
    const hover = (line, name) => ls.hoverSymbol(source, [source], line, name);
    assert.equal(hover(5, 'amount').type, 'Integer');
    assert.equal(hover(5, 'other').type, 'Integer');
    assert.equal(hover(5, 'label').type, 'String');
    assert.match(hover(5, 'rate').description, /read-only/i);
    assert.equal(hover(5, 'outside'), undefined);
    assert.equal(hover(9, 'outside').type, 'String');
    for (const name of ['amount', 'other', 'total']) assert.equal(hover(9, name), undefined);
    assert.equal(hover(9, 'fn').type, 'Calculator');
    assert.equal(hover(9, 'result').type, 'Integer');
    assert.deepEqual(ls.signatureAt(source, [source], 8, 'fn.Invoke(').symbol.parameters, ['x As Integer', 'y As Integer']);
    assert.equal(hover(12, 'result'), undefined);
});

test('a closure invoked on its closing line infers the result of the member chain', () => {
    const source = ls.parseDocument([
        'Delegate Function Reader() As Integer',
        'Dim answer = Function() Captures() As Reader',
        '    Return 42',
        "End Function.Invoke() ' used immediately",
        'Delegate Function Words() As String[]',
        'Dim count = Function() Captures() As Words',
        '    Return Split("red blue", " ")',
        'End Function.Invoke().Length',
        'Print answer + count'
    ].join('\n'), entryPath);
    assert.equal(ls.hoverSymbol(source, [source], 8, 'answer').type, 'Integer');
    assert.equal(ls.hoverSymbol(source, [source], 8, 'count').type, 'Integer');
    assert.ok(!names(ls.completionSymbols(source, [source], 8, 'Print answer.')).includes('Invoke'));
});

test('returned and inline closures use qualified signatures and hide outer loop variables', () => {
    const api = ls.parseDocument([
        'Module HttpApi',
        'Delegate Function Handler(input As JsonValue, subject As String) As JsonValue',
        'End Module'
    ].join('\n'), path.resolve('HttpApi.bas'));
    const source = ls.parseDocument([
        'Import HttpApi',
        'Function Create() As HttpApi.Handler',
        '    Return Function(data, user) Captures() As HttpApi.Handler',
        '        Return data',
        '    End Function',
        'End Function',
        'Dim app As HttpApi.Router',
        'For i As Integer = 1 To 2',
        '    app.Map("GET", "/", Function(body, who) Captures() As HttpApi.Handler',
        '        Dim reply = body',
        '        Return reply',
        '    End Function)',
        '    Print i',
        'Next i'
    ].join('\n'), entryPath);
    const hover = (line, name) => ls.hoverSymbol(source, [source, api], line, name);
    assert.equal(hover(3, 'data').type, 'JsonValue');
    assert.equal(hover(3, 'user').type, 'String');
    assert.equal(hover(10, 'reply').type, 'JsonValue');
    assert.equal(hover(10, 'who').type, 'String');
    assert.equal(hover(10, 'i'), undefined);
    assert.equal(hover(12, 'i').type, 'Integer');
    assert.equal(hover(12, 'reply'), undefined);
});

test('a closure passed in a For Each expression has its own scope before the loop body', () => {
    const source = ls.parseDocument([
        'Delegate Function Reader() As Integer',
        'Function ReadAll(rate As Integer) As Integer',
        '    For Each item In Collect(Function() Captures(rate As Integer) As Reader',
        '        Dim total = rate',
        '        Return total',
        '    End Function)',
        '        Print item',
        '    Next item',
        '    Return rate',
        'End Function'
    ].join('\n'), entryPath);
    const visible = line => names(ls.completionSymbols(source, [source], line, 'Print '));
    assert.ok(!visible(4).includes('item'));
    assert.ok(visible(6).includes('item'));
    assert.ok(!visible(6).includes('total'));
    assert.ok(visible(8).includes('rate'));
});

test('Captures is contextual and closure headers start an indented block', () => {
    const { patterns } = require('../syntaxes/geobasic.tmLanguage.json');
    const rule = patterns.find(pattern => pattern.name === 'storage.modifier.captures.geobasic');
    const modifier = new RegExp(rule.match.slice(4), 'iu');
    assert.ok(modifier.test('Function() captures() As Reader'));
    assert.ok(!modifier.test('Dim Captures = 42'));
    assert.ok(!modifier.test('Print Captures(42)'));
    const { increaseIndentPattern } = require('../language-configuration.json').indentationRules;
    const indent = new RegExp(increaseIndentPattern);
    assert.ok(indent.test('    Dim fn = Function() Captures() As Reader'));
    assert.ok(indent.test('    Return function(x) captures(n As Integer) As Calculator'));
    assert.ok(indent.test('    app.Map("GET", "/", Function(body, who) Captures() As HttpApi.Handler'));
    assert.ok(!indent.test('Print "Function() Captures() As Reader"'));
    assert.ok(!indent.test("' Function() Captures() As Reader"));
});

test('typed JSON signatures and result members resolve source and compiled module types', () => {
    const compiled = ls.parseDocument([
        'Module Models',
        'Class Place',
        '    Public Property Name As String',
        'End Class',
        'Class Envelope(Of T)',
        '    Public Property Payload As T',
        'End Class',
        'End Module'
    ].join('\n'), path.resolve('Models.blc'));
    const source = ls.parseDocument([
        'Import Models',
        'Dim response As HttpResponse',
        'Dim envelope = JsonDeserialize(Of Models.Envelope(Of Models.Place))(response.Body)',
        'Dim places = JsonDeserialize(Of List(Of Models.Place))(response.Body)',
        'Dim array = JsonDeserialize(Of Models.Place[])(response.Body)',
        'Dim parsed = ParseJson(response.Body)',
        'Dim item = parsed.JsonDeserialize(Of Models.Place)()',
        'Dim text = item.JsonSerialize()',
        'Dim badKeys = New Dictionary(Of Integer,String)()',
        'Dim goodKeys = New Dictionary(Of String,Models.Place)()',
        'Dim unsupported As CsvTable',
        'Sub Completed(result As Models.Place)',
        'End Sub',
        'Sub Unrelated(result As Integer)',
        'End Sub',
        'Async(JsonDeserialize(Of Models.Place)(response.Body) As Models.Place, Completed)'
    ].join('\n'), entryPath);
    const all = [source, compiled];
    const complete = before => names(ls.completionSymbols(source, all, 15, before));
    const hover = expression => ls.hoverSymbol(source, all, 15, expression);
    const signature = before => ls.signatureAt(source, all, 15, before);

    assert.equal(hover('envelope').type, 'Models.Envelope(Of Models.Place)');
    assert.equal(hover('envelope.Payload.Name').type, 'String');
    assert.ok(complete('Print envelope.Payload.').includes('Name'));
    assert.equal(hover('places').type, 'List(Of Models.Place)');
    assert.ok(complete('Print places[0].').includes('Name'));
    assert.ok(complete('Print array[0].').includes('Name'));
    assert.ok(complete('Print item.').includes('Name'));
    assert.equal(hover('text').type, 'String');
    assert.match(ls.labelFor(signature('JsonDeserialize(Of Models.Place)(').symbol),
        /JsonDeserialize\(Of Models\.Place\)\(source As String or JsonValue\) As Models\.Place/);
    assert.match(ls.labelFor(signature('parsed.JsonDeserialize(Of Models.Place)(').symbol),
        /JsonDeserialize\(Of Models\.Place\)\(\) As Models\.Place/);
    assert.equal(signature('JsonSerialize(').symbol.type, 'String');
    assert.ok(complete('Print item.').includes('JsonSerialize'));
    assert.ok(complete('Print goodKeys.').includes('JsonSerialize'));
    assert.ok(!complete('Print badKeys.').includes('JsonSerialize'));
    assert.ok(!complete('Print unsupported.').includes('JsonSerialize'));
    assert.ok(!complete('Print response.').includes('JsonSerialize'));
    assert.ok(complete('Print response.Body.').includes('JsonDeserialize'));
    assert.ok(complete('Print parsed.').includes('JsonDeserialize'));
    assert.ok(complete('JsonDeserialize(Of ').includes('Models'));
    assert.ok(complete('JsonDeserialize(Of ').includes('List'));
    assert.ok(!complete('JsonDeserialize(Of ').includes('item'));
    assert.ok(complete('JsonDeserialize(Of Models.').includes('Place'));
    assert.ok(complete('Async(JsonDeserialize(Of Models.Place)(response.Body) As Models.Place, ').includes('Completed'));
    assert.ok(!complete('Async(JsonDeserialize(Of Models.Place)(response.Body) As Models.Place, ').includes('Unrelated'));
});

test('HTTP response properties, header arrays and Async handlers resolve their types', () => {
    const source = ls.parseDocument([
        'Dim headers = New Dictionary(Of String,String)()',
        'Dim response = HttpRequest("GET", "https://example.invalid", headers)',
        'Dim body = response.Body',
        'Dim code = response.StatusCode',
        'Dim values = response.HeaderValues("set-cookie")',
        'Sub Completed(result As HttpResponse)',
        '    Print result.StatusCode',
        'End Sub',
        'Sub Unrelated(result As Integer)',
        'End Sub',
        'Async(HttpRequest("GET", "https://example.invalid") As HttpResponse, Completed)'
    ].join('\n'), entryPath);
    const all = [source];
    const complete = (before, line = 10) => names(ls.completionSymbols(source, all, line, before));
    const hover = (expression, line = 10) => ls.hoverSymbol(source, all, line, expression);
    for (const member of ['Url', 'StatusCode', 'ReasonPhrase', 'Body', 'Data', 'IsSuccess', 'Headers', 'HeaderValues', 'QueryValues']) {
        assert.ok(complete('Print response.').includes(member), member);
        assert.ok(complete('Print result.', 6).includes(member), member);
    }
    assert.equal(hover('response').type, 'HttpResponse');
    assert.equal(hover('body').type, 'String');
    assert.equal(hover('code').type, 'Integer');
    assert.equal(hover('response.IsSuccess').type, 'Boolean');
    assert.equal(hover('response.Headers').type, 'Dictionary(Of String,String[])');
    assert.equal(hover('values').type, 'String[]');
    assert.equal(hover('response.Headers["set-cookie"][0]').type, 'String');
    assert.equal(hover('response.Url').type, 'String');
    assert.ok(complete('Print body.').includes('URLEncode'));
    assert.ok(complete('Print response.Url.').includes('URLDecode'));
    assert.ok(complete('Print response.QueryValues().').includes('ContainsKey'));
    assert.deepEqual(ls.signatureAt(source, all, 10, 'Print response.QueryValues(').symbol.parameters, []);
    assert.ok(complete('Print response.Headers.').includes('ContainsKey'));
    assert.ok(complete('Print response.HeaderValues("set-cookie").').includes('Length'));
    assert.deepEqual(ls.signatureAt(source, all, 10, 'Print response.HeaderValues(').symbol.parameters, ['name As String']);
    assert.ok(complete('Async(HttpRequest("GET", "https://example.invalid") As ').includes('HttpResponse'));
    assert.ok(complete('Async(HttpRequest("GET", "https://example.invalid") As HttpResponse, ').includes('Completed'));
    assert.ok(!complete('Async(HttpRequest("GET", "https://example.invalid") As HttpResponse, ').includes('Unrelated'));
});

test('MCP server descriptors, constructor and named tool results have typed editor support', () => {
    const source = ls.parseDocument([
        'Dim headers = New Dictionary(Of String,String)()',
        'Dim railinfo = New MCPServer("https://example.invalid/mcp", headers)',
        'Dim tools = railinfo.Tools',
        'Dim result = railinfo.getStationData("BRI")',
        'Dim raw = railinfo.Call("getStationData", ParseJson("{}"))',
        'Sub Complete(value As MCPTool[])',
        'End Sub',
        'Wait(railinfo.ListTools() As MCPTool[], Complete, Seconds(5))',
        'Print result.Len()'
    ].join('\n'), entryPath);
    const all = [source];
    const complete = before => names(ls.completionSymbols(source, all, 8, before));
    assert.ok(complete('railinfo.').includes('Tools'));
    assert.ok(complete('railinfo.').includes('CallText'));
    assert.ok(complete('railinfo.').includes('ListSkills'));
    assert.ok(complete('tools[0].').includes('InputSchema'));
    assert.equal(ls.hoverSymbol(source, all, 8, 'tools[0].Name').type, 'String');
    assert.equal(ls.hoverSymbol(source, all, 8, 'result').type, 'String');
    assert.equal(ls.hoverSymbol(source, all, 8, 'raw').type, 'JsonValue');
    assert.ok(complete('result.').includes('Len'));
    assert.ok(complete('Wait(railinfo.ListTools() As MCPTool[], ').includes('Complete'));
    const signature = ls.signatureAt(source, all, 8, 'Dim server = New MCPServer("https://example.invalid/mcp", ');
    assert.equal(signature.symbol.parameters[1], 'headers As Dictionary(Of String,String)');
    assert.equal(ls.signatureAt(source, all, 8, 'railinfo.getStationData(').symbol.type, 'String');
});

test('web canvas and binary MCP results have typed editor support', () => {
    const source = ls.parseDocument([
        'Dim server = New MCPServer("https://example.invalid/mcp")',
        'Dim result = server.Call("map")',
        'Dim image = MCPBinary(result)',
        'Dim direct = server.CallBinary("map")',
        'Dim canvas = image.ToCanvas()',
        'Dim file = ReadBinary("map.png")',
        'Dim raw = New BinaryData("", "application/octet-stream")',
        'canvas.LoadHtml("<p>Hello</p>")'
    ].join('\n'), entryPath);
    const all = [source];
    const line = 7;
    const complete = before => names(ls.completionSymbols(source, all, line, before));
    const signature = before => ls.signatureAt(source, all, line, before).symbol;
    for (const variable of ['image', 'direct', 'file', 'raw']) {
        assert.equal(ls.hoverSymbol(source, all, line, variable).type, 'BinaryData');
    }
    assert.equal(ls.hoverSymbol(source, all, line, 'canvas').type, 'UICanvas');
    assert.equal(ls.hoverSymbol(source, all, line, 'canvas.WebUrl').type, 'String?');
    assert.equal(ls.hoverSymbol(source, all, line, 'canvas.IsWebPage').type, 'Boolean');
    assert.ok(complete('image.').includes('Base64'));
    assert.ok(complete('server.').includes('ReadResourceBinary'));
    assert.ok(complete('canvas.').includes('LoadWebPage'));
    assert.deepEqual(signature('canvas.LoadHtml(').parameters, ['html As String']);
    assert.deepEqual(signature('New BinaryData(').parameters, ['base64 As String', 'mimeType As String']);
    assert.equal(signature('MCPBinary(result, ').parameters.at(-1), 'index As Integer');
    assert.equal(signature('server.CallBinary("map", ParseJson("{}"), ').parameters.at(-1), 'index As Integer');
});

test('binary data is a known native reference for generic receiver inference', () => {
    const source = ls.parseDocument([
        'Function Identity(Of T As Class)(value As T) As T',
        '    Return value',
        'End Function',
        'Function StructValue(Of T As Structure)(value As T) As T',
        '    Return value',
        'End Function',
        'Function Constructible(Of T As New)(value As T) As T',
        '    Return value',
        'End Function',
        'Dim image As BinaryData',
        'Print image'
    ].join('\n'), entryPath);
    const complete = names(ls.completionSymbols(source, [source], 10, 'image.'));
    assert.ok(complete.includes('Identity'));
    assert.ok(!complete.includes('StructValue'));
    assert.ok(!complete.includes('Constructible'));
});

test('abstract UI elements, event properties, constructors and binding overloads resolve', () => {
    const source = ls.parseDocument([
        'Class Model',
        '    Public Property Name As String',
        'End Class',
        'Dim data = New Model()',
        'Dim window = New UIWindow("Form", "Headless")',
        'Dim field = New UIElement("TextBox", "name")',
        'window.Root.Add(field)',
        'field.Bind(data, "Name", "Text", True)',
        'Dim event = window.NextEvent(0)',
        'Dim other = window.Find("name")',
        'Print event.Name'
    ].join('\n'), entryPath);
    const all = [source];
    const complete = before => names(ls.completionSymbols(source, all, 10, before));
    assert.ok(complete('window.').includes('LoadXml'));
    assert.ok(complete('window.').includes('NextEvent'));
    assert.ok(complete('window.').includes('ShowDialog'));
    assert.ok(complete('window.Root.Children[0].').includes('Bind'));
    assert.ok(complete('field.').includes('Checked'));
    assert.ok(complete('field.').includes('BindRows'));
    assert.ok(complete('field.').includes('BindItems'));
    assert.ok(complete('field.').includes('BindQuery'));
    assert.ok(complete('field.').includes('SelectedIndex'));
    assert.ok(complete('field.').includes('ColumnSpan'));
    assert.ok(complete('other.').includes('Text'));
    assert.ok(complete('event.').includes('Target'));
    assert.equal(ls.hoverSymbol(source, all, 10, 'event.Target').type, 'UIElement');
    assert.equal(ls.hoverSymbol(source, all, 10, 'event.Checked').type, 'Boolean');
    assert.equal(ls.hoverSymbol(source, all, 10, 'event.SelectedIndex').type, 'Integer');
    assert.equal(ls.hoverSymbol(source, all, 10, 'field.Data').type, 'CsvTable');
    assert.equal(ls.signatureAt(source, all, 10, 'window.ShowDialog("Confirm", ').symbol.type, 'String');
    assert.deepEqual(ls.signatureAt(source, all, 10, 'field.BindItems(data, "Stations", ').symbol.parameters,
        ['target As Class', 'member As String', 'displayMember As String']);
    const queryBinding = ls.signatureAt(source, all, 10, 'field.BindQuery(db, query, ').symbol;
    assert.deepEqual(queryBinding.parameters, ['database As Database', 'query As DBQuery', 'interval As Duration or Number']);
    assert.match(queryBinding.description, /read-only database query/);
    const constructor = ls.signatureAt(source, all, 10, 'New UIWindow("Form", ');
    assert.deepEqual(constructor.symbol.parameters, ['title As String', 'backend As String']);
    assert.match(constructor.symbol.description, /GTK \(GNOME\), Qt \(KDE\)/);
    const binding = ls.signatureAt(source, all, 10, 'field.Bind(data, "Name", "Text", ');
    assert.equal(binding.symbol.parameters.at(-1), 'twoWay As Boolean');
    assert.equal(ls.signatureAt(source, all, 10, 'window.NextEvent(').symbol.type, 'UIEvent');
});

test('editable database grids expose proposal types, metadata and transaction-aware signatures', () => {
    const source = ls.parseDocument([
        'Dim db = New Database("SQLite", "Data Source=:memory:")',
        'Dim schema = New DBTable("stations").Column("code", "String").Column("platforms", "Integer").PrimaryKey("code")',
        'Dim query = New DBQuery("stations").ProjectAs("code", "Code").ProjectAs("platforms", "Platforms")',
        'Dim grid = New UIElement("DataGrid")',
        'grid.BindEditableQuery(db, query, schema, Split("Platforms", ","))',
        'Dim proposal = grid.ProposeEdit(0, 1, "5")',
        'Dim changed = grid.CommitEdit(proposal)',
        'Print proposal.OldValue.ToInt()'
    ].join('\n'), entryPath);
    const all = [source];
    const line = 7;
    const complete = before => names(ls.completionSymbols(source, all, line, before));
    const hover = expression => ls.hoverSymbol(source, all, line, expression);
    const signature = before => ls.signatureAt(source, all, line, before).symbol;
    assert.ok(['Editable', 'EditableColumns', 'BindEditableQuery', 'ProposeEdit', 'CommitEdit'].every(member => complete('grid.').includes(member)));
    assert.ok(['RowIndex', 'ColumnIndex', 'ColumnName', 'OldText', 'OldValue', 'Text'].every(member => complete('proposal.').includes(member)));
    assert.ok(complete('proposal.OldValue.').includes('ToInt'));
    assert.equal(hover('grid.Editable').type, 'Boolean');
    assert.equal(hover('grid.EditableColumns').type, 'String[]');
    assert.equal(hover('proposal').type, 'UIEvent');
    assert.equal(hover('proposal.RowIndex').type, 'Integer');
    assert.equal(hover('proposal.ColumnIndex').type, 'Integer');
    assert.equal(hover('proposal.ColumnName').type, 'String');
    assert.equal(hover('proposal.OldText').type, 'String');
    assert.equal(hover('proposal.OldValue').type, 'DBValue');
    assert.equal(hover('changed').type, 'Boolean');
    assert.match(hover('proposal.Text').description, /proposed/);
    const binding = signature('grid.BindEditableQuery(db, query, schema, ');
    assert.deepEqual(binding.parameters, ['database As Database', 'query As DBQuery', 'schema As DBTable', 'editableColumns As String[]']);
    assert.match(binding.description, /primary key/);
    assert.equal(signature('grid.BindEditableQuery(db, query, schema, columns, ').parameters.at(-1), 'interval As Duration or Number');
    assert.deepEqual(signature('grid.ProposeEdit(0, 1, ').parameters, ['rowIndex As Integer', 'columnIndex As Integer', 'text As String']);
    assert.equal(signature('grid.ProposeEdit(').type, 'UIEvent');
    assert.deepEqual(signature('grid.CommitEdit(proposal, ').parameters, ['edit As UIEvent', 'value As DBValue']);
    assert.match(signature('grid.CommitEdit(').description, /Transaction/);
});

test('canvas types, drawing overloads, tooltips and masked secret dialogs expose contextual help', () => {
    const source = ls.parseDocument([
        'Dim canvas = New UICanvas(640, 480)',
        'Dim view = New UIElement("Canvas", "map")',
        'view.Canvas = canvas',
        'Dim window = New UIWindow("Map")',
        'Dim secret = window.ShowSecret("MFA", "Enter code", "######", True, False)',
        'Dim click = window.NextEvent(1)',
        'Dim other = canvas.Clone()'
    ].join('\n'), entryPath);
    const all = [source];
    const line = 6;
    assert.equal(ls.hoverSymbol(source, all, line, 'canvas').type, 'UICanvas');
    assert.equal(ls.hoverSymbol(source, all, line, 'view.Canvas').type, 'UICanvas');
    assert.equal(ls.hoverSymbol(source, all, line, 'other').type, 'UICanvas');
    assert.equal(ls.hoverSymbol(source, all, line, 'secret').type, 'String?');
    assert.equal(ls.hoverSymbol(source, all, line, 'click.X').type, 'Integer?');
    assert.ok(names(ls.completionSymbols(source, all, line, 'view.')).includes('TrackInput'));
    assert.equal(ls.hoverSymbol(source, all, line, 'view.TrackInput').type, 'Boolean');
    assert.equal(ls.hoverSymbol(source, all, line, 'view.Responsive').type, 'Boolean');
    assert.equal(ls.hoverSymbol(source, all, line, 'window.Responsive').type, 'Boolean');
    assert.equal(ls.hoverSymbol(source, all, line, 'window.TrackResize').type, 'Boolean');
    assert.equal(ls.hoverSymbol(source, all, line, 'view.Wrap').type, 'Boolean');
    assert.equal(ls.hoverSymbol(source, all, line, 'click.ClientWidth').type, 'Integer?');
    assert.equal(ls.hoverSymbol(source, all, line, 'click.ClientHeight').type, 'Integer?');
    assert.equal(ls.hoverSymbol(source, all, line, 'click.Button').type, 'String');
    assert.equal(ls.hoverSymbol(source, all, line, 'click.Key').type, 'String');
    assert.equal(ls.hoverSymbol(source, all, line, 'click.Shift').type, 'Boolean');
    assert.equal(ls.hoverSymbol(source, all, line, 'click.Control').type, 'Boolean');
    assert.equal(ls.hoverSymbol(source, all, line, 'click.Alt').type, 'Boolean');
    assert.equal(ls.hoverSymbol(source, all, line, 'click.DeltaX').type, 'Double');
    assert.equal(ls.hoverSymbol(source, all, line, 'click.DeltaY').type, 'Double');
    assert.match(ls.hoverSymbol(source, all, line, 'click.Kind').description, /DragCancel.*Scroll/);
    assert.match(ls.hoverSymbol(source, all, line, 'click.Kind').description, /\bHover\b/);
    assert.ok(names(ls.completionSymbols(source, all, line, 'view.Canvas.')).includes('DrawPolygon'));
    assert.ok(names(ls.completionSymbols(source, all, line, 'canvas.')).includes('PushTransform'));
    const ctor = ls.signatureAt(source, all, line, 'New UICanvas(').symbol;
    assert.deepEqual(ctor.parameters, ['width As Integer', 'height As Integer']);
    const dialog = ls.signatureAt(source, all, line, 'window.ShowSecret(').symbol;
    assert.equal(dialog.type, 'String?');
    assert.match(dialog.description, /mask/i);
    const tooltip = ls.signatureAt(source, all, line, 'window.ShowTooltip(click, ').symbol;
    assert.deepEqual(tooltip.parameters, ['event As UIEvent', 'text As String']);
    assert.match(tooltip.description, /current Hover event/);
    const drawing = ls.signatureAt(source, all, line, 'canvas.DrawRectangle(0, 0, 10, 20, "red", ').symbol;
    assert.ok(drawing.parameters.includes('fill As Boolean'));
});

test('database forms, master-detail relationships and record proposals expose typed editor help', () => {
    const source = ls.parseDocument([
        'Dim master = New UIElement("DataGrid")',
        'Dim detail = New UIElement("DataGrid")',
        'Dim form = New UIElement("StackPanel")',
        'Dim fields = New Dictionary(Of String,String)()',
        'detail.BindDetail(master, Split("Key", ","), Split("parent_id", ","))',
        'form.BindForm(detail, fields)',
        'Dim add = detail.ProposeInsert()',
        'Dim remove = detail.ProposeDelete(0)',
        'form.BeginInsert(add)',
        'Dim saved = form.CommitForm()',
        'Dim deleted = detail.DeleteRecord(remove)',
        'Print form.FormMode'
    ].join('\n'), entryPath);
    const all = [source];
    const line = 11;
    const complete = before => names(ls.completionSymbols(source, all, line, before));
    const hover = expression => ls.hoverSymbol(source, all, line, expression);
    const signature = before => ls.signatureAt(source, all, line, before).symbol;
    assert.ok(['BindForm', 'FormMode', 'FormDirty', 'BeginInsert', 'ReloadForm', 'CommitForm'].every(member => complete('form.').includes(member)));
    assert.ok(['BindDetail', 'ProposeInsert', 'ProposeDelete', 'InsertRecord', 'DeleteRecord'].every(member => complete('detail.').includes(member)));
    assert.equal(hover('add').type, 'UIEvent');
    assert.equal(hover('remove').type, 'UIEvent');
    assert.equal(hover('saved').type, 'Boolean');
    assert.equal(hover('deleted').type, 'Boolean');
    assert.equal(hover('form.FormDirty').type, 'Boolean');
    assert.equal(hover('form.FormMode').type, 'String');
    assert.match(hover('add.Kind').description, /RowInsert/);
    assert.deepEqual(signature('detail.BindDetail(master, ').parameters, ['master As UIElement', 'masterColumns As String[]', 'detailColumns As String[]']);
    assert.equal(signature('form.BindForm(detail, ').parameters[1], 'fields As Dictionary(Of String,String)');
    assert.equal(signature('detail.InsertRecord(add, ').parameters[1], 'values As Dictionary(Of String,DBValue)');
    assert.match(signature('form.CommitForm(').description, /Transaction/);
});

test('database types and native CRUD methods have typed completion and signature help', () => {
    const compiled = ls.parseDocument([
        'Module Stations',
        'Type Station',
        '    Name As String?',
        '    Platforms As Integer?',
        'End Type',
        'Function Connect() As Database',
        'End Function',
        'End Module'
    ].join('\n'), path.resolve('Stations.blc'));
    const source = ls.parseDocument([
        'Import Stations',
        'Class LocalStation',
        '    Public Property Code As String',
        'End Class',
        'Dim db = New Database("SQLite", "Data Source=:memory:")',
        'Dim other = Stations.Connect()',
        'Dim query = New DBQuery("stations").Where("code", "=", New DBValue("BRI"))',
        'Dim raw = db.Select(query)',
        'Dim rows = db.Select(Of List(Of Stations.Station))(query)',
        'Dim localRows = other.Select(Of LocalStation[])(query)',
        'Dim station = db.SelectOne(Of Stations.Station)(query)',
        'Dim names = db.QuerySql(Of String?[])("SELECT name FROM stations")',
        'Dim rawSql = db.QuerySql("SELECT code FROM stations")',
        'Dim generated = db.InsertReturning(Of Integer)("stations", station, New String[1])',
        'Dim text = raw[0]["code"].ToStr()',
        'Print station.Name'
    ].join('\n'), entryPath);
    const all = [source, compiled];
    const line = 15;
    const hover = expression => ls.hoverSymbol(source, all, line, expression);
    const complete = before => names(ls.completionSymbols(source, all, line, before));
    const signature = before => ls.signatureAt(source, all, line, before).symbol;

    assert.ok(['Database', 'DBQuery', 'DBValue'].every(type => complete('Dim v As ').includes(type)));
    assert.ok(['Open', 'Close', 'IsOpen', 'SupportsTransactions', 'SupportsSavepoints', 'SupportsReturning',
        'Driver', 'Select', 'SelectOne', 'Count', 'Exists', 'Insert', 'InsertMany', 'InsertReturning', 'Update', 'Delete',
        'QuerySql', 'ExecuteSql', 'Tables', 'Columns'].every(member => complete('db.').includes(member)));
    assert.equal(hover('db.Driver').type, 'String');
    assert.equal(hover('other.IsOpen').type, 'Boolean');
    assert.ok(['Where', 'WhereNull', 'OrderBy', 'Project', 'Limit', 'AllRows', 'Table'].every(member =>
        complete('query.').includes(member)));
    assert.equal(hover('query.WhereNull("name").Table').type, 'String');
    assert.equal(hover('raw').type, 'List(Of Dictionary(Of String,DBValue))');
    assert.equal(hover('rawSql[0]["code"]').type, 'DBValue');
    assert.ok(['Kind', 'IsNull', 'ToInt', 'ToDbl', 'ToStr', 'ToBool', 'ToDateTime', 'ToDuration', 'ToBytes'].every(member =>
        complete('raw[0]["code"].').includes(member)));
    assert.equal(hover('raw[0]["code"].IsNull').type, 'Boolean');
    assert.equal(hover('raw[0]["code"].ToBytes()').type, 'Integer[]');
    assert.equal(hover('text').type, 'String');
    assert.equal(hover('rows[0].Name').type, 'String?');
    assert.equal(hover('localRows[0].Code').type, 'String');
    assert.equal(hover('station.Platforms').type, 'Integer?');
    assert.equal(hover('names[0]').type, 'String?');
    assert.equal(hover('generated').type, 'Integer');
    assert.ok(complete('db.Select(Of Stations.').includes('Station'));
    assert.ok(complete('rows[0].').includes('Platforms'));
    assert.ok(complete('db.QuerySql(Of String?[])(').includes('query'));

    assert.deepEqual(signature('New Database("SQLite", ').parameters, ['driver As String', 'source As String']);
    assert.deepEqual(signature('New DBQuery(').parameters, ['table As String']);
    assert.match(signature('New DBValue(').parameters[0], /String\?.*Nothing/);
    assert.equal(signature('db.Select(').type, 'List(Of Dictionary(Of String,DBValue))');
    assert.equal(signature('db.Select(Of LocalStation[])(').type, 'LocalStation[]');
    assert.equal(signature('db.Select(Of LocalStation[])(query, ').parameters.at(-1), 'mapping As Dictionary(Of String,String)');
    assert.equal(signature('db.SelectOne(Of Stations.Station)(').type, 'Stations.Station');
    assert.equal(signature('db.InsertReturning(Of Integer)("stations", station, ').parameters[2], 'columns As String[]');
    assert.equal(signature('db.QuerySql(Of String?[])("SQL", ').type, 'String?[]');
    assert.equal(signature('db.QuerySql("SQL", ').parameters[1], 'parameters As Dictionary(Of String,DBValue)');
    assert.equal(signature('db.ExecuteSql("SQL", ').type, 'Integer');
    assert.equal(signature('query.OrderBy("code", ').parameters[1], 'descending As Boolean');
    assert.equal(signature('query.Limit(5, ').parameters[1], 'offset As Integer');
    assert.deepEqual(signature('raw[0]["code"].ToDateTime(').parameters, []);
    assert.match(hover('Transaction').description, /database connection/i);
});

test('spreadsheet formula recalculation exposes capability, completion and signature help', () => {
    const source = ls.parseDocument([
        'Dim workbook = New Database("Spreadsheet", "stations.ods")',
        'workbook.Open()',
        'Dim supported = workbook.SupportsFormulaEvaluation',
        'Transaction',
        '    workbook.Recalculate()',
        'End Transaction'
    ].join('\n'), entryPath);
    const all = [source];
    const complete = names(ls.completionSymbols(source, all, 4, 'workbook.'));
    assert.ok(complete.includes('Recalculate') && complete.includes('SupportsFormulaEvaluation'));
    const hover = ls.hoverSymbol(source, all, 4, 'workbook.SupportsFormulaEvaluation');
    assert.equal(hover.type, 'Boolean');
    const signature = ls.signatureAt(source, all, 4, 'workbook.Recalculate(').symbol;
    assert.deepEqual(signature.parameters, []);
    assert.match(signature.description, /Transaction/);
});

test('spreadsheet creation, formatting and array formulas expose member help', () => {
    const source = ls.parseDocument('Dim book = New Database("Spreadsheet", "created.xlsx")\nbook.Open()\nbook.FormatRange(', entryPath);
    const all = [source];
    const complete = names(ls.completionSymbols(source, all, 2, 'book.'));
    for (const method of ['CreateWorksheet', 'FormatRange', 'SetSharedFormula', 'SetArrayFormula', 'ClearArrayFormula']) {
        assert.ok(complete.includes(method), method);
        assert.ok(ls.hoverSymbol(source, all, 2, 'book.' + method).description);
    }
    const format = ls.signatureAt(source, all, 2, 'book.FormatRange(').symbol;
    assert.deepEqual(format.parameters, ['sheet As String', 'range As String', 'formatting As Dictionary(Of String,String)']);
    const array = ls.signatureAt(source, all, 2, 'book.SetArrayFormula(').symbol;
    assert.deepEqual(array.parameters, ['sheet As String', 'range As String', 'formula As String']);
});

test('optional native modules require an import and expose typed signatures', () => {
    const bare = ls.parseDocument('Print Math.Mean(', entryPath);
    assert.ok(!ls.completionSymbols(bare, [bare], 0, '').some(item => item.name === 'Math'));
    assert.deepEqual(names(ls.completionSymbols(bare, [bare], 0, 'Import ')), ['Math', 'Inference', 'Map', 'Credentials']);
    assert.deepEqual(names(ls.completionSymbols(bare, [bare], 0, 'Import ', ['CentralTools', 'math'])),
        ['Math', 'Inference', 'Map', 'Credentials', 'CentralTools']);
    const doc = ls.parseDocument('Import Math\nImport Inference\nDim result = Math.LinearRegression(x, y)\nDim text = Inference.Query("OpenAI", "model", "token", "hi")', entryPath);
    const symbols = ls.completionSymbols(doc, [doc], 3, 'Math.');
    assert.ok(symbols.some(item => item.name === 'NormalQuantile'));
    assert.equal(ls.hoverSymbol(doc, [doc], 3, 'result').type, 'Double[]');
    assert.equal(ls.hoverSymbol(doc, [doc], 3, 'text').type, 'String');
    const chat = ls.signatureAt(doc, [doc], 3, 'Inference.ChatWithToolsAt(').symbol;
    assert.equal(chat.type, 'JsonValue');
    assert.ok(chat.parameters.includes('allowedTools As String[]'));
    const local = ls.parseDocument('Module Math\nFunction Local() As Integer\nReturn 1\nEnd Function\nEnd Module', path.resolve('Math.bas'));
    assert.deepEqual(names(ls.completionSymbols(doc, [doc, local], 3, 'Math.')), ['Local']);
    const own = ls.parseDocument('Import Math\nPrint Math.Pow(3, 2)', path.resolve('Math.bas'));
    assert.ok(names(ls.completionSymbols(own, [own], 1, 'Math.')).includes('Pow'));
});

test('the Credentials module exposes nullable reads and typed signatures', () => {
    const doc = ls.parseDocument('Import Credentials\nDim key = Credentials.Read("Dropbox")\nDim gone = Credentials.Remove("Dropbox")', entryPath);
    assert.deepEqual(names(ls.completionSymbols(doc, [doc], 2, 'Credentials.')), ['Read', 'Save', 'Remove']);
    assert.equal(ls.hoverSymbol(doc, [doc], 2, 'key').type, 'String?');
    assert.equal(ls.hoverSymbol(doc, [doc], 2, 'gone').type, 'Boolean');
    assert.deepEqual(ls.signatureAt(doc, [doc], 2, 'Credentials.Save(').symbol.parameters, ['name As String', 'secret As String']);
});

test('Inference M37 streams, conversations, models and JSON schemas expose typed editor help', () => {
    const source = ls.parseDocument([
        'Import Inference',
        'Dim conversation = Inference.Conversation("OpenAI", "model", "token")',
        'Dim history = conversation.History',
        'Dim stream = conversation.Stream("Question")',
        'Dim chunk = stream.Read()',
        'Dim models = Inference.Models("OpenAI", "token")'
    ].join('\n'), entryPath);
    const all = [source];
    const line = 5;
    for (const name of ['Stream', 'StreamAt', 'Conversation', 'RestoreConversationAt', 'Models', 'ModelsAt', 'ChatJson', 'QueryJsonAt'])
        assert.ok(names(ls.completionSymbols(source, all, line, 'Inference.')).includes(name), name);
    assert.equal(ls.hoverSymbol(source, all, line, 'conversation').type, 'InferenceConversation');
    assert.equal(ls.hoverSymbol(source, all, line, 'history').type, 'JsonValue');
    assert.equal(ls.hoverSymbol(source, all, line, 'stream').type, 'InferenceStream');
    assert.equal(ls.hoverSymbol(source, all, line, 'chunk').type, 'String?');
    assert.equal(ls.hoverSymbol(source, all, line, 'models').type, 'JsonValue');
    assert.ok(names(ls.completionSymbols(source, all, line, 'conversation.')).includes('AskWithTools'));
    assert.ok(names(ls.completionSymbols(source, all, line, 'stream.')).includes('IsComplete'));
    const structured = ls.signatureAt(source, all, line, 'conversation.AskJson(').symbol;
    assert.deepEqual(structured.parameters, ['prompt As String', 'schema As JsonValue']);
    assert.equal(structured.type, 'JsonValue');
});

test('Inference M42 local model discovery, hardware selection and inference expose typed editor help', () => {
    const bare = ls.parseDocument('Print Inference.LocalModels()', entryPath);
    assert.ok(!ls.signatureAt(bare, [bare], 0, 'Inference.LocalModels('));
    const source = ls.parseDocument([
        'Import Inference',
        'Dim models = Inference.LocalModels()',
        'Dim downloaded = Inference.LocalDownload("phi-4-mini", "CPU")',
        'Dim reply = Inference.LocalQuery("phi-4-mini", "Question", "Auto")',
        'Dim messages = ParseJson("[]")',
        'Dim answer = Inference.LocalChat("phi-4-mini", messages, "NPU", 64)',
        'Dim streamed = Inference.LocalStream("phi-4-mini", messages, "GPU")',
        'Dim delta = streamed.Read()',
        'Dim hardware = Inference.LocalHardware()',
        'Dim prepared = Inference.LocalPrepare("provider-name")'
    ].join('\n'), entryPath);
    const all = [source];
    const line = 9;
    const suggestions = names(ls.completionSymbols(source, all, line, 'Inference.'));
    for (const name of ['LocalHardware', 'LocalPrepare', 'LocalModels', 'LocalDownload', 'LocalQuery', 'LocalChat', 'LocalStream']) {
        assert.ok(suggestions.includes(name), name);
        assert.ok(ls.hoverSymbol(source, all, line, 'Inference.' + name).description, name);
    }
    for (const name of ['models', 'downloaded', 'answer', 'hardware', 'prepared'])
        assert.equal(ls.hoverSymbol(source, all, line, name).type, 'JsonValue');
    assert.equal(ls.hoverSymbol(source, all, line, 'reply').type, 'String');
    assert.equal(ls.hoverSymbol(source, all, line, 'streamed').type, 'InferenceStream');
    assert.equal(ls.hoverSymbol(source, all, line, 'delta').type, 'String?');
    assert.ok(names(ls.completionSymbols(source, all, line, 'streamed.')).includes('Result'));
    const signature = before => ls.signatureAt(source, all, line, before);
    assert.deepEqual(signature('Inference.LocalHardware(').symbol.parameters, []);
    assert.deepEqual(signature('Inference.LocalPrepare("provider-name"').symbol.parameters, ['provider As String']);
    assert.deepEqual(signature('Inference.LocalModels(').symbol.parameters, []);
    assert.deepEqual(signature('Inference.LocalDownload("phi-4-mini", ').symbol.parameters,
        ['model As String', 'device As String']);
    const query = signature('Inference.LocalQuery("phi-4-mini", "Question", ').symbol;
    assert.deepEqual(query.parameters, ['model As String', 'prompt As String', 'device As String']);
    assert.match(query.description, /Auto.*CPU.*GPU.*NPU/);
    for (const name of ['LocalChat', 'LocalStream']) {
        const prefix = `Inference.${name}("phi-4-mini", messages, `;
        assert.equal(signature(prefix + '32').symbol.parameters[2], 'maxTokens As Integer');
        assert.equal(signature(prefix + '"CPU"').symbol.parameters[2], 'device As String');
        assert.deepEqual(signature(prefix + '"GPU", 32').symbol.parameters,
            ['model As String', 'messages As JsonValue', 'device As String', 'maxTokens As Integer']);
        assert.equal(signature(prefix).signatures.length, 4);
    }
});

test('Map optional module, view and layer members provide typed completion and contextual help', () => {
    const bare = ls.parseDocument('Print Map.Project(', entryPath);
    assert.ok(!names(ls.completionSymbols(bare, [bare], 0, 'Print ')).includes('Map'));
    assert.ok(!ls.signatureAt(bare, [bare], 0, 'Map.Project('));
    const source = ls.parseDocument([
        'Import Map',
        'Dim view = Map.Create(640, 480)',
        'Dim canvas = view.Canvas',
        'Dim attached = Map.Attach(canvas)',
        'Dim layer = view.AddGeoJson("Stations", ParseJson("{}"))',
        'Dim another = view.LoadGeoJson("Lines", "lines.geojson", "EPSG:27700")',
        'Dim picked = view.Select(320, 240)',
        'Dim html = view.LeafletHtml()',
        'Dim coords = Map.Project(-2.5, 51, "EPSG:4326", "EPSG:3857")',
        'Dim ordered = view.Layers',
        'Print view.Layer("Stations").Name'
    ].join('\n'), entryPath);
    const all = [source];
    const line = 10;
    const complete = before => names(ls.completionSymbols(source, all, line, before));
    const hover = expression => ls.hoverSymbol(source, all, line, expression);
    const signature = expression => ls.signatureAt(source, all, line, expression);
    assert.deepEqual(complete('Map.'), ['Create', 'Attach', 'Project']);
    for (const [expression, type] of Object.entries({ view: 'MapView', attached: 'MapView', canvas: 'UICanvas', layer: 'MapLayer',
        another: 'MapLayer', picked: 'JsonValue', html: 'String', coords: 'Double[]', ordered: 'MapLayer[]',
        'view.Layer("Stations").Name': 'String', 'ordered[0].GeoJson': 'JsonValue' }))
        assert.equal(hover(expression).type, type, expression);
    for (const method of ['LayerCount', 'Canvas', 'Selection', 'SetProjection', 'SetTileBasemap', 'FitBounds', 'Render', 'SaveLeaflet']) {
        assert.ok(complete('view.').includes(method), method);
        assert.ok(hover('view.' + method).description, method);
    }
    for (const method of ['Visible', 'Opacity', 'FeatureCount', 'SetStyle', 'SetFeatureStyle', 'ClearFeatureStyle']) {
        assert.ok(complete('ordered[0].').includes(method), method);
        assert.ok(hover('layer.' + method).description, method);
    }
    assert.deepEqual(signature('Map.Project(').symbol.parameters, ['x As Number', 'y As Number', 'sourceCRS As String', 'targetCRS As String']);
    assert.deepEqual(signature('view.AddGeoJson("Stations", parsed, ').symbol.parameters, ['name As String', 'geoJson As JsonValue', 'sourceCRS As String']);
    assert.deepEqual(signature('view.ZoomBy(1, ').symbol.parameters, ['delta As Number', 'x As Number', 'y As Number']);
    assert.deepEqual(signature('view.Select(320, 240, ').symbol.parameters, ['x As Number', 'y As Number', 'tolerance As Number']);
    assert.deepEqual(signature('layer.SetFeatureStyle(').symbol.parameters, ['index As Integer', 'fill As String', 'stroke As String', 'strokeWidth As Number', 'pointRadius As Number']);
    const grammar = require('../syntaxes/geobasic.tmLanguage.json');
    const datatype = grammar.patterns.find(pattern => pattern.name === 'storage.type.geobasic');
    assert.match(datatype.match, /MapView\|MapLayer/);
    assert.ok(grammar.patterns.some(pattern => pattern.match?.includes('(Create|Attach|Project)')));
});

test('portable schema, migration and joined-query contexts resolve native types', () => {
    const source = ls.parseDocument([
        'Type StationInfo',
        '    StationName As String',
        '    RegionName As String?',
        'End Type',
        'Dim db = New Database("SQLite", "Data Source=:memory:")',
        'Dim id = New DBColumn("id", "Integer").Identity()',
        'Dim region = New DBColumn("region", "String", True, 120)',
        'Dim table = New DBTable("stations").Column(id).Column(region).PrimaryKey("id")',
        'Dim migration = New DBMigration(1, "Stations").CreateTable(table)',
        'Dim query = New DBQuery("stations").Alias("s").LeftJoin("regions", "r", "s.region", "r.name").ProjectAs("s.name", "StationName").ProjectAs("r.name", "RegionName")',
        'Dim result = db.Select(Of StationInfo[])(query)',
        'Dim current = db.SchemaVersion()',
        'Dim applied = db.Migrate(migration)',
        'Print result[0].StationName'
    ].join('\n'), entryPath);
    const all = [source];
    const line = 13;
    const hover = expression => ls.hoverSymbol(source, all, line, expression);
    const complete = before => names(ls.completionSymbols(source, all, line, before));
    const signature = before => ls.signatureAt(source, all, line, before).symbol;

    assert.ok(['DBColumn', 'DBTable', 'DBMigration'].every(type => complete('Dim v As ').includes(type)));
    assert.ok(['SupportsTransactionalDdl', 'CreateTable', 'AddColumn', 'CreateIndex', 'DropTable', 'DropColumn',
        'RenameTable', 'RenameColumn', 'TableExists', 'SchemaVersion', 'Migrate'].every(member => complete('db.').includes(member)));
    assert.ok(['Identity', 'WithDefault', 'Nullable', 'Length', 'HasDefault', 'IsIdentity'].every(member => complete('id.').includes(member)));
    assert.ok(['Column', 'Columns', 'PrimaryKey', 'Unique', 'ForeignKey'].every(member => complete('table.').includes(member)));
    assert.ok(['CreateTable', 'RenameColumn', 'AddColumn', 'CreateIndex', 'Version', 'StepCount'].every(member => complete('migration.').includes(member)));
    assert.ok(['Alias', 'InnerJoin', 'LeftJoin', 'ProjectAs'].every(member => complete('query.').includes(member)));

    assert.equal(hover('id').type, 'DBColumn');
    assert.equal(hover('id.Type').type, 'String');
    assert.equal(hover('region.Length').type, 'Integer?');
    assert.equal(hover('table.Columns[0].Name').type, 'String');
    assert.equal(hover('migration.StepCount').type, 'Integer');
    assert.equal(hover('query').type, 'DBQuery');
    assert.equal(hover('result[0].RegionName').type, 'String?');
    assert.equal(hover('current').type, 'Integer');
    assert.equal(hover('applied').type, 'Boolean');

    assert.equal(signature('New DBColumn("region", "String", True, ').parameters[3], 'length As Integer');
    assert.deepEqual(signature('New DBMigration(').parameters, ['version As Integer', 'name As String']);
    assert.equal(signature('table.Column(id').type, 'DBTable');
    assert.equal(signature('query.LeftJoin("regions", "r", "s.region", ').parameters[3], 'rightColumn As String');
    assert.equal(signature('migration.AddColumn("stations", ').parameters[1], 'column As DBColumn');
    assert.equal(signature('db.Migrate(').type, 'Boolean');
    assert.equal(signature('db.CreateTable(').type, '');
    const datatype = require('../syntaxes/geobasic.tmLanguage.json').patterns.find(pattern => pattern.name === 'storage.type.geobasic');
    assert.match(datatype.match, /DBColumn\|DBTable\|DBMigration/);
});

test('structured database expressions and grouped queries expose fluent types and overloads', () => {
    const source = ls.parseDocument([
        'Type RegionSummary',
        '    Region As String',
        '    StationCount As Integer',
        'End Type',
        'Dim db = New Database("SQLite", "Data Source=:memory:")',
        'Dim nameColumn = New DBExpr("name")',
        'Dim bound = New DBValue("Bath")',
        'Dim conditions = nameColumn.Compare("=", bound).Or(nameColumn.IsNull()).Not()',
        'Dim values = New DBValue[2]',
        'Dim membership = nameColumn.In(values)',
        'Dim subquery = New DBQuery("stations").ProjectAs("name", "Name")',
        'Dim existence = New DBExpr(subquery).Exists()',
        'Dim countExpr = New DBExpr("*").Aggregate("COUNT")',
        'Dim query = New DBQuery("stations").Where(conditions).GroupBy("region").ProjectAs("region", "Region").ProjectAs(countExpr, "StationCount").Having(countExpr.Compare(">", New DBValue(1))).OrderBy(countExpr, True)',
        'Dim rows = db.Select(Of RegionSummary[])(query)',
        'Print rows[0].Region'
    ].join('\n'), entryPath);
    const all = [source];
    const line = 15;
    const hover = expression => ls.hoverSymbol(source, all, line, expression);
    const complete = before => names(ls.completionSymbols(source, all, line, before));
    const signature = before => ls.signatureAt(source, all, line, before);

    assert.ok(complete('Dim expression As ').includes('DBExpr'));
    assert.ok(complete('db.').includes('SupportsAdvancedQueries'));
    assert.ok(['Kind', 'Compare', 'And', 'Or', 'Not', 'IsNull', 'IsNotNull', 'In', 'NotIn', 'Between', 'Aggregate', 'Exists', 'Outer'].every(member => complete('nameColumn.').includes(member)));
    assert.ok(['Where', 'GroupBy', 'Having', 'Aggregate', 'ProjectAs', 'OrderBy'].every(member => complete('query.').includes(member)));
    assert.equal(hover('conditions').type, 'DBExpr');
    assert.equal(hover('conditions.Kind').type, 'String');
    assert.equal(hover('membership').type, 'DBExpr');
    assert.equal(hover('existence').type, 'DBExpr');
    assert.equal(hover('query').type, 'DBQuery');
    assert.equal(hover('rows[0].StationCount').type, 'Integer');
    assert.deepEqual(signature('New DBExpr(').signatures.map(overload => overload.parameters[0]),
        ['column As String', 'value As DBValue', 'query As DBQuery']);
    assert.equal(signature('nameColumn.Compare("=", bound').symbol.parameters[1], 'other As DBValue');
    assert.equal(signature('nameColumn.In(subquery').symbol.parameters[0], 'query As DBQuery');
    assert.equal(signature('query.Where(conditions').symbol.parameters[0], 'expression As DBExpr');
    assert.equal(signature('query.OrderBy(countExpr, ').symbol.parameters[0], 'expression As DBExpr');
    assert.equal(signature('query.Aggregate("COUNT", "*", "count", ').symbol.parameters[3], 'distinct As Boolean');
    const datatype = require('../syntaxes/geobasic.tmLanguage.json').patterns.find(pattern => pattern.name === 'storage.type.geobasic');
    assert.match(datatype.match, /DBExpr/);
});

test('analytic database queries expose window, CTE and set operation completion and signatures', () => {
    const source = ls.parseDocument([
        'Type RankedStation',
        '    Code As String',
        '    Position As Integer',
        'End Type',
        'Dim db = New Database("SQLite", "Data Source=:memory:")',
        'Dim spec = New DBWindow().PartitionBy("region").OrderBy("platforms", True).RowsBetween(Nothing, 0)',
        'Dim sum = New DBExpr("platforms").Aggregate("SUM").Over(spec)',
        'Dim rows = New DBQuery("stations").ProjectAs("code", "Code").ProjectAs(sum, "Total")',
        'Dim rankSpec = New DBWindow().OrderBy("Total", True)',
        'Dim rankQuery = New DBQuery("totals").With("totals", rows).ProjectAs("Code", "Code").Window("ROW_NUMBER", "*", "Position", rankSpec)',
        'Dim compound = rankQuery.UnionAll(New DBQuery("totals").ProjectAs("Code", "Code").Window("ROW_NUMBER", "*", "Position", rankSpec))',
        'Dim ranked = db.Select(Of RankedStation[])(compound)',
        'Print ranked[0].Position'
    ].join('\n'), entryPath);
    const all = [source];
    const line = 12;
    const hover = expression => ls.hoverSymbol(source, all, line, expression);
    const complete = before => names(ls.completionSymbols(source, all, line, before));
    const signature = before => ls.signatureAt(source, all, line, before);
    assert.ok(complete('Dim window As ').includes('DBWindow'));
    assert.ok(complete('db.').includes('SupportsAnalyticQueries'));
    assert.ok(['PartitionBy', 'OrderBy', 'RowsBetween', 'HasFrame', 'PartitionColumns'].every(member => complete('spec.').includes(member)));
    assert.ok(['With', 'Union', 'UnionAll', 'Intersect', 'Except', 'Window'].every(member => complete('rows.').includes(member)));
    assert.ok(complete('Dim ordering = New DBWindow().').includes('RowsBetween'));
    assert.ok(complete('Dim report = New DBQuery("stations").ProjectAs("code", "Code").').includes('Window'));
    assert.equal(hover('spec').type, 'DBWindow');
    assert.equal(hover('spec.FrameEnd').type, 'Integer?');
    assert.equal(hover('sum').type, 'DBExpr');
    assert.equal(hover('rankQuery').type, 'DBQuery');
    assert.equal(hover('compound').type, 'DBQuery');
    assert.equal(hover('ranked[0].Position').type, 'Integer');
    assert.deepEqual(signature('New DBWindow(').symbol.parameters, []);
    assert.deepEqual(signature('spec.RowsBetween(Nothing, ').symbol.parameters, ['start As Integer?', 'end As Integer?']);
    assert.equal(signature('rankQuery.With("totals", ').symbol.parameters[1], 'query As DBQuery');
    assert.equal(signature('rankQuery.Window("LAG", "Total", "Prev", rankSpec, 1, ').symbol.parameters[5], 'defaultValue As DBValue');
    const datatype = require('../syntaxes/geobasic.tmLanguage.json').patterns.find(pattern => pattern.name === 'storage.type.geobasic');
    assert.match(datatype.match, /DBWindow/);
});

test('nullable String retains its type and offers only compatible routines and handlers', () => {
    const source = ls.parseDocument([
        'Function OptionalText() As String?',
        '    Return Nothing',
        'End Function',
        'Function Identity(Of T)(value As T) As T',
        '    Return value',
        'End Function',
        'Sub Handler(value As String?)',
        'End Sub',
        'Sub Required(value As String)',
        'End Sub',
        'Function Receiver(value As String?) As Integer',
        '    Return 1',
        'End Function',
        'Dim requiredText As String',
        'Dim optional = Identity(OptionalText())',
        'Dim elements = New String?[2]',
        'Dim list = New List(Of String?)()',
        'Print optional'
    ].join('\n'), entryPath);
    const all = [source];
    const line = 17;
    const hover = expression => ls.hoverSymbol(source, all, line, expression);
    const complete = before => names(ls.completionSymbols(source, all, line, before));
    assert.equal(hover('optional').type, 'String?');
    assert.equal(hover('elements[0]').type, 'String?');
    assert.equal(hover('list[0]').type, 'String?');
    assert.ok(complete('optional.').includes('ToStr'));
    assert.ok(!complete('optional.').includes('Len'));
    assert.ok(complete('requiredText.').includes('Receiver'));
    assert.ok(complete('Async(OptionalText() As ').includes('String?'));
    assert.ok(complete('Async(OptionalText() As String?, ').includes('Handler'));
    assert.ok(!complete('Async(OptionalText() As String?, ').includes('Required'));
    assert.match(hover('String?').description, /Nothing/);
    assert.equal(ls.expressionAt('Dim item As String?', 19), 'String?');
    const grammar = require('../syntaxes/geobasic.tmLanguage.json');
    const datatype = grammar.patterns.find(pattern => pattern.name === 'storage.type.geobasic');
    assert.match(datatype.match, /Database\|DBValue\|DBQuery/);
    assert.ok(datatype.match.includes('String'));
    assert.ok(datatype.match.includes('\\?'));
});

test('HTTP overload signature help follows optional content types and request headers', () => {
    const source = ls.parseDocument([
        'Dim url As String',
        'Dim body As String',
        'Dim headers = New Dictionary(Of String,String)()',
        'Dim data As BinaryData',
        'Print HttpPut(url, body, headers)'
    ].join('\n'), entryPath);
    const all = [source];
    const signature = before => ls.signatureAt(source, all, 4, before);
    assert.equal(signature('HttpPut(url, data, data.MimeType, ').symbol.parameters[1], 'body As BinaryData');
    const headerParameter = 'headers As Dictionary(Of String,String)';
    assert.equal(signature('HttpGet(url, ').symbol.parameters[1], headerParameter);
    assert.equal(signature('HttpDelete(url, ').symbol.parameters[1], headerParameter);
    assert.equal(signature('HttpPut(url, body, ').symbol.parameters[2], 'contentType As String');
    assert.equal(signature('HttpPost(url, body, headers').symbol.parameters[2], headerParameter);
    assert.equal(signature('HttpPost(url, body, Nothing').symbol.parameters[2], headerParameter);
    assert.equal(signature('HttpPut(url, body, "application/json", ').symbol.parameters[3], headerParameter);
    assert.equal(signature('HttpRequest("HEAD", url, headers').symbol.parameters[2], headerParameter);
    assert.equal(signature('HttpRequest("PATCH", url, body').symbol.parameters[2], 'body As String');
    assert.equal(signature('HttpRequest("POST", url, body, headers').symbol.parameters[3], headerParameter);
    const request = signature('HttpRequest("POST", url, body, "application/json", ');
    assert.equal(request.symbol.parameters[4], headerParameter);
    assert.equal(request.signatures.length, 8);
    assert.equal(request.signatures[request.activeSignature], request.symbol);
    assert.equal(signature('url.HttpPost(body, headers').symbol.parameters[1], headerParameter);
    assert.equal(signature('HttpBasicAuth("user", ').symbol.parameters[1], 'password As String');
    assert.deepEqual(signature('HttpBearerAuth(').symbol.parameters, ['token As String']);
});

test('compiled declarations and generic reference constraints preserve HttpResponse members', () => {
    const compiled = ls.parseDocument([
        'Module Workers',
        'Function Fetch(url As String) As HttpResponse',
        '    Return Nothing',
        'End Function',
        'End Module'
    ].join('\n'), path.resolve('Workers.blc'));
    const source = ls.parseDocument([
        'Import Workers',
        'Function Identity(Of T As Class)(value As T) As T',
        '    Return value',
        'End Function',
        'Dim response = Workers.Fetch("https://example.invalid")',
        'Dim copied = Identity(response)',
        'Print copied.StatusCode'
    ].join('\n'), entryPath);
    const all = [source, compiled];
    assert.equal(ls.hoverSymbol(source, all, 6, 'response').type, 'HttpResponse');
    assert.equal(ls.hoverSymbol(source, all, 6, 'copied').type, 'HttpResponse');
    assert.ok(names(ls.completionSymbols(source, all, 6, 'copied.')).includes('Headers'));
});

test('completes direct imported modules, inherited and interface members, enum values and arrays', () => {
    assert.ok(complete('Print vehicles.').includes('CreateTrain'));
    assert.deepEqual(complete('Print VEHICLES.Status.'), ['Scheduled', 'Delayed']);
    assert.ok(complete('train.').includes('Destination'));
    assert.ok(complete('train.').includes('Describe'));
    assert.ok(complete('train.').includes('Gauge'));
    assert.ok(!complete('train.').includes('hidden'));
    assert.ok(!complete('train.').includes('name'));
    assert.ok(complete('copy.').includes('Destination'));
    assert.ok(complete('fleet[0].').includes('Destination'));
    assert.deepEqual(complete('fleet[1].Position.'), ['Latitude', 'JsonSerialize']);
    assert.ok(complete('numbers.').includes('Length'));
    assert.ok(complete('numbers.').includes('Append'));
    assert.ok(!complete('numbers.').includes('Trim'));
    assert.ok(complete('parameter.', 8).includes('Destination'));
    assert.ok(!complete('Print parameter.').includes('Destination'));
});

test('respects quoted import paths and case-insensitive identifiers', () => {
    const source = ls.parseDocument('Import "./Vehicles.bas"\nPrint vehicles.Status.Delayed', entryPath);
    assert.equal(ls.hoverSymbol(source, [source, moduleDoc], 1, 'vehicles.status.delayed').kind, 'enumMember');
    assert.equal(ls.hoverSymbol(source, [source, moduleDoc], 1, 'vehicles.CreateTrain').parameters[0], 'destination As String');
    const notImported = ls.parseDocument('Print vehicles.Status', entryPath);
    assert.equal(ls.hoverSymbol(notImported, [notImported, moduleDoc], 0, 'vehicles.Status'), undefined);
});

test('signature help locates the innermost call and ignores quoted commas and parentheses', () => {
    const help = ls.signatureAt(doc, docs, 10, 'Print MakeDate(2026, Month(UtcNow()), ');
    assert.equal(help.symbol.name, 'MakeDate');
    assert.equal(help.activeParameter, 2);
    assert.equal(ls.signatureAt(doc, docs, 10, 'Print Replace("a,b(", "a", ').activeParameter, 2);
    assert.equal(ls.signatureAt(doc, docs, 10, 'Print vehicles.CreateTrain(').symbol.name, 'CreateTrain');
    assert.equal(ls.signatureAt(doc, docs, 10, 'Dim train = New vehicles.Train(').symbol.name, 'New Train');
});

test('hover resolves member types, inferred variable types and built-in documentation', () => {
    assert.equal(ls.hoverSymbol(doc, docs, 10, 'fleet[1].Position.Latitude').type, 'Double');
    assert.equal(ls.hoverSymbol(doc, docs, 10, 'copy').type, 'Train');
    assert.equal(ls.hoverSymbol(doc, docs, 10, 'toint').name, 'ToInt');
});

test('preserves comment and string offsets and parses Windows paths with diagnostic locations', () => {
    const line = 'Print "He said ""hello""", (1) \'ignored';
    const masked = ls.codeLine(line);
    assert.equal(masked.length, line.length);
    assert.ok(masked.includes('(1)'));
    assert.ok(!masked.includes('hello'));
    assert.deepEqual(ls.parseDiagnostics('C:\\Work Space\\main.bas:12:3: error: Type mismatch.'), [
        { file: 'C:\\Work Space\\main.bas', line: 12, column: 3, message: 'Type mismatch.' }
    ]);
});

test('native API members are inherited, protected Call is scoped, and request signatures are typed', () => {
    const source = ls.parseDocument([
        'Class GeoShade Inherits API',
        '    Sub New(endpoint As String)',
        '        MyBase.New(endpoint)',
        '    End Sub',
        '    Function GetMap() As HttpResponse',
        '        Return Me.Get("maps")',
        '    End Function',
        'End Class',
        'Dim client = New GeoShade("https://example.invalid")',
        'Dim generic As API = client',
        'Dim response = generic.Get("maps")',
        'Dim server = client.ConnectMCP("mcp")',
        'Print response.Body'
    ].join('\n'), entryPath);
    const all = [source];
    const complete = (before, line = 12) => names(ls.completionSymbols(source, all, line, before));
    for (const name of ['Endpoint', 'AuthType', 'AuthToken', 'SetHeader', 'Request', 'Get', 'Post', 'Discover', 'ConnectMCP', 'GetMap']) {
        assert.ok(complete('client.').includes(name), name);
    }
    assert.ok(!complete('client.').includes('Call'));
    assert.ok(!complete('generic.').includes('GetMap'));
    assert.ok(complete('Me.', 5).includes('Call'));
    assert.ok(complete('MyBase.', 5).includes('Call'));
    assert.ok(complete('server.').includes('Tools'));
    assert.ok(complete('Class Another Inherits ').includes('API'));
    assert.equal(ls.hoverSymbol(source, all, 12, 'response').type, 'HttpResponse');
    assert.match(ls.hoverSymbol(source, all, 12, 'client.AuthToken').description, /write-only/i);
    assert.equal(ls.signatureAt(source, all, 12, 'Dim direct = New API(').signatures.length, 2);
    assert.equal(ls.signatureAt(source, all, 2, 'MyBase.New(').signatures.length, 2);
    assert.deepEqual(ls.signatureAt(source, all, 12, 'client.Request("GET", "maps", ').symbol.parameters,
        ['method As String', 'path As String', 'body As String?']);
    assert.deepEqual(ls.signatureAt(source, all, 5, 'MyBase.Call(').symbol.parameters,
        ['method As String', 'path As String', 'body As String?', 'contentType As String?']);
});


test('compiled metadata is preferred for named imports, and quoted paths stay exact', () => {
    const compiled = { ...moduleDoc, fileName: path.resolve('Vehicles.blc'), declarations: [
        { name: 'CompiledOnly', kind: 'routine', type: 'Integer', parameters: ['n As Integer'], line: 1 },
        ...moduleDoc.declarations
    ] };
    const alternatives = [doc, moduleDoc, compiled];
    assert.ok(names(ls.completionSymbols(doc, alternatives, 10, 'vehicles.')).includes('CompiledOnly'));
    const explicitSource = ls.parseDocument('Import "Vehicles.bas"', entryPath);
    assert.ok(!names(ls.completionSymbols(explicitSource, [explicitSource, moduleDoc, compiled], 0, 'vehicles.')).includes('CompiledOnly'));
    const explicitCompiled = ls.parseDocument('Import "Vehicles.blc"', entryPath);
    assert.equal(ls.hoverSymbol(explicitCompiled, [explicitCompiled, compiled], 0, 'vehicles.CompiledOnly').type, 'Integer');
    assert.equal(ls.signatureAt(explicitCompiled, [explicitCompiled, compiled], 0, 'vehicles.CompiledOnly(').symbol.parameters[0], 'n As Integer');
    assert.equal(ls.hoverSymbol(explicitCompiled, [explicitCompiled, moduleDoc], 0, 'vehicles.CreateTrain'), undefined);
    assert.equal(ls.namedImportFile('Vehicles', ['Vehicles.bas', 'VEHICLES.BLC']), 'VEHICLES.BLC');
    assert.equal(ls.namedImportFile('Vehicles', ['Vehicles.blc', 'VEHICLES.BLC', 'Vehicles.bas']), undefined);
});

test('Environment is nullable unless the call supplies a default', () => {
    const source = ls.parseDocument([
        'Dim key = Environment("TIMETABLE_KEY")',
        'Dim port = Environment("TIMETABLE_PORT", "8080")',
        'Dim name = "TIMETABLE_PORT"',
        'Dim received = name.Environment("8080")',
        'Print key'
    ].join('\n'), entryPath);
    const all = [source];
    const type = name => ls.hoverSymbol(source, all, 4, name).type;
    assert.equal(type('key'), 'String?');
    assert.equal(type('port'), 'String');
    assert.equal(type('received'), 'String');
    assert.ok(names(ls.completionSymbols(source, all, 4, 'port.')).includes('Trim'));
    const help = ls.signatureAt(source, all, 4, 'Environment("TIMETABLE_PORT", ');
    assert.deepEqual(help.signatures.map(ls.labelFor), [
        'Environment(name As String) As String?',
        'Environment(name As String, defaultValue As String) As String'
    ]);
    assert.equal(help.activeSignature, 1);
    const setting = ls.signatureAt(source, all, 4, 'SetEnvironment("TIMETABLE_PORT", ');
    assert.deepEqual(setting.signatures.map(ls.labelFor), [
        'SetEnvironment(name As String, value As String?)'
    ]);
});

test('regex and glob completion includes typed capture access', () => {
    const doc = ls.parseDocument([
        'Dim found = RegexMatch("AB12", "([0-9]+)")',
        'Dim group = found.Group(1)',
        'Print found.Value',
        'Print GlobMatch("test.txt", "*.txt")'
    ].join('\n'), entryPath);
    const all = [doc];
    const complete = names(ls.completionSymbols(doc, all, 3, 'found.'));
    for (const name of ['Value', 'Index', 'Length', 'GroupCount', 'Group']) assert.ok(complete.includes(name));
    const group = ls.signatureAt(doc, all, 3, 'found.Group(');
    assert.deepEqual(group.signatures.map(item => ls.labelFor(item)), [
        'Group(number As Integer) As String?', 'Group(name As String) As String?'
    ]);
    assert.ok(names(ls.completionSymbols(doc, all, 3, 'Print ')).includes('GlobMatch'));
});

test('ValueOr takes its result type from the kind of value it replaces', () => {
    const source = ls.parseDocument([
        'Dim key = ValueOr(Environment("TIMETABLE_KEY"), "none")',
        'Dim values As String[]',
        'Dim count = ValueOr(ArrayLen(values), 0)',
        'Dim home = Environment("HOME").ValueOr("/")',
        'Dim size = ArrayLen(values).ValueOr(0)',
        'Dim plain = 4',
        'Dim same = plain.ValueOr(0)',
        'Dim loop = ValueOr(loop, 1)',
        'Print key'
    ].join('\n'), entryPath);
    const all = [source];
    const type = name => ls.hoverSymbol(source, all, 8, name).type;
    assert.deepEqual(['key', 'count', 'home', 'size', 'same', 'loop'].map(type),
        ['String', 'Integer', 'String', 'Integer', 'Integer', 'Integer']);
    const labels = before => ls.signatureAt(source, all, 8, before).signatures.map(ls.labelFor);
    assert.deepEqual(labels('ValueOr('), [
        'ValueOr(value As String?, defaultValue As String) As String',
        'ValueOr(value As Integer?, defaultValue As Integer) As Integer',
        'ValueOr(value As Decimal?, defaultValue As Decimal) As Decimal'
    ]);
    assert.equal(ls.signatureAt(source, all, 8, 'ValueOr(ArrayLen(values), ').activeSignature, 1);
    assert.equal(ls.labelFor(ls.signatureAt(source, all, 8, 'plain.ValueOr(').symbol), 'ValueOr(defaultValue As Integer) As Integer');
    assert.ok(!names(ls.completionSymbols(source, all, 8, 'values.')).includes('ValueOr'));
});

test('the 0.48 library routines have result types and signatures', () => {
    const source = ls.parseDocument([
        'Dim words = Arguments()',
        'Dim roll = RandomInteger(1, 6)',
        'Dim part = RandomDouble()',
        'Dim key = RandomBytes(16)',
        'Dim fare = part.FormatNumber("0.00")',
        'Dim rounded = Round(part, 2)',
        'Dim clock = UtcNow().ToTimeZone("Europe/London")',
        'Dim zone = LocalTimeZone()',
        'Print roll'
    ].join('\n'), entryPath);
    const all = [source];
    const type = name => ls.hoverSymbol(source, all, 8, name).type;
    assert.deepEqual(['words', 'roll', 'part', 'key', 'fare', 'rounded', 'clock', 'zone'].map(type),
        ['String[]', 'Integer', 'Double', 'BinaryData', 'String', 'Double', 'DateTime', 'String']);
    const rounding = ls.signatureAt(source, all, 8, 'Round(part, ');
    assert.deepEqual(rounding.signatures.map(ls.labelFor),
        ['Round(value As Number) As Double', 'Round(value As Number, places As Integer) As Double',
            'Round(value As Decimal) As Decimal', 'Round(value As Decimal, places As Integer) As Decimal']);
    assert.equal(rounding.activeSignature, 1);
    assert.ok(names(ls.completionSymbols(source, all, 8, 'clock.')).includes('FromTimeZone'));
});

test('a debugging session can pass program arguments', () => {
    const settings = require('../package.json').contributes.debuggers[0].configurationAttributes.launch.properties;
    assert.equal(settings.args.type, 'array');
    assert.equal(settings.args.items.type, 'string');
});

test('receiver-style builtins use the first argument, expose array aliases and infer result types', () => {
    const source = ls.parseDocument([
        'Dim text As String = "hello"',
        'Dim numbers = New Integer[2]',
        'Dim more = numbers.Append(3)',
        'Dim words = text.Split(",")',
        'Dim length = text.Trim().Len()',
        'Dim dt As DateTime',
        'Print text'
    ].join('\n'), entryPath);
    const all = [source];
    const completion = before => names(ls.completionSymbols(source, all, 6, before));
    assert.ok(completion('text.').includes('Len'));
    assert.ok(!completion('text.').includes('Append'));
    assert.ok(completion('numbers.').includes('Append'));
    assert.ok(completion('more.').includes('Concat'));
    assert.ok(completion('words.').includes('Join'));
    assert.ok(completion('dt.').includes('AddYears'));
    assert.ok(completion('"hello".').includes('Len'));
    assert.ok(completion('text.Trim().').includes('Len'));
    assert.equal(ls.hoverSymbol(source, all, 6, 'length').type, 'Integer');
    assert.equal(ls.hoverSymbol(source, all, 6, 'more').type, 'Integer[]');
    assert.equal(ls.hoverSymbol(source, all, 6, 'numbers.Append').description.includes('ArrayAppend'), true);
    const call = ls.signatureAt(source, all, 6, 'numbers.Append(');
    assert.deepEqual(call.symbol.parameters, ['value As Integer']);
    assert.equal(call.symbol.type, 'Integer[]');
    assert.deepEqual(ls.signatureAt(source, all, 6, 'text.Trim().Len(').symbol.parameters, []);
    assert.equal(ls.expressionAt('Print text.Trim().Len()', 19), 'text.Trim().Len()');
});

test('receiver-style user routines use visible parameters and preserve actual member priority', () => {
    const source = ls.parseDocument([
        'Class Counter',
        '    Public Property Len As Integer',
        'End Class',
        'Function Len(counter As Counter) As String',
        'End Function',
        'Function DoubleUp(n As Double, count As Integer) As Double',
        'End Function',
        'Function Append(n As String) As Integer',
        'End Function',
        'Dim n As Integer',
        'Dim text As String',
        'Dim values As Integer[]',
        'Dim c As Counter',
        'Print n'
    ].join('\n'), entryPath);
    const all = [source];
    const completion = before => names(ls.completionSymbols(source, all, 13, before));
    assert.ok(completion('n.').includes('DoubleUp'));
    assert.ok(!completion('text.').includes('DoubleUp'));
    assert.ok(!completion('text.').includes('Len'));
    assert.ok(!completion('values.').includes('Append'));
    assert.ok(completion('values.').includes('ArrayAppend'));
    assert.equal(ls.hoverSymbol(source, all, 13, 'c.Len').kind, 'property');
    assert.deepEqual(ls.signatureAt(source, all, 13, 'n.DoubleUp(').symbol.parameters, ['count As Integer']);
});

test('structured exception help includes scoped catch variables, properties and constructor', () => {
    const source = ls.parseDocument([
        'Try',
        '    Dim hidden As Integer = 1',
        '    Throw New Exception("failed")',
        'Catch problem As Exception',
        '    Print problem.Message',
        '    Try',
        '        Throw "inner"',
        '    Catch problem',
        '        Print problem.Line',
        '    End Try',
        '    Print problem.Source',
        'Finally',
        '    Print "cleanup"',
        'End Try',
        'Print "finished"'
    ].join('\n'), entryPath);
    const all = [source];
    const completion = (before, line) => names(ls.completionSymbols(source, all, line, before));
    for (const word of ['Try', 'Catch', 'Finally', 'Throw', 'Exception']) {
        assert.ok(completion('Print ', 14).includes(word));
        assert.ok(ls.hoverSymbol(source, all, 14, word).description);
    }
    assert.ok(!completion('Print ', 4).includes('hidden'));
    assert.ok(completion('problem.', 4).includes('Message'));
    assert.ok(completion('problem.', 8).includes('Line'));
    assert.equal(ls.hoverSymbol(source, all, 10, 'problem.Source').type, 'String');
    assert.ok(!completion('Print ', 11).includes('problem'));
    assert.ok(!completion('Print ', 14).includes('problem'));
    assert.equal(ls.hoverSymbol(source, all, 4, 'problem').type, 'Exception');
    assert.deepEqual(ls.signatureAt(source, all, 2, 'Throw New Exception(').symbol.parameters, ['message As String']);
});

test('Transaction keyword help, nested block scope, grammar and snippet', () => {
    const source = ls.parseDocument([
        'Dim balance As Integer = 1',
        'Transaction',
        '    Dim tentative As Integer = 2',
        '    Transaction',
        '        Dim nested As String = "pending"',
        '        Print nested',
        '    End Transaction',
        '    Print tentative',
        'End Transaction',
        'Print balance'
    ].join('\n'), entryPath);
    const completion = line => names(ls.completionSymbols(source, [source], line, 'Print '));
    assert.ok(completion(5).includes('nested'));
    assert.ok(completion(5).includes('tentative'));
    assert.ok(completion(5).includes('balance'));
    assert.ok(!completion(7).includes('nested'));
    assert.ok(completion(7).includes('tentative'));
    assert.ok(!completion(9).includes('tentative'));
    assert.ok(completion(9).includes('Transaction'));
    assert.match(ls.hoverSymbol(source, [source], 1, 'Transaction').description, /savepoints/);
    const grammar = require('../syntaxes/geobasic.tmLanguage.json');
    assert.match(grammar.patterns.find(pattern => pattern.name === 'keyword.control.geobasic').match, /Transaction/);
    assert.deepEqual(require('../snippets/geobasic.json')['Transaction block'].body,
        ['Transaction', '    $0', 'End Transaction']);
    const indentation = require('../language-configuration.json').indentationRules;
    assert.ok(new RegExp(indentation.increaseIndentPattern).test('    Transaction'));
    assert.ok(new RegExp(indentation.decreaseIndentPattern).test('    End Transaction'));
});

test('generic types and routines, lists, dictionaries and nullable array lengths', () => {
    const source = ls.parseDocument([
        'Class Box(Of T)',
        '    Public Property Value As T',
        '    Public Sub New(value As T)',
        '    End Sub',
        'End Class',
        'Function Identity(Of T)(value As T) As T',
        '    Return value',
        'End Function',
        'Dim box = New Box(Of String)("text")',
        'Dim items As List(Of Box(Of Integer))',
        'Dim map = New Dictionary(Of String,Integer)()',
        'Dim answer = Identity(Of Integer)(42)',
        'Dim array = New Integer[0]',
        'Dim length = ArrayLen(array)',
        'Print answer'
    ].join('\n'), entryPath);
    const all = [source];
    const at = before => names(ls.completionSymbols(source, all, 14, before));
    assert.ok(at('Dim t As ').includes('List'));
    assert.ok(at('Dim t As ').includes('Dictionary'));
    assert.ok(at('box.').includes('Value'));
    assert.equal(ls.hoverSymbol(source, all, 14, 'box.Value').type, 'String');
    assert.ok(at('items.').includes('Add'));
    assert.equal(ls.hoverSymbol(source, all, 14, 'items[0].Value').type, 'Integer');
    assert.ok(at('map.').includes('ContainsKey'));
    assert.deepEqual(ls.signatureAt(source, all, 14, 'map.Add(').symbol.parameters, ['key As String', 'value As Integer']);
    assert.equal(ls.hoverSymbol(source, all, 14, 'answer').type, 'Integer');
    assert.deepEqual(ls.signatureAt(source, all, 14, 'Identity(Of String)(').symbol.parameters, ['value As String']);
    assert.equal(ls.hoverSymbol(source, all, 14, 'array.Len').type, 'Integer?');
    assert.equal(ls.hoverSymbol(source, all, 14, 'length').type, 'Integer?');
});


test('generic method and routine inference specialize known argument types and receiver calls', () => {
    const source = ls.parseDocument([
        'Class Box(Of T)',
        '    Public Property Value As T',
        '    Public Function Convert(Of U)(value As U) As U',
        '        Return value',
        '    End Function',
        'End Class',
        'Function Identity(Of T)(value As T) As T',
        '    Return value',
        'End Function',
        'Function First(Of T)(items As List(Of T)) As T',
        '    Return items[0]',
        'End Function',
        'Function Choose(Of T)(left As T, right As T) As T',
        '    Return left',
        'End Function',
        'Dim boxed = New Box(Of Integer)()',
        'Dim items = New List(Of String)()',
        'Dim value = boxed.Convert("Bath")',
        'Dim explicit = boxed.Convert(Of Boolean)(True)',
        'Dim inferred = Identity(42)',
        'Dim element = First(items)',
        'Dim alternate = items.First()',
        'Dim conflicting = Choose(1, "x")',
        'Dim reference = boxed.Convert(boxed)',
        'Print value'
    ].join('\n'), entryPath);
    const all = [source];
    const hover = expression => ls.hoverSymbol(source, all, 24, expression);
    assert.equal(hover('value').type, 'String');
    assert.equal(hover('explicit').type, 'Boolean');
    assert.equal(hover('inferred').type, 'Integer');
    assert.equal(hover('element').type, 'String');
    assert.equal(hover('alternate').type, 'String');
    assert.equal(hover('reference.Value').type, 'Integer');
    assert.equal(hover('boxed.Convert(42)').type, 'Integer');
    assert.equal(hover('Choose(1, "x")').typeParameters[0], 'T');
    assert.deepEqual(ls.signatureAt(source, all, 24, 'boxed.Convert(42').symbol.parameters, ['value As Integer']);
    assert.deepEqual(ls.signatureAt(source, all, 24, 'boxed.Convert(Of String)(').symbol.parameters, ['value As String']);
    assert.deepEqual(ls.signatureAt(source, all, 24, 'Choose(1, ').symbol.parameters, ['left As Integer', 'right As Integer']);
    assert.ok(names(ls.completionSymbols(source, all, 24, 'value.')).includes('Len'));
    assert.ok(names(ls.completionSymbols(source, all, 24, 'items.')).includes('First'));
    assert.equal(ls.expressionAt('Print boxed.Convert(42)', 15), 'boxed.Convert(42)');
});

test('For Each iterators use collection element or pair types and remain within loop scope', () => {
    const source = ls.parseDocument([
        'Class Box',
        '    Public Property Label As String',
        'End Class',
        'Dim values = New Box[2]',
        'Dim words = New List(Of String)()',
        'Dim map = New Dictionary(Of String,Box)()',
        'For Each item In values',
        '    Print item.Label',
        '    For Each word In words',
        '        Print word.Len()',
        '    Next word',
        '    Print item.Label',
        'Next item',
        'For Each pair In map',
        '    Print pair.Key',
        '    Print pair.Value.Label',
        'Next pair',
        'For Each label As String In words',
        '    Print label',
        'Next label',
        'Print "done"'
    ].join('\n'), entryPath);
    const all = [source];
    const hover = (line, expr) => ls.hoverSymbol(source, all, line, expr);
    const complete = (line, before) => names(ls.completionSymbols(source, all, line, before));
    assert.equal(hover(7, 'item').type, 'Box');
    assert.equal(hover(7, 'item.Label').type, 'String');
    assert.ok(complete(9, 'word.').includes('Len'));
    assert.ok(complete(9, 'item.').includes('Label'));
    assert.ok(!complete(11, 'Print ').includes('word'));
    assert.ok(!complete(13, 'Print ').includes('item'));
    assert.equal(hover(14, 'pair').type, 'KeyValuePair(Of String,Box)');
    assert.equal(hover(14, 'pair.Key').type, 'String');
    assert.equal(hover(15, 'pair.Value.Label').type, 'String');
    assert.deepEqual(complete(14, 'pair.').filter(name => ['Key', 'Value'].includes(name)), ['Key', 'Value']);
    assert.equal(hover(18, 'label').type, 'String');
    assert.ok(!complete(20, 'Print ').includes('label'));
    assert.ok(complete(20, 'Print ').includes('Each'));
    assert.ok(complete(20, 'Print ').includes('In'));
});


test('inferred generic class constructors provide completed types and constructor hints', () => {
    const source = ls.parseDocument([
        'Class Crate(Of T)',
        '    Public Property Value As T',
        '    Public Sub New(value As T)',
        '    End Sub',
        'End Class',
        'Dim inferred = New Crate(42)',
        'Dim words = New List(Of String)()',
        'Dim nested = New Crate(words)',
        'Print inferred.Value'
    ].join('\n'), entryPath);
    const all = [source];
    assert.equal(ls.hoverSymbol(source, all, 8, 'inferred').type, 'Crate(Of Integer)');
    assert.equal(ls.hoverSymbol(source, all, 8, 'inferred.Value').type, 'Integer');
    assert.ok(names(ls.completionSymbols(source, all, 8, 'nested.Value.')).includes('Add'));
    const hint = ls.signatureAt(source, all, 8, 'Dim c = New Crate(42');
    assert.equal(hint.symbol.name, 'New Crate(Of Integer)');
    assert.deepEqual(hint.symbol.parameters, ['value As Integer']);
});

test('constants have inferred types within their scope and across modules', () => {
    const units = ls.parseDocument([
        'Module Units',
        '    Const MetresPerMile = 1609.344',
        '    Const Marathon = MetresPerMile * 26.2',
        '    Const Feet As Integer = 5280',
        'End Module'
    ].join('\n'), path.resolve('Units.bas'));
    const source = ls.parseDocument([
        'Import Units',
        'Const Day = 24 * 60 * 60',
        "Const Greeting = \"Hello, \" & \"it's\" ' a comment",
        'Const Quick = Not False',
        'Const Tenth = .5 / 5',
        'Const Long = Units.Marathon + Day',
        'Function Age(seconds As Integer) As Double',
        '    Const Week = Day * 7',
        '    Return seconds / Week',
        'End Function',
        'Print Day'
    ].join('\n'), entryPath);
    const all = [source, units];
    const hover = (line, expression) => ls.hoverSymbol(source, all, line, expression);
    const type = (line, expression) => hover(line, expression)?.type;
    assert.equal(type(10, 'Day'), 'Integer');
    assert.equal(type(10, 'Greeting'), 'String');
    assert.equal(type(10, 'Quick'), 'Boolean');
    assert.equal(type(10, 'Tenth'), 'Double');
    assert.equal(type(10, 'Long'), 'Double');
    assert.equal(type(8, 'Week'), 'Integer');
    assert.equal(type(10, 'Week'), undefined);
    assert.equal(type(10, 'Units.Marathon'), 'Double');
    assert.equal(type(10, 'Units.Feet'), 'Integer');
    assert.match(hover(10, 'Greeting').description, /"Hello, " & "it's"\./);
    assert.equal(ls.labelFor(hover(10, 'Day')), 'Const Day As Integer');
    assert.equal(ls.labelFor(hover(10, 'Units.Feet')), 'Const Feet As Integer');
    const completion = (line, before) => ls.completionSymbols(source, all, line, before);
    assert.ok(completion(8, 'Print ').some(item => item.name === 'Day' && item.kind === 'constant'));
    assert.ok(names(completion(8, 'Print ')).includes('Week'));
    assert.ok(!names(completion(10, 'Print ')).includes('Week'));
    assert.ok(names(completion(10, 'Print Units.')).includes('Marathon'));
    assert.ok(names(completion(10, 'Print Greeting.')).includes('UCase'));
});

test('ElseIf, Exit, Continue, Const and shorthand assignment have help, highlighting and snippets', () => {
    for (const word of ['ElseIf', 'Exit', 'Continue', 'Const'])
        assert.ok(ls.library.some(item => item.name === word && item.kind === 'keyword' && item.description), word);

    // None of these words is reserved, so an ordinary use is not highlighted as a statement.
    const { patterns } = require('../syntaxes/geobasic.tmLanguage.json');
    const scope = text => {
        const rule = patterns.find(({ match }) => {
            // The grammar's inline case option applies to the whole pattern in these rules.
            const found = match?.startsWith('(?i)') && new RegExp(match.slice(4), 'iu').exec(text);
            return found && found.index === 0 && found[0].trim();
        });
        return rule && (rule.name || rule.captures['1'].name);
    };
    for (const text of ['ElseIf total > 3 Then', '    elseif (a) = 2 Then', 'Exit For', '  Continue While'])
        assert.equal(scope(text), 'keyword.control.contextual.geobasic', text);
    assert.equal(scope('Const Day = 86400'), 'storage.type.geobasic');
    for (const text of ['ElseIf(3)', 'exit = 2', 'Exit()', 'continue += 1', 'const = 4', 'const.Name = 1'])
        assert.equal(scope(text), undefined, text);
    const operator = new RegExp(patterns.find(pattern => pattern.name === 'keyword.operator.geobasic').match);
    for (const text of ['+=', '-=', '*=', '/=', '&=']) assert.equal(operator.exec(text)[0], text);

    const { increaseIndentPattern, decreaseIndentPattern } = require('../language-configuration.json').indentationRules;
    for (const text of ['ElseIf total = 2 Then', '    elseif total = 2 then', 'Else If total = 2 Then', 'Else']) {
        assert.ok(new RegExp(increaseIndentPattern).test(text), text);
        assert.ok(new RegExp(decreaseIndentPattern).test(text), text);
    }
    for (const text of ['Exit For', 'Continue While', 'elseif = 2']) {
        assert.ok(!new RegExp(increaseIndentPattern).test(text), text);
        assert.ok(!new RegExp(decreaseIndentPattern).test(text), text);
    }
    const snippets = require('../snippets/geobasic.json');
    assert.deepEqual(snippets['If / ElseIf / Else block'].body,
        ['If ${1:condition} Then', '    ${2}', 'ElseIf ${3:condition} Then', '    ${4}', 'Else', '    $0', 'End If']);
    assert.deepEqual(snippets['Constant'].body, ['Const ${1:Name} = ${2:value}', '$0']);
});

test('For Each grammar and snippet follow the existing For block indentation', () => {
    const grammar = require('../syntaxes/geobasic.tmLanguage.json');
    const control = grammar.patterns.find(pattern => pattern.name === 'keyword.control.geobasic');
    assert.ok(control.match.includes('|Each|In|'));
    const snippets = require('../snippets/geobasic.json');
    assert.ok(snippets['For Each loop'].body[0].includes('For Each'));
    const indentation = require('../language-configuration.json').indentationRules;
    assert.ok(new RegExp(indentation.increaseIndentPattern).test('    For Each item In collection'));
    assert.ok(new RegExp(indentation.decreaseIndentPattern).test('    Next item'));
});


test('generic interfaces specialize inherited members and generic method constraints', () => {
    const source = ls.parseDocument([
        'Interface IShape',
        '    ReadOnly Property Name As String',
        'End Interface',
        'Interface IReader(Of T As IShape)',
        '    Function Read() As T',
        '    Function Echo(Of U As T)(value As U) As U',
        'End Interface',
        'Interface IChild(Of T As IShape) Inherits IReader(Of T)',
        'End Interface',
        'Class Shape Implements IShape',
        '    Public ReadOnly Property Name As String',
        'End Class',
        'Dim reader As IChild(Of IShape)',
        'Dim shape As Shape',
        'Dim result = reader.Echo(shape)',
        'Print result.Name'
    ].join('\n'), entryPath);
    const all = [source];
    assert.ok(names(ls.completionSymbols(source, all, 15, 'reader.')).includes('Read'));
    assert.equal(ls.hoverSymbol(source, all, 15, 'reader.Read').type, 'IShape');
    const echo = ls.hoverSymbol(source, all, 15, 'reader.Echo');
    assert.deepEqual(echo.typeParameters, ['U']);
    assert.deepEqual(echo.typeConstraints.U, ['IShape']);
    assert.match(ls.labelFor(echo), /Echo\(Of U As IShape\)/);
    assert.equal(ls.hoverSymbol(source, all, 15, 'result.Name').type, 'String');
    assert.match(ls.labelFor(ls.signatureAt(source, all, 15, 'reader.Echo(shape').symbol), /Echo\(Of Shape\)\(value As Shape\) As Shape/);
});

test('named and multiple constraints provide scoped members and suppress ineligible inferred receiver calls', () => {
    const source = ls.parseDocument([
        'Interface IShape',
        '    ReadOnly Property Name As String',
        'End Interface',
        'Class Shape Implements IShape',
        '    Public ReadOnly Property Name As String',
        'End Class',
        'Class Container(Of T As IShape)',
        '    Public Overridable Function Make(Of U As {T, New})(value As U) As String',
        '        Dim instance As U = New U()',
        '        Return value.Name',
        '    End Function',
        'End Class',
        'Function Describe(Of T As {IShape, New}, V As Structure)(value As T, count As V) As String',
        '    Return value.Name',
        'End Function',
        'Dim shape = New Shape()',
        'Dim n As Integer',
        'Dim container As Container(Of IShape)',
        'Print shape'
    ].join('\n'), entryPath);
    const all = [source];
    assert.equal(ls.hoverSymbol(source, all, 9, 'value.Name').type, 'String');
    assert.equal(ls.hoverSymbol(source, all, 9, 'instance.Name').type, 'String');
    const constrained = ls.hoverSymbol(source, all, 9, 'U');
    assert.deepEqual(constrained.constraints, ['T', 'New']);
    assert.match(ls.labelFor(constrained), /U As \{T, New\}/);
    assert.match(ls.labelFor(ls.signatureAt(source, all, 8, 'Dim instance As U = New U(').symbol), /New U\(\)/);
    assert.equal(ls.hoverSymbol(source, all, 13, 'value.Name').type, 'String');
    assert.ok(!names(ls.completionSymbols(source, all, 18, 'Print ')).includes('U'));
    assert.ok(names(ls.completionSymbols(source, all, 18, 'shape.')).includes('Describe'));
    assert.ok(!names(ls.completionSymbols(source, all, 18, 'n.')).includes('Describe'));
    assert.match(ls.labelFor(ls.signatureAt(source, all, 18, 'Describe(').symbol), /T As \{IShape, New\},V As Structure/);
    const method = ls.hoverSymbol(source, all, 18, 'container.Make');
    assert.match(ls.labelFor(method), /Overridable Make\(Of U As \{IShape, New\}\)/);
});

test('compiled-only generic interface inheritance retains caller-defined argument types', () => {
    const contract = ls.parseDocument([
        'Module Contracts',
        'Interface IBase(Of T)',
        '    Function GetValue() As T',
        '    Function Convert(Of U As Class)(value As U) As U',
        'End Interface',
        'Interface IReader(Of T) Inherits IBase(Of T)',
        'End Interface',
        'End Module'
    ].join('\n'), path.resolve('Contracts.blc'));
    const source = ls.parseDocument([
        'Import Contracts',
        'Class Place',
        '    Public Property Label As String',
        'End Class',
        'Dim reader As Contracts.IReader(Of Place)',
        'Dim place As Place',
        'Dim converted = reader.Convert(place)',
        'Print reader.GetValue().Label'
    ].join('\n'), entryPath);
    const all = [source, contract];
    assert.equal(ls.hoverSymbol(source, all, 7, 'reader.GetValue().Label').type, 'String');
    assert.ok(names(ls.completionSymbols(source, all, 7, 'reader.GetValue().')).includes('Label'));
    assert.equal(ls.hoverSymbol(source, all, 7, 'converted.Label').type, 'String');
    assert.match(ls.labelFor(ls.signatureAt(source, all, 7, 'reader.Convert(').symbol), /U As Class/);
});

test('Async syntax provides typed result signature and contextual sender and handler completion', () => {
    const doc = ls.parseDocument([
        'Function Sender(value As Integer) As Integer',
        '    Return value',
        'End Function',
        'Sub Notify()',
        'End Sub',
        'Sub Handler(value As Integer?)',
        '    Print value',
        'End Sub',
        'Sub Incompatible(value As String)',
        'End Sub',
        'Class Receiver',
        '    Public Sub Complete(value As Integer?)',
        '    End Sub',
        '    Public Sub Bad(value As String)',
        '    End Sub',
        '    Public Function Fetch(value As Integer) As Integer',
        '        Return value',
        '    End Function',
        'End Class',
        'Dim target = New Receiver()',
        'Async(Sender(42) As Integer?, Handler)'
    ].join('\n'), entryPath);
    const all = [doc];
    const line = 20;
    const complete = before => names(ls.completionSymbols(doc, all, line, before));
    assert.match(ls.hoverSymbol(doc, all, line, 'Async').description, /handler/i);
    const sender = complete('Async(');
    assert.ok(sender.includes('Sender'));
    assert.ok(sender.includes('Notify'));
    assert.ok(sender.includes('HttpGet'));
    assert.ok(sender.includes('HttpPut'));
    assert.ok(sender.includes('target'));
    assert.ok(complete('Async(target.').includes('Fetch'));
    assert.equal(ls.signatureAt(doc, all, line, 'Async(target.Fetch(').symbol.parameters[0], 'value As Integer');
    assert.equal(ls.signatureAt(doc, all, line, 'Async(HttpGet(').symbol.name, 'HttpGet');
    const resultType = complete('Async(Sender(42) As ');
    assert.ok(resultType.includes('Integer?'));
    const handler = complete('Async(Sender(42) As Integer?, ');
    assert.ok(handler.includes('Handler'));
    assert.ok(!handler.includes('Incompatible'));
    assert.ok(handler.includes('target'));
    const member = complete('Async(target.Fetch(42) As Integer?, target.');
    assert.ok(member.includes('Complete'));
    assert.ok(!member.includes('Bad'));
    const signature = ls.signatureAt(doc, all, line, 'Async(target.Fetch(42) As Integer?, ');
    assert.equal(signature.symbol.name, 'Async');
    assert.equal(signature.activeParameter, 1);
    assert.match(ls.hoverSymbol(doc, all, line, 'Wait').description, /60 seconds/);
    assert.ok(complete('Wait(').includes('Sender'));
    assert.ok(complete('Wait(Sender(42) As Integer?, ').includes('Handler'));
    assert.ok(!complete('Wait(Sender(42) As Integer?, ').includes('Incompatible'));
    assert.ok(complete('Wait(Sender(42) As Integer?, Handler, ').includes('Seconds'));
    const waitSignature = ls.signatureAt(doc, all, line, 'Wait(Sender(42) As Integer?, Handler, ');
    assert.equal(waitSignature.symbol.name, 'Wait');
    assert.equal(waitSignature.activeParameter, 2);
    assert.match(waitSignature.symbol.parameters[2], /Duration or Number/);
});

test('Watch suggests handlers which accept a path in both call forms', () => {
    const doc = ls.parseDocument([
        'Sub Changed(path As String)',
        'End Sub',
        'Sub Incompatible(value As Integer)',
        'End Sub',
        'Class Folder',
        '    Public Sub Watch(count As Integer)',
        '    End Sub',
        '    Public Sub Arrived(path As String)',
        '    End Sub',
        'End Class',
        'Dim inbox = "inbox"',
        'Dim folder = New Folder()',
        'inbox.Watch(Changed)'
    ].join('\n'), entryPath);
    const all = [doc];
    const complete = before => names(ls.completionSymbols(doc, all, 12, before));
    assert.ok(complete('inbox.').includes('Watch'));
    for (const call of ['Watch(inbox, ', 'inbox.Watch(', 'HomeDirectory().Watch(']) {
        assert.ok(complete(call).includes('Changed'), call);
        assert.ok(!complete(call).includes('Incompatible'), call);
        assert.ok(complete(call + 'folder.').includes('Arrived'), call);
        assert.ok(!complete(call + 'folder.').includes('Watch'), call);
    }
    assert.ok(complete('Watch(').includes('inbox'));
    assert.ok(complete('inbox.Watch(Changed, ').includes('Seconds'));
    assert.ok(complete('folder.Watch(').includes('Incompatible'));
    const help = ls.signatureAt(doc, all, 12, 'inbox.Watch(Changed, ');
    assert.equal(ls.labelFor(help.symbol), 'Watch(Handler, timeout As Duration or Number)');
    assert.equal(help.activeParameter, 1);
});

test('access rights are read with one argument and changed with two', () => {
    const doc = ls.parseDocument('Dim locked = "report.txt".Writable()\nDim path = "report.txt"\nPrint locked', entryPath);
    assert.equal(ls.hoverSymbol(doc, [doc], 2, 'locked').type, 'Boolean');
    const help = ls.signatureAt(doc, [doc], 2, 'path.Writable(');
    assert.deepEqual(help.signatures.map(ls.labelFor), ['Writable() As Boolean', 'Writable(allowed As Boolean)']);
});

test('expressions inside text that begins with $ have help and completion', () => {
    const line = 'Print $"Platform {number.ToStr()} ""to"" {{no}} {stations["Bath, (Spa"]} {$"a {Name(2)}"}." & number';
    const at = word => line.indexOf(word);
    // The expressions keep their columns, and everything around them is blank.
    const code = ls.codeLine(line);
    assert.equal(code.length, line.length);
    assert.equal(code.trim().replace(/\s+/g, ' '), 'Print number.ToStr() stations[ ] Name(2) & number');
    for (const word of ['number.', 'stations', 'Name']) assert.equal(code.indexOf(word), at(word), word);
    assert.equal(ls.codeLine('Print $"a {1 } b" \' it\'s').trimEnd(), 'Print      1');
    assert.equal(ls.codeLine('Print $"a \'b\' {4}"').trimEnd(), 'Print          4');
    assert.equal(ls.codeLine('Print $"a {4 \' "}"').trimEnd(), 'Print      4');
    for (const [start, inText] of [['Print $"Pl', true], ['Print $"Pl {', false], ['Print $"Pl {number', false], ['Print $"Pl {number}', true],
        ['Print $"Pl {number}"', false], ['Print $"Pl {{number', true], ['Print $"Pl {stations["Ba', true], ['Print $"Pl {4 \' no', true],
        ['Print "Pl {number', true], ['Print "Pl"', false], ['Print 4 \' "no"', true], ['', false]])
        assert.equal(ls.endsInText(start), inText, start);

    assert.equal(ls.expressionAt(line, at('number.') + 2), 'number');
    assert.equal(ls.expressionAt(line, at('stations') + 1), 'stations');
    assert.equal(ls.expressionAt(line, at('Name') + 1), 'Name(2)');
    for (const word of ['Platform', 'to""', 'no}', 'Bath', 'a {'])
        assert.equal(ls.expressionAt(line, at(word) + 1), undefined, word);

    const doc = ls.parseDocument([
        'Function Name(index As Integer) As String',
        '    Return $"train {index}"',
        'End Function',
        'Dim number = 4',
        'Dim label = $"Platform {number}, (track {number})"',
        'Const Braces = $"{{}}"',
        'Dim missing As String?',
        'Print label'
    ].join('\n'), entryPath);
    const all = [doc];
    const complete = before => names(ls.completionSymbols(doc, all, 7, before));
    assert.equal(ls.hoverSymbol(doc, all, 7, 'label').type, 'String');
    assert.equal(ls.hoverSymbol(doc, all, 7, 'Braces').type, 'String');
    assert.ok(complete('Print $"Platform {').includes('number'));
    assert.ok(complete('Print $"Platform {number.').includes('ToStr'));
    assert.ok(!complete('Print $"Platform {number.').includes('UCase'));
    assert.ok(complete('Print $"Platform {number}".').includes('UCase'));
    assert.ok(complete('Print $"Platform {number}, {$"{number}".').includes('UCase'));
    const inside = ls.signatureAt(doc, all, 7, 'Print $"Platform {number}, {Name(');
    assert.equal(ls.labelFor(inside.symbol), 'Name(index As Integer) As String');
    const after = ls.signatureAt(doc, all, 7, 'Print Replace($"{number}, (a", ');
    assert.equal(after.symbol.name, 'Replace');
    assert.equal(after.activeParameter, 1);
    assert.equal(ls.callAt('Print Replace($"{number}, (a", ').arguments.length, 2);
});

test('text that begins with $ highlights its expressions as code', () => {
    const { patterns } = require('../syntaxes/geobasic.tmLanguage.json');
    const text = patterns.find(pattern => pattern.name === 'string.quoted.double.interpolated.geobasic');
    // The rule for a comment stays first and that for an ordinary text cannot take the opening mark.
    assert.ok(patterns.indexOf(text) < patterns.findIndex(pattern => pattern.name === 'string.quoted.double.geobasic'));
    assert.ok(new RegExp('^' + text.begin).test('$"Platform'));
    assert.ok(!new RegExp('^' + text.begin).test('"Platform'));
    const [escape, expression] = text.patterns;
    for (const doubled of ['""', '{{', '}}']) assert.equal(new RegExp(escape.match).exec(doubled)[0], doubled);
    assert.equal(escape.name, 'constant.character.escape.geobasic');
    assert.equal(expression.begin, '\\{');
    // VS Code treats meta.embedded as code, so brackets close themselves there.
    assert.match(expression.name, /^meta\.embedded\./);
    assert.deepEqual(expression.patterns, [{ include: '$self' }]);
});

test('RunProgram describes its result and Watch its option for subdirectories', () => {
    const doc = ls.parseDocument([
        'Sub Changed(path As String)',
        'End Sub',
        'Sub Finished(result As ProgramResult)',
        'End Sub',
        'Dim result = RunProgram("git", Split("status --short", " "))',
        'Dim inbox = "inbox"',
        'Print result.Output'
    ].join('\n'), entryPath);
    const all = [doc];
    const complete = before => names(ls.completionSymbols(doc, all, 6, before));
    assert.equal(ls.hoverSymbol(doc, all, 6, 'result').type, 'ProgramResult');
    assert.equal(ls.hoverSymbol(doc, all, 6, 'result.ExitCode').type, 'Integer');
    assert.deepEqual(['ExitCode', 'Output', 'ErrorOutput'].filter(name => !complete('result.').includes(name)), []);
    assert.ok(complete('result.Output.').includes('Trim'));
    assert.ok(complete('Dim last As ').includes('ProgramResult'));
    assert.ok(complete('Wait(RunProgram("git") As ProgramResult, ').includes('Finished'));
    const run = ls.signatureAt(doc, all, 6, 'RunProgram("git", Split("status", " "), ');
    assert.equal(ls.labelFor(run.signatures[run.activeSignature]),
        'RunProgram(program As String, arguments As String[], timeout As Duration or Number) As ProgramResult');
    assert.equal(run.activeParameter, 2);
    // The option can follow the timeout or take its place.
    const watch = ls.signatureAt(doc, all, 6, 'Watch(inbox, Changed, True');
    assert.equal(ls.labelFor(watch.signatures[watch.activeSignature]), 'Watch(path As String, Handler, includeSubdirectories As Boolean)');
    const both = ls.signatureAt(doc, all, 6, 'inbox.Watch(Changed, 5, ');
    assert.equal(ls.labelFor(both.signatures[both.activeSignature]),
        'Watch(Handler, timeout As Duration or Number, includeSubdirectories As Boolean)');
    const { patterns } = require('../syntaxes/geobasic.tmLanguage.json');
    const words = name => patterns.filter(pattern => pattern.name === name).map(pattern => pattern.match).join();
    assert.match(words('storage.type.geobasic'), /\|ProgramResult\|/);
    assert.match(words('support.function.builtin.geobasic'), /\|RunProgram\|/);
    assert.match(words('support.function.builtin.geobasic'), /\|SetEnvironment\|/);
});

test('XML and HTTP snippets use members from the packaged module sources', () => {
    const snippets = Object.values(require('../snippets/geobasic.json'));
    const modules = ['Xml', 'HttpApi'].map(name => {
        const source = path.resolve(__dirname, '../../src/GeoBasic.Cli/modules', name + '.bas');
        return ls.parseDocument(require('node:fs').readFileSync(source, 'utf8'), source);
    });
    for (const prefix of ['xmlfields', 'xmlpage']) {
        const snippet = snippets.find(item => item.prefix === prefix);
        assert.ok(snippet, prefix);
        const lines = snippet.body.map(line => line.replace(/\$\{\d+:([^}]+)\}/g, '$1').replace('$0', ''));
        const program = ls.parseDocument(lines.join('\n'), entryPath);
        // Match extension.js when a module is found outside the document directory.
        for (const item of program.imports) {
            item.resolvedPath = modules.find(doc => doc.name === item.name).fileName;
        }
        const expected = prefix === 'xmlfields'
            ? { Xml: ['LoadDictionary', 'SaveDictionary'] }
            : { Xml: ['Load', 'RenderHtml'], HttpApi: ['HtmlResponse', 'Router'] };
        for (const [module, members] of Object.entries(expected)) {
            assert.ok(lines.includes('Import ' + module));
            const symbols = names(ls.completionSymbols(program, [program, ...modules], lines.length - 1, module + '.'));
            for (const member of members) {
                assert.ok(lines.some(line => line.includes(module + '.' + member)), member);
                assert.ok(symbols.includes(member), member);
            }
        }
    }
});

test('Data snippets resolve readers, typed results, diagnostics and read-only grid bindings', () => {
    const snippets = Object.values(require('../snippets/geobasic.json'));
    const file = path.resolve(__dirname, '../../src/GeoBasic.Cli/modules/Data.bas');
    const data = ls.parseDocument(require('node:fs').readFileSync(file, 'utf8'), file);
    for (const prefix of ['datacsv', 'dataexcel', 'datagrid']) {
        const snippet = snippets.find(item => item.prefix === prefix);
        assert.ok(snippet, prefix);
        const lines = snippet.body.map(line => line.replace(/\$\{\d+:([^}]+)\}/g, '$1').replace('$0', ''));
        const program = ls.parseDocument(lines.join('\n'), entryPath);
        assert.equal(program.imports[0].name, 'Data');
        program.imports[0].resolvedPath = file;
        const all = [program, data];
        const line = lines.length - 1;
        const members = before => names(ls.completionSymbols(program, all, line, before));
        const read = prefix === 'dataexcel' ? 'ReadExcel' : 'ReadCsv';
        assert.ok(lines.some(text => text.includes('Data.' + read + '(')));
        assert.ok(members('Data.').includes(read));
        assert.ok(members('Data.ColumnKind.').includes('Decimal'));
        assert.ok(members('source.').includes('ConvertColumn'));
        assert.ok(members('result.').includes('Accepted'));
        assert.ok(members('result.').includes('Rejected'));
        assert.equal(ls.hoverSymbol(program, all, line, 'result.Accepted.Sum').type, 'Decimal');
        assert.equal(ls.hoverSymbol(program, all, line, 'result.Diagnostics[0].Code').type, 'String');
        if (prefix === 'datagrid') {
            assert.equal(lines.filter(text => text.includes('Data.BindTable(')).length, 2);
            assert.ok(members('result.DiagnosticsTable.').includes('Preview'));
            const call = ls.signatureAt(program, all, line, 'Data.BindTable(window.Find("accepted"), ');
            assert.deepEqual(call.symbol.parameters, ['grid As UIElement', 'view As ITableView']);
            assert.equal(call.activeParameter, 1);
        }
    }
});

test('Decimal literals, nullable values and exact overloads remain distinct from Double', () => {
    const code = [
        'Dim amount = -1.25d',
        'Const factor = 1D / 3',
        'Dim pending As Decimal? = Nothing',
        'Dim due = ValueOr(pending, 0D)',
        'Dim cents = Round(amount, 2)',
        'Dim whole = Round(2)',
        'Dim floating = Round(2.0, 1)',
        'Dim parsed = ToDecimal("1.25")',
        'Print due'
    ];
    const source = ls.parseDocument(code.join('\n'), entryPath);
    const hover = expression => ls.hoverSymbol(source, [source], code.length - 1, expression);
    const members = expression => names(ls.completionSymbols(source, [source], code.length - 1, expression));
    assert.ok(members('Dim cost As ').includes('Decimal'));
    assert.ok(members('1.25D.').includes('Round'));
    assert.ok(members('pending.').includes('ValueOr'));
    assert.ok(!members('amount.').includes('Sqrt'));
    assert.ok(!members('floating.').includes('ToDecimal'));
    assert.equal(ls.expressionAt(code[2], 20), 'Decimal?');
    assert.match(hover('Decimal?').description, /ValueOr/);
    for (const name of ['amount', 'factor', 'due', 'cents', 'parsed', '1D.Round()'])
        assert.equal(hover(name).type, 'Decimal', name);
    for (const name of ['whole', 'floating']) assert.equal(hover(name).type, 'Double', name);
    const hint = ls.signatureAt(source, [source], 8, 'Round(1.25D, ');
    assert.equal(ls.labelFor(hint.symbol), 'Round(value As Decimal, places As Integer) As Decimal');
    const grammar = require('../syntaxes/geobasic.tmLanguage.json');
    const numeric = new RegExp(grammar.patterns.find(item => item.name === 'constant.numeric.geobasic').match, 'gu');
    assert.deepEqual('1D 0.10d Ada1D 1.2 1E-3'.match(numeric), ['1D', '0.10d', '1.2', '1E-3']);
    assert.ok(grammar.patterns.some(rule => rule.match?.includes('ToDecimal')));
    assert.ok(grammar.patterns.some(rule => rule.match?.includes('OpenCsv')));
});

test('Decimal arrays expose callbacks, selector element types, sorting and checked aggregates', () => {
    const source = ls.parseDocument([
        'Delegate Function Price(value As Integer) As Decimal',
        'Delegate Function Keep(value As Decimal) As Boolean',
        'Dim convert As Price',
        'Dim positive As Keep',
        'Dim ids = New Integer[2]',
        'Dim money = ids.Map(convert)',
        'Dim selected = ArrayFilter(money, positive)',
        'Dim ordered = selected.Sort()',
        'Dim subtotal = Sum(ordered)',
        'Dim mean = money.Average()',
        'Dim other = Average(ids)',
        'Print mean'
    ].join('\n'), entryPath);
    const type = name => ls.hoverSymbol(source, [source], 11, name).type;
    const completion = names(ls.completionSymbols(source, [source], 11, 'money.'));
    for (const name of ['Map', 'Filter', 'Any', 'All', 'Sum', 'Average', 'Sort']) assert.ok(completion.includes(name), name);
    for (const name of ['money', 'selected', 'ordered', 'ArrayMap(ids, convert)']) assert.equal(type(name), 'Decimal[]', name);
    for (const name of ['subtotal', 'mean', 'money.Sum()']) assert.equal(type(name), 'Decimal', name);
    assert.equal(type('other'), 'Double');
    assert.equal(type('money.All(positive)'), 'Boolean');
    assert.equal(type('money.Any(positive)'), 'Boolean');
    assert.equal(type('ids.Sum()'), 'Integer');
});

test('Batch and group snippets bind the typed Data module and retain the cell diagnostic location', () => {
    const snippets = Object.values(require('../snippets/geobasic.json'));
    const file = path.resolve(__dirname, '../../src/GeoBasic.Cli/modules/Data.bas');
    const data = ls.parseDocument(require('node:fs').readFileSync(file, 'utf8'), file);
    for (const prefix of ['datagroups', 'databatches']) {
        const snippet = snippets.find(item => item.prefix === prefix);
        const lines = snippet.body.map(line => line.replace(/\$\{\d+:([^}]+)\}/g, '$1').replace('$0', ''));
        const program = ls.parseDocument(lines.join('\n'), entryPath);
        program.imports[0].resolvedPath = file;
        const members = before => names(ls.completionSymbols(program, [program, data], lines.length - 1, before));
        if (prefix === 'datagroups') {
            assert.ok(members('groups.').includes('Members'));
            assert.ok(members('groups.Sum("Amount").').includes('WriteDisplayCsv'));
            assert.ok(members('groups.Members(0).Row(0).Raw("Amount").').includes('Cell'));
            assert.equal(lines.filter(line => line.includes('Data.BindTable(')).length, 2);
        } else {
            assert.ok(members('reader.').includes('Close'));
            assert.ok(members('reader.ReadBatch().').includes('GroupBy'));
        }
    }
});
