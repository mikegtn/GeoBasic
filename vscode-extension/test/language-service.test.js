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
    assert.equal(builtinList.length, 105);
    for (const name of ['ToInt', 'ToBool', 'UtcNow', 'ArraySlice', 'WriteCsv', 'JsonAppend', 'MakeDateTime']) {
        assert.ok(builtinList.some(item => item.name === name && item.description && Array.isArray(item.parameters)));
    }
    assert.ok(complete('Print ').includes('TryCast'));
    assert.ok(complete('Dim x As ').includes('CsvTable'));
    assert.ok(complete('Dim x As ').includes('Vehicles'));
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
    assert.deepEqual(complete('fleet[1].Position.'), ['Latitude']);
    assert.deepEqual(complete('numbers.'), ['Length']);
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
