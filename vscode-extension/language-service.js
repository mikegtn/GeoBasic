'use strict';

const path = require('node:path');
const builtins = require('./builtins.json');

const key = value => value.toLowerCase();
const identifier = String.raw`[\p{L}_][\p{L}\p{N}_]*`;
const typeName = String.raw`${identifier}(?:\s*\.\s*${identifier})?(?:\s*\[\s*\])?`;
const memberPart = String.raw`${identifier}(?:\s*\[[^\]\r\n]*\])?`;
const memberChain = String.raw`${memberPart}(?:\s*\.\s*${memberPart})*`;
const modifiers = String.raw`(?:(?:Public|Protected|Private|Abstract|Overridable|Overrides|ReadOnly)\s+)*`;
const re = pattern => new RegExp(pattern, 'iu');
const cleanType = value => value.replace(/\s/g, '');
const keywords = {
    Dim: 'Declares a local variable with a type, an initial value or both.',
    As: 'Specifies the type of a variable, parameter, field, property or function result.',
    Print: 'Writes values to the program output, followed by a newline.',
    If: 'Begins a conditional block, followed by a condition and Then.',
    Then: 'Introduces the statements executed when an If condition is True.',
    Else: 'Introduces the alternative branch of an If block.',
    End: 'Closes the current declaration or structured statement (for example, End If).',
    While: 'Repeats a block while its Boolean condition is True.',
    For: 'Begins a counted loop with an Integer iterator.',
    To: 'Specifies the inclusive limit of a For loop.',
    Step: 'Specifies the Integer increment of a For loop.',
    Next: 'Ends a For loop; optionally names the iterator.',
    Class: 'Declares an object type with reference semantics, fields, properties and routines.',
    Sub: 'Declares a routine with no return value. Sub New declares a constructor.',
    Function: 'Declares a routine with a typed return value.',
    Public: 'Makes a class member accessible to other code.',
    Private: 'Limits class member access to its declaring class.',
    Protected: 'Allows access to a class member from its declaring class and derived classes.',
    Property: 'Declares a typed property, optionally with Get and Set accessors.',
    ReadOnly: 'Declares a property which may be read but cannot be assigned.',
    Get: 'Begins a property getter, which returns the property value.',
    Set: 'Begins a property setter; the typed Value parameter is implicit.',
    New: 'Allocates a class instance, record or fixed-length typed array.',
    Me: 'Refers to the current class instance.',
    MyBase: 'Accesses an immediate base class member or constructor.',
    Return: 'Returns from a routine, with an expression in a Function or Get accessor.',
    Let: 'Optional prefix for an assignment.',
    True: 'Boolean truth value.',
    False: 'Boolean false value.',
    Nothing: 'Absent object, array, CsvTable or JsonValue reference.',
    And: 'Short-circuit Boolean conjunction.',
    Or: 'Short-circuit Boolean disjunction.',
    Not: 'Boolean negation.',
    Mod: 'Numeric remainder after division.',
    Type: 'Declares a record value type with named fields.',
    Enum: 'Declares a nominal enumeration of unique named 64-bit integer values.',
    Interface: 'Declares a contract comprised of method and property signatures.',
    Inherits: 'Specifies a class base type or one or more parent interfaces.',
    Implements: 'Specifies the interfaces which a class implements.',
    Overridable: 'Permits a derived class to override a method or property.',
    Overrides: 'Supplies a derived implementation of an inherited virtual member.',
    Abstract: 'Declares a class that cannot be instantiated, or a member requiring an implementation.',
    Cast: 'Converts a related reference type with a runtime check. An invalid conversion raises an error.',
    TryCast: 'Attempts a related reference conversion; returns Nothing when the runtime type is incompatible.',
    Module: 'Declares a separate namespace containing types and routines.',
    Import: 'Imports a named module or a quoted source/compiled file path.'
};
const types = {
    Integer: 'Signed 64-bit whole number.',
    Double: 'IEEE 754 binary64 floating-point number.',
    Boolean: 'Logical truth value.',
    String: 'Immutable Unicode text; use doubled quotes to include a quote in a string.',
    DateTime: 'Immutable UTC date and time with 100 ns precision.',
    Duration: 'Immutable signed interval with 100 ns precision.',
    CsvTable: 'Reference to an immutable rectangular table of text fields.',
    JsonValue: 'Reference to an immutable JSON value.'
};
const library = [
    ...Object.entries(keywords).map(([name, description]) => ({ name, description, kind: 'keyword' })),
    ...Object.entries(types).map(([name, description]) => ({ name, description, kind: 'type' })),
    ...builtins
];

// Blank strings and comments while preserving column offsets.
function codeLine(line) {
    return line.replace(/"(?:[^"]|"")*(?:"|$)|'.*$/g, match => ' '.repeat(match.length));
}

function cleanCode(source) {
    return source.split(/\r?\n/).map(codeLine).join('\n');
}

function newSymbol(name, kind, type, line, extra = {}) {
    return { name, kind, type: type || '', line, ...extra };
}

function parseParameters(text) {
    return text.trim() ? text.split(',').map(parameter => parameter.trim()) : [];
}

function parameterSymbol(parameter, line) {
    const match = re(String.raw`^(${identifier})\s+As\s+(${typeName})$`).exec(parameter);
    return match && newSymbol(match[1], 'variable', cleanType(match[2]), line);
}

function parseDocument(source, fileName = '') {
    const doc = { fileName, name: '', declarations: [], imports: [], scopes: [], variables: [] };
    const lines = source.split(/\r?\n/);
    let owner;
    let scope;
    let property;
    const closeScope = line => {
        if (scope) {
            scope.end = line;
            scope = undefined;
        }
    };
    for (let line = 0; line < lines.length; line++) {
        const code = codeLine(lines[line]).trim();
        if (!code) continue;

        const importLine = /^\s*Import\s+(?:"((?:[^"]|"")*)"|([\p{L}_][\p{L}\p{N}_]*))/iu.exec(lines[line]);
        if (importLine) {
            doc.imports.push(importLine[1] === undefined ? { name: importLine[2] } : { path: importLine[1].replace(/""/g, '"') });
            continue;
        }
        const end = /^End\s+(\w+)\b/i.exec(code);
        if (end) {
            const block = key(end[1]);
            if (['sub', 'function', 'get', 'set'].includes(block)) closeScope(line);
            if (block === 'property') property = undefined;
            if (owner && block === owner.kind) {
                owner.end = line;
                owner = undefined;
                property = undefined;
            }
            continue;
        }
        const module = re(String.raw`^Module\s+(${identifier})\b`).exec(code);
        if (module) { doc.name = module[1]; continue; }

        const type = re(String.raw`^(?:Abstract\s+)?(Class|Interface|Type|Enum)\s+(${identifier})(.*)$`).exec(code);
        if (type) {
            owner = newSymbol(type[2], key(type[1]), '', line, { members: [], bases: [], end: lines.length - 1 });
            const parents = /\bInherits\s+(.+?)(?=\s+Implements\b|$)/i.exec(type[3]);
            const contracts = /\bImplements\s+(.+)$/i.exec(type[3]);
            owner.bases = [parents, contracts].filter(Boolean).flatMap(match => match[1].split(',').map(cleanType));
            doc.declarations.push(owner);
            continue;
        }
        const routine = re(String.raw`^(${modifiers})(Sub|Function)\s+(${identifier})\s*\(([^)]*)\)(?:\s+As\s+(${typeName}))?`).exec(code);
        if (routine) {
            closeScope(line - 1);
            property = undefined;
            const member = newSymbol(routine[3], 'routine', cleanType(routine[5] || ''), line, {
                parameters: parseParameters(routine[4]),
                access: accessOf(routine[1])
            });
            (owner ? owner.members : doc.declarations).push(member);
            if (owner?.kind !== 'interface' && !/\bAbstract\b/i.test(routine[1])) {
                scope = { start: line, end: lines.length - 1, owner, variables: member.parameters.map(p => parameterSymbol(p, line)).filter(Boolean) };
                doc.scopes.push(scope);
            }
            continue;
        }
        const prop = re(String.raw`^(${modifiers})Property\s+(${identifier})\s+As\s+(${typeName})`).exec(code);
        if (owner && prop) {
            property = newSymbol(prop[2], 'property', cleanType(prop[3]), line, { access: accessOf(prop[1]) });
            owner.members.push(property);
            continue;
        }
        if (owner && property && /^(Get|Set)$/i.test(code)) {
            closeScope(line - 1);
            scope = { start: line, end: lines.length - 1, owner, variables: [] };
            if (/^Set$/i.test(code)) scope.variables.push(newSymbol('Value', 'variable', property.type, line));
            doc.scopes.push(scope);
            continue;
        }
        const variable = re(String.raw`^Dim\s+(${identifier})(?:\s+As\s+(${typeName}))?`).exec(code);
        const iterator = re(String.raw`^For\s+(${identifier})(?:\s+As\s+Integer)?\s*=`).exec(code);
        if (variable || iterator) {
            const sym = newSymbol((variable || iterator)[1], 'variable', variable?.[2] ? cleanType(variable[2]) : iterator ? 'Integer' : '', line);
            if (variable && !sym.type) {
                const assignment = code.indexOf('=');
                if (assignment >= 0) sym.initializer = lines[line].slice(lines[line].indexOf('=') + 1).trim();
            }
            (scope?.variables || doc.variables).push(sym);
        } else if (owner && !scope && owner.kind === 'enum') {
            const member = re(String.raw`^(${identifier})(?:\s*=\s*[+-]?\d+)?$`).exec(code);
            if (member) owner.members.push(newSymbol(member[1], 'enumMember', owner.name, line));
        } else if (owner && !scope && ['class', 'type'].includes(owner.kind)) {
            const field = re(String.raw`^(${modifiers})(${identifier})\s+As\s+(${typeName})$`).exec(code);
            if (field) owner.members.push(newSymbol(field[2], 'field', cleanType(field[3]), line, { access: accessOf(field[1]) }));
        }
    }
    return doc;
}

function accessOf(text) {
    return /\bPrivate\b/i.test(text) ? 'private' : /\bProtected\b/i.test(text) ? 'protected' : 'public';
}

function sameName(a, b) { return key(a) === key(b); }
const normalizedPath = name => process.platform === 'win32' ? key(path.resolve(name)) : path.resolve(name);

function importedDocuments(doc, all) {
    return all.filter(candidate => candidate.name && candidate !== doc && doc.imports.some(item => {
        if (item.name) {
            return sameName(item.name, candidate.name) && normalizedPath(path.dirname(doc.fileName)) === normalizedPath(path.dirname(candidate.fileName))
                && sameName(path.basename(candidate.fileName, path.extname(candidate.fileName)), item.name);
        }
        const target = path.resolve(path.dirname(doc.fileName), item.path);
        return normalizedPath(target) === normalizedPath(candidate.fileName) ||
            (path.extname(target).toLowerCase() === '.blc' &&
                normalizedPath(target.replace(/\.blc$/i, '.bas')) === normalizedPath(candidate.fileName));
    }));
}

function context(doc, all, line) {
    const scope = doc.scopes.find(scope => line >= scope.start && line <= scope.end);
    const imported = importedDocuments(doc, all);
    const owner = scope?.owner || doc.declarations.find(symbol => symbol.kind === 'class' && symbol.line <= line && symbol.end >= line);
    const variables = [...(scope?.variables || []), ...(!scope ? doc.variables : [])].filter(symbol => symbol.line <= line);
    return { doc, all, line, owner, variables, imported };
}

function declaredType(name, doc, all) {
    if (!name || name.endsWith('[]')) return undefined;
    const parts = name.split('.');
    const source = parts.length === 2 ? [doc, ...importedDocuments(doc, all)].find(module => sameName(module.name, parts[0])) : doc;
    const symbol = source?.declarations.find(item => item.kind !== 'routine' && sameName(item.name, parts.at(-1)));
    return symbol && { doc: source, symbol };
}

function isDescendant(type, target, all, seen = new Set()) {
    if (!type || seen.has(type.symbol)) return false;
    if (type.symbol === target) return true;
    seen.add(type.symbol);
    return type.symbol.bases.some(base => isDescendant(declaredType(base, type.doc, all), target, all, seen));
}

function getMembers(type, current, seen = new Set()) {
    if (!type || seen.has(type.symbol)) return [];
    seen.add(type.symbol);
    const members = type.symbol.members
        .filter(member => member.name.toLowerCase() !== 'new')
        .filter(member => member.access !== 'private' || current.owner === type.symbol)
        .filter(member => member.access !== 'protected' || current.owner &&
            isDescendant({ symbol: current.owner, doc: current.doc }, type.symbol, current.all))
        .map(member => ({ ...member, declarationDocument: type.doc }));
    for (const name of type.symbol.bases) {
        for (const member of getMembers(declaredType(name, type.doc, current.all), current, seen)) {
            if (!members.some(item => sameName(item.name, member.name))) members.push(member);
        }
    }
    return members;
}

function typeOf(symbol, doc, current, visited = new Set()) {
    if (!symbol || visited.has(symbol)) return { name: '', doc };
    if (symbol.type) return { name: symbol.type, doc };
    if (!symbol.initializer) return { name: '', doc };
    visited.add(symbol);
    const expr = symbol.initializer;
    const allocation = re(String.raw`^New\s+(${identifier}(?:\s*\.\s*${identifier})?)\s*(\(|\[)`).exec(expr);
    if (allocation) return { name: cleanType(allocation[1]) + (allocation[2] === '[' ? '[]' : ''), doc };
    if (/^"/.test(expr)) return { name: 'String', doc };
    if (/^(True|False)$/i.test(expr)) return { name: 'Boolean', doc };
    if (/^[+-]?\d+$/.test(expr)) return { name: 'Integer', doc };
    if (/^[+-]?(?:\d+\.\d+|\.\d+|\d+[eE][+-]?\d+)/.test(expr)) return { name: 'Double', doc };
    const reference = re(String.raw`^(${memberChain})\s*(?:\(|$)`).exec(expr);
    if (!reference) return { name: '', doc };
    const resolved = resolveChain(chainParts(reference[1]), current, visited);
    return typeOf(resolved?.symbol, resolved?.doc || doc, current, visited);
}

function globalSymbols(current) {
    return [...current.variables,
        ...[current.doc, ...current.imported].filter(doc => doc.name).map(doc => ({ name: doc.name, kind: 'module', module: doc })),
        ...current.doc.declarations,
        ...library];
}

function asReceiver(symbol, doc, current, visited) {
    if (!symbol) return undefined;
    if (symbol.kind === 'module') return { module: symbol.module };
    if (symbol.kind === 'enum') return { type: { doc, symbol }, enum: true };
    const type = typeOf(symbol, doc, current, visited);
    if (type.name.endsWith('[]')) return { array: true };
    return { type: declaredType(type.name, type.doc, current.all) };
}

function memberList(receiver, current) {
    if (!receiver) return [];
    if (receiver.module) return receiver.module.declarations.map(symbol => ({ ...symbol, declarationDocument: receiver.module }));
    if (receiver.array) return [{ name: 'Length', kind: 'property', type: 'Integer', description: 'Read-only length of the allocated array.' }];
    if (receiver.enum) return receiver.type.symbol.members.map(symbol => ({ ...symbol, declarationDocument: receiver.type.doc }));
    if (receiver.type?.symbol.kind === 'enum') return [];
    return getMembers(receiver.type, current);
}

function chainParts(expression) {
    return [...expression.matchAll(new RegExp(memberPart, 'gu'))].map(match => match[0]);
}

function applyIndex(symbol, part, doc, current, visited) {
    if (!symbol || !part.includes('[')) return { symbol, doc };
    const type = typeOf(symbol, doc, current, visited);
    return {
        symbol: type.name.endsWith('[]') ? { name: part, kind: 'variable', type: type.name.slice(0, -2) } : undefined,
        doc: type.doc
    };
}

function resolveChain(parts, current, visited = new Set()) {
    const first = parts[0].split('[')[0].trim();
    let symbol;
    let doc = current.doc;
    if (current.owner && sameName(first, 'Me')) symbol = { name: 'Me', kind: 'variable', type: current.owner.name };
    else if (current.owner && sameName(first, 'MyBase')) symbol = { name: 'MyBase', kind: 'variable', type: current.owner.bases[0] || '' };
    else symbol = globalSymbols(current).find(item => sameName(item.name, first));
    ({ symbol, doc } = applyIndex(symbol, parts[0], doc, current, visited));
    if (!symbol) return undefined;
    for (let i = 1; i < parts.length; i++) {
        const receiver = asReceiver(symbol, doc, current, visited);
        const name = parts[i].split('[')[0].trim();
        symbol = memberList(receiver, current).find(item => sameName(item.name, name));
        if (!symbol) return undefined;
        doc = symbol.declarationDocument || doc;
        ({ symbol, doc } = applyIndex(symbol, parts[i], doc, current, visited));
        if (!symbol) return undefined;
    }
    return { symbol, doc };
}

function completionSymbols(doc, all, line, before) {
    const current = context(doc, all, line);
    const match = re(String.raw`(${memberChain})\s*\.\s*(${identifier})?$`).exec(codeLine(before));
    if (match) {
        const result = resolveChain(chainParts(match[1]), current);
        return memberList(asReceiver(result?.symbol, result?.doc, current), current);
    }
    const symbols = globalSymbols(current);
    const names = new Set();
    return symbols.filter(symbol => {
        if (names.has(key(symbol.name))) return false;
        names.add(key(symbol.name));
        return true;
    });
}

function hoverSymbol(doc, all, line, expression) {
    const current = context(doc, all, line);
    const result = resolveChain(chainParts(expression), current);
    if (!result) return;
    if (result.symbol.kind === 'variable' && !result.symbol.type) {
        return { ...result.symbol, type: typeOf(result.symbol, result.doc, current).name };
    }
    return result.symbol;
}

function callAt(source) {
    const code = cleanCode(source);
    const stack = [];
    for (let i = 0; i < code.length; i++) {
        if (code[i] === '(') {
            const callee = re(String.raw`(${memberChain})\s*$`).exec(code.slice(0, i));
            stack.push({ bracket: '(', name: callee?.[1], activeParameter: 0, constructor: !!callee && /\bNew\s*$/i.test(code.slice(0, callee.index)) });
        } else if (code[i] === '[') stack.push({ bracket: '[' });
        else if (code[i] === ')' || code[i] === ']') stack.pop();
        else if (code[i] === ',' && stack.at(-1)?.bracket === '(') stack.at(-1).activeParameter++;
    }
    return stack.findLast(frame => frame.name);
}

function signatureAt(doc, all, line, source) {
    const call = callAt(source);
    if (!call) return;
    const result = resolveChain(chainParts(call.name), context(doc, all, line));
    let symbol = result?.symbol;
    if (call.constructor && symbol?.kind === 'class') {
        const name = symbol.name;
        symbol = symbol.members.find(member => sameName(member.name, 'New')) || { name: 'New', parameters: [], kind: 'routine' };
        symbol = { ...symbol, name: 'New ' + name };
    }
    if (symbol?.kind === 'routine') return { symbol, activeParameter: call.activeParameter };
}

function labelFor(symbol) {
    if (symbol.kind === 'routine') {
        return symbol.name + '(' + symbol.parameters.join(', ') + ')' + (symbol.type ? ' As ' + symbol.type : '');
    }
    if (symbol.type) return symbol.name + ' As ' + symbol.type;
    return symbol.kind === 'keyword' ? symbol.name : symbol.kind + ' ' + symbol.name;
}

function parseDiagnostics(text) {
    return text.split(/\r?\n/).flatMap(line => {
        const match = /^(.*):(\d+):(\d+):\s*error:\s*(.+)$/i.exec(line);
        return match ? [{ file: match[1], line: Number(match[2]), column: Number(match[3]), message: match[4] }] : [];
    });
}

module.exports = { parseDocument, completionSymbols, hoverSymbol, signatureAt, callAt, labelFor, codeLine, cleanCode, parseDiagnostics, library };
