'use strict';

const path = require('node:path');
const builtins = require('./builtins.json');
const { bundledModule, bundledModuleNames } = require('./optional-modules');

const key = value => value.toLowerCase();
const identifier = String.raw`[\p{L}_][\p{L}\p{N}_]*`;
// Accept complete call/index suffixes while scanning a member chain. Nested calls
// are bounded here because this is a lightweight lexical service, not a parser.
const balanced = (open, close, levels) => {
    const inner = `[^\\${open}\\${close}\\r\\n]`;
    return `\\${open}(?:${inner}${levels ? '|' + balanced(open, close, levels - 1) : ''})*\\${close}`;
};
const callSuffix = balanced('(', ')', 3);
const genericSuffix = String.raw`\(\s*Of\s+(?:[^()\r\n]|${balanced('(', ')', 3)})*\)`;
const qualifiedName = String.raw`${identifier}(?:\s*\.\s*${identifier})?`;
const typeName = String.raw`${qualifiedName}(?:\s*${genericSuffix})?(?:\s*\?)?(?:\s*\[\s*\])?`;
const indexSuffix = balanced('[', ']', 2);
const suffix = String.raw`(?:\s*(?:${callSuffix}|${indexSuffix}))*`;
const memberPart = String.raw`${identifier}${suffix}`;
const literalPart = String.raw`(?:"[^"\r\n]*"|[0-9]+(?:\.[0-9]+)?(?:[Dd]|[eE][+-]?[0-9]+)?)`;
const firstPart = String.raw`(?:${memberPart}|${literalPart})`;
const memberChain = String.raw`${firstPart}(?:\s*\.\s*${memberPart})*`;
const modifiers = String.raw`(?:(?:Public|Protected|Private|Abstract|Overridable|Overrides|ReadOnly)\s+)*`;
const re = pattern => new RegExp(pattern, 'iu');
const closureHeader = re(String.raw`(?<![\p{L}\p{N}_])Function\s*\(([^()]*)\)\s*Captures\s*\(([^()]*)\)\s+As\s+(${qualifiedName})$`);
const cleanType = value => value.replace(/\s/g, '').replace(/\(of/gi, '(Of ');
const keywords = {
    Dim: 'Declares a local variable with a type, an initial value or both.',
    Const: 'Declares a name for a fixed Integer, Double, Decimal, String or Boolean value. The value can use literals, constants declared earlier, and the arithmetic, text and Boolean operators.',
    As: 'Specifies the type of a variable, parameter, field, property or function result.',
    Of: 'Introduces type parameters in a generic declaration or type arguments in a constructed type or routine call. Use As to constrain a parameter.',
    Structure: 'Constrains a generic type parameter to a nonnullable value type.',
    Print: 'Writes values to the program output, followed by a newline.',
    If: 'Begins a conditional block, followed by a condition and Then.',
    Then: 'Introduces the statements executed when an If condition is True.',
    ElseIf: 'Introduces another condition, tested only when the earlier conditions of the If block are False.',
    Else: 'Introduces the alternative branch of an If block.',
    End: 'Closes the current declaration or structured statement (for example, End If).',
    While: 'Repeats a block while its Boolean condition is True.',
    Exit: 'Leaves the innermost loop of the named kind: Exit For, which includes For Each, or Exit While.',
    Continue: 'Starts the next pass of the innermost loop of the named kind: Continue For, which includes For Each, or Continue While.',
    Try: 'Begins a protected block with a Catch clause, a Finally clause, or both.',
    Catch: 'Handles a runtime exception from the Try block. An optional variable of type Exception exposes its details.',
    Finally: 'Runs cleanup when leaving the Try or Catch block, including on return or exception.',
    Throw: 'Raises a String or Exception value. A bare Throw in a Catch block rethrows the caught exception.',
    Transaction: 'Begins an isolated block. GeoBasic-managed state and buffered Print output commit on successful completion, or roll back if an exception escapes. Structured CRUD operations may enlist one open database connection. Nested blocks establish savepoints. Raw SQL, schema changes, migrations, database opening/closing, HTTP, MCP, file operations and live UI effects are unavailable inside the block.',
    Async: 'Schedules a Sub, Function or instance method on a worker and invokes the completion handler with the declared result type. Sender arguments are evaluated when scheduled. A Sub supplies Nothing.',
    Wait: 'Runs an asynchronous sender and pauses the scheduling execution until its typed completion handler returns. The default timeout is 60 seconds. Pass a Duration or a positive number of seconds to change it.',
    For: 'Begins a counted loop with an Integer iterator or a For Each collection loop.',
    Each: 'Introduces a collection iterator in a For Each statement.',
    In: 'Specifies the collection traversed by a For Each iterator.',
    To: 'Specifies the inclusive limit of a For loop.',
    Step: 'Specifies the Integer increment of a For loop.',
    Next: 'Ends a For loop; optionally names the iterator.',
    Class: 'Declares an object type with reference semantics, fields, properties and routines. As a generic constraint, requires a reference type.',
    Sub: 'Declares a routine with no return value. Sub New declares a constructor.',
    Function: 'Declares a routine with a typed return value. Function(names) Captures(values) As Signature creates an anonymous function.',
    Captures: 'Lists the scalar values copied when the function is created. These are read-only inside the function. Use Captures() for no captures.',
    Delegate: 'Declares a typed function signature with a single Invoke method.',
    AddressOf: 'Binds a named function to a signature for later use. For example, AddressOf Greet As ToolHandler.',
    Public: 'Makes a class member accessible to other code.',
    Private: 'Limits class member access to its declaring class.',
    Protected: 'Allows access to a class member from its declaring class and derived classes.',
    Property: 'Declares a typed property, optionally with Get and Set accessors.',
    ReadOnly: 'Declares a property which may be read but cannot be assigned.',
    Get: 'Begins a property getter, which returns the property value.',
    Set: 'Begins a property setter; the typed Value parameter is implicit.',
    New: 'Allocates a class instance, record or fixed-length typed array. As a generic constraint, requires a public parameterless constructor.',
    Me: 'Refers to the current class instance.',
    MyBase: 'Accesses an immediate base class member or constructor.',
    Return: 'Returns from a routine, with an expression in a Function or Get accessor.',
    Let: 'Optional prefix for an assignment, including the short forms +=, -=, *=, /= and &=.',
    True: 'Boolean truth value.',
    False: 'Boolean false value.',
    Nothing: 'Absent reference or nullable scalar value, including Integer? and String?.',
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
    Decimal: 'Base-ten number with scale 0 to 28. Write 0.10D or ToDecimal("0.10"). Convert explicitly to mix with Double.',
    'Decimal?': 'Nullable Decimal. Use ValueOr(value, 0D) for a default or ToDecimal(value) to require a present amount.',
    Double: 'IEEE 754 binary64 floating-point number.',
    Boolean: 'Logical truth value.',
    String: 'Immutable Unicode text; use doubled quotes to include a quote in a string.',
    DateTime: 'Immutable UTC date and time with 100 ns precision.',
    Duration: 'Immutable signed interval with 100 ns precision.',
    CsvTable: 'Reference to an immutable rectangular table of text fields.',
    JsonValue: 'Reference to an immutable JSON value.',
    Exception: 'Immutable reference value describing a runtime exception. Message, Source, Line and Column are read-only.',
    RegexMatchResult: 'Immutable regular expression match with its text, UTF-16 position and captured groups.',
    ProgramResult: 'Read-only result of a program that RunProgram has run: its exit code, and the text it wrote to its output and error output.',
    HttpResponse: 'Immutable HTTP response returned by HttpRequest. Includes the requested address, status code, reason phrase, response body and headers. HeaderValues(name) returns all values for a header using case-insensitive lookup. QueryValues() returns the decoded query string of the address.',
    API: 'Native, inheritable authenticated API client. Configure Endpoint and optional authentication and headers, discover OpenAPI or MCP, and call HTTP methods. Derived classes may override the protected Call method and add domain-specific methods.',
    MCPServer: 'Connection to a remote Model Context Protocol server. Discover tools, prompts (Skills) and resources, then invoke tools and retrieve text, structured results or binary media. Calls can be scheduled with Async or Wait.',
    BinaryData: 'Immutable binary media with a MIME type. Read or save bytes, use their Base64 representation in JSON arguments, or decode an image into a UICanvas.',
    MCPTool: 'Read-only description of an advertised MCP tool, including its name, description and input schema.',
    MCPPrompt: 'Read-only description of a server-advertised reusable MCP prompt.',
    MCPResource: 'Read-only description of an MCP resource offered by a server.',
    InferenceConversation: 'Persistent conversation context created or restored using the Inference module. Retains successful replies and exposes portable JSON History.',
    InferenceStream: 'Live inference text stream. Read returns a nullable text delta; Result is available after successful completion. Close releases the response.',
    UIWindow: 'Backend-independent UI window with XML markup, an element tree and events. Select Native, Windows, Tk, GTK (GNOME), Qt (KDE) or Headless as the backend.',
    UIElement: 'A backend-independent control, Grid or stack container, menu, ListBox, ComboBox, DataGrid or Canvas. Supports properties, child elements and data binding.',
    UICanvas: 'Toolkit-neutral drawing and web presentation surface for pictures, graphs and maps. Draw or load images, or display a live web page or inline HTML using the selected toolkit’s web client.',
    MapView: 'Geographic map created by Map.Create or Map.Attach from Import Map. Draws multiple GeoJSON layers and optional raster basemaps on a UICanvas. Supports projection, navigation, feature selection and standalone Leaflet HTML export.',
    MapLayer: 'A named feature layer of a MapView, returned by AddGeoJson, LoadGeoJson or Layer. Supports visibility, opacity, layer-wide styles and individual feature styles.',
    UIEvent: 'Read-only event returned by UIWindow.NextEvent or UIElement.ProposeEdit. CellEdit events describe a proposed database cell change, including its original value and projected column.',
    Database: 'Provider-independent database connection. Select SQLite, PostgreSQL, MySQL, SQLServer or Spreadsheet in New Database(driver, source), then call Open. Spreadsheet supports XLSX/ODS creation, queries, cell and row writes, formatting, shared and array formulas and transactions.',
    DBValue: 'An immutable database value, including a database NULL, a scalar value or a byte array. Use IsNull and Kind to inspect it, and explicit conversion methods to extract a typed non-null value.',
    DBQuery: 'Immutable database selection with predicates, joins, grouping, CTEs, window functions, set operations, ordering and pagination. Each builder returns a new query.',
    DBExpr: 'Immutable structured database expression. Construct it from a column name, DBValue or DBQuery, then combine comparisons, predicates, aggregates or subqueries. Values are bound as parameters.',
    DBWindow: 'Immutable window specification. PartitionBy and OrderBy define the rows of a window; RowsBetween supplies optional signed or unbounded row-frame bounds.',
    DBColumn: 'Immutable database column definition. Specify a portable data type, nullability and optional length. WithDefault and Identity return a new definition.',
    DBTable: 'Immutable table schema definition. Add columns, primary keys, unique constraints and foreign keys before creating the table or adding it to a migration.',
    DBMigration: 'Immutable versioned sequence of portable database schema operations. Apply it using Database.Migrate outside a Transaction.',
    'Integer?': 'Nullable Integer containing a whole number or Nothing.',
    'String?': 'Nullable String containing Unicode text (including an empty string) or Nothing. Defaults to Nothing; converts explicitly with ToStr, ToInt, ToDbl or ToBool.',
    List: 'Mutable, ordered and typed collection. Construct with New List(Of T)().',
    Dictionary: 'Mutable collection of typed key-value pairs. Construct with New Dictionary(Of K,V)().',
    KeyValuePair: 'Immutable pair yielded by dictionary iteration, with read-only Key and Value properties.'
};
const library = [
    ...Object.entries(keywords).map(([name, description]) => ({ name, description, kind: 'keyword' })),
    ...Object.entries(types).map(([name, description]) => ({ name, description, kind: 'type' })),
    ...builtins
];

const nativeApiDocument = {
    fileName: path.join(__dirname, 'native-api.bas'), imports: [],
    declarations: [{ name: 'API', kind: 'class', members: apiMembers(), bases: [], typeParameters: [], description: types.API }]
};

// Find the text and the comment in a line. The text $"Platform {number}" holds an expression, which is
// code and can hold more text. A text or an expression that is not closed goes on to the end of the line.
function textRanges(line, index = 0, inExpression = false) {
    const ranges = [];
    while (index < line.length && !(inExpression && line[index] === '}')) {
        const hasExpressions = line.startsWith('$"', index);
        const range = { start: index, end: line.length, closed: false, expressions: [] };
        if (line[index] === "'") {
            ranges.push(range);
            index = line.length;
        } else if (hasExpressions || line[index] === '"') {
            ranges.push(range);
            index += hasExpressions ? 2 : 1;
            while (index < line.length && !range.closed) {
                const mark = line[index] === '"' || hasExpressions && '{}'.includes(line[index]);
                if (mark && line[index + 1] === line[index]) index += 2;
                else if (line[index] === '"') {
                    range.end = ++index;
                    range.closed = true;
                } else if (mark && line[index] === '{') {
                    const inner = textRanges(line, index + 1, true);
                    range.expressions.push({ start: index + 1, end: inner.end, closed: inner.end < line.length, ranges: inner.ranges });
                    index = inner.end + 1;
                } else index++;
            }
        } else index++;
    }
    return { ranges, end: Math.min(index, line.length) };
}

function endsInText(line) {
    const isOpen = ranges => {
        const last = ranges.at(-1);
        if (!last || last.closed) return false;
        const expression = last.expressions.at(-1);
        return !expression || expression.closed || isOpen(expression.ranges);
    };
    return isOpen(textRanges(line).ranges);
}

function blankText(line, keepMarks) {
    const code = line.split('');
    const blank = ranges => {
        for (const { start, end, closed, expressions } of ranges) {
            code.fill(' ', start, end);
            if (keepMarks && closed) {
                code[start] = code[end - 1] = '"';
                continue;
            }
            for (const expression of expressions) {
                for (let index = expression.start; index < expression.end; index++) code[index] = line[index];
                blank(expression.ranges);
            }
        }
    };
    blank(textRanges(line).ranges);
    return code.join('');
}

// Blank strings and comments while preserving column offsets.
function codeLine(line) {
    return blankText(line, false);
}

function cleanCode(source) {
    return source.split(/\r?\n/).map(codeLine).join('\n');
}

// Preserve the delimiters of string literals for receiver recognition while
// masking quote escapes, commas and parentheses inside their text.
function expressionCode(line) {
    return blankText(line, true);
}

function newSymbol(name, kind, type, line, extra = {}) {
    return { name, kind, type: type || '', line, ...extra };
}

function parseParameters(text) {
    if (!text.trim()) return [];
    const parts = [];
    let depth = 0;
    let start = 0;
    for (let i = 0; i < text.length; i++) {
        if ('([{'.includes(text[i])) depth++;
        else if (')]}'.includes(text[i])) depth--;
        else if (text[i] === ',' && depth === 0) {
            parts.push(text.slice(start, i).trim());
            start = i + 1;
        }
    }
    parts.push(text.slice(start).trim());
    return parts;
}

function genericType(name) {
    const match = /^(.+?)\(\s*Of\s+(.+)\)$/i.exec(name.trim());
    return match ? { definition: cleanType(match[1]), args: parseParameters(match[2]).map(cleanType) }
        : { definition: cleanType(name), args: [] };
}

function formatGeneric(name, args) {
    return args.length ? `${name}(Of ${args.join(',')})` : name;
}

function typeParameters(suffix) {
    return suffix ? genericType('Type' + suffix).args : [];
}

function genericDeclaration(suffix) {
    const contents = /^\(\s*Of\s+(.+)\)$/i.exec(suffix || '')?.[1] || '';
    const typeParameters = [];
    const typeConstraints = Object.create(null);
    for (const parameter of parseParameters(contents)) {
        const match = re(String.raw`^(${identifier})(?:\s+As\s+(.+))?$`).exec(parameter);
        if (!match) continue;
        const [, name, annotation] = match;
        typeParameters.push(name);
        if (!annotation) continue;
        const text = annotation.trim();
        const values = text.startsWith('{') && text.endsWith('}') ? parseParameters(text.slice(1, -1)) : [text];
        typeConstraints[name] = values.map(cleanType);
    }
    return { typeParameters, typeConstraints };
}

function constraintsFor(symbol, parameter) {
    const match = Object.keys(symbol?.typeConstraints || {}).find(name => sameName(name, parameter));
    return match ? symbol.typeConstraints[match] : [];
}

function parameterLabel(name, constraints) {
    if (!constraints.length) return name;
    return `${name} As ${constraints.length === 1 ? constraints[0] : '{' + constraints.join(', ') + '}'}`;
}

function genericParametersLabel(symbol) {
    return (symbol.typeParameters || []).map(name => parameterLabel(name, constraintsFor(symbol, name)));
}

function constraintDescription(symbol) {
    const constrained = (symbol.typeParameters || []).filter(name => constraintsFor(symbol, name).length);
    return constrained.length ? `Type constraints: ${constrained.map(name => parameterLabel(name, constraintsFor(symbol, name))).join('; ')}.` : '';
}

function substituteType(value, parameters, args) {
    const substitutions = new Map(parameters.map((parameter, index) => [key(parameter), args[index]]));
    return value.replace(new RegExp(identifier, 'gu'), word => substitutions.get(key(word)) || word);
}

function specializeSymbol(symbol, parameters, args) {
    if (!parameters?.length || parameters.length !== args.length) return symbol;
    const substitute = value => substituteType(value, parameters, args);
    return { ...symbol,
        type: substitute(symbol.type || ''),
        ...(symbol.parameters ? { parameters: symbol.parameters.map(parameter =>
            parameter.replace(/(\s+As\s+)(.*)$/i, (_, prefix, type) => prefix + substitute(type))) } : {}),
        ...(symbol.bases ? { bases: symbol.bases.map(substitute) } : {}),
        ...(symbol.typeConstraints ? { typeConstraints: Object.fromEntries(Object.entries(symbol.typeConstraints).map(
            ([name, constraints]) => [name, constraints.map(substitute)])) } : {}),
        ...(symbol.members ? { members: symbol.members.map(member => specializeSymbol(member, parameters, args)) } : {})
    };
}

function parameterSymbol(parameter, line) {
    const match = re(String.raw`^(${identifier})\s+As\s+(${typeName})$`).exec(parameter);
    return match && newSymbol(match[1], 'variable', cleanType(match[2]), line);
}

function parseDocument(source, fileName = '') {
    const doc = { fileName, name: '', declarations: [], imports: [], scopes: [], variables: [], exceptionScopes: [], loopScopes: [], transactionScopes: [] };
    const lines = source.split(/\r?\n/);
    let owner;
    let scope;
    let property;
    const exceptionStack = [];
    const loopStack = [];
    const transactionStack = [];
    const openLoop = (line, variable) => {
        const body = { scope, start: line + 1, end: lines.length - 1, variables: variable ? [variable] : [] };
        doc.loopScopes.push(body);
        loopStack.push(body);
    };
    const localVariables = () => {
        const nested = [exceptionStack.at(-1), loopStack.at(-1), transactionStack.at(-1)]
            .filter(block => block && block.scope === scope).sort((a, b) => b.start - a.start);
        return nested[0]?.variables || scope?.variables || doc.variables;
    };
    const openExceptionScope = (line, variable) => {
        const clause = { scope, start: line, end: lines.length - 1, variables: [] };
        if (variable) clause.variables.push(newSymbol(variable, 'variable', 'Exception', line,
            { description: 'Read-only exception caught by this clause.' }));
        doc.exceptionScopes.push(clause);
        exceptionStack.push(clause);
    };
    const closeExceptionScope = line => { exceptionStack.pop().end = line; };
    const closeScope = line => {
        if (scope) {
            scope.end = scope.closure ? line - 1 : line;
            scope = scope.enclosing;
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
        const closure = closureHeader.exec(code);
        const end = /^End\s+(\w+)\b/i.exec(code);
        if (end) {
            const block = key(end[1]);
            if (block === 'function' && scope?.closure?.variable) {
                const suffix = expressionCode(lines[line]).trim().slice(end[0].length).trim();
                if (suffix.startsWith('.')) scope.closure.variable.closureSuffix = suffix.slice(1);
            }
            if (block === 'try' && exceptionStack.length) closeExceptionScope(line - 1);
            if (block === 'transaction' && transactionStack.length) transactionStack.pop().end = line - 1;
            if (['sub', 'function', 'get', 'set'].includes(block)) closeScope(line);
            if (block === 'property') property = undefined;
            if (owner && block === owner.kind) {
                owner.end = line;
                owner = undefined;
                property = undefined;
            }
            // A second function argument can start on the same line as End Function.
            if (!closure) continue;
        }
        if (/^Try$/i.test(code)) {
            openExceptionScope(line);
            continue;
        }
        if (/^Transaction$/i.test(code)) {
            const body = { scope, start: line + 1, end: lines.length - 1, variables: [] };
            doc.transactionScopes.push(body);
            transactionStack.push(body);
            continue;
        }
        const caught = re(String.raw`^Catch(?:\s+(${identifier})(?:\s+As\s+Exception)?)?$`).exec(code);
        if (exceptionStack.length && (caught || /^Finally$/i.test(code))) {
            closeExceptionScope(line - 1);
            openExceptionScope(line, caught?.[1]);
            continue;
        }
        const module = re(String.raw`^Module\s+(${identifier})\b`).exec(code);
        if (module) { doc.name = module[1]; continue; }

        // Use the same interface shape as a compiled module's symbol index.
        const delegate = re(String.raw`^Delegate\s+Function\s+(${identifier})\s*(${callSuffix})\s+As\s+(${typeName})$`).exec(code);
        if (delegate && !owner && !scope) {
            const invoke = newSymbol('Invoke', 'routine', cleanType(delegate[3]), line, {
                parameters: parseParameters(delegate[2].slice(1, -1)), access: 'public'
            });
            doc.declarations.push(newSymbol(delegate[1], 'interface', '', line, {
                members: [invoke], bases: [], end: line
            }));
            continue;
        }

        const type = re(String.raw`^(?:Abstract\s+)?(Class|Interface|Type|Enum)\s+(${identifier})(.*)$`).exec(code);
        if (type) {
            const generic = re(String.raw`^\s*(${genericSuffix})`).exec(type[3]);
            owner = newSymbol(type[2], key(type[1]), '', line, {
                members: [], bases: [], end: lines.length - 1, ...genericDeclaration(generic?.[1]),
                abstract: /^Abstract\s/i.test(code)
            });
            const parents = /\bInherits\s+(.+?)(?=\s+Implements\b|$)/i.exec(type[3]);
            const contracts = /\bImplements\s+(.+)$/i.exec(type[3]);
            owner.bases = [parents, contracts].filter(Boolean).flatMap(match => parseParameters(match[1]).map(cleanType));
            doc.declarations.push(owner);
            continue;
        }
        const routine = re(String.raw`^(${modifiers})(Sub|Function)\s+(${identifier})(?:\s*(${genericSuffix}))?\s*(${callSuffix})(?:\s+As\s+(${typeName}))?`).exec(code);
        if (routine) {
            closeScope(line - 1);
            property = undefined;
            const member = newSymbol(routine[3], 'routine', cleanType(routine[6] || ''), line, {
                parameters: parseParameters(routine[5].slice(1, -1)),
                ...genericDeclaration(routine[4]),
                access: accessOf(routine[1]), abstract: /\bAbstract\b/i.test(routine[1]),
                virtualKind: /\b(Abstract|Overridable|Overrides)\b/i.exec(routine[1])?.[1].toLowerCase()
            });
            (owner ? owner.members : doc.declarations).push(member);
            if (owner?.kind !== 'interface' && !/\bAbstract\b/i.test(routine[1])) {
                scope = { start: line, end: lines.length - 1, owner, typeParameters: member.typeParameters, typeConstraints: member.typeConstraints,
                    variables: member.parameters.map(p => parameterSymbol(p, line)).filter(Boolean) };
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
        const forEach = re(String.raw`^For\s+Each\s+(${identifier})(?:\s+As\s+(${typeName}))?\s+In\s+(.+)$`).exec(code);
        if (forEach) {
            // Use the original expression so literal arguments survive the lexical mask.
            const expressionStart = code.length - forEach[3].length;
            const raw = lines[line].trimStart();
            const iterator = newSymbol(forEach[1], 'variable', cleanType(forEach[2] || ''), line, {
                iteratorSource: expressionStart >= 0 ? raw.slice(expressionStart).trim() : forEach[3],
                description: 'For Each iterator.'
            });
            openLoop(line, iterator);
            if (!closure) continue;
        }
        if (loopStack.length && re(String.raw`^Next(?:\s+${identifier})?$`).test(code)) {
            loopStack.pop().end = line;
            continue;
        }
        const constant = re(String.raw`^Const\s+(${identifier})(?:\s+As\s+(${typeName}))?\s*=`).exec(code);
        if (constant) {
            // Keep the text of string literals, but not a comment after the value.
            const end = expressionCode(lines[line]).trimEnd().length;
            const initializer = lines[line].slice(0, end).trimStart().slice(constant[0].length).trim();
            const symbol = newSymbol(constant[1], 'constant', constant[2] ? cleanType(constant[2]) : '', line,
                { initializer, description: `Constant with the value ${initializer}.` });
            const local = scope || exceptionStack.length || loopStack.length || transactionStack.length;
            (local ? localVariables() : doc.declarations).push(symbol);
            continue;
        }
        const variable = re(String.raw`^Dim\s+(${identifier})(?:\s+As\s+(${typeName}))?`).exec(code);
        const iterator = re(String.raw`^For\s+(${identifier})(?:\s+(As\s+Integer))?\s*=`).exec(code);
        let closureVariable;
        if (variable || iterator) {
            const sym = newSymbol((variable || iterator)[1], 'variable', variable?.[2] ? cleanType(variable[2]) : iterator ? 'Integer' : '', line);
            if (variable && !sym.type) {
                const assignment = code.indexOf('=');
                if (assignment >= 0) sym.initializer = lines[line].slice(lines[line].indexOf('=') + 1).trim();
                if (closure && /^Function\s*\(/i.test(sym.initializer)) closureVariable = sym;
            }
            if (iterator) openLoop(line, iterator[2] ? sym : undefined);
            else localVariables().push(sym);
        } else if (owner && !scope && owner.kind === 'enum') {
            const member = re(String.raw`^(${identifier})(?:\s*=\s*[+-]?\d+)?$`).exec(code);
            if (member) owner.members.push(newSymbol(member[1], 'enumMember', owner.name, line));
        } else if (owner && !scope && ['class', 'type'].includes(owner.kind)) {
            const field = re(String.raw`^(${modifiers})(${identifier})\s+As\s+(${typeName})$`).exec(code);
            if (field) owner.members.push(newSymbol(field[2], 'field', cleanType(field[3]), line, { access: accessOf(field[1]) }));
        }
        if (closure) {
            // The initializer belongs to the enclosing scope. Only its explicit captures enter the body.
            const captures = parseParameters(closure[2]).map(p => parameterSymbol(p, line)).filter(Boolean);
            for (const capture of captures) capture.description = 'Read-only copy captured when the function was created.';
            scope = { start: line + 1, end: lines.length - 1, enclosing: scope, variables: captures,
                closure: { names: parseParameters(closure[1]), type: cleanType(closure[3]), variable: closureVariable } };
            doc.scopes.push(scope);
        }
    }
    return doc;
}

function accessOf(text) {
    return /\bPrivate\b/i.test(text) ? 'private' : /\bProtected\b/i.test(text) ? 'protected' : 'public';
}

function sameName(a, b) { return key(a) === key(b); }
const normalizedPath = name => process.platform === 'win32' ? key(path.resolve(name)) : path.resolve(name);

// Match the runtime's named-module resolution: check .blc before .bas,
// rejecting multiple case-insensitive names rather than choosing arbitrarily.
function namedImportFile(name, entries) {
    for (const extension of ['.blc', '.bas']) {
        const matches = entries.filter(entry => sameName(entry, name + extension));
        if (matches.length) return matches.length === 1 ? matches[0] : undefined;
    }
}

function importedDocuments(doc, all) {
    const documents = [];
    for (const item of doc.imports) {
        let target = item.resolvedPath;
        if (!target && item.path) target = path.resolve(path.dirname(doc.fileName), item.path);
        if (!target && !item.path) {
            const ownModule = !doc.name && sameName(path.parse(doc.fileName).name, item.name) ? bundledModule(item.name) : undefined;
            if (ownModule) {
                if (!documents.includes(ownModule)) documents.push(ownModule);
                continue;
            }
            const siblings = all.filter(candidate => candidate !== doc &&
                normalizedPath(path.dirname(candidate.fileName)) === normalizedPath(path.dirname(doc.fileName)));
            const selected = namedImportFile(item.name, siblings.map(candidate => path.basename(candidate.fileName)));
            if (selected) target = path.join(path.dirname(doc.fileName), selected);
            else if (!item.unresolved && !siblings.some(candidate => ['.blc', '.bas'].some(extension =>
                sameName(path.basename(candidate.fileName), item.name + extension)))) {
                const bundled = bundledModule(item.name);
                if (bundled && !documents.includes(bundled)) documents.push(bundled);
            }
        }
        if (!target || item.unresolved) continue;
        const candidate = all.find(candidate => candidate !== doc && candidate.name &&
            normalizedPath(candidate.fileName) === normalizedPath(target));
        if (candidate && (!item.name || sameName(item.name, candidate.name)) && !documents.includes(candidate)) {
            documents.push(candidate);
        }
    }
    return documents;
}

function context(doc, all, line) {
    const scope = doc.scopes.findLast(scope => line >= scope.start && line <= scope.end);
    const imported = importedDocuments(doc, all);
    const owner = scope ? scope.owner : doc.declarations.find(symbol =>
        ['class', 'interface', 'type'].includes(symbol.kind) && symbol.line <= line && symbol.end >= line);
    const nestedVariables = [...(doc.exceptionScopes || []), ...(doc.loopScopes || []), ...(doc.transactionScopes || [])]
        .filter(clause => clause.scope === scope && line >= clause.start && line <= clause.end)
        .sort((a, b) => b.start - a.start).flatMap(clause => clause.variables.slice().reverse());
    // Imported and forward-declared signatures are available only after indexing.
    const closure = scope?.closure;
    const signature = closure && declaredType(closure.type, doc, all);
    const invoke = signature?.symbol.members?.find(member => sameName(member.name, 'Invoke'));
    const argumentsInScope = closure?.names.map((name, index) =>
        newSymbol(name, 'variable', cleanType(parameterType(invoke?.parameters?.[index])), scope.start - 1,
            { declarationDocument: signature?.doc })) || [];
    const variables = [...nestedVariables, ...argumentsInScope, ...(scope?.variables || doc.variables)]
        .filter(symbol => symbol.line <= line);
    const declarationOnLine = (owner?.members || doc.declarations).find(symbol => symbol.kind === 'routine' && symbol.line === line);
    const parameterOwners = [owner, scope || declarationOnLine].filter(Boolean);
    const parameters = parameterOwners.flatMap(declaration => (declaration.typeParameters || []).map(name => {
        const constraints = constraintsFor(declaration, name);
        return { name, kind: 'type', constraints, description: constraints.length
            ? `Generic type parameter constrained by ${constraints.join(', ')}.` : 'Generic type parameter.' };
    }));
    return { doc, all, line, owner, variables, imported, parameters };
}

function declaredType(name, doc, all) {
    if (!name || name.endsWith('[]')) return undefined;
    const generic = genericType(name);
    if (sameName(generic.definition, 'API') && !generic.args.length)
        return { doc: nativeApiDocument, symbol: nativeApiDocument.declarations[0], args: [], argumentTypes: [], argumentDoc: doc };
    const parts = generic.definition.split('.');
    const source = parts.length === 2 ? [doc, ...importedDocuments(doc, all)].find(module => sameName(module.name, parts[0])) : doc;
    const symbol = source?.declarations.find(item => item.kind !== 'routine' && sameName(item.name, parts.at(-1)));
    return symbol && { doc: source, symbol, args: generic.args, argumentDoc: doc,
        argumentTypes: generic.args.map(name => ({ name, doc })) };
}

function apiMembers() {
    const property = (name, description) => ({ name, kind: 'property', type: 'String', access: 'public', description });
    const routine = (name, parameters, type, description, overloads, access = 'public') =>
        ({ name, kind: 'routine', parameters, type, description, overloads, access });
    const path = 'path As String';
    const method = 'method As String';
    const body = 'body As String';
    const nullableBody = 'body As String?';
    const content = 'contentType As String?';
    const write = name => routine(name, [path, body], 'HttpResponse',
        `Makes an authenticated ${name.toUpperCase()} request with a body, through the overridable Call method.`, [[path, body, content]]);
    return [
        property('Endpoint', 'Absolute HTTP or HTTPS base URL. Relative request paths resolve beneath its path; credentials stay within the configured origin.'),
        property('AuthType', 'Authentication scheme: None, Bearer, Basic or ApiKey.'),
        property('AuthToken', 'Write-only authentication credential. Assign the token, password or API key.'),
        property('AuthUser', 'Username for Basic authentication.'),
        property('AuthHeader', 'API-key request header name. Defaults to X-API-Key.'),
        routine('SetHeader', ['name As String', 'value As String'], '', 'Sets a custom request header.'),
        routine('RemoveHeader', ['name As String'], '', 'Removes a configured request header.'),
        routine('ClearHeaders', [], '', 'Clears configured request headers.'),
        routine('Request', [method, path], 'HttpResponse', 'Makes an authenticated request using the specified HTTP method, through the overridable Call method.',
            [[method, path, nullableBody], [method, path, nullableBody, content]]),
        routine('Get', [path], 'HttpResponse', 'Makes an authenticated GET request through the overridable Call method.'),
        routine('Delete', [path], 'HttpResponse', 'Makes an authenticated DELETE request through the overridable Call method.'),
        write('Post'), write('Put'), write('Patch'),
        routine('Discover', [], 'JsonValue', 'Retrieves an authenticated OpenAPI or Swagger JSON definition. Defaults to openapi.json.', [[path]]),
        routine('ConnectMCP', [], 'MCPServer', 'Creates an MCP connection using this API’s endpoint and authentication. The optional path selects a same-origin MCP endpoint.', [[path]]),
        routine('Call', [method, path, nullableBody, content], 'HttpResponse', 'Protected overridable transport method. A derived class may override it and call MyBase.Call to make the actual request.', undefined, 'protected')
    ];
}

function inferredDocument(expression, parameters, argumentTypes, fallback) {
    const base = expression.replace(/\[\]$/, '');
    const index = parameters.findIndex(parameter => sameName(parameter, base));
    if (index >= 0 && argumentTypes[index]) return argumentTypes[index].doc;
    const generic = genericType(base);
    if (['list', 'dictionary', 'keyvaluepair'].includes(key(generic.definition))) {
        const documents = generic.args.map(argument => inferredDocument(argument, parameters, argumentTypes, fallback));
        if (documents.length && documents.every(doc => doc === documents[0])) return documents[0];
    }
    return fallback;
}

function inheritedTypes(type, current) {
    const parameters = type.symbol.typeParameters || [];
    const argumentsInContext = type.argumentTypes || [];
    return (type.symbol.bases || []).flatMap(base => {
        const name = parameters.length === type.args?.length ? substituteType(base, parameters, type.args) : base;
        const resolved = declaredType(name, type.doc, current.all);
        if (!resolved) return [];
        resolved.argumentTypes = genericType(base).args.map((argument, index) => ({
            name: resolved.args[index], doc: inferredDocument(argument, parameters, argumentsInContext, type.doc)
        }));
        return [resolved];
    });
}

function isDescendant(type, target, all, seen = new Set()) {
    if (!type || seen.has(type.symbol)) return false;
    if (type.symbol === target) return true;
    seen.add(type.symbol);
    return inheritedTypes(type, { all }).some(base => isDescendant(base, target, all, seen));
}

function getMembers(type, current, seen = new Set()) {
    if (!type || seen.has(type.symbol)) return [];
    seen.add(type.symbol);
    const members = type.symbol.members
        .filter(member => member.name.toLowerCase() !== 'new')
        .filter(member => member.access !== 'private' || current.owner === type.symbol)
        .filter(member => member.access !== 'protected' || current.owner &&
            isDescendant({ symbol: current.owner, doc: current.doc }, type.symbol, current.all))
        .map(member => {
            const specialized = specializeSymbol(member, type.symbol.typeParameters, type.args || []);
            return { ...specialized, signatureDocument: type.doc, declarationDocument: inferredDocument(member.type || '', type.symbol.typeParameters || [],
                type.argumentTypes || [], type.doc) };
        });
    for (const base of inheritedTypes(type, current)) {
        for (const member of getMembers(base, current, seen)) {
            if (!members.some(item => sameName(item.name, member.name))) members.push(member);
        }
    }
    return members;
}

function constrainedTypes(name, current, seen = new Set()) {
    const parameter = current.parameters.find(parameter => sameName(parameter.name, name));
    if (!parameter || seen.has(key(name))) return [];
    seen.add(key(name));
    return parameter.constraints.flatMap(constraint => {
        if (['class', 'structure', 'new'].includes(key(constraint))) return [];
        const named = declaredType(constraint, current.doc, current.all);
        return named ? [named] : constrainedTypes(constraint, current, seen);
    });
}

function iterationType(type) {
    if (type.name.endsWith('[]')) return { name: type.name.slice(0, -2), doc: type.doc };
    const collection = genericType(type.name);
    if (sameName(collection.definition, 'List') && collection.args.length === 1) {
        return { name: collection.args[0], doc: type.doc };
    }
    if (sameName(collection.definition, 'Dictionary') && collection.args.length === 2) {
        return { name: formatGeneric('KeyValuePair', collection.args), doc: type.doc };
    }
    return { name: '', doc: type.doc };
}

function typeOf(symbol, doc, current, visited = new Set()) {
    if (!symbol || visited.has(symbol)) return { name: '', doc };
    if (symbol.type) return { name: symbol.type, doc };
    visited.add(symbol);
    try {
        if (symbol.iteratorSource) {
            const outer = context(current.doc, current.all, symbol.line);
            return iterationType(typeOfExpression(symbol.iteratorSource, outer, visited));
        }
        if (symbol.kind === 'constant')
            return { name: constantType(symbol.initializer, context(doc, current.all, symbol.line), visited), doc };
        const initial = typeOfExpression(symbol.initializer || '', current, visited);
        if (!symbol.closureSuffix) return initial;
        const seed = { name: symbol.name, kind: 'variable', type: initial.name };
        const result = resolveMembers(seed, initial.doc, chainParts(symbol.closureSuffix), current, visited);
        return typeOf(result?.symbol, result?.doc || doc, current, visited);
    } finally {
        visited.delete(symbol);
    }
}

function typeOfExpression(expression, current, visited = new Set()) {
    const doc = current.doc;
    const expr = expression.trim();
    if (!expr || /^Nothing$/i.test(expr)) return { name: '', doc };
    if (/^Function\s*\(/i.test(expr)) {
        const closure = closureHeader.exec(expressionCode(expr).trimEnd());
        if (closure) return { name: cleanType(closure[3]), doc };
    }
    if (/^AddressOf\s/i.test(expr)) {
        const binding = re(String.raw`^AddressOf\s+${qualifiedName}\s+As\s+(${qualifiedName})\s*$`).exec(expressionCode(expr));
        if (binding) return { name: cleanType(binding[1]), doc };
    }
    const allocation = re(String.raw`^New\s+(${identifier}(?:\s*\.\s*${identifier})?(?:\s*${genericSuffix})?(?:\s*\?)?)\s*(\(|\[)`).exec(expr);
    if (allocation) {
        const written = cleanType(allocation[1]);
        if (allocation[2] === '[') return { name: written + '[]', doc };
        const declared = declaredType(written, doc, current.all);
        if (declared?.symbol.kind === 'class' && declared.symbol.typeParameters?.length && !declared.args.length) {
            const call = re(String.raw`^(${callSuffix})\s*$`).exec(expressionCode(expr.slice(allocation[0].length - 1)));
            if (call) {
                const specialized = inferConstructor(declared.symbol, parseParameters(call[1].slice(1, -1)), current, declared.doc, visited);
                if (specialized.constructedType && !specialized.typeParameters.length) {
                    return { name: formatGeneric(written, genericType(specialized.constructedType).args), doc };
                }
            }
        }
        return { name: written, doc };
    }
    if (/^[+-]?[0-9]+(?:\.[0-9]+)?[Dd]$/.test(expr)) return { name: 'Decimal', doc };
    if (/^[+-]\d+$/.test(expr)) return { name: 'Integer', doc };
    if (/^[+-]?(?:\d+\.\d+|\.\d+|\d+[eE][+-]?\d+)$/.test(expr)) return { name: 'Double', doc };
    const reference = re(String.raw`^(${memberChain})\s*$`).exec(expressionCode(expr));
    if (!reference) return { name: '', doc };
    const resolved = resolveChain(chainParts(reference[1]), current, visited);
    return typeOf(resolved?.symbol, resolved?.doc || doc, current, visited);
}

// A constant's value is a calculation with literals and other constants, so its type follows from theirs.
function constantType(value, current, visited) {
    const code = expressionCode(value);
    if (/\b(?:And|Or|Not|True|False)\b/i.test(code)) return 'Boolean';
    if (/["&]/.test(code)) return 'String';
    const operands = [...code.matchAll(new RegExp(memberChain, 'gu'))].map(match => match[0]).filter(name => !/^Mod$/i.test(name));
    const types = operands.map(operand => typeOfExpression(operand, current, visited).name);
    if (types.includes('Decimal')) return 'Decimal';
    const other = types.find(type => !['Integer', 'Double'].includes(type));
    if (other !== undefined) return other;
    return types.includes('Double') || /\/|(?<![\p{L}\p{N}_])\.\d/u.test(code) ? 'Double' : 'Integer';
}

function globalSymbols(current) {
    return [...current.variables, ...current.parameters,
        ...[current.doc, ...current.imported].filter(doc => doc.name).map(doc => ({ name: doc.name, kind: 'module', module: doc })),
        ...current.doc.declarations,
        ...library];
}

function asReceiver(symbol, doc, current, visited) {
    if (!symbol) return undefined;
    if (symbol.kind === 'module') return { module: symbol.module };
    if (symbol.kind === 'enum') return { type: { doc, symbol }, enum: true };
    const valueType = typeOf(symbol, doc, current, visited);
    const parameter = current.parameters.some(parameter => sameName(parameter.name, valueType.name));
    return { valueType, array: valueType.name.endsWith('[]'), type: parameter ? undefined : declaredType(valueType.name, valueType.doc, current.all),
        constraints: constrainedTypes(valueType.name, current) };
}

function actualMemberNames(type, current, seen = new Set()) {
    if (!type || seen.has(type.symbol) || type.symbol.kind === 'enum') return [];
    seen.add(type.symbol);
    return [...type.symbol.members.map(member => member.name), ...inheritedTypes(type, current).flatMap(base =>
        actualMemberNames(base, current, seen))];
}

function declaredIdentity(type, current) {
    return formatGeneric(`${normalizedPath(type.doc.fileName)}:${key(type.symbol.name)}`,
        (type.argumentTypes || []).map(argument => typeIdentity(argument, current)));
}

function inheritsType(from, expected, current, seen = new Set()) {
    if (!from || seen.has(from.symbol)) return false;
    if (declaredIdentity(from, current) === expected) return true;
    seen.add(from.symbol);
    return inheritedTypes(from, current).some(base => inheritsType(base, expected, current, seen));
}

function jsonCompatibleType(actual, current) {
    const { name, doc } = actual;
    if (name.endsWith('[]')) return jsonCompatibleType({ name: name.slice(0, -2), doc }, current);
    const generic = genericType(name);
    if (sameName(generic.definition, 'List') && generic.args.length === 1)
        return jsonCompatibleType({ name: generic.args[0], doc }, current);
    if (sameName(generic.definition, 'Dictionary') && generic.args.length === 2)
        return sameName(generic.args[0], 'String') && jsonCompatibleType({ name: generic.args[1], doc }, current);
    if (['integer', 'integer?', 'double', 'boolean', 'string', 'string?', 'datetime', 'duration', 'jsonvalue'].includes(key(name)))
        return true;
    if (current.parameters.some(parameter => sameName(parameter.name, name))) return true;
    return ['class', 'interface', 'type', 'enum'].includes(declaredType(name, doc, current.all)?.symbol.kind);
}

function typeMatches(actual, expected, current, builtin, expectedDoc = current.doc) {
    const actualName = actual.name;
    if (!actualName || !expected) return false;
    if (builtin) {
        return expected.split(/,\s*|\s+or\s+/i).some(option => {
            if (sameName(option, 'T[]')) return actualName.endsWith('[]');
            if (sameName(option, 'Number')) return ['integer', 'double', 'number'].includes(key(actualName));
            if (sameName(option, 'Enum')) return declaredType(actualName, actual.doc, current.all)?.symbol.kind === 'enum';
            if (sameName(option, 'JSON-compatible value')) return jsonCompatibleType(actual, current);
            return sameName(actualName, option) || sameName(`${actualName}?`, option);
        });
    }
    if (sameName(actualName, 'Integer') && ['double', 'decimal', 'integer?', 'decimal?'].includes(key(expected))) return true;
    if (sameName(actualName, 'Decimal') && sameName(expected, 'Decimal?')) return true;
    if (sameName(actualName, 'String') && sameName(expected, 'String?')) return true;
    const expectedIdentity = typeIdentity({ name: expected, doc: expectedDoc }, current);
    if (typeIdentity(actual, current) === expectedIdentity) return true;
    if (actualName.endsWith('[]') || expected.endsWith('[]')) return false;
    const from = declaredType(actualName, actual.doc, current.all);
    return [from, ...constrainedTypes(actualName, current)].some(type => inheritsType(type, expectedIdentity, current));
}

function parameterType(parameter) {
    return /\s+As\s+(.+)$/i.exec(parameter || '')?.[1] || '';
}

function typeIdentity(type, current) {
    if (type.name.endsWith('[]')) return typeIdentity({ name: type.name.slice(0, -2), doc: type.doc }, current) + '[]';
    const generic = genericType(type.name);
    const declared = declaredType(generic.definition, type.doc, current.all);
    const definition = declared ? `${normalizedPath(declared.doc.fileName)}:${key(declared.symbol.name)}` : key(generic.definition);
    return formatGeneric(definition, generic.args.map(name => typeIdentity({ name, doc: type.doc }, current)));
}

function hasTypeParameter(pattern, parameters) {
    return [...pattern.matchAll(new RegExp(identifier, 'gu'))].some(match => parameters.has(key(match[0])));
}

function inferFrom(pattern, actual, parameters, bindings, formalDoc, current) {
    pattern = cleanType(pattern);
    if (!actual.name || !hasTypeParameter(pattern, parameters)) return true;
    if (parameters.has(key(pattern))) {
        const existing = bindings.get(key(pattern));
        if (existing) return typeIdentity(existing, current) === typeIdentity(actual, current);
        bindings.set(key(pattern), actual);
        return true;
    }
    if (pattern.endsWith('[]')) {
        return actual.name.endsWith('[]') && inferFrom(pattern.slice(0, -2),
            { name: actual.name.slice(0, -2), doc: actual.doc }, parameters, bindings, formalDoc, current);
    }
    const expected = genericType(pattern);
    const provided = genericType(actual.name);
    if (!expected.args.length || expected.args.length !== provided.args.length ||
        typeIdentity({ name: expected.definition, doc: formalDoc }, current) !==
        typeIdentity({ name: provided.definition, doc: actual.doc }, current)) return false;
    return expected.args.every((name, index) => inferFrom(name, { name: provided.args[index], doc: actual.doc },
        parameters, bindings, formalDoc, current));
}

function knownArgumentKind(actual, current) {
    const declared = declaredType(actual.name, actual.doc, current.all);
    if (declared) return declared.symbol.kind;
    if (actual.name.endsWith('[]')) return 'reference';
    const name = key(genericType(actual.name).definition);
    if (['list', 'dictionary', 'keyvaluepair', 'exception', 'csvtable', 'jsonvalue', 'httpresponse', 'regexmatchresult', 'programresult',
        'mcpserver', 'mcptool', 'mcpprompt', 'mcpresource', 'binarydata', 'uiwindow', 'uielement', 'uievent',
        'database', 'dbvalue', 'dbquery', 'dbexpr', 'dbwindow', 'dbcolumn', 'dbtable', 'dbmigration'].includes(name)) return 'reference';
    if (['integer', 'double', 'decimal', 'boolean', 'string', 'datetime', 'duration'].includes(name)) return 'value';
    if (name === 'integer?' || name === 'decimal?' || name === 'string?') return 'nullable';
}

function hasDefaultConstructor(actual, current, kind) {
    const name = key(genericType(actual.name).definition);
    if (kind === 'type' || ['list', 'dictionary'].includes(name)) return true;
    if (kind !== 'class') return false;
    const declaration = declaredType(actual.name, actual.doc, current.all)?.symbol;
    if (declaration.abstract) return false;
    const constructor = declaration.members.find(member => sameName(member.name, 'New'));
    return !constructor || (constructor.access === 'public' && constructor.parameters.length === 0);
}

function constraintsSatisfied(symbol, bindings, current) {
    const parameters = symbol.typeParameters || [];
    const names = new Set(parameters.map(key));
    const types = parameters.map(name => bindings.get(key(name))?.name || name);
    const unresolved = new Set([...names].filter(name => !bindings.has(name)));
    const formalDoc = symbol.signatureDocument || symbol.declarationDocument || current.doc;
    return parameters.every(parameter => {
        const actual = bindings.get(key(parameter));
        if (!actual) return true;
        const kind = knownArgumentKind(actual, current);
        if (!kind) return true; // editor cannot establish a concrete constraint violation
        return constraintsFor(symbol, parameter).every(constraint => {
            switch (key(constraint)) {
                case 'class': return ['class', 'interface', 'reference'].includes(kind);
                case 'structure': return ['type', 'enum', 'value'].includes(kind);
                case 'new': return hasDefaultConstructor(actual, current, kind);
                default:
                    if (hasTypeParameter(constraint, unresolved)) return true;
                    const expected = bindings.get(key(constraint));
                    return typeMatches(actual, substituteType(constraint, parameters, types), current, false, expected?.doc || formalDoc);
            }
        });
    });
}

function applyTypeArguments(symbol, bindings, current) {
    const parameters = symbol.typeParameters || [];
    if (!parameters.some(name => bindings.has(key(name)))) return symbol;
    const args = parameters.map(name => bindings.get(key(name))?.name || name);
    const result = specializeSymbol(symbol, parameters, args);
    // When a return type is the inferred parameter, or a collection of it, resolve
    // its members in the argument's own declaration context.
    const baseReturn = (symbol.type || '').replace(/\[\]$/, '');
    let document = bindings.get(key(baseReturn))?.doc;
    const collection = genericType(baseReturn);
    if (['list', 'dictionary', 'keyvaluepair'].includes(key(collection.definition))) {
        const documents = collection.args.map(name => bindings.get(key(name))?.doc).filter(Boolean);
        if (documents.length && documents.every(doc => doc === documents[0])) document = documents[0];
    }
    return { ...result, name: formatGeneric(symbol.name, args), typeParameters: [],
        description: [symbol.description, constraintDescription(symbol)].filter(Boolean).join('\n\n'),
        constructedType: formatGeneric(symbol.name, args), declarationDocument: document || symbol.declarationDocument };
}

function inferBindings(symbol, expressions, current, visited = new Set()) {
    const parameters = new Set(symbol.typeParameters.map(key));
    const bindings = new Map();
    const formalDoc = symbol.signatureDocument || symbol.declarationDocument || current.doc;
    if (symbol.receiverFormal && !inferFrom(symbol.receiverFormal, symbol.receiverType, parameters, bindings, formalDoc, current)) {
        return;
    }
    for (let index = 0; index < Math.min(expressions.length, symbol.parameters.length); index++) {
        const actual = typeOfExpression(expressions[index], current, new Set(visited));
        if (!inferFrom(parameterType(symbol.parameters[index]), actual, parameters, bindings, formalDoc, current)) return;
    }
    return constraintsSatisfied(symbol, bindings, current) ? bindings : undefined;
}

function inferRoutine(symbol, expressions, current, visited = new Set()) {
    // A named selector supplies Map's output type even for an empty input.
    if (symbol?.category === 'Collections' && symbol.type === 'U[]' && expressions.length) {
        const selector = typeOfExpression(expressions.at(-1), current, visited);
        const delegate = declaredType(selector.name, selector.doc, current.all);
        const invoke = delegate?.symbol.members?.find(member => sameName(member.name, 'Invoke'));
        if (invoke?.type) return { ...symbol, type: invoke.type + '[]', declarationDocument: delegate.doc };
    }
    if (symbol?.category === 'Collections' && symbol.type === 'T[]' && expressions.length) {
        const input = typeOfExpression(expressions[0], current, visited);
        if (input.name.endsWith('[]')) return { ...symbol, type: input.name, declarationDocument: input.doc };
    }
    if (symbol?.kind !== 'routine' || !symbol.typeParameters?.length) return symbol;
    const bindings = inferBindings(symbol, expressions, current, visited);
    return bindings ? applyTypeArguments(symbol, bindings, current) : symbol;
}

function inferConstructor(symbol, expressions, current, declarationDocument, visited = new Set()) {
    if (!symbol.typeParameters?.length) return symbol;
    const constructor = symbol.members.find(member => sameName(member.name, 'New'));
    if (!constructor) return symbol;
    const candidate = { ...constructor, typeParameters: symbol.typeParameters, typeConstraints: symbol.typeConstraints, declarationDocument };
    const bindings = inferBindings(candidate, expressions, current, visited);
    // The allocation needs complete class type arguments. Signature help still
    // displays the declared constructor when the user has not supplied enough.
    if (bindings?.size !== symbol.typeParameters.length) return symbol;
    return applyTypeArguments(symbol, bindings, current);
}

/** The forms of a built-in routine that accept this receiver as their first argument. */
function receiverForms(routine, receiver, current) {
    const forms = routineSignatures(routine).filter(form =>
        typeMatches(receiver.valueType, parameterType(form.parameters[0]), current, true));
    if (!forms.length) return routine;
    const [first, ...others] = forms;
    return others.length ? { ...first, overloads: others.map(form => form.parameters), overloadTypes: others.map(form => form.type) } : first;
}

function receiverRoutines(receiver, current, blocked) {
    if (!receiver.valueType?.name) return [];
    const available = current.doc.declarations.filter(symbol => symbol.kind === 'routine');
    const candidates = new Map(available.map(symbol => [key(symbol.name), { name: symbol.name, routine: symbol, builtin: false }]));
    for (const routine of builtins) {
        if (!candidates.has(key(routine.name))) candidates.set(key(routine.name), { name: routine.name, routine, builtin: true });
    }
    if (receiver.array) {
        for (const routine of builtins.filter(symbol => symbol.name.startsWith('Array'))) {
            const alias = routine.name.slice('Array'.length);
            if (!candidates.has(key(alias))) candidates.set(key(alias), { name: alias, routine, builtin: true });
        }
    }
    const results = [];
    for (const { name, routine: candidate, builtin } of candidates.values()) {
        if (blocked.has(key(name)) || !candidate.parameters.length) continue;
        const routine = builtin && candidate.overloadTypes ? receiverForms(candidate, receiver, current) : candidate;
        const expected = parameterType(routine.parameters[0]);
        const genericParameters = new Set((routine.typeParameters || []).map(key));
        const genericReceiver = !builtin && hasTypeParameter(expected, genericParameters);
        if (genericReceiver) {
            const bindings = new Map();
            if (!inferFrom(expected, receiver.valueType, genericParameters, bindings, current.doc, current) ||
                !constraintsSatisfied(routine, bindings, current)) continue;
        } else if (!typeMatches(receiver.valueType, expected, current, builtin)) continue;
        const element = receiver.array ? receiver.valueType.name.slice(0, -2) : receiver.valueType.name;
        if (builtin && routine.name === 'ArraySort' && !['integer', 'double', 'decimal', 'string', 'datetime', 'duration'].includes(key(element))) continue;
        const specialize = value => builtin && !routine.typeParameters?.length ? value.replace(/\bT\b/g, element) : value;
        const genericResult = builtin && routine.type === 'T[]';
        const numericResult = builtin && routine.type === 'Number' &&
            (routine.name === 'Abs' || sameName(element, 'Double'));
        results.push({
            ...routine, name, type: numericResult ? element : specialize(routine.type),
            parameters: routine.parameters.slice(1).map(specialize),
            ...(routine.overloads ? { overloads: routine.overloads.map(parameters => parameters.slice(1).map(specialize)) } : {}),
            description: [routine.description, `Receiver syntax for ${routine.name}(${routine.parameters.join(', ')}).`].filter(Boolean).join('\n\n'),
            declarationDocument: genericResult ? receiver.valueType.doc : current.doc,
            ...(genericReceiver ? { receiverFormal: expected, receiverType: receiver.valueType } : {})
        });
    }
    return results;
}

function collectionMembers(type) {
    const { definition, args } = genericType(type);
    const property = name => ({ name, kind: 'property', type: 'Integer', description: 'Read-only collection count.' });
    const routine = (name, parameters = [], result = '', description = '') =>
        ({ name, kind: 'routine', type: result, parameters, description });
    if (sameName(definition, 'KeyValuePair') && args.length === 2) {
        return [
            { name: 'Key', kind: 'property', type: args[0], description: 'Read-only key of the entry.' },
            { name: 'Value', kind: 'property', type: args[1], description: 'Read-only value of the entry.' }
        ];
    }
    if (sameName(definition, 'List') && args.length === 1) {
        const [element] = args;
        const value = `value As ${element}`;
        return [property('Count'), property('Length'),
            routine('Add', [value], '', 'Adds an element to the end of the list.'),
            routine('Append', [value], '', 'Adds an element to the end of the list.'),
            routine('Insert', ['index As Integer', value], '', 'Inserts an element at a zero-based index.'),
            routine('RemoveAt', ['index As Integer'], '', 'Removes the element at the specified index.'),
            routine('Remove', [value], 'Boolean', 'Removes the first matching element.'),
            routine('Contains', [value], 'Boolean', 'Tests whether the list contains the value.'),
            routine('IndexOf', [value], 'Integer', 'Returns the index of the first match, or -1.'),
            routine('Clear', [], '', 'Removes every element.'),
            routine('ToArray', [], `${element}[]`, 'Returns a typed array containing the list elements.')];
    }
    if (sameName(definition, 'Dictionary') && args.length === 2) {
        const [keyType, valueType] = args;
        const keyParameter = `key As ${keyType}`;
        return [property('Count'), property('Length'),
            routine('Add', [keyParameter, `value As ${valueType}`], '', 'Adds a new key and value.'),
            routine('ContainsKey', [keyParameter], 'Boolean', 'Tests whether the key is present.'),
            routine('Remove', [keyParameter], 'Boolean', 'Removes the entry for a key.'),
            routine('Clear', [], '', 'Removes all entries.'),
            routine('Keys', [], `${keyType}[]`, 'Returns an array of keys.'),
            routine('Values', [], `${valueType}[]`, 'Returns an array of values.')];
    }
}

function regexMatchMembers() {
    return [
        { name: 'Value', kind: 'property', type: 'String', description: 'The entire text matched by the pattern.' },
        { name: 'Index', kind: 'property', type: 'Integer', description: 'The zero-based UTF-16 offset of this match in the input.' },
        { name: 'Length', kind: 'property', type: 'Integer', description: 'The length of this match in UTF-16 code units.' },
        { name: 'GroupCount', kind: 'property', type: 'Integer', description: 'The count of capture groups, including group 0 for the entire match.' },
        { name: 'Group', kind: 'routine', type: 'String?', parameters: ['number As Integer'], overloads: [['name As String']],
            description: 'Returns the selected capture group, or Nothing when it is absent or did not participate.' }
    ];
}

function programResultMembers() {
    return [
        { name: 'ExitCode', kind: 'property', type: 'Integer', description: 'Read-only number that the program left when it ended. Most programs use 0 for success.' },
        { name: 'Output', kind: 'property', type: 'String', description: 'Read-only text that the program wrote to its output.' },
        { name: 'ErrorOutput', kind: 'property', type: 'String', description: 'Read-only text that the program wrote to its error output. Some programs also report progress there.' }
    ];
}

function httpResponseMembers() {
    return [
        { name: 'Url', kind: 'property', type: 'String',
            description: 'Read-only address that was requested, in its encoded form and without credentials or a fragment.' },
        { name: 'StatusCode', kind: 'property', type: 'Integer', description: 'Read-only HTTP status code.' },
        { name: 'ReasonPhrase', kind: 'property', type: 'String', description: 'Read-only HTTP reason phrase.' },
        { name: 'Body', kind: 'property', type: 'String', description: 'Read-only response body as text.' },
        { name: 'Data', kind: 'property', type: 'BinaryData', description: 'Read-only response body as its original bytes.' },
        { name: 'IsSuccess', kind: 'property', type: 'Boolean', description: 'True when StatusCode is between 200 and 299.' },
        { name: 'Headers', kind: 'property', type: 'Dictionary(Of String,String[])',
            description: 'A fresh snapshot of response headers with lower-case names and arrays of individual values.' },
        { name: 'HeaderValues', kind: 'routine', type: 'String[]', parameters: ['name As String'],
            description: 'Returns all values for the named response header using case-insensitive lookup, or an empty array when absent.' },
        { name: 'QueryValues', kind: 'routine', type: 'Dictionary(Of String,String[])', parameters: [],
            description: 'Returns the decoded names and values in the query string of Url. Names are case-sensitive and keep every repeated value. The dictionary is empty when there is no query string.' }
    ];
}

function inferenceMembers(type) {
    const property = (name, type, description) => ({ name, kind: 'property', type, description });
    const routine = (name, parameters, type, description, overloads = []) => ({ name, kind: 'routine', parameters, type, description, overloads });
    const prompt = ['prompt As String'];
    const json = [...prompt, 'schema As JsonValue'];
    const tools = [...prompt, 'server As MCPServer', 'allowedTools As String[]'];
    const optionalLimit = parameters => [[...parameters, 'maxTokens As Integer']];
    switch (key(type)) {
        case 'inferenceconversation': return [
            property('Provider', 'String', 'Configured inference provider.'),
            property('Model', 'String', 'Configured model name.'),
            property('TurnCount', 'Integer', 'Number of successfully committed conversation turns.'),
            property('History', 'JsonValue', 'Portable snapshot of the conversation messages, excluding connection credentials.'),
            routine('Ask', prompt, 'JsonValue', 'Sends a prompt with the conversation context and commits a successful turn.', optionalLimit(prompt)),
            routine('AskJson', json, 'JsonValue', 'Sends a prompt and commits the schema-validated JSON response.', optionalLimit(json)),
            routine('AskWithTools', tools, 'JsonValue', 'Allows the specified MCP tools during a conversation turn.', optionalLimit(tools)),
            routine('Stream', prompt, 'InferenceStream', 'Starts a streaming turn. History advances on successful completion.', optionalLimit(prompt)),
            routine('Reset', [], '', 'Clears committed turns, retaining the system instructions.')
        ];
        case 'inferencestream': return [
            property('IsComplete', 'Boolean', 'Whether streaming completed successfully.'),
            property('IsClosed', 'Boolean', 'Whether the response has been released.'),
            property('Result', 'JsonValue', 'The normalised inference response, available after successful completion.'),
            routine('Read', [], 'String?', 'Reads the next nonempty text delta; Nothing indicates successful completion.'),
            routine('Close', [], '', 'Closes the stream and cancels an unfinished turn.')
        ];
    }
}

function mcpMembers(type) {
    const property = (name, valueType, description) => ({ name, kind: 'property', type: valueType, description });
    const routine = (name, parameters, valueType, description, overloads) =>
        ({ name, kind: 'routine', parameters, type: valueType, description, overloads });
    const metadata = [property('Name', 'String', 'Name advertised by the MCP server.'),
        property('Description', 'String', 'Description supplied by the MCP server.')];
    const argumentsOverload = [['name As String', 'arguments As JsonValue']];
    switch (key(type)) {
        case 'mcpserver': return [
            property('Url', 'String', 'Remote HTTP or HTTPS endpoint.'),
            property('ServerName', 'String', 'Identity supplied by the connected MCP server.'),
            property('IsClosed', 'Boolean', 'Whether this connection was closed.'),
            property('Tools', 'MCPTool[]', 'Discovers the available MCP tools.'),
            property('Prompts', 'MCPPrompt[]', 'Discovers reusable prompts advertised by the server.'),
            property('Skills', 'MCPPrompt[]', 'Alias for the server-advertised reusable prompts.'),
            property('Resources', 'MCPResource[]', 'Discovers resources advertised by the server.'),
            routine('ListTools', [], 'MCPTool[]', 'Discovers tool descriptors; can be scheduled with Async or Wait.'),
            routine('ListPrompts', [], 'MCPPrompt[]', 'Discovers prompt descriptors.'),
            routine('ListSkills', [], 'MCPPrompt[]', 'Discovers reusable prompt descriptors.'),
            routine('ListResources', [], 'MCPResource[]', 'Discovers resource descriptors.'),
            routine('Call', ['name As String'], 'JsonValue', 'Invokes an advertised MCP tool and returns its complete result.', argumentsOverload),
            routine('CallText', ['name As String'], 'String', 'Invokes an advertised MCP tool and returns text or JSON text.', argumentsOverload),
            routine('CallBinary', ['name As String'], 'BinaryData', 'Invokes an MCP tool and returns its first binary media item, or the item at the supplied zero-based index.', [['name As String', 'arguments As JsonValue'], ['name As String', 'index As Integer'], ['name As String', 'arguments As JsonValue', 'index As Integer']]),
            routine('GetPrompt', ['name As String'], 'JsonValue', 'Retrieves an advertised MCP prompt.', argumentsOverload),
            routine('ReadResource', ['uri As String'], 'JsonValue', 'Reads a resource by URI.'),
            routine('ReadResourceBinary', ['uri As String'], 'BinaryData', 'Reads the first binary media item in a resource, or the item at the supplied zero-based index.', [['uri As String', 'index As Integer']]),
            routine('Close', [], '', 'Closes the MCP connection.')
        ];
        case 'binarydata': return [
            property('MimeType', 'String', 'Media type of the binary data.'),
            property('Length', 'Integer', 'Number of bytes.'),
            property('Base64', 'String', 'Base64 representation suitable for a JSON argument.'),
            routine('Save', ['path As String'], '', 'Writes the original bytes to a file.'),
            routine('ToCanvas', [], 'UICanvas', 'Decodes a supported raster image from the original bytes.')
        ];
        case 'mcptool': return [...metadata, property('InputSchema', 'JsonValue', 'JSON schema describing tool arguments.')];
        case 'mcpprompt': return [...metadata, property('Arguments', 'JsonValue', 'Prompt argument descriptors.')];
        case 'mcpresource': return [...metadata, property('Uri', 'String', 'Resource URI.'), property('MimeType', 'String', 'Advertised MIME type.')];
    }
}

function mapMembers(type) {
    const property = (name, type, description) => ({ name, kind: 'property', type, description });
    const routine = (name, parameters, type, description, overloads = []) => ({ name, kind: 'routine', parameters, type, description, overloads });
    const coordinate = ['longitude As Number', 'latitude As Number'];
    const pixel = ['x As Number', 'y As Number'];
    const style = ['fill As String', 'stroke As String', 'strokeWidth As Number', 'pointRadius As Number'];
    const layerName = 'name As String';
    const geoJson = [layerName, 'geoJson As JsonValue'];
    const file = [layerName, 'path As String'];
    const tiles = ['urlTemplate As String', 'attribution As String'];
    const zoom = 'delta As Number';
    switch (key(type)) {
        case 'mapview': return [
            property('Canvas', 'UICanvas', 'Read-only toolkit-neutral drawing surface. Assign it to a Canvas UI element and call the window’s Refresh after rendering.'),
            property('Longitude', 'Double', 'Read-only WGS84 longitude of the current viewport centre.'),
            property('Latitude', 'Double', 'Read-only WGS84 latitude of the current viewport centre.'),
            property('Zoom', 'Double', 'Read-only current zoom level.'),
            property('Projection', 'String', 'Read-only display coordinate reference system.'),
            property('Background', 'String', 'Map canvas background colour.'),
            property('Basemap', 'String', 'Read-only basemap kind: None, OSM or XYZ.'),
            property('Attribution', 'String', 'Read-only basemap credit.'),
            property('LayerCount', 'Integer', 'Read-only number of feature layers.'),
            property('Layers', 'MapLayer[]', 'Read-only snapshot of the ordered feature layer references.'),
            property('Selection', 'JsonValue', 'Read-only selected feature information, or Nothing when there is no selection.'),
            routine('AddGeoJson', geoJson, 'MapLayer', 'Adds a named feature layer from a parsed GeoJSON value. Input coordinates default to WGS84 longitude/latitude.', [[...geoJson, 'sourceCRS As String']]),
            routine('LoadGeoJson', file, 'MapLayer', 'Loads GeoJSON from a file. Supply the optional source coordinate reference system for projected coordinates.', [[...file, 'sourceCRS As String']]),
            routine('Layer', [layerName], 'MapLayer', 'Returns the layer with the given name, or Nothing if absent.'),
            routine('RemoveLayer', [layerName], 'Boolean', 'Removes a named feature layer, returning whether it existed.'),
            routine('MoveLayer', [layerName, 'index As Integer'], '', 'Moves a layer to the given zero-based drawing-order index.'),
            routine('SetProjection', ['projection As String'], '', 'Changes the display projection. Supports EPSG:4326, EPSG:3857, EPSG:27700 and WGS84 UTM zones.'),
            routine('SetBasemap', ['basemap As String'], '', 'Selects an OpenStreetMap or empty basemap. Tiles use Web Mercator.'),
            routine('SetTileBasemap', tiles, '', 'Sets a custom XYZ tile URL or local path template containing {z}, {x} and {y}, with the required credit and optional native HTTP User-Agent.', [[...tiles, 'userAgent As String']]),
            routine('SetBackground', ['colour As String'], '', 'Sets the map background colour.'),
            routine('SetView', [...coordinate, 'zoom As Number'], '', 'Centres the map on a WGS84 longitude and latitude at the given zoom level.'),
            routine('FitLayers', [], '', 'Adjusts the viewport to the visible feature layers.'),
            routine('FitBounds', ['west As Number', 'south As Number', 'east As Number', 'north As Number'], '', 'Fits the map to a WGS84 geographic bounding box.'),
            routine('Pan', ['deltaX As Number', 'deltaY As Number'], '', 'Pans the map by canvas pixel offsets.'),
            routine('ZoomBy', [zoom], '', 'Changes zoom by a relative amount. An optional canvas pixel coordinate anchors the zoom.', [[zoom, ...pixel]]),
            routine('CoordinateToScreen', coordinate, 'Double[]', 'Converts WGS84 longitude and latitude to canvas x and y pixels.'),
            routine('ScreenToCoordinate', pixel, 'Double[]', 'Converts canvas x and y pixels to WGS84 longitude and latitude.'),
            routine('Select', pixel, 'JsonValue', 'Selects the topmost matching visible feature at a canvas pixel coordinate. The optional tolerance is measured in pixels.', [[...pixel, 'tolerance As Number']]),
            routine('ClearSelection', [], '', 'Clears the currently selected feature.'),
            routine('Render', [], '', 'Renders the layers, styling, basemap and selection into the UICanvas.'),
            routine('LeafletHtml', [], 'String', 'Returns a standalone interactive Leaflet HTML map, including the vector data, styles, visibility, viewport and selected feature.'),
            routine('SaveLeaflet', ['path As String'], '', 'Saves the standalone interactive Leaflet HTML map. Public OpenStreetMap tiles require serving the page over HTTP(S).')
        ];
        case 'maplayer': return [
            property('Name', 'String', 'Read-only feature layer name.'),
            property('Visible', 'Boolean', 'Whether the layer is displayed.'),
            property('Opacity', 'Double', 'Overall layer opacity between zero and one.'),
            property('FeatureCount', 'Integer', 'Read-only number of features in the layer.'),
            property('GeoJson', 'JsonValue', 'Read-only GeoJSON feature collection.'),
            property('Fill', 'String', 'Read-only layer-wide fill colour.'),
            property('Stroke', 'String', 'Read-only layer-wide stroke colour.'),
            property('StrokeWidth', 'Double', 'Read-only layer-wide stroke width in pixels.'),
            property('PointRadius', 'Double', 'Read-only layer-wide point radius in pixels.'),
            routine('SetStyle', style, '', 'Changes the layer-wide fill, stroke, stroke width and point radius.'),
            routine('SetFeatureStyle', ['index As Integer', ...style], '', 'Overrides the style of the feature at a zero-based ordinal.'),
            routine('ClearFeatureStyle', ['index As Integer'], '', 'Removes the feature’s individual style override.')
        ];
    }
}

function uiMembers(type) {
    const property = (name, valueType, description) => ({ name, kind: 'property', type: valueType, description });
    const routine = (name, parameters, valueType, description, overloads) =>
        ({ name, kind: 'routine', parameters, type: valueType, description, overloads });
    const find = routine('Find', ['name As String'], 'UIElement', 'Finds a named element in the UI tree.');
    const add = routine('Add', ['element As UIElement'], '', 'Attaches an element to the container.');
    switch (key(type)) {
        case 'uiwindow': return [
            property('Title', 'String', 'Window title.'),
            property('Width', 'Integer', 'Window width.'),
            property('Height', 'Integer', 'Window height.'),
            property('Responsive', 'Boolean', 'Whether the window’s contents resize with it. Applies to every nested container which does not set its own value. Defaults to False.'),
            property('TrackResize', 'Boolean', 'Whether this window reports changes to its client area as Resize events. Defaults to False.'),
            property('Backend', 'String', 'Selected toolkit backend name.'),
            property('IsOpen', 'Boolean', 'Whether the window is open.'),
            property('Root', 'UIElement', 'Root container for the window.'), add, find,
            routine('LoadXml', ['xml As String'], '', 'Loads markup describing an abstract UI tree.'),
            routine('LoadFile', ['path As String'], '', 'Loads a UI description from a file.'),
            routine('Show', [], '', 'Opens the window using the selected UI backend.'),
            routine('Close', [], '', 'Closes the window.'),
            routine('Refresh', [], '', 'Refreshes the window and its bound data.'),
            routine('ShowTooltip', ['event As UIEvent', 'text As String'], '', 'Shows text beside the pointer for the current Hover event on a tracked raster canvas. An empty string hides the tooltip.'),
            routine('ShowDialog', ['kind As String', 'title As String'], 'String', 'Shows a modal Message, Confirm, OpenFile, SaveFile, Password, Secret or MFA dialog. Confirm returns Yes, No or Cancel. Use ShowSecret to distinguish cancellation from empty input.',
                [['kind As String', 'title As String', 'message As String'], ['kind As String', 'title As String', 'message As String', 'mask As String'],
                    ['kind As String', 'title As String', 'message As String', 'mask As String', 'individualCells As Boolean'],
                    ['kind As String', 'title As String', 'message As String', 'mask As String', 'individualCells As Boolean', 'conceal As Boolean']]),
            routine('ShowSecret', ['title As String', 'message As String'], 'String?', 'Prompts for a password, secret or verification code. Nothing means cancelled. Optional mask uses # for a digit, @ for a letter, ? for an alphanumeric, * for any non-control BMP character, and other characters as literals. Individual cells and concealment are optional.',
                [['title As String', 'message As String', 'mask As String'], ['title As String', 'message As String', 'mask As String', 'individualCells As Boolean'],
                    ['title As String', 'message As String', 'mask As String', 'individualCells As Boolean', 'conceal As Boolean']]),
            routine('NextEvent', [], 'UIEvent', 'Waits for a UI event, returning Nothing on timeout. The default is 60 seconds.',
                [['timeout As Duration or Number']])
        ];
        case 'uielement': return [
            property('Kind', 'String', 'Abstract control kind.'),
            property('Name', 'String', 'Element name.'),
            property('Text', 'String', 'Displayed text or editable text value.'),
            property('Enabled', 'Boolean', 'Whether the control can be used.'),
            property('Visible', 'Boolean', 'Whether the element is visible.'),
            property('Checked', 'Boolean', 'Checked state of a CheckBox.'),
            property('Orientation', 'String', 'Layout direction of a panel.'),
            property('Width', 'Integer', 'Requested element width.'),
            property('Height', 'Integer', 'Requested element height.'),
            property('Row', 'Integer', 'Zero-based Grid row.'),
            property('Column', 'Integer', 'Zero-based Grid column.'),
            property('RowSpan', 'Integer', 'Number of Grid rows occupied.'),
            property('ColumnSpan', 'Integer', 'Number of Grid columns occupied.'),
            property('Spacing', 'Integer', 'Space between controls in a Grid or stack layout.'),
            property('Responsive', 'Boolean', 'Whether a Panel, StackPanel or Grid and everything it holds resize with the window. Follows the enclosing container or window until set.'),
            property('Wrap', 'Boolean', 'Whether a horizontal Panel or StackPanel places its children on successive rows when the current row is full. Defaults to False.'),
            property('Items', 'String[]', 'ListBox or ComboBox choices, including choices bound from a List(Of String).'),
            property('Columns', 'String[]', 'DataGrid headings or public member names used by BindRows.'),
            property('Data', 'CsvTable', 'DataGrid rows, including the last committed result of an editable database binding.'),
            property('Canvas', 'UICanvas', 'Drawing surface attached to a Canvas element. Call window.Refresh() after drawing to publish the updated image.'),
            property('TrackInput', 'Boolean', 'Enables pointer movement, hover, additional clicks, drag, drop, scroll and focused key input for a raster Canvas. Defaults to False.'),
            property('Editable', 'Boolean', 'Read-only flag indicating whether a DataGrid has an editable database binding.'),
            property('EditableColumns', 'String[]', 'Read-only array of projected output column names that permit database edits.'),
            property('FormMode', 'String', 'Current record form mode: Empty, Edit or Insert.'),
            property('FormDirty', 'Boolean', 'True when an editable form contains a draft which differs from its captured record.'),
            property('SelectedIndex', 'Integer', 'Zero-based selection in ListBox, ComboBox or DataGrid. -1 means no selection. Supports two-way binding.'),
            property('SelectedText', 'String', 'Read-only label or first cell of the selected row.'),
            property('Children', 'UIElement[]', 'Child elements of the container.'), add, find,
            routine('Remove', ['element As UIElement'], 'Boolean', 'Removes a child element.'),
            routine('Bind', ['target As Class', 'member As String'], '', 'Binds a public member to a UI property. Two-way bindings support TextBox.Text, CheckBox.Checked and collection controls’ SelectedIndex.',
                [['target As Class', 'member As String', 'property As String'],
                    ['target As Class', 'member As String', 'twoWay As Boolean'],
                    ['target As Class', 'member As String', 'property As String', 'twoWay As Boolean']]),
            routine('BindRows', ['target As Class', 'member As String'], '', 'Projects an array or typed List of class, interface or record values into DataGrid.Data using Columns as member names.'),
            routine('BindItems', ['target As Class', 'member As String', 'displayMember As String'], '', 'Projects a public member of each object or record in an array or typed List into ListBox or ComboBox choices.'),
            routine('BindQuery', ['database As Database', 'query As DBQuery'], '', 'Binds a DataGrid, ListBox or ComboBox to a read-only database query with explicit output columns. Refreshes committed results while NextEvent pumps, on Show and on Refresh. Default polling interval is one second; zero disables periodic polling.',
                [['database As Database', 'query As DBQuery', 'interval As Duration or Number']]),
            routine('BindEditableQuery', ['database As Database', 'query As DBQuery', 'schema As DBTable', 'editableColumns As String[]'], '', 'Binds a DataGrid to one physical database table. Explicit projected columns must include the verified primary key, and editableColumns names the editable output labels. Key and identity columns are read-only. The schema supplies types, nullability and length validation. The optional polling interval defaults to one second.',
                [['database As Database', 'query As DBQuery', 'schema As DBTable', 'editableColumns As String[]', 'interval As Duration or Number']]),
            routine('ProposeEdit', ['rowIndex As Integer', 'columnIndex As Integer', 'text As String'], 'UIEvent', 'Creates a CellEdit event for zero-based coordinates in the current editable DataGrid snapshot. The proposed text is held until CommitEdit applies it to the database.'),
            routine('CommitEdit', ['edit As UIEvent'], 'Boolean', 'Validates and applies a CellEdit to its original row. Detects conflicting database changes, returns True if the value changed, and joins a surrounding Transaction or performs an atomic edit itself. A DBValue override can supply typed data, including SQL NULL. Refresh the window after a successful commit to display the stored result.',
                [['edit As UIEvent', 'value As DBValue']]),
            routine('BindDetail', ['master As UIElement', 'masterColumns As String[]', 'detailColumns As String[]'], '', 'Links an existing database query binding to the selected master row using matching projected master output and physical detail column names. An unselected master produces empty detail results.'),
            routine('BindForm', ['master As UIElement', 'fields As Dictionary(Of String,String)'], '', 'Binds named TextBox, CheckBox and Label form controls to output columns on the selected editable DataGrid record. Dirty drafts remain pinned to their original record.'),
            routine('BeginInsert', ['proposal As UIEvent'], '', 'Starts an insert draft from a RowInsert proposal, including any captured master-detail key.'),
            routine('ReloadForm', [], '', 'Discards the form draft and loads the currently selected committed row. Refresh the window first after a successful commit.'),
            routine('CommitForm', [], 'Boolean', 'Validates and saves the form draft atomically, joining a surrounding Transaction if present. Refresh and ReloadForm after a successful commit.'),
            routine('ProposeInsert', [], 'UIEvent', 'Creates a RowInsert proposal from the current editable grid and its selected master, if linked.'),
            routine('ProposeDelete', ['rowIndex As Integer'], 'UIEvent', 'Creates a RowDelete proposal capturing the selected record and its original values.'),
            routine('InsertRecord', ['proposal As UIEvent', 'values As Dictionary(Of String,DBValue)'], 'Boolean', 'Validates and inserts a record using projected output labels and typed DBValues. Captured relationship keys are enforced, and the insert participates in Transaction.'),
            routine('DeleteRecord', ['proposal As UIEvent'], 'Boolean', 'Deletes the original record after verifying its primary key and captured values. The deletion participates in Transaction.'),
            routine('Unbind', ['property As String'], 'Boolean', 'Removes a property binding.')
        ];
        case 'uievent': return [
            property('Kind', 'String', 'Click, Change, CellEdit, RowInsert, RowDelete, Close, PointerMove, RightClick, MiddleClick, DoubleClick, KeyDown, DragStart, DragMove, Drop, DragCancel, Scroll or Hover.'),
            property('Name', 'String', 'Target element name.'),
            property('Target', 'UIElement', 'Target control, or Nothing for a window close.'),
            property('Text', 'String', 'Text associated with the event. For CellEdit, the proposed cell value before validation or persistence.'),
            property('Checked', 'Boolean', 'Checked value associated with the event.'),
            property('SelectedIndex', 'Integer', 'Selected zero-based index associated with a selection event, or -1.'),
            property('RowIndex', 'Integer', 'Zero-based row index in the captured DataGrid snapshot for CellEdit or RowDelete, or -1 otherwise.'),
            property('ColumnIndex', 'Integer', 'Zero-based column index for a CellEdit, or -1 otherwise.'),
            property('ColumnName', 'String', 'Projected output column name for a CellEdit.'),
            property('OldText', 'String', 'Original displayed cell text for a CellEdit.'),
            property('OldValue', 'DBValue', 'Original typed database value for a CellEdit, preserving SQL NULL. Nothing outside a CellEdit.'),
            property('X', 'Integer?', 'Logical x coordinate of a Canvas pointer or click event, or Nothing.'),
            property('Y', 'Integer?', 'Logical y coordinate of a Canvas pointer or click event, or Nothing.'),
            property('CanvasRevision', 'Integer?', 'Revision of the raster displayed during a Canvas pointer or click event, or Nothing.'),
            property('Button', 'String', 'Canvas mouse button. Left, Right, Middle or an empty string.'),
            property('Key', 'String', 'Name of the key in a Canvas KeyDown event, or an empty string.'),
            property('Shift', 'Boolean', 'True when Shift was held during the Canvas input event.'),
            property('Control', 'Boolean', 'True when Ctrl was held during the Canvas input event.'),
            property('Alt', 'Boolean', 'True when Alt was held during the Canvas input event.'),
            property('DeltaX', 'Double', 'Horizontal Canvas scroll in wheel units. Positive values scroll right. Zero for other events.'),
            property('DeltaY', 'Double', 'Vertical Canvas scroll in wheel units. Positive values scroll up. Zero for other events.'),
            property('ClientWidth', 'Integer?', 'New client width for a Resize event. Nothing for other events.'),
            property('ClientHeight', 'Integer?', 'New client height for a Resize event. Nothing for other events.')
        ];
        case 'uicanvas': {
            const shape = ['x As Number', 'y As Number', 'width As Number', 'height As Number', 'color As String'];
            const points = ['xs As Integer[] or Double[]', 'ys As Integer[] or Double[]', 'color As String'];
            const line = ['x1 As Number', 'y1 As Number', 'x2 As Number', 'y2 As Number', 'color As String'];
            const text = ['text As String', 'x As Number', 'y As Number', 'size As Number', 'color As String'];
            const image = ['source As UICanvas', 'x As Number', 'y As Number'];
            const withStroke = parameters => [[...parameters, 'strokeWidth As Number']];
            const filled = parameters => [[...parameters, 'fill As Boolean'], [...parameters, 'fill As Boolean', 'strokeWidth As Number']];
            return [
                property('Width', 'Integer', 'Raster width in pixels.'), property('Height', 'Integer', 'Raster height in pixels.'),
                property('Revision', 'Integer', 'Unique revision of the current canvas presentation.'),
                property('IsWebPage', 'Boolean', 'Whether the canvas has a web page or inline HTML presentation.'),
                property('WebUrl', 'String?', 'Requested web page URL when set, or Nothing.'),
                routine('Clear', ['color As String'], '', 'Fills the entire canvas, ignoring the drawing transform.'),
                routine('DrawLine', line, '', 'Draws a line in the current coordinate system.', withStroke(line)),
                routine('DrawRectangle', shape, '', 'Draws an outlined or filled rectangle.', filled(shape)),
                routine('DrawEllipse', shape, '', 'Draws an outlined or filled ellipse.', filled(shape)),
                routine('DrawPolygon', points, '', 'Draws a closed polygon from matching numeric coordinate arrays.', filled(points)),
                routine('DrawPolyline', points, '', 'Draws an open line from matching numeric coordinate arrays.', withStroke(points)),
                routine('DrawText', text, '', 'Draws text at the given baseline using the requested size and optional font family.', [[...text, 'font As String']]),
                routine('DrawImage', image, '', 'Draws another canvas at its natural or specified size.', [[...image, 'width As Number', 'height As Number']]),
                routine('Load', ['path As String'], '', 'Loads an image, replacing the raster and its dimensions.'),
                routine('LoadWebPage', ['url As String'], '', 'Displays a live web page with the selected UI backend’s web client.'),
                routine('LoadHtml', ['html As String'], '', 'Displays inline HTML with the selected UI backend’s web client.'),
                routine('CloseWebPage', [], '', 'Closes the web presentation and restores the canvas raster.'),
                routine('Save', ['path As String'], '', 'Exports the raster to PNG, JPEG or WebP.'),
                routine('Resize', ['width As Integer', 'height As Integer'], '', 'Resizes the raster, optionally retaining original pixel scale.', [['width As Integer', 'height As Integer', 'resample As Boolean']]),
                routine('Translate', ['x As Number', 'y As Number'], '', 'Translates the coordinates used for subsequent drawing.'),
                routine('Scale', ['x As Number', 'y As Number'], '', 'Scales the coordinates used for subsequent drawing.'),
                routine('Rotate', ['degrees As Number'], '', 'Rotates the drawing coordinate system in degrees.'),
                routine('PushTransform', [], '', 'Saves the current drawing transform.'),
                routine('PopTransform', [], '', 'Restores the most recently saved transform.'),
                routine('ResetTransform', [], '', 'Resets the current drawing coordinate system.'),
                routine('Clone', [], 'UICanvas', 'Creates an independent copy of the drawing surface.'),
                routine('GetPixel', ['x As Integer', 'y As Integer'], 'String', 'Reads a raster pixel in #AARRGGBB format.')
            ];
        }
    }
}

const databaseRowType = 'Dictionary(Of String,DBValue)';
const databaseRowsType = `List(Of ${databaseRowType})`;
const databaseMapping = 'mapping As Dictionary(Of String,String)';
const databaseScalar = 'value As Integer, Integer?, Double, Boolean, String, String?, DateTime, Duration, Enum, Integer[], DBValue or Nothing';

function databaseMembers(type) {
    const property = (name, valueType, description) => ({ name, kind: 'property', type: valueType, description });
    const routine = (name, parameters, valueType, description, overloads) =>
        ({ name, kind: 'routine', parameters, type: valueType, description, overloads });
    const query = 'query As DBQuery';
    const expression = 'expression As DBExpr';
    const otherExpression = 'other As DBExpr';
    const otherValue = 'other As DBValue';
    const table = 'table As String';
    const column = 'column As String';
    const row = `values As ${databaseRowType} or Class or record`;
    const rows = 'values As array or List of row dictionaries, classes or records';
    const sql = 'sql As String';
    const sqlParameters = `parameters As ${databaseRowType}`;
    const projection = { type: 'T', typeParameters: ['T'] };
    const columnNames = 'columns As String[]';
    const schemaColumn = 'column As DBColumn';
    const schemaTable = 'table As DBTable';
    const columnArguments = ['name As String', 'type As String'];
    const optionalNullable = [...columnArguments, 'nullable As Boolean'];
    const optionalLength = [...optionalNullable, 'length As Integer'];
    const schemaOperations = valueType => {
        const action = valueType ? 'Adds the operation to a new migration.' : 'Applies the operation outside a Transaction.';
        return [
            routine('CreateTable', [schemaTable], valueType, `Creates a table with its defined constraints. ${action}`),
            routine('AddColumn', [table, schemaColumn], valueType, `Adds a column to a table. ${action}`),
            routine('CreateIndex', [table, 'name As String', columnNames], valueType, `Creates an index with optional uniqueness. ${action}`,
                [[table, 'name As String', columnNames, 'unique As Boolean'], [table, 'name As String', column],
                    [table, 'name As String', column, 'unique As Boolean']]),
            routine('DropTable', [table], valueType, `Drops a table. ${action}`),
            routine('DropColumn', [table, column], valueType, `Drops a column from a table. ${action}`),
            routine('RenameTable', [table, 'newName As String'], valueType, `Renames a table. ${action}`),
            routine('RenameColumn', [table, column, 'newName As String'], valueType, `Renames a column. ${action}`)
        ];
    };

    switch (key(type)) {
        case 'database': return [
            property('Driver', 'String', 'Name of the database driver selected when the connection was created.'),
            property('IsOpen', 'Boolean', 'Whether the database connection is currently open.'),
            property('SupportsTransactions', 'Boolean', 'Whether the connected driver supports transactions.'),
            property('SupportsSavepoints', 'Boolean', 'Whether the connected driver supports nested transaction savepoints.'),
            property('SupportsReturning', 'Boolean', 'Whether the connected driver can return values from an insert.'),
            property('SupportsTransactionalDdl', 'Boolean', 'Whether the connected driver supports transactional schema changes for migrations.'),
            property('SupportsJoinedQueries', 'Boolean', 'Whether the connected driver supports aliases, joined queries and named projections.'),
            property('SupportsAdvancedQueries', 'Boolean', 'Whether the connected driver supports structured expressions, groups, aggregates and subqueries.'),
            property('SupportsAnalyticQueries', 'Boolean', 'Whether the connected driver supports common table expressions, window functions and set operations.'),
            property('SupportsFormulaEvaluation', 'Boolean', 'Whether the connected database supports spreadsheet formula evaluation and recalculation.'),
            routine('Open', [], '', 'Opens the database connection. The Spreadsheet driver creates a missing XLSX or ODS workbook with an initial worksheet. Call outside a Transaction.'),
            routine('Close', [], '', 'Closes the database connection. Call outside a Transaction.'),
            routine('Recalculate', [], '', 'Recalculates supported workbook formulas and their dependent values. Changes participate in a surrounding Transaction or are persisted in an atomic workbook commit.'),
            routine('CreateWorksheet', ['name As String'], '', 'Creates a worksheet, optionally with column headers. Requires the Spreadsheet driver; participates in Transaction.', [['name As String', 'headers As String[]']]),
            routine('FormatRange', ['sheet As String', 'range As String', 'formatting As Dictionary(Of String,String)'], '', 'Applies font, fill, alignment, wrapping or number-format options to an A1 cell or rectangular range. Requires the Spreadsheet driver; participates in Transaction.'),
            routine('SetSharedFormula', ['sheet As String', 'range As String', 'formula As String'], '', 'Fills a range with a formula translated from its top-left cell, preserving absolute references. Requires the Spreadsheet driver; participates in Transaction.'),
            routine('SetArrayFormula', ['sheet As String', 'range As String', 'formula As String'], '', 'Assigns an array formula to a fixed rectangular output region. Individual output cells cannot be edited. Requires the Spreadsheet driver; participates in Transaction.'),
            routine('ClearArrayFormula', ['sheet As String', 'range As String'], '', 'Removes an entire array formula, retaining its calculated values as literals. Requires the Spreadsheet driver; participates in Transaction.'),
            { ...routine('Select', [query], databaseRowsType,
                'Returns detached row dictionaries. Use Select(Of T) to project rows into a typed array or List, with an optional column-to-member mapping.'),
                explicitProjection: { ...projection, overloads: [[query, databaseMapping]] } },
            { ...routine('SelectOne', [query], 'T', 'Returns a single row projected to the explicit type T.', [[query, databaseMapping]]), ...projection },
            routine('Count', [query], 'Integer', 'Returns the number of matching rows.'),
            routine('Exists', [query], 'Boolean', 'Tests whether the query returns a row.'),
            routine('Insert', [table, row], 'Integer', 'Inserts a row and returns the affected row count.', [[table, row, databaseMapping]]),
            routine('InsertMany', [table, rows], 'Integer', 'Inserts an array or List of rows and returns the affected row count.', [[table, rows, databaseMapping]]),
            { ...routine('InsertReturning', [table, row, 'columns As String[]'], 'T',
                'Inserts a row and projects the requested returning columns into the explicit type T. Requires driver support.',
                [[table, row, 'columns As String[]', databaseMapping]]), ...projection },
            routine('Update', [query, row], 'Integer', 'Updates matching rows and returns the affected row count. Supply a predicate or AllRows().',
                [[query, row, databaseMapping]]),
            routine('Delete', [query], 'Integer', 'Deletes matching rows and returns the affected row count. Supply a predicate or AllRows().'),
            { ...routine('QuerySql', [sql], databaseRowsType,
                'Runs provider-specific SQL and returns detached row dictionaries. Use QuerySql(Of T) for a typed array or List. Values are bound through the optional parameter dictionary. Call outside a Transaction.',
                [[sql, sqlParameters]]), explicitProjection: projection },
            routine('ExecuteSql', [sql], 'Integer', 'Executes provider-specific SQL using optional bound parameters. Call outside a Transaction.', [[sql, sqlParameters]]),
            routine('Tables', [], 'String[]', 'Lists tables in the connected database. Call outside a Transaction.'),
            routine('Columns', [table], 'String[]', 'Lists column names for a table. Call outside a Transaction.'),
            routine('TableExists', [table], 'Boolean', 'Checks whether a table exists in the connected database. Call outside a Transaction.'),
            routine('SchemaVersion', [], 'Integer', 'Returns the latest applied migration version, or zero for an unmigrated database. Call outside a Transaction.'),
            routine('Migrate', ['migration As DBMigration'], 'Boolean', 'Applies a versioned schema migration. Returns False for an already applied matching migration. Call outside a Transaction.'),
            ...schemaOperations('')
        ];
        case 'dbquery': return [
            property('Table', 'String', 'Name of the selected table.'),
            routine('Alias', ['alias As String'], 'DBQuery', 'Returns a new query with an alias for its base table.'),
            routine('InnerJoin', [table, 'alias As String', 'leftColumn As String', 'rightColumn As String'], 'DBQuery',
                'Returns a new query with an inner equality join. Use qualified column names such as s.id and p.station_id.'),
            routine('LeftJoin', [table, 'alias As String', 'leftColumn As String', 'rightColumn As String'], 'DBQuery',
                'Returns a new query with a left equality join. Unmatched columns on the right have database NULL values.'),
            routine('Where', [column, 'operation As String', 'value As DBValue'], 'DBQuery', 'Returns a new query with an additional comparison or DBExpr predicate combined using AND.', [[expression]]),
            routine('WhereNull', [column], 'DBQuery', 'Returns a new query with a database NULL predicate.'),
            routine('OrderBy', [column], 'DBQuery', 'Returns a new query with an additional column or expression in the ordering.',
                [[column, 'descending As Boolean'], [expression], [expression, 'descending As Boolean']]),
            routine('Project', ['columns As String[]'], 'DBQuery', 'Returns a new query selecting the specified columns.'),
            routine('ProjectAs', [column, 'alias As String'], 'DBQuery', 'Appends a projected column or expression with a result alias. Use explicit projections for joined and grouped selections.', [[expression, 'alias As String']]),
            routine('GroupBy', [column], 'DBQuery', 'Appends grouping columns to the query.', [['columns As String[]']]),
            routine('Having', [expression], 'DBQuery', 'Adds a predicate evaluated against grouped or aggregated results.'),
            routine('Aggregate', ['function As String', column, 'alias As String'], 'DBQuery', 'Appends a named COUNT, SUM, AVG, MIN or MAX aggregate. The column can be * for COUNT.',
                [['function As String', column, 'alias As String', 'distinct As Boolean']]),
            routine('With', ['name As String', query], 'DBQuery', 'Adds a nonrecursive common table expression with explicit projected columns. Subsequent CTEs and the main query may reference its name.'),
            routine('Union', [query], 'DBQuery', 'Combines queries and removes duplicate result rows. Both queries must project the same number of columns.'),
            routine('UnionAll', [query], 'DBQuery', 'Combines queries, preserving duplicate result rows.'),
            routine('Intersect', [query], 'DBQuery', 'Returns distinct rows present in both queries.'),
            routine('Except', [query], 'DBQuery', 'Returns distinct rows present in the first query and absent from the other query.'),
            routine('Window', ['function As String', column, 'alias As String', 'window As DBWindow'], 'DBQuery',
                'Appends a named window expression. Use * for ROW_NUMBER, RANK or DENSE_RANK. LAG and LEAD accept an optional offset and default DBValue.',
                [['function As String', column, 'alias As String', 'window As DBWindow', 'offset As Integer'],
                    ['function As String', column, 'alias As String', 'window As DBWindow', 'offset As Integer', 'defaultValue As DBValue']]),
            routine('Limit', ['count As Integer'], 'DBQuery', 'Returns a new query with a row limit and optional offset.', [['count As Integer', 'offset As Integer']]),
            routine('AllRows', [], 'DBQuery', 'Permits an update or delete of all rows when the query has no predicates.')
        ];
        case 'dbvalue': return [
            property('Kind', 'String', 'Database value kind: Null, Integer, Double, String, Boolean, DateTime, Duration or Blob.'),
            property('IsNull', 'Boolean', 'True when the value represents database NULL.'),
            ...[['ToInt', 'Integer'], ['ToDbl', 'Double'], ['ToStr', 'String'], ['ToBool', 'Boolean'],
                ['ToDateTime', 'DateTime'], ['ToDuration', 'Duration'], ['ToBytes', 'Integer[]']].map(([name, result]) =>
                routine(name, [], result, `Converts the database value to ${result}. Raises an error for NULL or an incompatible value.`))
        ];
        case 'dbexpr': return [
            property('Kind', 'String', 'Expression category, such as Column, Literal, Comparison, Aggregate or Subquery.'),
            routine('Compare', ['operation As String', otherExpression], 'DBExpr', 'Returns a comparison predicate. Equality or inequality against a DBValue containing Nothing becomes a database NULL test.',
                [['operation As String', otherValue]]),
            routine('And', [otherExpression], 'DBExpr', 'Combines two predicates using SQL AND.'),
            routine('Or', [otherExpression], 'DBExpr', 'Combines two predicates using SQL OR.'),
            routine('Not', [], 'DBExpr', 'Negates a SQL predicate.'),
            routine('IsNull', [], 'DBExpr', 'Tests whether a database expression is NULL.'),
            routine('IsNotNull', [], 'DBExpr', 'Tests whether a database expression is not NULL.'),
            routine('In', ['values As DBValue[]'], 'DBExpr', 'Tests membership in a parameterised value list or a single-column subquery.', [[query]]),
            routine('NotIn', ['values As DBValue[]'], 'DBExpr', 'Tests non-membership using SQL NOT IN and database NULL semantics.', [[query]]),
            routine('Between', ['lower As DBExpr', 'upper As DBExpr'], 'DBExpr', 'Tests inclusive bounds using database expressions or values.',
                [['lower As DBValue', 'upper As DBValue'], ['lower As DBValue', 'upper As DBExpr'], ['lower As DBExpr', 'upper As DBValue']]),
            routine('Aggregate', ['function As String'], 'DBExpr', 'Creates a COUNT, SUM, AVG, MIN or MAX aggregate with optional DISTINCT.', [['function As String', 'distinct As Boolean']]),
            routine('Exists', [], 'DBExpr', 'Creates an EXISTS predicate from a query expression.'),
            routine('Outer', [], 'DBExpr', 'Marks a qualified column as a reference to the nearest parent query in a correlated subquery.'),
            routine('Over', ['window As DBWindow'], 'DBExpr', 'Applies a window to a non-distinct aggregate expression.'),
            routine('Window', ['function As String', 'window As DBWindow'], 'DBExpr', 'Creates an analytic function expression, including ranking, LAG, LEAD, FIRST_VALUE, LAST_VALUE and window aggregates.',
                [['function As String', 'window As DBWindow', 'offset As Integer'],
                    ['function As String', 'window As DBWindow', 'offset As Integer', 'defaultValue As DBValue']])
        ];
        case 'dbwindow': return [
            property('PartitionColumns', 'String[]', 'Columns defining independent window partitions.'),
            property('OrderCount', 'Integer', 'Number of ordering columns.'),
            property('HasFrame', 'Boolean', 'Whether explicit row-frame bounds have been set.'),
            property('FrameStart', 'Integer?', 'Starting row bound; Nothing means unbounded preceding.'),
            property('FrameEnd', 'Integer?', 'Ending row bound; Nothing means unbounded following.'),
            routine('PartitionBy', [column], 'DBWindow', 'Appends partition columns.', [['columns As String[]']]),
            routine('OrderBy', [column], 'DBWindow', 'Appends an ordered window column.', [[column, 'descending As Boolean']]),
            routine('RowsBetween', ['start As Integer?', 'end As Integer?'], 'DBWindow', 'Sets inclusive row-frame bounds. Negative offsets precede the current row, zero is current row, positive offsets follow it and Nothing is unbounded.')
        ];
        case 'dbcolumn': return [
            property('Name', 'String', 'Column identifier.'),
            property('Type', 'String', 'Portable database column type.'),
            property('Nullable', 'Boolean', 'Whether the column accepts database NULL.'),
            property('Length', 'Integer?', 'Optional declared text length.'),
            property('HasDefault', 'Boolean', 'Whether a default value is defined.'),
            property('IsIdentity', 'Boolean', 'Whether values are generated by the database identity mechanism.'),
            routine('WithDefault', ['value As DBValue'], 'DBColumn', 'Returns a column definition with the specified default value.'),
            routine('Identity', [], 'DBColumn', 'Returns an integer identity column definition.')
        ];
        case 'dbtable': return [
            property('Name', 'String', 'Name of the planned table.'),
            property('Columns', 'DBColumn[]', 'Detached array of column definitions.'),
            routine('Column', [schemaColumn], 'DBTable', 'Returns a table definition with an additional column.',
                [columnArguments, optionalNullable, optionalLength]),
            routine('PrimaryKey', [column], 'DBTable', 'Returns a table definition with a primary key.', [[columnNames]]),
            routine('Unique', [column], 'DBTable', 'Returns a table definition with a unique constraint.', [[columnNames]]),
            routine('ForeignKey', [column, 'referencesTable As String', 'referencesColumn As String'], 'DBTable',
                'Returns a table definition with a foreign key. The optional onDelete action is NoAction, Cascade or SetNull.',
                [[column, 'referencesTable As String', 'referencesColumn As String', 'onDelete As String'],
                    [columnNames, 'referencesTable As String', 'referencesColumns As String[]'],
                    [columnNames, 'referencesTable As String', 'referencesColumns As String[]', 'onDelete As String']])
        ];
        case 'dbmigration': return [
            property('Version', 'Integer', 'Ordered migration version.'),
            property('Name', 'String', 'Migration description.'),
            property('StepCount', 'Integer', 'Number of operations in the migration.'),
            ...schemaOperations('DBMigration')
        ];
    }
}

function memberList(receiver, current) {
    if (!receiver) return [];
    if (receiver.module) return receiver.module.declarations.map(symbol => ({ ...symbol, declarationDocument: receiver.module }));
    if (receiver.enum) return receiver.type.symbol.members.map(symbol => ({ ...symbol, declarationDocument: receiver.type.doc }));
    const members = receiver.array ? [
        { name: 'Length', kind: 'property', type: 'Integer', description: 'Read-only length of the allocated array.' },
        { name: 'Len', kind: 'property', type: 'Integer?', description: 'Number of elements, including zero for an allocated empty array or Nothing for an absent array.' }
    ] : collectionMembers(receiver.valueType?.name || '') || inferenceMembers(receiver.valueType?.name || '') || mcpMembers(receiver.valueType?.name || '') ||
        uiMembers(receiver.valueType?.name || '') || mapMembers(receiver.valueType?.name || '') || databaseMembers(receiver.valueType?.name || '') || (
        sameName(receiver.valueType?.name || '', 'Exception') ? [
            { name: 'Message', kind: 'property', type: 'String', description: 'Read-only exception message.' },
            { name: 'Source', kind: 'property', type: 'String', description: 'Read-only source file of the original exception.' },
            { name: 'Line', kind: 'property', type: 'Integer', description: 'Read-only line of the original exception (one-based).' },
            { name: 'Column', kind: 'property', type: 'Integer', description: 'Read-only column of the original exception (one-based).' }
        ] : sameName(receiver.valueType?.name || '', 'ProgramResult') ? programResultMembers() :
            sameName(receiver.valueType?.name || '', 'RegexMatchResult') ? regexMatchMembers() :
            sameName(receiver.valueType?.name || '', 'HttpResponse') ? httpResponseMembers() :
            receiver.type?.symbol.kind === 'enum' ? [] : getMembers(receiver.type, current));
    for (const constraint of receiver.constraints || []) {
        for (const member of getMembers(constraint, current)) {
            if (!members.some(item => sameName(item.name, member.name))) members.push(member);
        }
    }
    const blocked = new Set([...members.map(member => member.name), ...actualMemberNames(receiver.type, current),
        ...(receiver.constraints || []).flatMap(type => actualMemberNames(type, current))].map(key));
    return [...members, ...receiverRoutines(receiver, current, blocked)];
}

function chainParts(expression) {
    return [...expressionCode(expression).matchAll(new RegExp(firstPart, 'gu'))].map(match => match[0]);
}

function partName(part) {
    return re(String.raw`^${identifier}`).exec(part.trim())?.[0];
}

function applyIndex(symbol, part, doc, current, visited) {
    if (!symbol) return { symbol, doc };
    const name = partName(part);
    if (!name) return { symbol, doc };
    const endings = part.slice(name.length).matchAll(new RegExp(String.raw`(?:${callSuffix}|${indexSuffix})`, 'gu'));
    for (const ending of endings) {
        if (!ending[0].startsWith('[')) continue;
        const type = typeOf(symbol, doc, current, visited);
        const collection = genericType(type.name);
        const element = type.name.endsWith('[]') ? type.name.slice(0, -2) :
            sameName(collection.definition, 'List') ? collection.args[0] :
                sameName(collection.definition, 'Dictionary') ? collection.args[1] : undefined;
        if (!element) return { symbol: undefined, doc: type.doc };
        symbol = { name: part, kind: 'variable', type: element };
        doc = type.doc;
    }
    return { symbol, doc };
}

function specializePart(symbol, part, current, visited) {
    if (!symbol) return symbol;
    const name = partName(part);
    if (!name) return symbol;
    const suffixes = [...part.slice(name.length).matchAll(new RegExp(String.raw`(?:${callSuffix}|${indexSuffix})`, 'gu'))];
    const generic = suffixes[0]?.[0];
    if (generic && /^\(\s*Of\s+/i.test(generic)) {
        const args = typeParameters(generic);
        if (symbol.kind === 'type' && ['list', 'dictionary'].includes(key(symbol.name)))
            return { ...symbol, name: formatGeneric(symbol.name, args), constructedType: formatGeneric(symbol.name, args) };
        if (symbol.explicitProjection)
            symbol = { ...symbol, ...symbol.explicitProjection, explicitProjection: undefined };
        if (symbol.typeParameters?.length !== args.length) return symbol;
        const bindings = new Map(symbol.typeParameters.map((parameter, index) => [key(parameter), { name: args[index], doc: current.doc }]));
        return applyTypeArguments(symbol, bindings, current);
    }
    if (generic?.startsWith('(')) {
        const args = parseParameters(generic.slice(1, -1));
        // An overload may return a different type. Its arguments identify it.
        const forms = symbol.overloadTypes ? routineSignatures(symbol).filter(form => form.parameters.length === args.length) : [];
        const chosen = forms.length > 1 ? selectSignature(forms, { arguments: args, activeParameter: args.length - 1 }, current, visited) : 0;
        return inferRoutine(forms[chosen] || symbol, args, current, visited);
    }
    return symbol;
}

function resolveChain(parts, current, visited = new Set(), constructFirst = false) {
    if (!parts.length) return undefined;
    const first = partName(parts[0]);
    let symbol;
    let doc = current.doc;
    if (constructFirst && first) {
        const constructed = typeOfExpression(`New ${parts[0]}`, current, visited);
        symbol = { name: first, kind: 'variable', type: constructed.name };
        doc = constructed.doc;
    } else if (!first) {
        const type = parts[0].startsWith('"') ? 'String' : /[Dd]$/.test(parts[0]) ? 'Decimal' : /[.eE]/.test(parts[0]) ? 'Double' : 'Integer';
        symbol = { name: parts[0], kind: 'variable', type };
    } else if (['true', 'false'].includes(key(first))) symbol = { name: first, kind: 'variable', type: 'Boolean' };
    else if (current.owner && sameName(first, 'Me')) symbol = { name: 'Me', kind: 'variable', type: current.owner.name };
    else if (current.owner && sameName(first, 'MyBase')) symbol = { name: 'MyBase', kind: 'variable', type: current.owner.bases[0] || '' };
    else symbol = globalSymbols(current).find(item => sameName(item.name, first));
    if (!constructFirst) symbol = specializePart(symbol, parts[0], current, visited);
    doc = symbol?.declarationDocument || doc;
    ({ symbol, doc } = applyIndex(symbol, parts[0], doc, current, visited));
    if (!symbol) return undefined;
    return resolveMembers(symbol, doc, parts.slice(1), current, visited);
}

function resolveMembers(symbol, doc, parts, current, visited) {
    for (const part of parts) {
        const receiver = asReceiver(symbol, doc, current, visited);
        const name = partName(part);
        if (!name) return undefined;
        symbol = memberList(receiver, current).find(item => sameName(item.name, name));
        if (!symbol && sameName(receiver?.valueType?.name || '', 'MCPServer')) {
            symbol = { name, kind: 'routine', type: 'String', parameters: ['tool arguments'],
                description: 'Dynamic MCP tool call. Arguments are mapped using the advertised input schema when invoked. Use Call for the complete JSON result.' };
        }
        if (!symbol) return undefined;
        doc = symbol.declarationDocument || doc;
        symbol = specializePart(symbol, part, current, visited);
        doc = symbol?.declarationDocument || doc;
        ({ symbol, doc } = applyIndex(symbol, part, doc, current, visited));
        if (!symbol) return undefined;
    }
    return { symbol, doc };
}

function expressionAt(line, column) {
    for (const { start, end } of textRanges(line).ranges.flatMap(range => range.expressions)) {
        if (column >= start && column <= end) return expressionAt(line.slice(start, end), column - start);
    }
    const code = expressionCode(line);
    for (const match of codeLine(line).matchAll(/(?<![\p{L}\p{N}_])(?:Integer|Decimal|String)\s*\?/giu)) {
        if (column >= match.index && column <= match.index + match[0].length) return cleanType(match[0]);
    }
    for (const match of code.matchAll(new RegExp(memberChain, 'gu'))) {
        if (column < match.index || column > match.index + match[0].length) continue;
        for (const part of match[0].matchAll(new RegExp(firstPart, 'gu'))) {
            const name = partName(part[0]);
            if (!name) continue;
            const start = match.index + part.index;
            if (column >= start && column <= start + name.length) {
                const calls = re(String.raw`^(?:\s*${callSuffix})*`).exec(part[0].slice(name.length))[0];
                return match[0].slice(0, part.index + name.length + calls.length);
            }
            const endings = part[0].slice(name.length).matchAll(new RegExp(String.raw`(?:${callSuffix}|${indexSuffix})`, 'gu'));
            for (const ending of endings) {
                const offset = start + name.length + ending.index + 1;
                if (column >= offset && column <= offset + ending[0].length - 2) {
                    return expressionAt(ending[0].slice(1, -1), column - offset);
                }
            }
        }
    }
}

function asyncCallContext(call, current) {
    if (call && /(?:^|\.)\s*Watch$/i.test(call.name)) {
        // A program can declare its own Watch, which does not take a handler.
        const symbol = resolveChain(chainParts(call.name), current)?.symbol;
        return symbol?.category && symbol.parameters.indexOf('Handler') === call.activeParameter
            ? { stage: 'handler', resultType: 'String' } : undefined;
    }
    if (!call || !['async', 'wait'].includes(key(call.name)) || call.activeParameter > 1) return undefined;
    const sender = call.arguments[0] || '';
    let depth = 0;
    let asClause;
    for (let i = 0; i < sender.length; i++) {
        if ('(['.includes(sender[i])) depth++;
        else if (')]'.includes(sender[i])) depth--;
        else if (depth === 0 && /\s/.test(sender[i])) {
            const match = /^\s+As(?:\s|$)/i.exec(sender.slice(i));
            if (match) {
                asClause = { end: i + match[0].length };
                break;
            }
        }
    }
    return {
        stage: call.activeParameter === 1 ? 'handler' : asClause ? 'type' : 'sender',
        resultType: asClause ? cleanType(sender.slice(asClause.end)) : ''
    };
}

function asyncRoutineCandidate(symbol, async, current) {
    if (symbol.kind !== 'routine' || sameName(symbol.name, 'New')) return false;
    if (async.stage === 'sender') return true;
    if (symbol.typeParameters?.length || builtins.includes(symbol)) return false;
    if (async.stage !== 'handler' || symbol.parameters.length !== 1) return false;
    if (!async.resultType) return true;
    return typeMatches({ name: async.resultType, doc: current.doc }, parameterType(symbol.parameters[0]),
        current, false, symbol.declarationDocument || current.doc);
}

function completionSymbols(doc, all, line, before, installedModules = []) {
    if (/^\s*Import\s+[\p{L}\p{N}_]*$/iu.test(before))
        return [...bundledModuleNames.map(name => ({ name, kind: 'module', description: `Bundled optional GeoBasic module ${name}.` })),
            ...installedModules.filter(name => !bundledModuleNames.some(bundled => sameName(bundled, name)))
                .map(name => ({ name, kind: 'module', description: `Installed GeoBasic module ${name}.` }))];
    const current = context(doc, all, line);
    const call = callAt(before);
    const async = asyncCallContext(call, current);
    const typeArguments = /^Of(?:\s|$)/i.test(call?.arguments[0] || '');
    const typeSymbol = symbol => ['class', 'interface', 'type', 'enum'].includes(symbol.kind);
    const match = re(String.raw`(${memberChain})\s*\.\s*(${identifier})?$`).exec(expressionCode(before));
    if (match) {
        const constructed = /\bNew\s*$/i.test(before.slice(0, match.index));
        const result = resolveChain(chainParts(match[1]), current, new Set(), constructed);
        const receiver = asReceiver(result?.symbol, result?.doc, current);
        if (async?.stage === 'sender')
            return memberList(receiver, current).filter(symbol => asyncRoutineCandidate(symbol, async, current));
        if (async?.stage === 'handler')
            return (receiver?.module ? memberList(receiver, current) : getMembers(receiver?.type, current))
                .filter(symbol => asyncRoutineCandidate(symbol, async, current));
        if (async?.stage === 'type' || typeArguments)
            return memberList(receiver, current).filter(typeSymbol);
        return memberList(receiver, current);
    }
    const symbols = async || typeArguments ? globalSymbols(current).filter(symbol => {
        if (symbol.kind === 'module') return true;
        if (async?.stage === 'type' || typeArguments) return typeSymbol(symbol);
        if (current.doc.declarations.includes(symbol)) return asyncRoutineCandidate(symbol, async, current);
        if (async.stage === 'sender') return symbol.kind === 'variable' || asyncRoutineCandidate(symbol, async, current) ||
            current.owner && (sameName(symbol.name, 'Me') || sameName(symbol.name, 'MyBase'));
        if (async.stage === 'handler' && symbol.kind === 'variable') {
            const type = typeOf(symbol, current.doc, current);
            return !!declaredType(type.name, type.doc, current.all);
        }
        return async.stage === 'handler' && current.owner && sameName(symbol.name, 'Me');
    }) : globalSymbols(current);
    const names = new Set();
    return symbols.filter(symbol => {
        if (names.has(key(symbol.name))) return false;
        names.add(key(symbol.name));
        return true;
    });
}

function hoverSymbol(doc, all, line, expression) {
    if (/^(?:Integer|Decimal|String)\s*\?$/i.test(expression))
        return library.find(symbol => sameName(symbol.name, cleanType(expression)));
    const current = context(doc, all, line);
    const result = resolveChain(chainParts(expression), current);
    if (!result) return;
    if (['variable', 'constant'].includes(result.symbol.kind) && !result.symbol.type) {
        return { ...result.symbol, type: typeOf(result.symbol, result.doc, current).name };
    }
    return result.symbol;
}

function callAt(source) {
    const code = source.split(/\r?\n/).map(expressionCode).join('\n');
    const stack = [];
    for (let i = 0; i < code.length; i++) {
        if (code[i] === '(') {
            const callee = re(String.raw`(${memberChain})\s*$`).exec(code.slice(0, i));
            stack.push({ bracket: '(', name: callee?.[1], start: i + 1, activeParameter: 0, constructor: !!callee && /\bNew\s*$/i.test(code.slice(0, callee.index)) });
        } else if (code[i] === '[') stack.push({ bracket: '[' });
        else if (code[i] === ')' || code[i] === ']') stack.pop();
        else if (code[i] === ',' && stack.at(-1)?.bracket === '(') stack.at(-1).activeParameter++;
    }
    const frame = stack.findLast(frame => frame.name);
    return frame && { ...frame, arguments: parseParameters(code.slice(frame.start)) };
}

function routineSignatures(symbol) {
    if (!symbol.overloads?.length) return [symbol];
    return [symbol.parameters, ...symbol.overloads].map((parameters, index) =>
        ({ ...symbol, overloads: undefined, parameters, type: symbol.overloadTypes?.[index - 1] ?? symbol.type }));
}

function selectSignature(symbols, call, current, visited) {
    const argumentTypes = call.arguments.map(argument => typeOfExpression(argument, current, visited));
    const needed = call.activeParameter + 1;
    const score = symbol => {
        const count = symbol.parameters.length;
        const missing = Math.max(0, needed - count);
        let mismatches = 0;
        for (let index = 0; index < Math.min(count, argumentTypes.length); index++) {
            const actual = argumentTypes[index];
            const expected = parameterType(symbol.parameters[index]);
            if (sameName(call.arguments[index], 'Nothing')) {
                const kind = knownArgumentKind({ name: expected, doc: current.doc }, current);
                if (!['class', 'interface', 'reference', 'nullable'].includes(kind)) mismatches++;
            } else if (actual.name && !typeMatches(actual, expected, current, expected === 'Number' && !!symbol.category))
                mismatches++;
        }
        // Prefer a signature that accepts the current argument and fits known types.
        // When the next argument is still unwritten, select the shortest usable form.
        return [missing, mismatches, count];
    };
    const scores = symbols.map(score);
    const preferred = (a, b) => {
        for (let index = 0; index < a.length; index++) {
            if (a[index] !== b[index]) return a[index] < b[index];
        }
        return false;
    };
    return scores.reduce((best, score, index) => preferred(score, scores[best]) ? index : best, 0);
}

function signatureAt(doc, all, line, source) {
    const call = callAt(source);
    if (!call) return;
    if (sameName(call.name, 'Async')) return {
        symbol: { name: 'Async', kind: 'routine', type: '', parameters: ['Sender(arguments) As Type', 'Handler'],
            description: keywords.Async },
        activeParameter: call.activeParameter
    };
    if (sameName(call.name, 'Wait')) return {
        symbol: { name: 'Wait', kind: 'routine', type: '',
            parameters: ['Sender(arguments) As Type', 'Handler', 'timeout As Duration or Number (optional)'],
            description: keywords.Wait },
        activeParameter: call.activeParameter
    };
    const current = context(doc, all, line);
    const result = resolveChain(chainParts(call.name), current);
    let symbol = inferRoutine(result?.symbol, call.arguments, current);
    if ((call.constructor && sameName(symbol?.name || '', 'API')) ||
        (sameName(call.name, 'MyBase.New') && sameName(current.owner?.bases?.[0] || '', 'API'))) {
        symbol = { name: call.constructor ? 'New API' : 'MyBase.New', kind: 'routine', type: call.constructor ? 'API' : '', parameters: [],
            overloads: [['endpoint As String']], description: types.API };
    } else if (call.constructor && symbol?.constructedType && ['list', 'dictionary'].includes(key(genericType(symbol.constructedType).definition))) {
        symbol = { name: 'New ' + symbol.constructedType, kind: 'routine', type: symbol.constructedType, parameters: [] };
    } else if (call.constructor && symbol?.kind === 'type' && sameName(symbol.name, 'Exception')) {
        symbol = { name: 'New Exception', kind: 'routine', type: 'Exception', parameters: ['message As String'],
            description: 'Creates an exception value that can be raised using Throw.' };
    } else if (call.constructor && symbol?.kind === 'type' && sameName(symbol.name, 'MCPServer')) {
        symbol = { name: 'New MCPServer', kind: 'routine', type: 'MCPServer', parameters: ['url As String'],
            overloads: [['url As String', 'headers As Dictionary(Of String,String)']], description: types.MCPServer };
    } else if (call.constructor && symbol?.kind === 'type' && sameName(symbol.name, 'BinaryData')) {
        symbol = { name: 'New BinaryData', kind: 'routine', type: 'BinaryData', parameters: ['base64 As String', 'mimeType As String'], description: types.BinaryData };
    } else if (call.constructor && symbol?.kind === 'type' && sameName(symbol.name, 'UIWindow')) {
        symbol = { name: 'New UIWindow', kind: 'routine', type: 'UIWindow', parameters: ['title As String'],
            overloads: [['title As String', 'backend As String']], description: types.UIWindow };
    } else if (call.constructor && symbol?.kind === 'type' && sameName(symbol.name, 'UIElement')) {
        symbol = { name: 'New UIElement', kind: 'routine', type: 'UIElement', parameters: ['kind As String'],
            overloads: [['kind As String', 'name As String']], description: types.UIElement };
    } else if (call.constructor && symbol?.kind === 'type' && sameName(symbol.name, 'UICanvas')) {
        symbol = { name: 'New UICanvas', kind: 'routine', type: 'UICanvas', parameters: ['width As Integer', 'height As Integer'], description: types.UICanvas };
    } else if (call.constructor && symbol?.kind === 'type' && ['database', 'dbquery', 'dbvalue', 'dbexpr', 'dbwindow', 'dbcolumn', 'dbtable', 'dbmigration'].includes(key(symbol.name))) {
        const constructors = {
            database: ['driver As String', 'source As String'],
            dbquery: ['table As String'],
            dbvalue: [databaseScalar],
            dbexpr: ['column As String'],
            dbwindow: [],
            dbcolumn: ['name As String', 'type As String'],
            dbtable: ['name As String'],
            dbmigration: ['version As Integer', 'name As String']
        };
        const overloads = sameName(symbol.name, 'DBColumn') ?
            [['name As String', 'type As String', 'nullable As Boolean'], ['name As String', 'type As String', 'nullable As Boolean', 'length As Integer']] :
            sameName(symbol.name, 'DBExpr') ? [['value As DBValue'], ['query As DBQuery']] : undefined;
        symbol = { name: 'New ' + symbol.name, kind: 'routine', type: symbol.name,
            parameters: constructors[key(symbol.name)], overloads, description: symbol.description };
    } else if (call.constructor && symbol?.kind === 'type' && symbol.constraints?.some(constraint => sameName(constraint, 'New'))) {
        symbol = { name: 'New ' + symbol.name, kind: 'routine', type: symbol.name, parameters: [], description: symbol.description };
    } else if (call.constructor && symbol?.kind === 'class') {
        symbol = inferConstructor(symbol, call.arguments, current, result.doc);
        const name = symbol.name;
        symbol = symbol.members.find(member => sameName(member.name, 'New')) || { name: 'New', parameters: [], kind: 'routine' };
        symbol = { ...symbol, name: 'New ' + name };
    }
    if (symbol?.kind === 'routine') {
        const signatures = routineSignatures(symbol);
        const activeSignature = signatures.length === 1 ? 0 : selectSignature(signatures, call, current);
        return { symbol: signatures[activeSignature], signatures, activeSignature, activeParameter: call.activeParameter };
    }
}

function labelFor(symbol) {
    if (symbol.kind === 'constant') return 'Const ' + symbol.name + (symbol.type ? ' As ' + symbol.type : '');
    if (symbol.kind === 'routine') {
        const modifier = symbol.virtualKind ? symbol.virtualKind[0].toUpperCase() + symbol.virtualKind.slice(1) + ' ' : '';
        return modifier + formatGeneric(symbol.name, genericParametersLabel(symbol)) + '(' + symbol.parameters.join(', ') + ')' + (symbol.type ? ' As ' + symbol.type : '');
    }
    if (symbol.type) return symbol.name + ' As ' + symbol.type;
    if (symbol.constraints?.length) return parameterLabel(symbol.name, symbol.constraints);
    return symbol.kind === 'keyword' ? symbol.name : symbol.kind + ' ' + formatGeneric(symbol.name, genericParametersLabel(symbol));
}

function parseDiagnostics(text) {
    return text.split(/\r?\n/).flatMap(line => {
        const match = /^(.*):(\d+):(\d+):\s*error:\s*(.+)$/i.exec(line);
        return match ? [{ file: match[1], line: Number(match[2]), column: Number(match[3]), message: match[4] }] : [];
    });
}

module.exports = { parseDocument, completionSymbols, hoverSymbol, signatureAt, routineSignatures, callAt, labelFor, codeLine, cleanCode, endsInText, parseDiagnostics, namedImportFile, bundledModule, expressionAt, library };
