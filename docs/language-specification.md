# GeoBasic language specification

**Language version 0.53**

Version 0.53 adds Decimal and Decimal?, typed callbacks over arrays and the packaged [Data module](data.md). The [method reference](0.53-data-contract.md) defines the input, transformation, binding and export contracts. Read the [migration notes](0.53-migration.md) when updating an existing application.

GeoBasic is a structured, statically typed dialect of BASIC. Version 0.8 adds a stack-based bytecode compiler, virtual machine and independently compiled modules to the existing procedural and object-oriented language. Version 0.9 adds source-level debugger support for both execution modes. Version 0.10 introduces receiver-style routine calls and compiled-module symbol inspection under the new language name GeoBasic. Version 0.11 adds structured exceptions, handler and cleanup bytecode, and exception breakpoints. Version 0.12 adds generic declarations, typed collections and nullable array lengths. Version 0.13 adds generic methods, type argument inference and typed iteration. Version 0.14 adds generic interface declarations, constraints and polymorphic generic methods. Version 0.15 introduces typed asynchronous sender routines and completion handlers. Version 0.16 extends asynchronous calls to parameterised routines and instance methods, adds background-thread debugging, and introduces native HTTP requests. Version 0.17 adds HTTP POST and DELETE, custom request headers, authentication and typed HTTP response values. Version 0.18 adds typed JSON serialisation and deserialisation for nested objects, records and collections. Version 0.19 adds typed Wait statements with optional timeouts. Version 0.20 adds native remote MCP clients, tool and prompt discovery, and tool invocation. Version 0.21 adds abstract UI windows, controls, markup and bindings. Version 0.22 adds GTK 4 and Qt 6 UI adapters. Version 0.23 adds menus, modal dialogs, Grid layouts and collection-bound UI controls. Version 0.24 adds nested transactions, rollback and buffered output. This specification defines the source language independently of its C# implementation.

Version 0.25 introduces portable database operations, the SQLite driver, typed row mapping, database enlistment in Transaction blocks and nullable String values.

Version 0.26 adds PostgreSQL, MySQL and SQL Server database drivers through the same native types and transactional boundary.

Version 0.27 adds DBColumn, DBTable and DBMigration definitions, portable schema operations, native foreign-key constraints and joined DBQuery projections.

Version 0.28 introduces DBExpr, composed predicates, aggregate expressions, grouping, HAVING and nested queries within the portable database API.

Version 0.29 adds common table expressions, window functions, set operations and direct binding of database queries to UI collection controls.

Version 0.30 adds editable DataGrid database bindings, typed cell validation, edit proposals and transactional cell updates across the four database drivers and native UI adapters.

Version 0.31 adds database-bound editing forms, master-detail relationships, transactional record insertion and deletion, and a read-only XLSX and ODS spreadsheet driver.

Version 0.32 adds spreadsheet row and cell writes, workbook transactions and savepoints, formula evaluation and recalculation, and editable spreadsheet UI bindings.

Version 0.33 adds workbook and worksheet creation, cell and range formatting, shared and array formulas for XLSX and ODS, additional calculation functions and bulk database insertion improvements.

Version 0.34 introduces the optional Math module with numerical, statistical and distribution functions. Version 0.35 introduces the inheritable native API class and authenticated HTTP and MCP connections. Version 0.36 introduces the optional Inference module for text generation, conversation messages and explicitly enabled MCP tool calls.

Version 0.37 extends Inference with native live streams, portable persistent conversation history, schema-validated structured output and model discovery.

Version 0.38 introduces the toolkit-neutral UICanvas drawing and image surface, logical canvas click coordinates, and masked secret, password and verification-code dialogs.

Version 0.39 introduces the optional Map module with geographic layers, coordinate transformations, native rendering and interactive Leaflet export.

Version 0.40 adds standalone native executables and a shared compiled-module store.

Version 0.41 adds live web presentation in UICanvas, typed binary MCP media and toolkit-native control styling.

Version 0.42 adds hardware-aware local model inference, native Arm64 distribution targets for Windows and Linux, and standard library routines for checking and compiling GeoBasic files.

Version 0.43 adds general-purpose binary encoding, reading, hashing, character classification, absolute path and module-location routines. The compiler implemented in GeoBasic can compile its own source, named module artifacts and programs with compiled module imports. In the release distribution, `geobasic compile` and `geobasic check` for source files use this compiler, while `geobasic-cs` provides the original C# compiler. Both share the runtime and version 1 bytecode format. The [compiler documentation](../compiler/README.md) describes language coverage, bootstrapping and verification.

Version 0.44 adds the Terminal backend and opt-in raster canvas input with pointer movement, extra click types, keystrokes and modifier keys. The new Canvas and UIEvent properties use the existing native member-call bytecode.

Version 0.45 adds multi-way branching with Select Case and drag, drop, scroll and hover events on tracked raster canvases. Spreadsheet formulas gain SUMIF, SUMIFS, COUNTIF, COUNTIFS, AVERAGEIF, AVERAGEIFS, VLOOKUP and XLOOKUP.

Version 0.46 adds the Responsive property, which lets a window or container share its space among the controls it holds as the window is resized. The command line can also search an online module repository and install or update modules from it. HTTP requests and responses can carry binary data.

Version 0.47 adds URL encoding and decoding of text, and gives HTTP responses their requested address and its query values. The Environment routine reads environment variables so that API keys, passwords and settings can stay out of source files. File routines list, search, copy, move, rename, replace and delete files and directories, create temporary ones, and read their dates and access rights in the same way on Windows and Linux. Watch calls a handler when a file or directory changes. The optional Credentials module and the save-credential command keep secrets in the credential store of the operating system.

Version 0.48 adds ElseIf clauses, Exit and Continue for loops, named constants with Const, and shorthand assignment with `+=`, `-=`, `*=`, `/=` and `&=`. Text that begins with `$` can show values, as in `$"Platform {number}"`. Programs can read the arguments given on the command line, set their exit code, and run other programs with RunProgram. The library gains random values, number formats, rounding to decimal places, conversion between UTC and named time zones, and ValueOr, which replaces an optional value that is Nothing. Watch can include subdirectories. The command line gains `geobasic --version`.

Version 0.52 adds [editable XML documents and dictionaries](xml.md) and [HTML pages with optional partial updates](http-server.md#serving-an-html-page). The Canvas Designer edits the same XML tree.

Version 0.51 introduced [typed references to named functions](#named-function-references) and [closures with explicit scalar captures](#closures).

## 1. Source text

A program is a UTF-8 text file, conventionally using the extension `.bas`. The first line is line 1 and the first character of a line is column 1. CRLF and LF line endings are equivalent. A final newline is optional.

Keywords and identifiers are case-insensitive. Identifier spelling can be preserved in diagnostics. Spaces and tabs separate tokens. Indentation is optional. Newlines terminate statements. An apostrophe begins a comment extending to the end of the line, except inside a string literal. Blank lines and comment-only lines are permitted throughout the program.

An identifier consists of a letter or underscore followed by letters, digits or underscores. Language keywords are reserved. Type names, member names, parameter names and variable names are identifiers, with the exceptions for the constructor name `New` and the current object `Me`.

### Literals

| Literal | Type | Meaning |
|---|---|---|
| `42` | Integer | Base-ten whole number |
| `3.14` | Double | Floating-point number |
| `3.14D`, `42d` | Decimal | Base-ten number with retained scale |
| `True`, `False` | Boolean | Truth values |
| `"hello"` | String | Text |
| `"He said ""hello"""` | String | Text containing quotation marks |
| `$"Platform {number}"` | String | [Text with values](#text-with-values) (0.48) |
| `Nothing` | Special literal | Absence of an object or array reference |

A leading sign is a unary operator. A Decimal literal uses ASCII digits and an optional point with digits on both sides, followed immediately by D or d. An exponent is invalid. A Double literal has no suffix and contains a fractional part or an exponent. Digits must follow a decimal point, so .5 and 1.5 are valid while 1. is incomplete. Exponents use e or E followed by an optional sign and one or more digits. Numeric literal parsing is culture-independent. Integer literals must fit the signed 64-bit range, including -9223372036854775808. Double literals must be finite when parsed. String literals cannot span multiple lines.

### Text with values

A string literal that begins with `$` can contain expressions in braces (0.48). Each expression is evaluated from left to right, and its value becomes part of the text.

```basic
Dim number = 9
Dim fare = 12.5
Print $"Platform {number}"
Print $"Two tickets cost {(fare * 2).FormatNumber("0.00")}"
Print $"The next platform is {number + 1}"
```

This prints `Platform 9`, `Two tickets cost 25.00` and `The next platform is 10`.

The braces accept any expression with a value that [ToStr](#explicit-conversion) can convert, including text that contains quotation marks or that begins with `$` itself. The result is the same as joining the parts with `&` and calling ToStr for each value, so an Integer? or String? without a value is shown as `Nothing`. A routine of the program that is also called ToStr is not used. To show an object, use one of its members.

Write `{{` for an opening brace, `}}` for a closing brace and `""` for a quotation mark. An empty pair of braces is an error, as is a single closing brace. The text and its expressions must be on one line. An apostrophe in the text is an ordinary character. A format cannot follow the expression. Use a routine such as [FormatNumber](#mathematics) or FormatDateTime instead. The `$` must be directly before the opening quotation mark. A text without an expression is an ordinary String literal and can be used wherever one is allowed, for example in Const and Case.

## 2. Types and values

Every expression has a type determined before execution. The compiler resolves type names, members, parameter types, variables and function return types without evaluating expressions or executing code. Imported declarations are included in the same static checks as declarations in the entry program.

| Type | Representation | Default |
|---|---|---|
| Integer | Signed 64-bit whole number | 0 |
| Integer? | Nullable signed 64-bit whole number | Nothing |
| Double | IEEE 754 binary64 floating point | 0.0 |
| Decimal | Base-ten value with a 96-bit coefficient and scale 0 to 28 | 0D |
| Decimal? | Nullable Decimal | Nothing |
| DataSnapshot, DataCursor | Opaque references used by Data.Table and Data.CsvReader | Nothing |
| Boolean | Logical truth value | False |
| String | Immutable Unicode text | Empty string |
| String? | Nullable Unicode text | Nothing |
| DateTime | Immutable UTC date and time, with 100 ns precision | 0001-01-01T00:00:00.0000000+00:00 |
| Duration | Immutable signed interval, with 100 ns precision | Zero |
| CsvTable | Reference to an immutable rectangular table of text fields | Nothing |
| JsonValue | Reference to an immutable JSON value | Nothing |
| BinaryData | Reference to immutable bytes with a MIME type | Nothing |
| Exception | Reference to an immutable runtime error value | Nothing |
| HttpResponse | Reference to an immutable HTTP response | Nothing |
| ProgramResult | Reference to the immutable result of [another program](#running-another-program) (0.48) | Nothing |
| API | Inheritable native authenticated API client | Nothing |
| MCPServer | Reference to a remote MCP client connection | Nothing |
| MCPTool | Reference to an immutable advertised tool descriptor | Nothing |
| MCPPrompt | Reference to an immutable advertised prompt descriptor | Nothing |
| MCPResource | Reference to an immutable advertised resource descriptor | Nothing |
| UIWindow | Reference to a backend-independent window and its control tree | Nothing |
| UIElement | Reference to an abstract control or container | Nothing |
| UIEvent | Reference to an event delivered by a UI backend | Nothing |
| Database | Reference to a driver-managed database connection | Nothing |
| DBQuery | Reference to an immutable database query | Nothing |
| DBExpr | Reference to an immutable database scalar or predicate expression | Nothing |
| DBWindow | Reference to an immutable database window definition | Nothing |
| DBValue | Reference to an immutable database scalar, including SQL NULL | Nothing |
| DBColumn | Reference to an immutable portable column definition | Nothing |
| DBTable | Reference to an immutable portable table and relationship definition | Nothing |
| DBMigration | Reference to an immutable ordered schema migration | Nothing |
| Any declared class | Reference to an instance of that class or a derived class | Nothing |
| Any declared interface | Reference to an object implementing that interface | Nothing |
| Any declared Type | Record value with named fields | Each field's default |
| Any declared Enum | A member of the named enumeration | First declared member |
| T[] | Reference to a fixed-length array of elements of type T | Nothing |
| List(Of T) | Reference to a mutable ordered collection of T values | Nothing |
| Dictionary(Of K,V) | Reference to a mutable collection associating K keys with V values | Nothing |
| KeyValuePair(Of K,V) | Reference to an immutable dictionary entry | Nothing |

Class, interface, record and enumeration types are nominal. Two declarations with identical members still define distinct types. Primitive, class, interface, record and enumeration names share the type namespace within a source unit. A module gives its declared types distinct qualified identities. Type declarations may refer to types defined later in the same source file or in a directly imported module.

### Decimal

Decimal stores a sign, an unsigned coefficient up to 79228162514264337593543950335 and a divisor of ten raised to the scale. Check the coefficient and the original scale on input, including trailing zeroes. Reject unrepresentable literals and strings. Arithmetic is checked and finite precision. Division can round a repeating result. Equality and ordering compare values, so 1.0D equals 1.00D. Invariant conversion to text retains the scale and omits the sign of zero.

An Integer widens exactly to Decimal. Decimal and Double cannot mix implicitly in assignments, calls, comparisons or arithmetic. ToDbl explicitly accepts possible precision loss. For Decimal? supply a Decimal fallback with ValueOr or use ToDecimal to unwrap a present value. Unwrapping Nothing fails. Resolve missing values before arithmetic. Decimal does not imply a currency, a fixed number of places or a database mapping.

Integer values convert implicitly to Double in numeric expressions and when assigned to Double variables, parameters, fields, properties or return values. This conversion can lose precision for large integers. Other conversions require an explicitly defined language operation. The standard library provides explicit conversions among supported scalar types and from enumerations to Integer or String. DateTime and Duration are directly constructible and formattable through temporal routines.

A class reference converts implicitly to any of its base class types and to every interface implemented by its class or an ancestor, including the parent interfaces of those contracts. An interface reference converts implicitly to any of its parent interfaces. Nothing is assignable to class, interface, array, List, Dictionary, KeyValuePair, CsvTable, JsonValue, Exception, HttpResponse, ProgramResult, MCPServer, MCPTool, MCPPrompt, MCPResource, UIWindow, UIElement, UIEvent, Database, DBQuery, DBExpr, DBWindow, DBValue, DBColumn, DBTable and DBMigration references and the nullable Integer?, Decimal? and String? types. Accessing a member or array element through Nothing produces a runtime error. The Nothing literal cannot initialise a variable with an inferred type.

### Arrays

An array is a fixed-length reference type. Append square brackets to an element type to declare an array of that type. A New expression allocates storage for the specified number of elements. An array of length N has valid indices from 0 through N-1, inclusive. Zero-length arrays are permitted.

```basic
Dim scores As Integer[] = New Integer[3]
scores[0] = 12
scores[1] = 8
Print scores.Length
Print scores[0] + scores[1]
```

Length and index expressions must be Integer. Each element is initialised to the default for its declared type, including a distinct default record value for each element of a record array. Element assignments use the same type rules as variable assignments. The read-only Length member returns Integer.

An index outside the array's bounds is a runtime error. The current language supports one-dimensional arrays of built-in, class, interface, record or enumeration elements and limits an allocation to 1,000,000 elements. Each array type is invariant in its element type. Array assignment copies the reference, and comparing two compatible array references with equality or inequality compares identity. A reference can be Nothing.

```basic
Function Total(values As Integer[]) As Integer
    Dim sum As Integer
    For i As Integer = 0 To values.Length - 1
        sum = sum + values[i]
    Next i
    Return sum
End Function
```

### Nullable array lengths

`ArrayLen(array)` returns an Integer? containing the number of elements in an allocated array. An allocated array of length zero returns 0. An absent array reference returns Nothing, including a variable declared as an array without an allocation. For the same array, `.Len` and `.ArrayLen()` return the same nullable value. The original `.Length`, `Len(array)` and `array.Len()` remain strict Integer operations on allocated arrays.

`Integer?` accepts an Integer or Nothing. It can be assigned to another Integer? variable, printed and compared for equality or inequality with Integer or Nothing. Use [ValueOr](#optional-values) to obtain an Integer with a default for Nothing (0.48), or `ToInt`, `ToDbl` or `ToBool` to convert an available value explicitly. These conversions raise a runtime error for Nothing. `ToStr` returns the printed representation, including `Nothing`. Ordinary numeric operators still require a non-nullable numeric type.

`String?` accepts String or Nothing. It defaults to Nothing and supports equality and inequality with String and Nothing. The empty String remains distinct from Nothing. Conversion from String to String? is implicit. Assignment to String and ordinary String operations require explicit conversion. [ValueOr](#optional-values) returns the text or a default (0.48). `ToStr` returns the text or the printed representation `Nothing`. `ToInt`, `ToDbl` and `ToBool` convert available text and raise an error for Nothing. Both nullable scalar types are excluded by the Structure, Class and New generic constraints.

### Generic declarations and constructed types

A generic class, interface, standalone routine or method declares one or more type parameters in an `(Of ...)` clause. Each explicit argument supplies a concrete GeoBasic type. Type parameters may appear wherever the declaration uses a type, including fields, parameters and result types, and can be used inside another constructed type.

```basic
Class Box(Of T)
    Public Property Value As T
    Public Sub New(value As T)
        Me.Value = value
    End Sub
End Class

Function Identity(Of T)(value As T) As T
    Return value
End Function

Dim box = New Box(Of String)(Identity(Of String)("Bath"))
Print box.Value
```

The compiler forms a distinct closed class, interface, routine or method for each combination of type arguments and statically checks its substituted types. Distinct closed class and interface types have distinct nominal identities and are invariant in their type arguments. Generic class and interface members can use their enclosing type parameters. Standalone Sub and Function declarations, class methods and interface routine signatures can introduce their own type parameters.

A call can supply explicit type arguments or allow the compiler to infer them from the statically known types of its arguments. For example, `Identity(42)` specialises `Identity(Of Integer)`, and `New Box("Bath")` specialises `Box(Of String)` when the constructor takes the class type parameter. Inference matches parameter types structurally, including array element types and nested generic arguments. Repeated occurrences of a type parameter must infer the same type. Nothing does not determine a type argument by itself. If one or more parameters cannot be inferred, an explicit argument list is required. Inference does not use the assignment target or return type context.

Generic methods introduce their own type parameters, which are distinct from the enclosing class's parameters. For example, a class method declared as `Public Function Echo(Of U)(value As U) As U` can be called using `object.Echo(value)` or `object.Echo(Of String)(value)`. Generic methods may be ordinary, Overridable, Abstract or Overrides methods. Generic interface method signatures may declare independent type parameters. Constructors do not introduce independent type parameters, but generic class constructors can use their class's type parameters. The names and arity of generic declarations are checked, and a constructed type requires the correct number of concrete arguments. Generic declarations can be imported through their module qualifiers, including from compiled modules. Their templates are retained in compiled module metadata and can be specialised during linking without the original source files.

### Generic interfaces and polymorphic methods

An interface can declare type parameters and inherit one or more constructed generic interfaces. A class can implement one or more constructed interfaces alongside ordinary interfaces. Interface assignments, inheritance and checked casts follow the normal nominal type rules after type substitution. `IProvider(Of String)` and `IProvider(Of Integer)` are distinct types.

```basic
Interface IProvider(Of T)
    Function GetValue() As T
    Function Echo(Of U As Structure)(value As U) As U
End Interface
```

An abstract class may declare a generic abstract method. Its concrete descendants must supply an implementation. An overridable generic method can supply a body and a derived class can override it. A call through a base or interface reference chooses the implementing or overriding method on the receiver's actual class. The selected type arguments are preserved through dispatch. `MyBase` selects the base implementation of an overridable or overridden generic method. It cannot select an abstract body.

An implementation or override must have the same generic arity, parameter and return types, and constraints as the contract after substitution. Type parameter names may differ between declarations. Generic constraints form part of the contract, and the compiler validates the open signature even when no call instantiates that method. The runtime executes the corresponding closed method body using the ordinary call and dispatch instructions.

### Type constraints

A type parameter may include a constraint following `As`. One requirement can be written directly; multiple requirements are enclosed in braces. Each supplied or inferred type argument must satisfy every requirement.

```basic
Class Factory(Of T As {Class, IProvider(Of String), New})
    Public Function Create() As T
        Return New T()
    End Function
End Class
```

| Constraint | Required type |
|---|---|
| Named type | The same type, a derived class, or a class/interface implementing or inheriting the named interface; numeric widening is excluded |
| `Class` | A class, interface, array or other reference type in GeoBasic |
| `Structure` | A non-nullable scalar type, record or enumeration |
| `New` | A concrete class with a public zero-argument or implicit default constructor, a record, or a native List or Dictionary with a default constructor |

Named requirements can refer to other type parameters and constructed generic types. Constraints on generic classes, interfaces, standalone routines and methods are checked against the concrete types during specialisation, whether arguments are explicit or inferred. An unknown named constraint, duplicate constraint or combination of Class and Structure is invalid. Generic bodies are type-checked in their concrete specialisations.

### Lists and dictionaries

`New List(Of T)()` creates an empty ordered collection. `New Dictionary(Of K,V)()` creates a collection of distinct keys and their associated values. Both support read-only Integer Count and Length properties, reference identity, and ordinary typed index selection. Lists use zero-based Integer indices. Dictionary keys have the declared key type; supported keys are Integer, Double, Boolean, String, DateTime, Duration and enumerations. A dictionary indexed assignment inserts a new entry or updates the existing key. Reading a missing key raises a runtime exception, as does adding a duplicate key with Add. Invalid list indices produce a runtime exception.

| List operation | Effect or result |
|---|---|
| `Add(value)`, `Append(value)` | Append a single element in place |
| `Insert(index, value)` | Insert an element |
| `RemoveAt(index)` | Remove an element by index |
| `Remove(value)` | Remove the first match and return Boolean success |
| `Contains(value)` | Test for an element |
| `IndexOf(value)` | Return the first index or -1 |
| `Clear()` | Remove all elements |
| `ToArray()` | Return a typed array of elements |

| Dictionary operation | Effect or result |
|---|---|
| `Add(key, value)` | Insert a new entry |
| `ContainsKey(key)` | Test for a key |
| `Remove(key)` | Remove the entry and return Boolean success |
| `Clear()` | Remove all entries |
| `Keys()`, `Values()` | Return typed arrays with corresponding entries in insertion order |

Contained values follow the usual assignment rules, including numeric widening and record value-copy semantics. Closed collection types are invariant. Conversion to an array follows the one-dimensional array type restrictions. Lists and dictionaries have a maximum of 1,000,000 elements or entries.

### Record value types

A Type declaration defines a nominal aggregate of typed public fields. Each field has independent storage in each instance of the type. Declare a variable with As and the type name, or use a zero-argument New expression to create a default record.

```basic
Type Coordinate
    Latitude As Double
    Longitude As Double
End Type

Dim location As Coordinate
location.Latitude = 51.148
location.Longitude = -2.714
Dim second = location
second.Latitude = 50
Print location.Latitude
```

This prints 51.148. Copying a record copies its fields recursively for nested record fields. Array, class and interface fields copy the reference they hold. Passing a record as an argument, returning one from a routine, reading one or assigning it to another storage location follows the same value semantics.

A field's type can be any supported type. Direct and indirect cycles of record-valued fields are invalid because a record must have a finite default layout. A cycle through a class, interface or array reference is valid because references default to Nothing.

A record field can be mutated through a mutable variable, an accessible class field, another addressable record field or an array element. A class property, routine return or temporary record expression supplies a value copy. To modify a record-valued property, read it into a local variable, update that local and assign the whole record back through the setter.

Two records of the same declared type can be compared for equality or inequality; this compares the corresponding field values recursively. Class, interface and array fields are compared by reference identity.

### Enumerations

An Enum declaration defines a nominal set of named values represented internally by unique signed 64-bit integers.

```basic
Enum ServiceStatus
    Scheduled
    Delayed
    Cancelled = 10
End Enum

Dim status As ServiceStatus = ServiceStatus.Delayed
Print ToInt(status)
Print ToStr(status)
```

This prints 1 and ServiceStatus.Delayed. Enum members can be used as qualified constants in expressions. The first member has numeric value 0 when no explicit value is supplied. Each subsequent implicit value is the previous member's value plus 1, subject to the Integer range. Explicit values are signed Integer literals. Enumerations must contain at least one member, and member names and numeric values must each be unique.

The default enum value is the first declared member. A variable of an enum type accepts values of that enum only. Enum values support equality and inequality with the same declared enum. ToInt exposes the numeric value, and ToStr returns the qualified member name. A local variable takes precedence when its name also identifies an enum type in a member expression.

## 3. Variables, scope and assignment

```basic
Dim seats As Integer = 120
Dim occupied As Integer
Dim fraction = 0.75
occupied = 80
```

A declaration specifies a type, an initial value, or both. If a type is absent, the initial expression determines the variable's type. A declaration without an initial value receives the default for its declared type. Variables are mutable and retain their declared or inferred type throughout their lifetime.

Declarations take effect in source order. A variable can be referenced after its declaration within its lexical scope. A program has a top-level scope. Each routine invocation has its own scope containing parameters and local variables. A class routine also has an immutable reference named `Me`.

If, While and For bodies have lexical block scope. A declared For control variable belongs to its body scope. A nested block may introduce a locally shadowing name. Names within a single scope must be unique. Top-level variables belong to the executing program and are unavailable as implicit globals inside routines.

An assignment resolves its storage target and evaluates its value, then stores it in an accessible variable, field, writable property or array element. `Let` is optional before an assignment. Assignment uses a single equals sign in statement position. In an expression, the same token means equality comparison.

### Shorthand assignment

A shorthand assignment combines an operator with an assignment to the same target (0.48).

```basic
total += fare
stock[item] -= 1
message &= "."
```

| Statement | Meaning |
|---|---|
| `target += value` | `target = target + value` |
| `target -= value` | `target = target - value` |
| `target *= value` | `target = target * value` |
| `target /= value` | `target = target / value` |
| `target &= value` | `target = target & value` |

The value is a complete expression, so `n *= 2 + 1` multiplies by 3. The type rules are those of the full form. For example, `/=` with two Integer operands yields a Double and cannot store its result in an Integer. A call or calculation within the target is evaluated once, before the value. In `items[NextIndex()] += 1`, NextIndex runs once. Reading and then writing a property calls its Get and Set accessors once each, but a property that supplies an object in the middle of a target, such as Current in `queue.Current.Count += 1`, can be read twice.

### Constants

Const gives a name to a fixed value (0.48).

```basic
Const SecondsPerDay = 24 * 60 * 60
Const StandardFare As Double = 12
Const Operator = "Great " & "Western"

Function Days(seconds As Integer) As Double
    Return seconds / SecondsPerDay
End Function
```

A constant is an Integer, Double, Decimal, String or Boolean. An As clause is optional, and an Integer value converts to a declared Double or Decimal. The value may use literals, constants declared before it, parentheses and the operators `+ - * / \ Mod & And Or Not`. It is calculated when the program is checked, so a value that overflows or divides by zero is reported before the program runs. A constant cannot be assigned or used as the control variable of a For loop without an As clause.

A constant declared outside every routine and block is visible throughout its source file, including inside routines and classes. Its name must differ from those of the routines, types, imported modules and top-level variables of that file. An importing program reads a module's constant through its qualified name, such as `Units.MetresPerMile`. A constant declared inside a routine or block is visible from its declaration to the end of that block. A parameter, local variable or local constant may shadow a constant of the file.

Compilation replaces each use of a constant with its value. A program compiled against a module therefore keeps the value from when it was compiled.

## 4. Expressions

Operators in the following table appear from lowest to highest precedence. Binary operators in the same row associate to the left. Parentheses establish explicit grouping.

| Operators | Meaning |
|---|---|
| `Or` | Boolean disjunction |
| `And` | Boolean conjunction |
| `= <> < > <= >=` | Comparisons |
| `&` | String concatenation |
| `+ -` | Numeric addition and subtraction |
| `* / \ Mod` | Multiplication, real division, integer division, remainder |
| unary `+ - Not` | Numeric sign, Boolean negation |
| `.`, `(...)`, `[...]` | Member selection, calls and array indexing |

Arithmetic requires numeric operands. With at least one Decimal, the other operand must be Decimal or Integer, and `+`, `-`, `*` and `/` yield Decimal. Without Decimal, addition, subtraction and multiplication yield Integer when both operands are Integer, and Double otherwise. Division without Decimal yields Double. Integer division (`\`) and remainder (`Mod`) require Integer operands. Integer division truncates towards zero. Integer arithmetic reports overflow and division by zero at runtime. Double division by zero also reports a runtime error.

The concatenation operator requires two Strings and returns a String. The logical operators require Boolean operands. And evaluates its right operand only when the left operand is True. Or evaluates its right operand only when the left operand is False.

Numeric values can be compared with other numeric values. String comparisons use ordinal character ordering. DateTime values compare chronologically and Duration values compare by elapsed interval. Boolean equality and inequality compare truth values. Class reference equality and inequality compare object identity, including Nothing. Class, interface and array reference comparisons require compatible reference types. References are compatible for comparison when one declared reference type is assignable to the other, or either reference is Nothing. Records and enumeration values support equality and inequality with their own declared type. CsvTable, JsonValue, Exception, HttpResponse, ProgramResult, MCPServer, MCPTool, MCPPrompt, MCPResource, UIWindow, UIElement and UIEvent values support reference identity equality and inequality with their own type or Nothing. All comparisons yield Boolean.

DateTime and Duration values have additional arithmetic operators.

| Expression | Result |
|---|---|
| DateTime + Duration | DateTime |
| Duration + DateTime | DateTime |
| DateTime - Duration | DateTime |
| DateTime - DateTime | Duration |
| Duration + Duration | Duration |
| Duration - Duration | Duration |
| +Duration or -Duration | Duration |

Temporal arithmetic reports a runtime error if a result falls outside the representable date or interval range. DateTime represents a UTC instant and Duration represents an elapsed time interval, each stored with 100 ns precision. DateTime spans years 1 through 9999, and Duration spans signed 64-bit ticks of 100 ns each.

Expressions and argument lists evaluate from left to right, subject to operator precedence and the short-circuit rules.

## 5. Control flow

Statements normally execute in order.

```basic
If occupied < seats Then
    Print "Seats available"
ElseIf occupied = seats Then
    Print "Full"
Else
    Print "Standing room only"
End If

While occupied < seats
    occupied = occupied + 1
End While

For i As Integer = 1 To 10
    Print i
Next i
```

If and While require a Boolean condition. An If block may have any number of ElseIf clauses, followed by an optional Else block (0.48). Conditions are evaluated in order until one is True. Its block then runs, the later conditions are not evaluated, and execution continues after End If. The Else block runs when every condition is False. `Else If` followed by a condition and Then on the same line is accepted as another way to write ElseIf. The condition of a While statement is evaluated before each iteration.

The For statement requires an Integer loop variable, Integer initial and final bounds, and an optional Integer Step. The start, end and step expressions are evaluated once in the surrounding scope before iteration. The default step is 1. The final bound is inclusive. A negative Step traverses the range in descending order. A zero Step is a runtime error. With an As clause, the loop declares a new variable local to the loop. Without an As clause, a previously declared mutable Integer must be available. The optional name after Next must match the control variable. The control variable is incremented after each iteration, including the last. When the next value exceeds the representable Integer range, the loop terminates with the last representable control value.

### Leaving and continuing loops

`Exit For` and `Exit While` leave a loop at once. `Continue For` and `Continue While` skip the rest of the loop body and start the next iteration (0.48). For includes both For and For Each.

```basic
For Each service In services
    If service.Cancelled Then
        Continue For
    End If
    If service.Destination = "Bath Spa" Then
        Print service.Departure
        Exit For
    End If
Next service
```

Each statement acts on the innermost enclosing loop of the kind it names, so `Exit For` within a While loop leaves the For loop around it and the While loop as well. After Exit, execution continues with the statement that follows the loop. Continue in a While loop evaluates the condition again. In a For loop it adds the step, and in a For Each loop it moves to the next element. When a For loop without an As clause is left early, its control variable keeps its current value.

A Finally block runs when Exit or Continue leaves its Try or Catch block, and a Transaction left in this way commits, as it does on Return. Exit and Continue cannot transfer control out of a Finally block, but may be used for a loop inside one. Use Return to leave a routine. Exit, Continue, ElseIf and Const remain valid identifiers outside their statement contexts.

### Select Case

Select Case evaluates one expression and tests it against one or more cases.

```basic
Select Case event.Kind
    Case "Click", "DoubleClick"
        Print event.Button
    Case "KeyDown"
        Print event.Key
    Case Else
        Print event.Kind
End Select
```

The selector is evaluated once. Case expressions are evaluated in order using the ordinary rules for equality. The first match runs its case body and ends the statement. Remaining tests are skipped. Each case body has its own scope. An optional Case Else must be last and runs when no case matches. Select and Case remain valid identifiers outside their statement contexts. Select Case uses the existing portable branch instructions.

### For Each iteration

For Each evaluates its collection expression once and iterates an array, List or Dictionary. The loop declares a mutable local variable, visible only inside the loop. If an As clause is absent its type is the element type. If present the declared type must accept the element type under the ordinary assignment rules. Assigning to the loop variable updates the local value and has no effect on the collection's storage. Next optionally repeats the variable name. The loop skips an empty collection and reports a runtime exception when its collection reference is Nothing.

```basic
For Each station In stations
    Print station
Next station

For Each entry As KeyValuePair(Of String,Integer) In platforms
    Print entry.Key & ": " & ToStr(entry.Value)
Next entry
```

Arrays and lists are traversed in index order. Dictionaries produce `KeyValuePair(Of K,V)` values in insertion order. This immutable reference type exposes read-only Key and Value properties of its respective declared types and cannot be constructed directly. Its default value is Nothing. The runtime captures a snapshot of the sequence at loop entry, copying record values and retaining object references according to the normal value semantics. Collection mutations do not insert, remove or replace elements in the current iteration sequence. A Return, Exit, Continue or exception unwinds the scope of the loop body under normal structured control-flow rules.

Print evaluates one expression and writes its text representation, followed by a newline. String text is written as-is. Numeric text uses culture-independent formatting. Booleans are printed as True or False. Objects and records are printed using their declared type name, arrays using their element type followed by [], enumerations using their qualified member name and null references as Nothing. DateTime prints its UTC invariant round-trip form; Duration prints its invariant constant form. CsvTable, JsonValue, HttpResponse and ProgramResult references print their type names; CsvText and JsonText produce their data representations. An Exception prints its message.

### Structured exception handling

A `Try` statement contains a protected block, an optional `Catch` block and an optional `Finally` block. At least one of Catch and Finally is required, and Catch precedes Finally when both are present. Each block has its own lexical scope. Catch may declare a read-only local variable of type Exception, with the `As Exception` clause optional. A bare Catch handles an error without declaring a variable. A Catch handles any language runtime exception raised by the protected block or a routine it calls.

```basic
Try
    Dim invalid = New Integer[1]
    Print invalid[5]
Catch err As Exception
    Print err.Message
    Print err.Line
Finally
    Print "Cleanup complete"
End Try
```

An Exception is an immutable reference with read-only properties `Message` and `Source` of type String, and `Line` and `Column` of type Integer. The source properties identify the exception's original failing location, using one-based coordinates. `New Exception(message)` constructs an exception with an empty source name and zero coordinates. `Throw message` and `Throw exception` raise an exception with the message at the Throw statement's source location. Raising Nothing produces a runtime exception. A bare `Throw` is permitted inside a Catch block and propagates the same caught exception, retaining its original location. A handler cannot catch errors raised by its own Catch or Finally block. These propagate to an enclosing handler or the program's caller.

On normal completion, Return, Exit, Continue, or exceptional exit from a Try or Catch block, the associated Finally block executes before control leaves the statement. It also executes after a Catch successfully handles the exception. Return, Exit and Continue cannot transfer control directly out of a Finally block. A new exception raised during Finally supersedes any pending exception or return. Runtime effects that occurred outside a transaction before an exception remain in effect. A debugger stop or process cancellation can interrupt program execution. Syntax errors, type errors and import or bytecode-validation errors are reported before execution begins.

### Transactions

A `Transaction` statement introduces a lexical block whose changes to GeoBasic-managed state and program output commit on successful completion. The executing code reads its provisional changes normally. An exception that escapes the block, including cancellation of its execution, restores state to its value at entry before control passes to the enclosing handler. An exception caught and handled within the block permits the block to complete successfully. A normal Return, Exit or Continue from the block commits before control leaves it.

```basic
Dim available = 1
Dim bookings = New List(Of String)()
Try
    Transaction
        available = available - 2
        bookings.Add("BRI")
        Print "Booking confirmed"
        If available < 0 Then
            Throw "Insufficient availability"
        End If
    End Transaction
Catch err
    Print err.Message
End Try
Print available
Print bookings.Count
```

This prints the error, 1 and 0. The tentative booking and its confirmation are discarded.

Transactions restore variables, class fields and properties backed by language state, records, array elements and typed List and Dictionary contents. Existing object, array and collection references retain their identities, including aliases to the same object. Dictionary insertion order is restored. Variables declared within the block have block scope. Synchronous routine calls, including user-defined setters, execute within the active transaction.

Nested transactions establish savepoints. Successful completion of an inner block merges its buffered output into the enclosing block. A failed inner block restores its entry state, so a Catch within the outer block can handle the exception and continue. Only successful completion of the outermost transaction publishes its buffered Print output in execution order. Output is formatted when Print executes. An external writer failure during publication is reported as a post-commit delivery failure. The language state has already committed at that point.

External I/O is restricted to enlisted database operations described in the database section. HTTP requests, MCP connections, discovery and tool calls, all general-purpose file and directory operations (including reads, queries, Watch and StopWatching), ReadLine, SetExitCode, SetEnvironment and RunProgram raise a runtime exception if invoked within a transaction, including through a user routine, property or receiver-style call. Pure in-memory CSV, JSON, string, numeric, path and authentication operations remain available, including the Math module. Native API configuration changes and HTTP or MCP operations through API are excluded, together with Inference network calls, conversation mutations and stream reads and closure. Existing immutable response and descriptor values can be inspected. Native UI creation, mutation, refresh, dialogs and event consumption are excluded. Bound data-model objects can be updated transactionally and the window refreshed after successful completion. DataGrid.ProposeEdit, ProposeInsert and ProposeDelete read the existing committed UI snapshot. CommitEdit, InsertRecord, DeleteRecord and CommitForm write to the enlisted database. These methods may be called within a Transaction and publish no changes to the native toolkit. Spreadsheet connections can enlist using their private workbook model and savepoints; only the outer database commit publishes workbook changes.

Transactions require isolation from active Async and Wait workers in the execution, including a timed-out sender that has yet to finish. Async and Wait cannot start within a transaction. A running Watch only looks at the file system, so it does not prevent a transaction. Ready asynchronous completion handlers, including those of a Watch, remain queued until the transaction has finished. This guarantees in-memory rollback within the execution. Enlisted database changes also follow the transaction boundary. Persistence of GeoBasic in-memory state across process failure and coordination across multiple database connections are outside the scope of this version.

The interpreter and bytecode virtual machine capture and restore state while preserving reference identity, and suspend verified CLR execution of transactional code so all updates obey the transaction boundary. Bytecode uses structured TransactionEnter and EndTransaction instructions. Debugger inspection within the block exposes provisional values, and buffered output becomes visible when the outer transaction commits.

## 6. Procedures and functions

```basic
Sub Announce(message As String)
    Print message
End Sub

Function Square(n As Integer) As Integer
    Return n * n
End Function

Announce("Square of five")
Print Square(5)
```

A Sub executes a sequence of statements and has no return value. A Function declares a result type and must return a compatible value on every control-flow path. The compiler can establish definite return from a Return or Throw statement, or from an If with an Else block, a Select Case with a Case Else, a Try or a Transaction when every path through it definitely returns. A loop does not establish definite return.

Arguments are evaluated before the call and bound to the parameters by value. For class, interface and array references, the copied value is the reference, so the called routine can modify the referenced storage. Records have value-copy semantics, including when passed to routines. Parameter declarations are typed and names must be unique. Calls require the declared argument count and compatible types. Routines can call themselves and other top-level routines, including declarations later in the source file. Class and top-level routine names occupy distinct namespaces from local variables. The prototype supports at most 256 nested routine, constructor or property-accessor bodies. An attempted further call produces a source-located runtime error.

Return exits the current routine immediately. In a Sub, it has no value. In a Function, its value is required. A routine call may be used as a statement. A Sub call cannot supply a value in an expression.

### Named function references

```basic
Delegate Function Transform(n As Integer) As Integer

Function Square(value As Integer) As Integer
    Return value * value
End Function

Function ApplyTwice(operation As Transform, n As Integer) As Integer
    Return operation.Invoke(operation.Invoke(n))
End Function

Dim operation = AddressOf Square As Transform
Print ApplyTwice(operation, 3)    ' 81
```

`Delegate Function` declares a named interface with one public function called `Invoke`. The declaration occupies one line. An ordinary non-generic interface with no base interfaces and just that one non-generic function is also a valid signature. Two separately declared signatures remain distinct types even if their parameters and results match.

`AddressOf Square As Transform` creates a value of type `Transform`. It does not run `Square`. The compiler resolves the target in the routine namespace and checks that the number, order and types of its parameters and its result type match the signature exactly. Parameter names can differ. An implicit conversion such as Integer to Double cannot make two signatures match. Calls to `Invoke` follow ordinary argument checking and evaluation rules.

The target must be a non-generic top-level Function declared in the program or a visible module. Both names may be qualified, as in `AddressOf Fares.RoundFare As Fares.Adjustment`. A Sub, a built-in routine, an instance method or a call with arguments cannot be the target. A bare name in a value expression still denotes a variable or constant. Function references capture no local variables or receivers.

References can be passed, returned and stored in fields, arrays and collections. Each evaluation of `AddressOf` creates a distinct object. Copying a reference preserves its identity. The default value is `Nothing`. Calling through `Nothing` raises the ordinary runtime error for a missing receiver. Each invocation enters the forwarding method and the target function, and the usual call depth, transaction and asynchronous execution rules apply.

### Closures

A `Function` expression creates a value with a [delegate signature](#named-function-references). Its body runs when the caller invokes the value. The names in the first pair of parentheses take their types, in order, from the signature's `Invoke` parameters. The signature also supplies the result type. The ordinary rules for a Function body apply, including the requirement to return a value on every reachable path.

```basic
Delegate Function Fare(zones As Integer) As Integer

Function MakeFare(rate As Integer) As Fare
    Return Function(zones) Captures(rate As Integer) As Fare
        Return zones * rate
    End Function
End Function

Dim adult = MakeFare(120)
Dim child = MakeFare(60)
Print child.Invoke(3)
Print adult.Invoke(3)
```

The two calls print `180` and `360`. Each evaluation of the expression creates a distinct object and copies the listed values at that point. Reassigning an outer variable leaves earlier copies unchanged. A closure created in a loop keeps that iteration's value. Copies remain available for as long as the closure is reachable, including after the enclosing routine returns. Copying the function reference preserves its identity.

`Captures` is required. Use `Captures()` for an empty list. Each entry names a visible variable or parameter and gives the type of the copy. The permitted types are `Integer`, `Integer?`, `Decimal`, `Decimal?`, `Double`, `Boolean`, `String`, `String?`, `DateTime` and `Duration`. Normal assignment conversions apply, so an Integer can supply a Double capture. Parameter and capture names must be unique under case-insensitive comparison.

Each captured name is read-only inside the function. Assignment, shorthand assignment and use as an existing `For` counter are errors. A nested closure must explicitly capture any value it needs from the enclosing function. A named routine or file-level constant remains available under the ordinary name resolution rules. A constant cannot be listed as a capture.

There is no implicit access to enclosing locals, `Me` or `MyBase`. To retain a scalar field or property, first read it into a local and capture that local. Objects, records, arrays and collections cannot be captured. They may still be supplied as arguments where the signature permits them. A generic routine may create a closure, but the closure body cannot use a type parameter of the enclosing routine or class.

The enclosing expression may continue immediately after `End Function`, for example with `.Invoke(3)` or the closing parenthesis of a call that accepts the function as an argument.

### Receiver-style routine calls

A call can pass its first argument before a dot. For example, `text.Len()` is equivalent to `Len(text)`, and `numbers.Append(42)` is equivalent to `ArrayAppend(numbers, 42)`. A receiver-style call evaluates its receiver once, before evaluating the remaining arguments in order. The call uses the routine's existing parameter types, conversions, return type, side effects and error behaviour.

A declared member of the receiver's static type takes precedence over an alternative routine call. When the receiver has no such member, the compiler looks for a visible standalone routine or standard library routine with the selected name. Unqualified standalone routines in the current program or module can be selected in this way. Imported routines continue to use their module qualifiers. The first parameter must accept the receiver's type. Member syntax uses parentheses even for a routine whose only argument is the receiver.

On arrays, the initial `Array` in a standard library routine name is optional in receiver-style syntax. For example, `values.Slice(1, 3)`, `values.Sort()` and `values.Concat(other)` use the same signatures as `ArraySlice`, `ArraySort` and `ArrayConcat`. Both forms remain available. The `Length` property is also available on allocated arrays.

### Asynchronous routines

An `Async(Sender(arguments) As R, Handler)` statement schedules a routine call as a background job. The sender may be a standalone Sub or Function, a module-qualified routine, an instance method or a standard library routine. A parameterless sender may omit its argument list, as in `Async(Sender As R, Handler)`. The call follows ordinary argument checking and method dispatch rules. Its receiver and arguments are evaluated once on the scheduling execution thread, before the sender runs in a separate runtime activation. R is a non-void declared result type. A Function's declared return type must be assignable to R under ordinary assignment rules. A Sub supplies Nothing and therefore requires a result type that accepts Nothing. A successful Function may also return Nothing when its declared return type permits it.

The handler names a standalone routine or a bound class or interface method that accepts exactly one parameter compatible with R. The receiver of a bound handler is evaluated when Async is scheduled, preserving its reference for the completion call. Any value returned by a handler is discarded. Completion handlers use named non-generic routines or methods. Both sender and handler can refer to declarations within compiled modules.

```basic
Function Sender(value As Integer) As Integer
    Return value * 2
End Function

Sub Handler(value As Integer?)
    Print value
End Sub

Async(Sender(21) As Integer?, Handler)
Print "Main program continues"
```

An instance method sender follows the same call syntax, for example `Async(worker.Fetch(21) As Integer?, Handler)`. Generic senders accept explicit and inferred type arguments under the ordinary call rules. Arguments preserve ordinary value and reference semantics. A record argument is copied. A class instance, array or collection argument retains its reference identity, so changes made to a shared object may be visible to concurrent executions. Individual native list and dictionary operations are synchronised. Compound updates to shared data, including read-modify-write expressions, can interleave between workers.

Scheduling does not block execution of the calling program. Completed jobs are processed serially on the calling runtime's execution thread at statement boundaries, including loop iterations. Jobs may finish in a different order from their scheduling. When multiple jobs are ready for delivery, they are processed in scheduling order among those ready jobs. A handler can schedule additional Async jobs. Program completion waits for outstanding jobs and dispatches their handlers before exit. An interactive submission likewise processes outstanding completions before returning to the prompt.

Results follow ordinary assignment and copying rules, including numeric widening and record value semantics. A sender's runtime exception is delivered as a language exception at a completion boundary and retains its original diagnostic location. The corresponding success handler is skipped. Handler errors propagate normally. Failure or cancellation of the calling execution requests cooperative cancellation of outstanding jobs at their execution boundaries. Synchronous host I/O can delay cancellation until it returns. Sender executions share synchronized program input and output with their caller, and input or output order between workers depends on scheduling.

### Timed waiting

`Wait(Sender(arguments) As R, Handler[, timeout])` has the same typed sender and handler binding rules as Async. It starts the sender on a worker and suspends the scheduling execution until that sender completes and its completion handler returns. The handler runs on the scheduling execution thread. Other queued Async completions remain pending until ordinary dispatch resumes.

The timeout defaults to 60 seconds. An explicit timeout may be a positive finite Integer or Double representing seconds, or a positive Duration. A timeout outside the supported runtime range is an error. The deadline covers sender and handler execution. If it expires before the sender completes, the worker is cancelled cooperatively and the handler is suppressed. An expired deadline raises a language exception at the Wait statement. Handler code already executed before timeout retains its effects. A synchronous host operation may delay cooperative cancellation until it returns. An exception from a sender or handler propagates under the normal structured exception rules.

```basic
Wait(Sender(21) As Integer?, Handler, Seconds(10))
Print "The completion handler has returned"
```

### Watching files and directories

`Watch(path, Handler[, timeout][, includeSubdirectories])` calls a handler each time a file changes, or each time an entry inside a directory changes (0.47). The receiver-style form `path.Watch(Handler[, timeout][, includeSubdirectories])` is equivalent. Watch is a statement with no value. It uses the same queue as Async: the program continues, and the handler runs on the calling runtime's execution thread at statement boundaries.

```basic
Dim inbox = HomeDirectory().JoinPath("inbox")

Sub Arrived(path As String)
    If path.FileExists() Then
        Print path.FileName() & " has " & ToStr(path.FileSize()) & " bytes"
    Else
        Print path.FileName() & " has gone"
    End If
End Sub

inbox.Watch(Arrived, Minutes(5))
Print "The program continues while it watches"
```

The handler follows the same binding rules as an Async handler and accepts one parameter compatible with String. It receives the full path of an entry which has been created, changed or deleted, once for each change noticed. Test whether the path still exists before using it. A rename is reported as two paths, one gone and one created. Entries which exist when the watch starts are not reported until they change. Changes made by the program itself, including those made by the handler, are reported too.

The timeout is the total time for which to watch. It may be a positive finite Integer or Double representing seconds, or a positive Duration. The watch ends without an error when that time has passed, after any changes already noticed have been handled. Without a timeout, the watch continues until `StopWatching(path)` is called or the program is stopped, because program completion waits for outstanding watches as it does for Async jobs. StopWatching ends every watch which this execution started on that path and discards changes which have not been handled. It has no effect if there are none.

A watch looks at the size and modification date of each entry about five times a second, and less often if the directory is large or slow to read. It reports a change once the entry has stayed the same between two looks, so a file is normally reported once it has been written. A file which keeps changing is reported about every two seconds. Changes which cancel each other between two looks are not noticed.

Only the entries directly inside a directory are watched, and a subdirectory is reported when it is created or deleted. If the Boolean includeSubdirectories is True, the entries inside its subdirectories are watched as well, at every depth (0.48). It is the last argument, with or without a timeout.

```basic
inbox.Watch(Arrived, True)               ' Until StopWatching(inbox)
inbox.Watch(Arrived, Minutes(5), True)   ' For five minutes
```

A subdirectory which is created or moved into the directory is reported together with everything in it. As with ListFiles, a link to a directory is reported as an entry, but its contents are not watched. A subdirectory which cannot be read for a time keeps its earlier contents until it can. Each look reads the whole tree, so choose a directory which is no larger than you need. For a file, the argument has no effect.

A watched file does not need to exist, but its directory must. If a watched directory is deleted, its entries are reported as deleted and the watch continues in case it returns. An error raised by the handler propagates normally. Watch cannot start within a transaction.

## 7. Classes and objects

```basic
Class Counter
    Private count As Integer
    Public Property Name As String

    Public Sub New(name As String)
        Me.Name = name
    End Sub

    Public Sub Increment(amount As Integer)
        Me.count = Me.count + amount
    End Sub

    Public ReadOnly Property Value As Integer
        Get
            Return Me.count
        End Get
    End Property
End Class

Dim visits = New Counter("Visits")
visits.Increment(15)
Print visits.Value
```

An object is created by evaluating a New expression. Its class must be declared in the program. The runtime allocates distinct instance storage, initialises fields and auto-properties to their default values, and invokes the class constructor. Access to a member is expressed through a receiver followed by a period and the member name.

Each class member has an explicit Public, Protected or Private access modifier. Public members can be accessed by other code. Protected member access is permitted inside the declaring class and its descendants. Private member access is permitted inside the declaring class, including access to another instance of the same class. The member namespace of each class is case-insensitive and unique across fields, properties and routines.

### Fields

A field declares a type and holds independent state in each instance of the class.

```basic
Private count As Integer
```

Fields initialise to their declared type's default. Class routines refer to fields through Me or an explicit object receiver.

### Constructors

A constructor is declared as Sub New. A class can declare one constructor. The caller supplies its arguments in the New expression. A class with no declared constructor has an implicit public constructor requiring zero arguments. Constructors initialise the newly allocated object. A constructor can be called through a New expression or through the special direct-base constructor call described below.

### Methods

Methods use the same Sub and Function syntax as top-level routines, preceded by an access modifier. A method can access the current object via Me and can call other methods using member selection. A method executes with a new local scope on each invocation.

### Properties

An auto-property stores a value of the declared type in each instance. Reading or assigning it uses member selection syntax in the same way as a public field.

```basic
Public Property Name As String
```

A custom property computes or validates its value through a getter and setter.

```basic
Public Property Doubled As Integer
    Get
        Return Me.stored
    End Get
    Set
        Me.stored = Value * 2
    End Set
End Property
```

The getter returns the declared property type. The setter receives an implicit typed local variable named `Value`. Assignment to a property invokes its setter, or stores directly in the auto-property. ReadOnly properties require a getter and cannot be assigned. Writable custom properties require both Get and Set, which may appear in either order. Property accessors share the property's access modifier.

### Reference semantics

Class assignment and argument passing copy the object reference. They do not create a second instance. Each New expression creates a distinct instance. The runtime automatically manages the lifetime of instances.

```basic
Dim first = New Counter("First")
Dim alias = first
Dim second = New Counter("Second")
alias.Increment(3)
Print first.Value
Print second.Value
```

This program prints 3 and 0 on separate lines.

### Single inheritance

A class declaration may specify one direct base class using Inherits. The base class must be a declared class. An inheritance hierarchy must be acyclic. A derived class inherits the fields, properties, methods and implemented interfaces of its ancestors. Access to an inherited member follows the access modifier in the class that declared it.

```basic
Class Vehicle
    Protected name As String

    Protected Sub New(name As String)
        Me.name = name
    End Sub

    Public Overridable Function Describe() As String
        Return Me.name
    End Function
End Class

Class Express Inherits Vehicle
    Public Sub New(name As String)
        MyBase.New(name)
    End Sub

    Public Overrides Function Describe() As String
        Return MyBase.Describe() & " express"
    End Function
End Class

Dim service As Vehicle = New Express("Bath")
Print service.Describe()
```

This program prints Bath express. A derived object can be assigned to a variable, field or property of any base class type, returned from a routine declared to return that base type, and passed to a parameter of that base type. The stored reference continues to identify the original object. Member availability and accessibility are checked against the receiver's declared type.

### Construction of derived objects

All instance fields and auto-properties in the hierarchy receive their type defaults when the object is allocated. The constructor chain then executes in order from the root base class to the most derived class. A virtual call made by a base constructor can therefore invoke a derived override while the derived instance fields still hold their default values.

A derived constructor can explicitly call the direct base constructor using MyBase.New(arguments) as its first statement. The supplied arguments are checked against the direct base constructor's parameter types and count. They may refer to the derived constructor's parameters and call existing top-level routines. Instance references Me and MyBase are unavailable while evaluating these arguments.

If there is no explicit base call, the direct base constructor must be accessible and accept zero arguments. This also applies when the derived class has an implicit public constructor. An inaccessible base constructor or absent required arguments is a static error. New uses the access modifier of the selected constructor. The constructor is available within its declaring class and, if Protected, within derived classes.

### Virtual methods and properties

Public and Protected methods and properties can be marked Overridable. A derived class may supply a replacement implementation marked Overrides. The override must have the same access modifier, name, parameter types and count, and return type as the inherited method. An abstract member is also overridable. For properties, the type and read-only status must agree. An override remains overridable by further descendants.

A regular method or property without Overridable cannot be overridden. Inherited member names cannot be hidden or reused, including names of private members; the constructor name New is separate for each class. Fields cannot be virtual. Private members and constructors cannot use Overridable or Overrides.

Members selected through an ordinary object reference dispatch to the most derived override. This applies to calls within base-class code using Me, calls through a base-typed variable and calls through an interface. The selected implementation sees Me as the same object. The implicit runtime type of the object remains its original concrete class.

A derived instance routine or property accessor can use MyBase.member to deliberately select the member found in its lexical direct base class or that class's ancestors. This bypasses any overriding implementation in the derived class for that selection. MyBase is usable as the direct receiver of member selection only. The normal accessibility rules continue to apply.

A virtual auto-property has separate backing storage for each declaration that supplies an auto-property implementation. If a derived override calls a base property's getter or setter via MyBase, it accesses the base implementation, including the base property's own storage. A direct MyBase selection of an abstract member is invalid because there is no implementation to invoke.

### Interfaces

An Interface declaration defines a named contract consisting of public method and property signatures. Signatures declare parameters, return types and property types. Their implementations are supplied by classes.

```basic
Interface IDisplay
    ReadOnly Property Name As String
    Function Describe() As String
End Interface

Class Station Implements IDisplay
    Public Property Name As String

    Public Sub New(name As String)
        Me.Name = name
    End Sub

    Public Function Describe() As String
        Return "Station: " & Me.Name
    End Function
End Class

Dim place As IDisplay = New Station("Glastonbury")
Print place.Describe()
```

A class can implement several interfaces by listing their names after Implements, separated by commas. A class that also inherits a base class places Inherits before Implements. The compiler verifies every declared contract. Interface methods require compatible public class methods with matching parameter and return types. Interface properties require public properties of the declared type. A writable property can fulfil a read-only interface property contract; a writable contract requires a writable implementation. An inherited public implementation can fulfil a contract. Interfaces implemented by base classes are automatically implemented by descendants.

Interfaces are nominal reference types. Variables, fields, properties, parameters, return values and array elements may have interface types. Their default value is Nothing. A class that explicitly implements an interface, directly or through inheritance, can supply a value for a reference of that interface type. Matching member names alone are insufficient. A New expression requires a concrete class or value type.

Access through an interface reference exposes the members declared or inherited by that interface; the runtime calls the appropriate implementation on the underlying object. The reference shares identity with any class-typed reference to the same object.

### Abstract classes and members

An abstract class is declared using Abstract Class. It can declare fields, constructors, concrete methods and properties, and abstract member signatures. It defines a base type from which concrete classes can inherit. A New expression that names an abstract class is a static error.

```basic
Abstract Class RailVehicle
    Protected label As String

    Protected Sub New(name As String)
        Me.label = name
    End Sub

    Public Abstract Function Seats() As Integer

    Public Function Describe() As String
        Return Me.label & ": " & ToStr(Me.Seats()) & " seats"
    End Function
End Class

Class MultipleUnit Inherits RailVehicle
    Public Sub New(name As String)
        MyBase.New(name)
    End Sub

    Public Overrides Function Seats() As Integer
        Return 216
    End Function
End Class

Dim train As RailVehicle = New MultipleUnit("Three-car unit")
Print train.Describe()
```

The abstract function is a signature without a body. Its implementation is supplied by an override in a descendant. Abstract members can be Public or Protected and can be Sub, Function or Property signatures, including ReadOnly Property. They have no executable body, getter, setter or backing storage. Constructors and fields cannot be abstract.

An abstract subclass can introduce abstract members or retain inherited abstract obligations. An override of an abstract member must be a concrete implementation with the matching signature and access modifier. A concrete class must implement every effective abstract member inherited from its ancestors. These rules apply even if no object of that class is created in the program.

An abstract class can explicitly implement an interface while deferring missing members to its descendants. Any member it does declare that would implement a contract must have a compatible public signature. A class cannot commit to conflicting same-name interface obligations even if it is abstract. The same typed property may satisfy both a read-only and a writable interface contract through a writable implementation. A concrete descendant must fulfil all of the interfaces declared by its class and its ancestors, as well as its inherited abstract members. Abstract methods and properties can participate in ordinary polymorphic dispatch through Me or a reference to the object.

### Interface inheritance

An interface can inherit one or several parent interfaces.

```basic
Interface INamed
    ReadOnly Property Name As String
End Interface

Interface ICapacity
    Function Seats() As Integer
End Interface

Interface ITrain Inherits INamed, ICapacity
    Function Describe() As String
End Interface
```

The effective contract of ITrain consists of its own members and the inherited members of INamed and ICapacity. Interface inheritance is nominal and transitive. A class that implements ITrain implements both parent interfaces. A reference of type ITrain can be assigned directly to INamed or ICapacity because every ITrain object fulfils those contracts. Assigning a reference in the other direction requires a checked cast.

Each parent must be a declared interface. Repeating a parent in the same Inherits list or forming an inheritance cycle is a static error. Multiple paths to a parent form a single inherited contract. Identically typed same-name signatures can be merged, including an identical redeclaration by the child. Conflicting same-name method or property signatures, including differences in property read-only status, are rejected. Parameter names may differ; parameter types, count, return type, and property type and access mode must agree.

Classes must implement the effective member set of every interface to which they commit, subject to the rules for abstract classes. Interface references expose the effective member set of their declared interface.

### Checked reference casts

Cast and TryCast are explicit conversions between class and interface reference types. They preserve object identity and evaluate their operand once.

```basic
Dim general As RailVehicle = New MultipleUnit("Unit")
Dim unit As MultipleUnit = Cast(general, MultipleUnit)

If TryCast(general, MultipleUnit) <> Nothing Then
    Print unit.Describe()
End If
```

The target type is supplied as the second part of the expression. The checker assigns that type to the cast expression. A source typed as Nothing, a class or an interface can be cast to a class or interface. Class-to-class casts require the classes to be related by inheritance. Class-to-interface, interface-to-class and interface-to-interface casts are allowed because a concrete object's dynamic type may fulfil both contracts.

At runtime, the conversion succeeds if the actual object's class is the target class, a descendant of it, or implements the target interface directly or transitively. A successful conversion returns the original reference. If the operand is Nothing, both forms return Nothing. For an incompatible non-null reference, Cast raises a source-located runtime error; TryCast returns Nothing. A successful TryCast expression has the target's static type, including when it evaluates to Nothing.

Scalar conversions continue to use ToInt, ToDbl, ToBool and ToStr. Arrays remain invariant, and casts between array or value types are outside the reference-cast grammar's permitted semantic types.

## 8. Modules and source files

A named module groups type and routine declarations in a single source file. It begins with a Module declaration, optionally imports other modules and ends with End Module. Module declarations may contain classes, interfaces, record types, enumerations, functions and subroutines. All such module declarations are available to importers through qualified names. Class member accessibility follows the existing Public, Protected and Private rules.

For example, a file named Arithmetic.bas can define the following module.

```basic
Module Arithmetic
    Function Twice(value As Integer) As Integer
        Return value * 2
    End Function
End Module
```

An entry program in the same directory can import it.

```basic
Import Arithmetic

Print Arithmetic.Twice(21)
```

This prints 42. Each source file may contain one named module, or it may contain an ordinary entry program. Imports appear before all declarations and executable statements, or immediately after the Module header. Module bodies contain declarations only; executable top-level statements and module-level variables belong in ordinary entry programs. Checking or running a file consisting of a named module validates its declarations and dependencies, and produces no program output from the module itself.

### Import resolution

An import identifies a source file using either a module name or a quoted path.

```basic
Import Arithmetic
Import "lib/vehicles.bas"
```

Import Arithmetic searches the importing file's own directory for Arithmetic.blc first, then Arithmetic.bas, matching filenames case-insensitively. An ambiguous case-insensitive match within either file kind produces a diagnostic. The selected file must declare a module named Arithmetic, with case-insensitive matching. An existing compiled module takes precedence over a source module of the same name. A compiled program cannot be imported as a module. A quoted path refers to that exact source or compiled module file and uses its declared module name as the qualifier. A relative quoted path is resolved against the importing file's directory. A quoted absolute path is also accepted. Source provided directly through the API, standard input or an interactive entry has the process working directory as its base directory.

Each imported file may declare further imports. They resolve relative to that imported file, rather than to the original entry program. The loader traverses the full dependency graph before static checking. Repeated references to the same normalised absolute file path share a single declaration set. Distinct files with the same declared module name and cyclic import graphs produce errors. Files referenced through imports must contain named module declarations, whether as BASIC source or compiled module metadata.

Only explicitly imported modules are visible as qualifiers in each source unit. Dependencies of a module are not automatically imported into its caller. A caller may nevertheless receive objects of other modules' types from exported routines and use those objects through their inferred or declared types. To name those types explicitly in source, the caller imports their declaring modules.

### Qualified references

If no matching local file exists, a named import searches the per-user central compiled-module store and then any packaged compiled modules alongside the runtime. Both locations use case-insensitive matches of the module name with a .blc extension. Ambiguous matches raise a diagnostic. The bundled native names Math, Inference, Map and Credentials resolve to the native runtime when no local module matches. Each source unit must explicitly import the module whose qualified routines it calls. An ordinary entry program with the same filename stem as a bundled module can import that bundled module by name. Quoted imports always resolve the specified file.

The per-user store is %LOCALAPPDATA%\GeoBasic\modules on Windows or $XDG_DATA_HOME/geobasic/modules on Unix systems, with ~/.local/share/geobasic/modules as the Unix fallback. GEOBASIC_MODULE_STORE provides an absolute-path override. The CLI manages valid compiled named modules with install-module, update-module, remove-module and query-modules. Install preserves existing names, Update requires an existing installed name, and Remove accepts the declared module name. Changes that would invalidate existing working installed or packaged modules are rejected. Compiled named dependencies must resolve from the installed module’s destination. Native module names are reserved in the managed store.

Module and declaration names are case-insensitive. A module creates a separate namespace for its type and routine names, so different modules can declare similarly named classes or functions.

```basic
Import Railway
Import Reporting

Dim train As Railway.Train = New Railway.Train("Bath")
Dim fleet = New Railway.IVehicle[2]
fleet[0] = train
Print Reporting.Total(fleet)
```

Use the qualified form ModuleName.DeclarationName wherever a type or module routine can appear, including parameter and return type declarations, class inheritance, interface implementation, interface inheritance, arrays, New expressions and Cast expressions.

Inside a module, its own types and routines are available by their unqualified names. An unqualified routine call resolves within the module, with standard library routines available as a fallback. A similarly named entry-program routine does not alter the meaning of calls within a module. A module can refer to its own namespace explicitly or to directly imported module namespaces. Unqualified name references in a module cannot access declarations belonging only to the entry program.

An in-scope variable or parameter takes priority over a module qualifier in member selection, so an expression such as Railway.Name refers to that variable's member when the variable Railway is available. Otherwise a visible module qualifier takes priority over a same-named enumeration. Qualified type names in type annotations use the module namespace directly.

An enumeration defined in a module can be accessed as ModuleName.EnumName.MemberName. Printing its values produces the fully qualified member name. Printing a class or record value declared in a module displays its qualified type name.

### Module repository

From 0.46, the CLI can install modules by name from the online repository at https://modules.geoshade.uk. The GEOBASIC_MODULE_REPOSITORY environment variable selects another repository. It must be an HTTPS address, or an HTTP address on the same computer. GEOBASIC_MODULE_REPOSITORY_KEY gives the public key of that repository's publisher, and has no effect on the default repository.

| Command | Behaviour |
|---|---|
| search-module pattern | Lists matching modules with their latest version and description. A pattern containing * or ? must match the whole name. Other text matches any part of a name. Matching is case-insensitive |
| search-updates | Lists modules installed from the repository for which it has a newer version |
| install-module name | Installs the latest version of a module that is not in the store |
| update-module name | Replaces an installed module if the repository has a newer version |
| remove-module name | Removes an installed module |

An argument to install-module or update-module that contains a dot, slash, backslash or colon is a compiled file. Any other argument is a module name. The two search commands accept --json.

The repository supplies source code. Installation proceeds in this order, and stops at the first step that fails without changing the store:

1. Every module that the source imports must be installed or part of GeoBasic. Otherwise the error lists the missing modules in the order to install them.
2. The repository's catalogue must hold a valid signature of the module's name, version and SHA-256 checksum. GeoBasic contains the public keys that it accepts.
3. The size and SHA-256 checksum of the downloaded source must match the catalogue.
4. The running version of GeoBasic compiles the source. If this fails, the error gives the compiler's message and the likely cause: an earlier GeoBasic version, or an earlier version of an imported module, than the one the module was checked with.
5. The compiled module passes the same checks as one installed from a file, including that no installed module would stop working.

Versions have three numbers, which are compared in order as integers. The source of each installed repository module is kept in the sources directory of the store, so error locations and the debugger can refer to it. Import resolution does not search that directory. Installing or updating a module from a compiled file discards its repository version, and search-updates then lists it as installed from a file.

### Static checking and diagnostics

Module loading, name resolution, and static type checking are completed for the entire dependency graph before any entry-program statement executes. A missing file, mismatched module declaration, duplicate module name, import cycle or invalid imported declaration terminates checking. Diagnostics identify the importing declaration or the failing source file and its line and column. A runtime error inside an imported routine or member identifies the source in which the operation occurs.

## 9. Formal grammar

The following EBNF describes version 0.53. Keywords in quoted strings are recognised regardless of case. Uppercase EOL and EOF represent the line terminator and end of file. Empty lines may appear between statements, declarations and block delimiters. The lexical token `identifier` excludes reserved keywords. The type checker imposes the additional constraints listed in earlier sections. Type, And, Or, Not, In and Get are also recognised contextually as member names after a dot. Select and Case are recognised contextually in selectStatement and remain valid identifiers. At the start of a statement in a Case body, Case begins the next clause. Const, Exit, Continue and ElseIf are also recognised contextually and remain valid identifiers. Const begins a declaration when an identifier follows it. Exit and Continue begin a statement when a word or the end of the line follows. At the start of a statement, ElseIf followed by `(`, `.`, `[`, `=` or a shorthand operator begins a clause only if Then occurs later on the line.

Delegate begins a declaration when followed by Function. AddressOf begins a function reference when followed by an identifier. Captures introduces the capture list of an anonymous Function. All three words remain available as identifiers elsewhere.

```ebnf
program       = ( ordinaryProgram | module ), EOF ;
ordinaryProgram = { EOL }, { import | EOL },
                { declarationUnit | statement | EOL } ;
module        = { EOL }, "Module", identifier, EOL,
                { import | EOL }, { declarationUnit | EOL },
                "End", "Module", EOL ;
import        = "Import", ( identifier | stringLiteral ), EOL ;
declarationUnit = class | interface | delegate | record | enumeration | routine | constant, EOL ;
delegate      = "Delegate", "Function", identifier, parameters, "As", type, EOL ;
constant      = "Const", identifier, [ "As", type ], "=", expression ;
record        = "Type", identifier, EOL, { field | EOL },
                "End", "Type", EOL ;
enumeration   = "Enum", identifier, EOL, { enumMember | EOL },
                "End", "Enum", EOL ;
enumMember    = identifier, [ "=", [ "+" | "-" ], integerLiteral ], EOL ;
class         = [ "Abstract" ], "Class", identifier, [ typeParameters ], [ "Inherits", type ],
                [ "Implements", type, { ",", type } ], EOL,
                { member | EOL }, "End", "Class", EOL ;
interface     = "Interface", identifier, [ typeParameters ], [ "Inherits", type, { ",", type } ], EOL,
                { interfaceMember | EOL }, "End", "Interface", EOL ;
interfaceMember = [ "Public" ], signature, EOL ;
signature     = "Sub", identifier, [ typeParameters ], parameters
              | "Function", identifier, [ typeParameters ], parameters, "As", type
              | [ "ReadOnly" ], "Property", identifier, "As", type ;
member        = access, ( field | [ virtual ], ( property | routine )
              | "Abstract", signature, EOL ) ;
virtual       = "Overridable" | "Overrides" ;
access        = "Public" | "Private" | "Protected" ;
field         = identifier, "As", type, EOL ;
property      = [ "ReadOnly" ], "Property", identifier, "As", type, EOL,
                [ ( getBlock, [ setBlock ] | setBlock, getBlock ),
                  "End", "Property", EOL ] ;
getBlock      = "Get", EOL, block, "End", "Get", EOL ;
setBlock      = "Set", EOL, block, "End", "Set", EOL ;
routine       = "Sub", ( identifier | "New" ), [ typeParameters ], parameters, EOL,
                block, "End", "Sub", EOL
              | "Function", identifier, [ typeParameters ], parameters, "As", type, EOL,
                block, "End", "Function", EOL ;
parameters    = "(", [ parameter, { ",", parameter } ], ")" ;
parameter     = identifier, "As", type ;
type          = qualifiedName, [ typeArguments ], [ "?" ], [ "[", "]" ] ;
typeParameters = "(", "Of", typeParameter, { ",", typeParameter }, ")" ;
typeParameter = identifier, [ "As", ( constraint | "{", constraint, { ",", constraint }, "}" ) ] ;
constraint    = type | "Class" | "Structure" | "New" ;
typeArguments = "(", "Of", type, { ",", type }, ")" ;
qualifiedName = identifier, [ ".", identifier ] ;

block         = { statement | EOL } ;
statement     = simple, EOL | ifStatement | selectStatement | whileStatement | forStatement | forEachStatement | tryStatement | transactionStatement ;
simple        = declaration | constant | assignment | print | return | throw | exit | continue | callStatement | asyncStatement | waitStatement ;
declaration   = "Dim", identifier, [ "As", type ], [ "=", expression ] ;
assignment    = [ "Let" ], target, ( "=" | "+=" | "-=" | "*=" | "/=" | "&=" ), expression ;
target        = identifier | memberExpression | indexExpression ;
print         = "Print", expression ;
return        = "Return", [ expression ] ;
throw         = "Throw", [ expression ] ;
exit          = "Exit", ( "For" | "While" ) ;
continue      = "Continue", ( "For" | "While" ) ;
asyncStatement = "Async", "(", asyncSender, "As", type, ",", asyncHandler, ")" ;
waitStatement  = "Wait", "(", asyncSender, "As", type, ",", asyncHandler, [ ",", expression ], ")" ;
asyncSender   = callExpression | qualifiedName | memberExpression ;
asyncHandler  = qualifiedName | memberExpression ;
callStatement = callExpression ;
ifStatement   = "If", expression, "Then", EOL, block,
                { ( "ElseIf" | "Else", "If" ), expression, "Then", EOL, block },
                [ "Else", EOL, block ], "End", "If", EOL ;
selectStatement = "Select", "Case", expression, EOL, { EOL },
                ( caseClause, { caseClause }, [ caseElse ] | caseElse ),
                "End", "Select", EOL ;
caseClause    = "Case", expression, { ",", expression }, EOL, block ;
caseElse      = "Case", "Else", EOL, block ;
whileStatement = "While", expression, EOL, block, "End", "While", EOL ;
forStatement  = "For", identifier, [ "As", type ], "=", expression,
                "To", expression, [ "Step", expression ], EOL,
                block, "Next", [ identifier ], EOL ;
forEachStatement = "For", "Each", identifier, [ "As", type ], "In", expression, EOL,
                block, "Next", [ identifier ], EOL ;
tryStatement  = "Try", EOL, block, ( catchBlock, [ finallyBlock ] | finallyBlock ),
                "End", "Try", EOL ;
transactionStatement = "Transaction", EOL, block, "End", "Transaction", EOL ;
catchBlock    = "Catch", [ identifier, [ "As", "Exception" ] ], EOL, block ;
finallyBlock  = "Finally", EOL, block ;

expression    = disjunction ;
disjunction   = conjunction, { "Or", conjunction } ;
conjunction   = comparison, { "And", comparison } ;
comparison    = concatenate, { comparisonOp, concatenate } ;
comparisonOp  = "=" | "<>" | "<" | ">" | "<=" | ">=" ;
concatenate   = sum, { "&", sum } ;
sum           = product, { ( "+" | "-" ), product } ;
product       = unary, { ( "*" | "/" | "\" | "Mod" ), unary } ;
unary         = ( "+" | "-" | "Not" ), unary | postfix ;
postfix       = primary, { "." , ( identifier | "New" ) | [ typeArguments ], arguments | index } ;
primary       = literal | identifier | "Me" | "MyBase" | functionReference | closure
              | "New", qualifiedName, [ typeArguments ], ( arguments | index ) | cast | "(", expression, ")" ;
functionReference = "AddressOf", qualifiedName, "As", qualifiedName ;
closure       = "Function", "(", [ identifier, { ",", identifier } ], ")",
                "Captures", parameters, "As", qualifiedName, EOL, block, "End", "Function" ;
cast          = ( "Cast" | "TryCast" ), "(", expression, ",", type, ")" ;
index         = "[", expression, "]" ;
arguments     = "(", [ expression, { ",", expression } ], ")" ;
literal       = integerLiteral | doubleLiteral | decimalLiteral | stringLiteral | textWithValues
              | "True" | "False" | "Nothing" ;

identifier    = identifierStart, { identifierPart } ;
identifierStart = letter | "_" ;
identifierPart  = letter | identifierDigit | "_" ;
integerLiteral  = digits ;
decimalLiteral  = digits, [ ".", digits ], ( "D" | "d" ) ;
doubleLiteral   = ( digits, ".", digits | ".", digits ),
                  [ exponent ]
                | digits, exponent ;
exponent      = ( "e" | "E" ), [ "+" | "-" ], digits ;
digits        = digit, { digit } ;
digit         = "0" | "1" | "2" | "3" | "4" | "5"
              | "6" | "7" | "8" | "9" ;
stringLiteral = quote, { nonQuoteCharacter | quote, quote }, quote ;
textWithValues = "$", quote, { textCharacter | "{", expression, "}" }, quote ;
textCharacter = plainCharacter | quote, quote | "{", "{" | "}", "}" ;
```

The lexical grammar uses Unicode letters for letter and Unicode decimal digits for identifierDigit. The quote terminal is U+0022. A nonQuoteCharacter is any character except a quotation mark or line terminator. A plainCharacter is any nonQuoteCharacter except a brace. In textWithValues, no space may separate the `$` from the quote, and the whole literal is on one line. Integer, Double and Decimal literal range constraints apply after parsing.

Here memberExpression, callExpression and indexExpression are postfix expressions terminating in a member selection, a call and an index respectively. End-of-file may substitute for the last EOL. Routine declarations are permitted at top level and as class members; constructors require class scope. MyBase and the reserved member name New are subject to the base access and constructor restrictions in Section 7. Dim requires a type or initializer. The type checker restricts assignment targets, constructor calls, use of Me, property modes and return statements.

## 10. Standard library

The built-in routines are available by name in every scope. If a program declares a top-level routine with the same name, that routine takes precedence. All library calls participate in static argument and return-type checking. Invalid conversion values, invalid ranges and file or input failures are reported at the call site. FileExists is a Boolean probe that returns False for absent, invalid or inaccessible paths.

### Strings

Character positions and lengths count UTF-16 code units, matching the underlying String representation. Mid and InStr positions are one-based, consistent with BASIC string conventions. Array indices remain zero-based.

| Routine | Signature | Behaviour |
|---|---|---|
| Len | (String or T[]) → Integer | String length or allocated array length |
| Left | (String, Integer) → String | First N code units |
| Right | (String, Integer) → String | Last N code units |
| Mid | (String, Integer, Integer) → String | Substring at the given start and length |
| Trim | (String) → String | Removes leading and trailing whitespace |
| UCase, LCase | (String) → String | Culture-independent upper or lower case |
| InStr | (String, String) → Integer | First ordinal match position, or 0 |
| InStrAny | (String, String, Integer) → Integer | First position of any specified UTF-16 code unit at or after the one-based start, or 0 |
| InStrNotAny | (String, String, Integer) → Integer | First position of a UTF-16 code unit outside the specified set at or after the one-based start, or 0 |
| Replace | (String, String, String) → String | Replaces every ordinal occurrence |
| URLEncode | (String) → String | Percent-encodes text for one part of a URL (0.47) |
| URLDecode | (String) → String | Decodes percent-encoded text (0.47) |
| CharCode | (String) → Integer | Numeric value of a single UTF-16 code unit |
| CharFromCode | (Integer) → String | Creates a String containing a single UTF-16 code unit |
| CharIsLetter | (String) → Boolean | Tests whether a code unit is a Unicode letter |
| CharIsDigit | (String) → Boolean | Tests whether a code unit is a Unicode decimal digit |
| CharIsWhitespace | (String) → Boolean | Tests whether a code unit is Unicode whitespace |

A requested substring length must be non-negative. Left and Right clamp length to the available text. Mid requires a start of at least 1 and clamps its length to the remaining text; a start beyond the end returns an empty string. InStr returns 1 for an empty search string. InStrAny and InStrNotAny require a start of at least 1. Both return 0 when the start is beyond the text or no qualifying code unit exists. For an empty character set, InStrAny returns 0 and InStrNotAny returns the start if it is within the text. Replace requires a nonempty search string. Len on a Nothing array reference is a runtime error.

CharFromCode accepts an Integer in the range 0–65535 and returns the corresponding UTF-16 code unit. CharCode and the three classification routines require a String containing exactly one UTF-16 code unit. They support individual surrogate code units, which are neither letters, decimal digits nor whitespace. These routines perform no file operations.

URLEncode encodes text as UTF-8 and leaves only unreserved characters unchanged: the letters A to Z in either case, the digits 0 to 9, hyphens, full stops, underscores and tildes. Every other byte becomes a percent sign and two upper-case hexadecimal digits, so a space becomes `%20`. The characters which separate the parts of a URL are encoded too. Encode each path name, query name and query value before joining them. Text containing an unpaired surrogate is an error.

URLDecode decodes each percent escape once and accepts hexadecimal digits in either case. A percent sign without two hexadecimal digits after it, or escapes which are not valid UTF-8, are errors. URLDecode leaves a plus sign unchanged, as it is an ordinary character in a path. Web forms write a space as a plus sign, so decode their text with `text.Replace("+", " ").URLDecode()`. Divide a path or query string into its parts before decoding them.

```basic
Dim place = "Bath & Wells"
Dim address = "https://example.com/stations/" & place.URLEncode()
Print address                          ' https://example.com/stations/Bath%20%26%20Wells
Print URLDecode("Bath%20%26%20Wells")  ' Bath & Wells
```

URLEncode does not make a name safe to use as a path. It leaves `..` unchanged, and decoded text can contain slashes. Check names which come from outside the program.

### Pattern matching

GeoBasic 0.49 provides these routines without an import. They accept receiver-style calls on the input text.

| Routine | Result |
|---|---|
| `RegexMatch(text As String, pattern As String [, ignoreCase As Boolean])` | `RegexMatchResult` for the first match anywhere in the text, or `Nothing` |
| `RegexReplace(text As String, pattern As String, replacement As String [, ignoreCase As Boolean])` | The text with all non-overlapping matches replaced |
| `GlobMatch(text As String, pattern As String [, ignoreCase As Boolean])` | `Boolean` indicating whether the pattern matches the entire text |

RegexMatch and RegexReplace use .NET regular expressions. Use `.` for one character other than a newline, `*` or `+` to repeat the preceding expression, `[A-Z]` for a character class, and `(?<name>...)` for a named capture. `\A` and `\z` anchor the match to the start and end of the entire input. Matching is case-sensitive by default. Passing True uses culture-invariant case matching. An inline regular expression option can change the case setting for all or part of its pattern.

RegexMatchResult is an immutable reference type. Its read-only Value is the whole match. Index is a zero-based UTF-16 offset, and Length counts UTF-16 code units. GroupCount includes group 0, which is the whole match. `Group(number As Integer)` and `Group(name As String)` return `String?`. An absent or unmatched group returns Nothing, while a participating empty group returns an empty String. Group names are case-sensitive. A repeated group returns its last capture. Explicit group numbers in .NET patterns can leave gaps, so GroupCount counts groups and does not give the highest number. A successful empty match has Length 0 and is distinct from a search that returns Nothing.

`RegexReplace` expands `$0` and `$&` to the whole match, `$1` and other decimal group numbers to their captured text, and `${name}` to a named capture. Braces also delimit group numbers, as in `${1}20`. Use `$$` for a literal dollar sign. An unmatched group contributes an empty string. A reference to an unknown group or an unclosed brace raises a runtime exception. Other dollar sequences are literal. When there is no match, the original text is returned.

`GlobMatch` is a simple wildcard test. `*` matches any number of code units, including zero, and `?` matches one UTF-16 code unit. A backslash escapes the next character. Other characters are literal. Matching does not treat path separators specially. Case-insensitive matching is ordinal. An empty pattern matches only empty text.

The routines permit up to 1,048,576 UTF-16 code units of input and 4,096 for the pattern. RegexReplace permits up to 16,384 in its replacement template and 4,194,304 in its output. Each regex search has a 100 ms evaluation timeout and the replacement loop has a one-second budget. GlobMatch limits the product of the input length plus one and pattern length plus one to 32,000,000. A malformed regex or an exceeded limit raises a runtime exception. The routines operate on in-memory text and may be called within Transaction.

### Explicit conversion

| Routine | Accepted arguments | Result |
|---|---|---|
| ToDecimal | Integer, String, Decimal or Decimal? | Decimal |
| ToInt | Integer, Integer?, Double, Decimal, Boolean, String, String? or Enum | Integer |
| ToDbl | Integer, Integer?, Double, Decimal, Boolean, String or String? | Double |
| ToBool | Integer, Integer?, Double, Boolean, String or String? | Boolean |
| ToStr | Integer, Integer?, Double, Decimal, Boolean, String, String?, Enum, DateTime or Duration | String |

ToInt truncates a finite Double towards zero and checks that the result fits Integer. It parses signed whole-number strings and returns an enum member's declared numeric value. ToDbl parses finite floating-point strings. Numeric parsing uses a culture-independent decimal representation. ToInt and ToDbl convert Boolean False to 0 and True to 1. ToBool converts finite numeric zero to False and nonzero to True; string inputs must contain True or False, case-insensitively. ToStr produces culture-independent number text, True or False, the original string, the qualified enum member, an ISO UTC date/time string or an invariant constant duration string. Unsupported conversions and out-of-range values are errors.

### Optional values

| Routine | Signature | Behaviour |
|---|---|---|
| ValueOr | (String?, String) → String | The text, or the second argument if it is Nothing (0.48) |
| ValueOr | (Decimal?, Decimal) → Decimal | The number or the fallback when it is Nothing. Both expressions are evaluated. |
| ValueOr | (Integer?, Integer) → Integer | The number, or the second argument if it is Nothing (0.48) |

ValueOr turns a String? or Integer? into a String or Integer that is always available. The first argument may also be a plain String or Integer. An empty String and zero are values, so the default does not replace them.

```basic
Dim operator = Environment("TIMETABLE_OPERATOR").ValueOr("Great Western")
Dim platforms As Integer[]
Print ValueOr(ArrayLen(platforms), 0)
```

Both arguments are calculated before the call, including a default that is not used. When a String? or Integer? is given where a String or number is needed, the compiler's message recommends ValueOr.

### Mathematics

Number in this table denotes Integer or Double.

| Routine | Signature | Behaviour |
|---|---|---|
| Abs | (Number) → Number | Absolute value, preserving type |
| Min, Max | (Number, Number) → Number | Smaller or larger value respectively |
| Sqrt | (Number) → Double | Square root of a non-negative value |
| Round | (Decimal [, Integer]) → Decimal | Scale 0 through 28, default 0. Ties round to even. |
| FormatNumber | (Decimal, String) → String | Invariant display. Fixed-place formatting rounds midpoint ties away from zero. |
| Round | (Number) → Double | Nearest whole number, ties towards the even integer |
| Round | (Number, Integer) → Double | Nearest number with 0 to 15 decimal places, ties towards the even digit (0.48) |
| Floor, Ceiling | (Number) → Double | Round down or up to a whole number |
| FormatNumber | (Number, String) → String | Text for a number in the given format (0.48) |
| RandomInteger | (Integer, Integer) → Integer | Random whole number from the first argument to the second, both included (0.48) |
| RandomDouble | () → Double | Random number from 0 up to, but not including, 1 (0.48) |
| RandomBytes | (Integer) → BinaryData | The given number of random bytes, up to 268,435,456 (0.48) |

Min and Max return Integer when both operands are Integer and Double otherwise. Integer absolute-value overflow and square roots of negative values or NaN produce errors.

FormatNumber accepts the standard and custom numeric formats of .NET. The result is the same on every computer, whatever its regional settings:

| Call | Result |
|---|---|
| `FormatNumber(1234.5, "N2")` | `1,234.50` |
| `FormatNumber(1234.5, "0.00")` | `1234.50` |
| `FormatNumber(7, "000")` | `007` |
| `FormatNumber(0.256, "P1")` | `25.6 %` |
| `FormatNumber(255, "X")` | `FF` |

A format that does not suit the number, such as `X` for a Double, is an error. FormatNumber rounds a digit that is exactly halfway away from zero, and Round moves it to the even digit, so `FormatNumber(2.5, "0")` returns `3` and `Round(2.5)` returns 2. Use Round for a value in a calculation and FormatNumber for text. A Double holds most decimal fractions approximately, so a value which looks halfway may be slightly above or below.

```basic
Dim dice = RandomInteger(1, 6)
Dim fare = 48.7625
Print Round(fare, 2)
Print "Fare: " & fare.FormatNumber("0.00")
Dim key = RandomBytes(32)
```

The random routines use the secure generator of the operating system, so their values are suitable for passwords, keys and tokens. Every whole number in the range of RandomInteger is equally likely. There is no seed, and a sequence cannot be repeated. A minimum greater than the maximum is an error. The random routines may be called within Transaction, and a rollback does not return a value for reuse.

### Optional Math module

`Import Math` enables the bundled mathematics and statistics library within the importing source unit. Calls are qualified with `Math.`. Named imports follow the normal local-module lookup rules and use the bundled implementation when no matching file is found. The library requires no separate GeoBasic source file and is available to source and compiled programs. Its routines are pure and may execute within Transaction blocks.

In the following tables, Number means Integer or Double and Sample means `Integer[]`, `Double[]`, `List(Of Integer)` or `List(Of Double)`. Every routine returns Double unless its signature specifies another type. Angles are expressed in radians.

| Routine | Arguments | Behaviour |
|---|---|---|
| Pi, E, Tau | () | Mathematical constants |
| Sqrt, Abs | (value As Number) | Square root and absolute value |
| Floor, Ceiling, Round, Truncate | (value As Number) | Rounding down, up, to nearest even on ties, and towards zero |
| Min, Max | (a As Number, b As Number) | Smaller or larger scalar argument |
| Sin, Cos, Tan, Asin, Acos, Atan | (value As Number) | Trigonometric and inverse trigonometric functions |
| Atan2 | (y As Number, x As Number) | Four-quadrant arctangent |
| Sinh, Cosh, Tanh | (value As Number) | Hyperbolic functions |
| Exp, Expm1 | (value As Number) | Exponential and accurate exp(value) − 1 |
| Log, Log1p, Log10, Log2 | (value As Number) | Natural logarithm, accurate log(1 + value), base-10 and base-2 logarithms |
| Hypot | (a As Number, b As Number) | Euclidean norm of two components |
| Pow | (base As Number, exponent As Number) | Real power |
| Root | (value As Number, degree As Integer) | Real nth root with positive degree up to 2147483647 |
| Clamp | (value As Number, minimum As Number, maximum As Number) | Restricts a value to the closed interval |
| Degrees, Radians | (value As Number) | Radians to degrees, or degrees to radians |
| Erf, Erfc | (value As Number) | Error function and complementary error function |
| Gamma, LogGamma | (value As Number) | Gamma function and natural logarithm of Gamma |
| Beta | (a As Number, b As Number) | Beta function |

Gamma is defined away from the nonpositive integer poles. LogGamma and Beta require positive arguments. Log requires a positive argument, Log1p an argument greater than −1, and Asin and Acos arguments between −1 and 1. Root supports negative inputs for odd degrees. All calls require finite numeric arguments and a finite result. Values below the representable magnitude may round to zero.

| Routine | Arguments | Behaviour |
|---|---|---|
| Sum, Mean | (values As Sample) | Total and arithmetic mean |
| Minimum, Maximum | (values As Sample) | Extremal observations |
| Median | (values As Sample) | Median |
| Quantile | (values As Sample, probability As Number) | Inclusive linearly interpolated quantile, probability from 0 to 1 |
| Percentile | (values As Sample, percentile As Number) | The same quantile using 0 to 100 |
| Variance, StdDev | (values As Sample) | Sample variance and standard deviation with divisor n − 1 |
| PopulationVariance, PopulationStdDev | (values As Sample) | Population variance and standard deviation with divisor n |
| Skewness, Kurtosis | (values As Sample) | Bias-corrected sample skewness and excess kurtosis |
| GeometricMean, HarmonicMean | (values As Sample) | Means of strictly positive observations |
| Covariance, PopulationCovariance | (x As Sample, y As Sample) | Sample and population covariance |
| Correlation | (x As Sample, y As Sample) | Pearson correlation coefficient |
| Dot | (x As Sample, y As Sample) | Sum of elementwise products |
| Slope, Intercept | (x As Sample, y As Sample) | Ordinary least squares coefficients for y on x |
| LinearRegression | (x As Sample, y As Sample) → Double[] | Slope, intercept and R-squared at indices 0, 1 and 2 |

Collections must be non-null and contain finite values. Sum and Dot return zero for empty collections. Other routines require at least one observation. Sample variance, sample covariance, correlation and regression require at least two observations. Skewness requires at least three and Kurtosis at least four, with nonzero variance in both cases. All paired collections must have equal lengths. Correlation requires nonconstant observations in both collections, while regression requires nonconstant x observations. A constant y has zero slope and R-squared 1. Quantile and Median use inclusive interpolation (R type 7) and leave the supplied collection's order unchanged.

The implementation takes a private numeric snapshot, using direct unboxed access for compact arrays. Integer totals and integer dot products accumulate exactly before conversion to Double, with extended precision for large intermediate results. Double sums use compensated summation and an exact binary fallback when an intermediate total exceeds the finite range. Variance, covariance, standard deviation and higher moments centre and scale observations before combining them. These operations preserve small differences between large Integer observations and reduce overflow and cancellation errors. Results remain subject to Double representability and rounding.

| Routine | Arguments | Behaviour |
|---|---|---|
| Factorial | (n As Integer) → Integer | Exact n! |
| Permutations | (n As Integer, k As Integer) → Integer | Ordered selections of k from n |
| Combinations | (n As Integer, k As Integer) → Integer | Unordered selections of k from n |
| NormalPdf, NormalCdf | (value As Number [, mean As Number, standardDeviation As Number]) | Normal density and cumulative probability |
| NormalQuantile | (probability As Number [, mean As Number, standardDeviation As Number]) | Inverse normal cumulative probability |
| StudentTPdf, StudentTCdf | (value As Number, degreesOfFreedom As Number) | Standard Student-t density and cumulative probability |
| ChiSquarePdf, ChiSquareCdf | (value As Number, degreesOfFreedom As Number) | Chi-square density and cumulative probability |
| BinomialPmf, BinomialCdf | (k As Integer, n As Integer, probability As Number) | Binomial probability at k and cumulative probability through k |
| PoissonPmf, PoissonCdf | (k As Integer, rate As Number) | Poisson probability at k and cumulative probability through k |

Combinatorial arguments must satisfy 0 ≤ k ≤ n, with n nonnegative. A count outside the Integer range raises an overflow error. Normal distribution parameters default to mean 0 and standard deviation 1 when omitted; a supplied standard deviation must be positive. NormalQuantile accepts probabilities strictly between 0 and 1. The degrees of freedom are positive and at most 2147483647. The binomial trial count and Poisson rate are nonnegative and at most 2147483647; Poisson counts may not exceed 2147483647. Probability parameters for the binomial distribution lie between 0 and 1, inclusive. Probability and density outside a distribution's support are zero, with cumulative probabilities reaching one above finite support. Special functions and distribution algorithms use [Math.NET Numerics](https://mathnet.github.io/mathnet-numerics/), with direct complementary-error-function evaluation of normal tails.

### Input, files and dates

| Routine | Signature | Behaviour |
|---|---|---|
| ReadLine | () → String | Reads one line from program input |
| ReadText | (String) → String | Reads a text file |
| WriteText | (String, String) → Sub | Creates or replaces a UTF-8 text file |
| FileExists | (String) → Boolean | Tests whether a file exists |
| FullPath | (String [, String]) → String | Resolves an absolute path against the current working directory or a supplied absolute base directory |
| ModuleFile | (String) → String | Locates a compiled module in the central or packaged module store, or returns an empty string |
| CheckFile | (String) → Sub | Checks a source or compiled file without executing it |
| CompileFile | (String, String) → Sub | Compiles a source file to bytecode without executing it |
| Today | () → String | Local date in yyyy-MM-dd form |
| Now | () → String | UTC date and time in ISO 8601 round-trip form |

ReadLine excludes the line terminator and reports an error at end of input. When the CLI reads program source from standard input using run -, the program input is at end of input after loading the source. ReadText reads UTF-8 by default, with recognition of a Unicode byte-order mark. WriteText encodes the complete string as UTF-8 without a byte-order mark before opening the output file; invalid Unicode sequences produce an error. Relative paths are resolved against the process working directory. FullPath performs the operating system's path resolution without checking whether a file exists and may be called within Transaction. Its optional second argument is a fully qualified base directory. Today and Now return formatted Strings.

CheckFile(path) checks a source or compiled file and resolves its imports using the normal compiler rules. CompileFile(sourcePath, outputPath) compiles a .bas program or named module to the specified .blc file using the same compiler as the CLI. Both routines have no return value. Neither runs the target program, and compilation replaces an existing output only after successful encoding. Compiler diagnostics raised by either routine retain the original source file, line and column in the caught Exception. I/O errors are reported as language exceptions at the call site. Both routines perform file operations and are excluded from Transaction blocks.

### Program arguments and exit code

| Routine | Signature | Behaviour |
|---|---|---|
| Arguments | () → String[] | The words that follow the program name on the command line (0.48) |
| SetExitCode | (Integer) → Sub | Sets the exit code, from 0 to 255, for when the program ends (0.48) |

```basic
Dim words = Arguments()
If words.Length = 0 Then
    Print "Give the name of a timetable file."
    SetExitCode(2)
Else
    For Each line In ReadLines(words[0])
        Print line
    Next line
End If
```

For `geobasic run report.bas "march timetable.csv" --quiet`, Arguments returns `march timetable.csv` and `--quiet`. Everything after the program name belongs to the program, including words that begin with a hyphen. The terminal removes the quotation marks and may expand patterns such as `*.csv` before the program starts. A [standalone executable](#standalone-executables) receives all of its arguments. Without arguments, and in an interactive session, the array is empty. Each call returns a new array. Any module that a program imports can read the arguments. Other users of the computer may be able to see them while the program runs, so do not pass a secret in this way.

SetExitCode does not stop the program. The last call decides the code, which another program or a scheduled task can test. By custom, 0 means success. A program that never calls SetExitCode ends with 0. An error that no Catch handles ends the program with 1, whatever code was set. A value outside the range is an error. SetExitCode cannot be used within Transaction, because the code cannot be rolled back. In an interactive session, the code applies when the session ends.

### Running another program

| Routine | Signature | Behaviour |
|---|---|---|
| RunProgram | (String [, String[] [, Duration or Number]]) → ProgramResult | Runs a program with the given arguments, waits for it to end and returns what it wrote (0.48) |

ProgramResult is an immutable native reference type. Its default value is Nothing, and it cannot be constructed directly. It has the following read-only members.

| Member | Type | Meaning |
|---|---|---|
| ExitCode | Integer | Exit code with which the program ended |
| Output | String | Text which the program wrote to standard output |
| ErrorOutput | String | Text which the program wrote to standard error |

```basic
Dim result = RunProgram("git", Split("status --short", " "), Seconds(10))
If result.ExitCode = 0 Then
    Print result.Output
Else
    Print $"git ended with {result.ExitCode}: {result.ErrorOutput}"
End If
```

A name on its own is looked for in the directories of the PATH variable, and never in the current directory. To run a program that is not in PATH, give its path, such as `./tool` or `C:\Tools\tool.exe`. A relative path starts from the current directory. On Windows, the extension `.exe` or `.com` can be left out.

RunProgram does not use a shell. Each element of the array reaches the program as one argument exactly as written, so a file name with spaces needs no quotation marks, and characters such as `|`, `>` and `*` have no special meaning. For the same reason, commands that belong to a shell, such as `dir` on Windows, are not programs. Windows batch files are refused, because Windows can read their arguments as commands. To run one, or a shell command, run `cmd` on Windows or `sh` on Linux, and never put text from an untrusted source in its arguments. On Windows, `cmd` also sees the quotation marks which the system needs around an argument that contains a space.

The child starts in the current directory and inherits the host environment with this execution's [environment overrides](#environment-variables) applied. That environment can contain secrets. RunProgram uses the host's PATH to find a bare executable name even when the environment passed to the child contains a different PATH. Its standard input receives end-of-file. Output is returned as UTF-8 text, with the Windows system code page used if the bytes are not valid UTF-8.

The time limit is a positive Duration or a positive number of seconds, and is 60 seconds if it is left out. RunProgram raises an exception at the deadline, or when either output exceeds 64 MiB. If the child is still running, GeoBasic asks the operating system to stop it and its process tree. A descendant that outlives an exited child can keep an output pipe open until the deadline and can survive it. Have a worker wait for its own subprocesses or let them close their inherited pipes before the worker exits. RunProgram also raises an exception if the program cannot be found or started. An exit code other than 0 is not an exception, so test ExitCode.

RunProgram blocks the calling execution. `Wait(RunProgram("git", words) As ProgramResult, Finished)` delivers the result to Finished before the program continues. `Async(RunProgram("git", words) As ProgramResult, Finished)` lets the program continue while the child runs. Cancelling that worker stops the child if it is still running. RunProgram cannot be used within Transaction.

Only a program can use RunProgram. A module that calls it is refused when it is checked or compiled, so importing a module cannot start other programs without the importing program showing it. A module may accept or return a ProgramResult.

For a batch exchange, pass the path of a JSON request file as one array element. Have the child write one UTF-8 JSON response to standard output, diagnostics to standard error, and a nonzero exit code when it fails. Inspect ExitCode and ErrorOutput before parsing Output with ParseJson. Both streams are collected while the child runs so a full pipe cannot stop it. GeoBasic delivers the complete result when the child exits and its pipes close. Async lets the caller keep working during that time and calls its handler on the scheduling execution. This interface has no stream of output events or interactive standard input.

### Environment variables

| Routine | Signature | Behaviour |
|---|---|---|
| Environment | (String) → String? | Value of the named environment variable, or Nothing if it is not set (0.47) |
| Environment | (String, String) → String | Value of the named environment variable, or the second argument if it is not set (0.47) |
| SetEnvironment | (String, String?) → Sub | Sets a variable in this GeoBasic execution, or removes it when the value is Nothing (0.49) |

Environment first looks for a value set by this execution, then reads the host environment at the time of the call. A variable removed by SetEnvironment stays absent even if it exists on the host. An empty string remains a present value. The compilers record only the calls, so a compiled program or linked executable never contains a value that was set while it was compiled. Use Environment to supply API keys and passwords without writing their values in source files.

```basic
Dim key = Environment("TIMETABLE_KEY")
If key = Nothing Then
    Throw New Exception("Set the TIMETABLE_KEY environment variable.")
End If
Dim authorization = HttpBearerAuth(ToStr(key))
Dim port = ToInt(Environment("TIMETABLE_PORT", "8080"))
```

The form with one argument returns String?, which must be converted before use as a String. Compare the result with Nothing first, because ToStr converts Nothing to the text `Nothing`, or use [ValueOr](#optional-values). A variable that is set to an empty value returns an empty String in both forms, and the default does not replace it.

Names ignore case on Windows and are case-sensitive on other systems. A name that is empty, or that contains an equals sign or null character, is an error. A value for SetEnvironment cannot contain a null character. Validation errors omit the value.

The entry program can call SetEnvironment outside Transaction. Its Wait and Async workers share the same environment. Each child launched with RunProgram receives a snapshot of the overrides when GeoBasic prepares its launch. Later changes cannot affect that child. The overrides last for the current run, or until an interactive session is reset or closed. GeoBasic preserves the host environment and uses it for its own module and toolkit configuration.

Environment may be called by imported modules and within Transaction. The [Credentials module](#optional-credentials-module) keeps a secret between runs, and only the program itself can use it.

### HTTP requests

The HTTP library uses absolute HTTP or HTTPS URLs. H in the signatures below denotes `Dictionary(Of String,String)`, whose entries represent HTTP request headers. Optional arguments appear in brackets. When a content type is omitted, H may be supplied directly in its place.

| Routine | Signature | Result |
|---|---|---|
| HttpGet | (String [, H]) | String |
| HttpDelete | (String [, H]) | String |
| HttpPost | (String, String [, String] [, H]) | String |
| HttpPut | (String, String [, String] [, H]) | String |
| HttpPost, HttpPut | (String, BinaryData, String [, H]) | String |
| HttpRequest | (String, String [, H]) | HttpResponse |
| HttpRequest | (String, String, String [, String] [, H]) | HttpResponse |
| HttpRequest | (String, String, BinaryData, String [, H]) | HttpResponse |
| HttpBasicAuth | (String, String) | String |
| HttpBearerAuth | (String) | String |

HttpGet and HttpDelete send GET and DELETE requests respectively. HttpPost and HttpPut send the specified String body as UTF-8. HttpRequest takes the HTTP method and URL as its first two arguments, and accepts any valid HTTP method token. Its optional body is UTF-8 text. A request body defaults to `text/plain`. An explicit content type or a Content-Type request header may override that default, and the charset, when supplied, must be UTF-8. Supplying both an explicit content type and a Content-Type header is an error.

From 0.46, HttpPost, HttpPut and HttpRequest also accept a BinaryData body, whose bytes are sent unchanged. It requires an explicit content type argument, which can be the value's own MimeType. A Nothing body is an error. API request methods accept text bodies only.

The headers dictionary is optional, and Nothing denotes an empty set of request headers. Header names are case-insensitive on the wire. Invalid names and values, duplicate names differing only in case and connection or framing headers managed by the HTTP runtime raise a language exception. Each request uses its own supplied headers. HttpBasicAuth encodes a username and password as UTF-8 and returns a Basic Authorization value. HttpBearerAuth returns a Bearer Authorization value. Assign the resulting String to the `Authorization` request header. Other authentication schemes and API keys may be supplied through ordinary request headers. The library does not follow redirects or persist cookies between requests.

Successful verb-specific requests return the response body as a String, including an empty String for a successful empty response. Non-success HTTP status codes raise a language exception containing the status code. HttpRequest returns an HttpResponse for all received HTTP statuses, including unsuccessful and redirect responses. Invalid URLs, request construction failures, transport failures and timeouts raise language exceptions in either form. Response bodies are decoded according to their declared character set, defaulting to UTF-8. Requests time out after 30 seconds. The routines block the calling execution until the response is available and can be scheduled on a worker with Async. Cancellation of that worker cancels its in-flight HTTP request.

### HTTP response values

HttpResponse is an immutable native reference type produced by HttpRequest. Its default value is Nothing, and it cannot be constructed directly. It has the following read-only members.

| Member | Type | Meaning |
|---|---|---|
| Url | String | Address which was requested (0.47) |
| StatusCode | Integer | Numeric HTTP status code |
| ReasonPhrase | String | Reason phrase supplied by the response |
| Body | String | Decoded response text |
| Data | BinaryData | Response bytes before decoding (0.46) |
| IsSuccess | Boolean | True for status codes from 200 to 299 inclusive |
| Headers | Dictionary(Of String,String[]) | Snapshot of response and content headers, with lower-case keys |
| HeaderValues(name As String) | String[] | All values for a case-insensitive header name, or an empty array if absent |
| QueryValues() | Dictionary(Of String,String[]) | Decoded names and values in the query string of Url (0.47) |

Url is the absolute address in its encoded form, after `.` and `..` have been resolved in its path. It omits any user name, password or fragment in the address supplied, because these are not sent. For a redirect response, it is the address which returned the redirect. The new address is in the Location header.

QueryValues returns the names in the order in which they first occur. Names are case-sensitive, and a name which occurs more than once keeps all its values. A name without a value has an empty String, and the dictionary is empty if the address has no query string. A plus sign is read as a space, as in web forms. A name or value which is not valid UTF-8 is an error. Each call returns an independent dictionary.

```basic
Dim response = HttpRequest("GET", "https://example.com/search?near=Bristol&near=Bath&place=" & URLEncode("Bath & Wells"))
Dim query = response.QueryValues()
Print query["place"][0]            ' Bath & Wells
Print query["near"].Join(", ")     ' Bristol, Bath
```

The MimeType of Data comes from the response's Content-Type header, or is `application/octet-stream` if that is missing or invalid. A response over 256 MiB raises an error when Data is read. Header values may occur more than once. They are retained as separate strings. The Headers property and HeaderValues method return independent collections, so changing a returned dictionary or array does not change the response.

```basic
Sub Complete(response As HttpResponse)
    Print response.StatusCode
    Print response.Body
End Sub

Dim headers = New Dictionary(Of String,String)()
headers.Add("Accept", "application/json")
Async(HttpRequest("GET", "http://localhost:8080/status", headers) As HttpResponse, Complete)
```

### Inference module

`Import Inference` makes the bundled provider-neutral text generation routines available to the importing source unit. The HTTP provider routines accept explicit credentials supplied by the caller. The `At` variants insert an endpoint As String parameter immediately after provider. The endpoint is the provider's HTTP API base URL. A credential may be empty for a compatible or local service that permits unauthenticated access. The Local routines use the optional on-device SDK directly.

| Routine | Arguments | Result |
|---|---|---|
| Inference.Query | provider, model, token, prompt As String [, system As String] | String |
| Inference.QueryAt | provider, endpoint, model, token, prompt As String [, system As String] | String |
| Inference.Chat | provider, model, token As String, messages As JsonValue [, maxTokens As Integer] | JsonValue |
| Inference.ChatAt | provider, endpoint, model, token As String, messages As JsonValue [, maxTokens As Integer] | JsonValue |
| Inference.ChatWithTools | provider, model, token As String, messages As JsonValue, server As MCPServer, allowedTools As String[] [, maxTokens As Integer] | JsonValue |
| Inference.ChatWithToolsAt | provider, endpoint, model, token As String, messages As JsonValue, server As MCPServer, allowedTools As String[] [, maxTokens As Integer] | JsonValue |

Provider names are case-insensitive. OpenAI uses Chat Completions, OpenAIResponses (also Responses) uses the Responses API, Anthropic (also Claude) uses Messages, and Gemini (also Google) uses GenerateContent. Compatible uses the Chat Completions protocol at a caller-specified endpoint. Ollama defaults to `http://localhost:11434/v1/`. The official provider endpoints are selected by default and may be overridden using the `At` methods. Authentication uses bearer tokens for OpenAI and compatible services, the `x-api-key` header for Anthropic and `x-goog-api-key` for Gemini. The caller selects a model that supports the corresponding protocol. Provider specifications are available in the [OpenAI API reference](https://developers.openai.com/api/reference/), [Anthropic Messages reference](https://platform.claude.com/docs/en/api/messages) and [Gemini REST reference](https://ai.google.dev/api/generate-content).

Messages contain an array of objects with string `role` and `content` properties. Supported roles are system, user and assistant, with any system instructions preceding the conversation. Query constructs a one-message conversation with an optional system instruction. Chat accepts up to 10,000 messages and an optional positive maxTokens value up to 1,000,000. Anthropic defaults to 1,024 output tokens when this argument is omitted. The response is a JSON object with `text`, `model`, `finishReason`, `usage` (nullable `inputTokens`, `outputTokens` and `totalTokens`), `toolCalls` (an array) and `response` (the final original provider JSON). Usage is accumulated across tool rounds when reported by the provider. Malformed provider responses and unsuccessful HTTP responses raise catchable runtime errors. Credentials and provider error body text are excluded from these diagnostics.

Use ChatWithTools or ChatWithToolsAt to enable MCP calls for the conversation. Supply the exact, case-sensitive names of tools which the model may use, with a maximum of 64 names. GeoBasic discovers their object input schemas from the supplied server, maps unsuitable provider identifiers to safe aliases, and passes only permitted definitions to the inference service. The model's selected name and arguments are validated before dispatch. Each round of calls must fall within the permission list and call identifiers must be unique where supplied. GeoBasic retains each executed tool's name, identifier, arguments and complete JSON result in `toolCalls`. The loop permits eight tool rounds and at most 32 executed calls, with a five-minute overall deadline. Inference limits each HTTP request and response to 16 MiB and each forwarded MCP result to 1 MiB. OpenAIResponses requests use stateless conversation history with provider-side storage disabled. The caller controls which MCP capabilities and data may be shared with the inference provider. This tool loop does not close the caller's MCPServer.

Inference network routines are synchronous native calls and can be scheduled using Async or Wait. They cannot execute inside Transaction. The module uses the API transport for HTTP requests and the existing MCPServer protocol for tool discovery and execution. `API.ConnectMCP` permits a configured API instance to create an authenticated MCPServer using the same endpoint origin and headers. Earlier MCPServer construction and direct named tool methods remain valid.

#### Streaming, structured output and models

The following additional routines are available through `Import Inference`. Each routine has an `At` variant that inserts endpoint As String immediately after provider. Model discovery accepts the provider and credential independently of a model selection.

| Routine | Arguments | Result |
|---|---|---|
| Inference.Stream | provider, model, token, prompt As String [, system As String] | InferenceStream |
| Inference.Stream | provider, model, token As String, messages As JsonValue [, maxTokens As Integer] | InferenceStream |
| Inference.QueryJson | provider, model, token, prompt As String, schema As JsonValue [, system As String] | JsonValue |
| Inference.ChatJson | provider, model, token As String, messages As JsonValue, schema As JsonValue [, maxTokens As Integer] | JsonValue |
| Inference.Models | provider, token As String | JsonValue |
| Inference.Conversation | provider, model, token As String [, system As String] | InferenceConversation |
| Inference.RestoreConversation | provider, model, token As String, history As JsonValue | InferenceConversation |

InferenceStream is a native reference type. Stream establishes the HTTP response and exposes live visible-text deltas from the provider's server-sent events. OpenAI Chat Completions, Responses, compatible services, Anthropic Messages and Gemini GenerateContent use their respective streaming protocols.

| Member | Type | Meaning |
|---|---|---|
| Read() | String? | Next nonempty text delta, or Nothing upon successful completion |
| IsComplete | Boolean | Whether the complete response has arrived successfully |
| IsClosed | Boolean | Whether the underlying response has been released |
| Result | JsonValue | Normalised completed response, including accumulated text, finish reason and available token usage |
| Close() | Void | Releases the response and cancels an unfinished stream |

An individual Read may block until the next event. A stream permits one active reader. `Async` and `Wait` may schedule Read, including a nullable String handler. A valid terminal provider event completes the stream, while malformed or truncated responses and cancellation terminate it with an error. Result is available only after successful completion. The underlying provider response in Result is reconstructed from streamed events when the provider supplies no complete response envelope. A stream has a five-minute deadline and the existing 16 MiB response budget. Execution disposal releases outstanding streams. Streams expose text generation. Explicit MCP tool calling uses the separate chat and conversation tool routines. See the [OpenAI streaming reference](https://developers.openai.com/api/reference/resources/responses/streaming-events), [Anthropic streaming reference](https://platform.claude.com/docs/en/build-with-claude/streaming) and [Gemini streaming reference](https://ai.google.dev/api/generate-content#method:-models.streamgeneratecontent).

QueryJson, ChatJson and their At variants request structured output using each provider's native schema format, including OpenAI response_format or Responses text format, Anthropic output_config and Gemini responseJsonSchema. The result is the JSON value itself. GeoBasic validates the original schema and the returned JSON locally and raises an exception if the value fails validation or the provider rejects, refuses or incompletely generates the response. Some providers require an object root, so other schema root types are wrapped for transport and unwrapped after parsing. A compatible service must support the corresponding schema format. Provider schema subsets differ, so portable validation can enforce constraints beyond the transmitted provider schema. Provider format details are documented for [OpenAI structured output](https://developers.openai.com/api/docs/guides/structured-outputs), [Anthropic structured output](https://platform.claude.com/docs/en/build-with-claude/structured-outputs), [Gemini GenerateContent](https://ai.google.dev/api/generate-content) and [Ollama structured output](https://docs.ollama.com/capabilities/structured-outputs).

The supported schema subset includes JSON types and unions, properties, required, additionalProperties, items, enum, const, allOf, anyOf, oneOf, not, uniqueItems, string pattern and length, object and array size, numeric bounds and multipleOf, and acyclic local references through definitions or $defs. Unsupported schema keywords, remote references and recursive schema references raise errors. Schemas and expanded references are limited to 1 MiB, nesting depth 32 and 4,000 nodes. Local validation is bounded to 1,000,000 checks. Numeric bounds use representable decimal values and patterns use bounded .NET regular expressions.

Models calls the provider's models endpoint and follows applicable continuation cursors on the same origin. It returns a JSON array of descriptors containing `id`, `name`, `description`, `provider` and `raw` (the original model metadata). Identifiers are deduplicated and the catalogue is bounded to 128 pages, 10,000 models and 16 MiB of aggregate data.

#### Persistent conversations

InferenceConversation is a native reference type returned by Conversation or RestoreConversation. A new conversation may contain an initial system instruction. Each subsequent request uses the committed conversation history and a new user prompt. History retains system messages and completed user/assistant pairs independently of provider-side conversation storage. An exported History is a portable JsonValue array of role/content messages with a toolCalls audit on assistant messages where applicable. Use the JSON file routines for durable storage. RestoreConversation takes the history and the desired provider configuration, validating the complete message pairs and retaining the supported message fields. Connection details and configured credentials are supplied separately.

| Member | Arguments | Result |
|---|---|---|
| Provider | property | String |
| Model | property | String |
| TurnCount | property | Integer |
| History | property | JsonValue |
| Ask | prompt As String [, maxTokens As Integer] | JsonValue |
| AskWithTools | prompt As String, server As MCPServer, allowedTools As String[] [, maxTokens As Integer] | JsonValue |
| AskJson | prompt As String, schema As JsonValue [, maxTokens As Integer] | JsonValue |
| Stream | prompt As String [, maxTokens As Integer] | InferenceStream |
| Reset | () | Void |

Ask and AskWithTools return the normalised response. AskJson returns the schema-validated JSON value and records its JSON representation as assistant content. Stream commits a turn after successful completion. A failed, cancelled or explicitly abandoned operation leaves the prior history intact. Tool results from completed turns are included as text context in future requests, with their original audit retained in History. Each conversation admits one pending request or stream. Parallel mutation attempts raise an error. History exposes the currently committed snapshot while a turn is pending. History is limited to 10,000 messages and 16 MiB, including future request context. Reset clears committed turns and preserves system instructions. Conversation construction and restoration and read-only properties are local operations. Conversation mutations, streaming and network operations cannot execute in Transaction.

#### Hardware-aware local inference

The Inference module includes local model execution through the optional Microsoft Foundry Local SDK. Windows uses the WinML variant of the SDK for hardware acceleration, with a compatible operating system and installed execution providers. Model aliases identify model families, and the SDK discovers available model variants for the current platform and hardware.

| Routine | Arguments | Result |
|---|---|---|
| Inference.LocalHardware | () | JsonValue |
| Inference.LocalPrepare | [provider As String] | JsonValue |
| Inference.LocalModels | () | JsonValue |
| Inference.LocalDownload | model As String [, device As String] | JsonValue |
| Inference.LocalQuery | model, prompt As String [, device As String] | String |
| Inference.LocalChat | model As String, messages As JsonValue [, device As String] [, maxTokens As Integer] | JsonValue |
| Inference.LocalStream | model As String, messages As JsonValue [, device As String] [, maxTokens As Integer] | InferenceStream |

The device selector is case-insensitive and accepts Auto, CPU, GPU or NPU. Auto is the default and selects a compatible variant using the SDK's hardware-aware ranking. Explicit device selection requires a matching compatible variant. Generation considers cached variants only. `LocalDownload` explicitly downloads a compatible model variant and returns its descriptor. `LocalPrepare` explicitly acquires and registers Windows ML execution providers where supported. Its result contains `success`, `status`, `registeredProviders`, `failedProviders` and updated `providers`. `LocalHardware` reports `platform`, `architecture`, `sdkVersion`, `backend`, `providerManagementAvailable` and a `providers` array with name and registration state.

`LocalModels` returns an array of objects with `alias` and `variants` fields. Each variant descriptor contains `alias`, `modelId`, `device`, `executionProvider`, `cached`, `fileSizeMb`, `contextLength`, `task` and `license`. The local chat and completed stream descriptors add `requestedDevice` to the selected variant data.

LocalChat uses the same role/content message schema and normalised result fields as Chat and additionally includes a `local` descriptor identifying the selected model, device and execution provider. LocalQuery constructs a single user message and returns the generated text. LocalChat and LocalStream accept a maximum token count by itself as their third argument. Generation defaults to 512 tokens. LocalStream returns the ordinary InferenceStream, including the local descriptor in Result once successful. All local inference operations are excluded from Transaction and may be scheduled through Async or Wait. Discovery has a two-minute deadline, generation five minutes, and explicit preparation or download thirty minutes. The runtime permits one active local operation per process. Close or complete a stream before opening another local operation. Successful operations retain the local SDK session, while each completed inference unloads the model. Cancellation releases the session and may require provider registration again for a subsequent session. Backend availability depends on the installed SDK and platform. The GeoBasic runtime searches for the optional Python interpreter through `GEOBASIC_INFERENCE_PYTHON`. Model data defaults to the per-user GeoBasic `inference-models` directory and `GEOBASIC_INFERENCE_CACHE` can specify a different absolute cache path.

### API clients

API is a native class. Its name is reserved for the runtime, and it is available without an import. `New API()` creates an unconfigured client and `New API(endpoint)` sets the initial endpoint. A user-defined class can inherit API and may call `MyBase.New(endpoint)` as the first statement of its constructor. An implicit base constructor creates an unconfigured client. Instance references, subtype assignment, casts and overrides have the ordinary class semantics.

| Configuration member | Type | Meaning |
|---|---|---|
| Endpoint | String (read/write) | Absolute HTTP or HTTPS base URL |
| AuthType | String (read/write) | None, Bearer, Basic or ApiKey, case-insensitive. Defaults to None |
| AuthToken | String (write-only) | Bearer token, Basic password or API key |
| AuthUser | String (read/write) | Basic-authentication username |
| AuthHeader | String (read/write) | API-key header name, defaulting to X-API-Key |
| SetHeader | (String, String) → Sub | Sets a named request header |
| RemoveHeader | (String) → Sub | Removes a named request header |
| ClearHeaders | () → Sub | Clears configured custom request headers |

Endpoint cannot contain user information, a query or a fragment. Relative request paths resolve with the endpoint treated as a directory. Paths beginning with `/` resolve from its origin, and absolute request URLs are also permitted if their scheme, host and port match. Requests cannot change the configured origin or contain a fragment. Authentication is generated from the selected scheme and merged with the configured custom headers. A custom header duplicating the generated authentication header raises a language exception. The write-only AuthToken property cannot be inspected as a language value. Native connection configuration is excluded from typed JSON and database member mapping.

| Request member | Signature | Result |
|---|---|---|
| Request | (method As String, path As String [, body As String? [, contentType As String?]]) | HttpResponse |
| Get, Delete | (path As String) | HttpResponse |
| Post, Put, Patch | (path As String, body As String [, contentType As String?]) | HttpResponse |
| Discover | ([path As String]) | JsonValue |
| ConnectMCP | ([path As String]) | MCPServer |

Request and the verb-specific methods invoke the protected overridable `Call(method As String, path As String, body As String?, contentType As String?) As HttpResponse` method. Omitted body and content type values become Nothing. A derived class can intercept or extend the request through an ordinary protected override and invoke the original transport using MyBase.Call with the four arguments.

```basic
Class Service Inherits API
    Public Function ListStations() As HttpResponse
        Return Me.Get("stations")
    End Function

    Protected Overrides Function Call(method As String, path As String, body As String?, contentType As String?) As HttpResponse
        Me.SetHeader("Accept", "application/json")
        Return MyBase.Call(method, path, body, contentType)
    End Function
End Class
```

The base Call implementation returns a HttpResponse for every received HTTP status. Its response decoding, body and Content-Type validation, header validation, timeout and cancellation semantics follow HttpRequest. Discover uses an authenticated GET request to `openapi.json` by default or to the specified path. It requires a successful HTTP response containing an OpenAPI or Swagger JSON object with a paths object. ConnectMCP creates a regular MCPServer using a snapshot of the configured authentication and headers at the same-origin URL, or at the Endpoint if the path is omitted. It participates in the normal MCP lifetime and discovery semantics. Discover and ConnectMCP use the configured native transport directly.

API calls block the calling execution and can be scheduled using Async or Wait. Changes to connection configuration, headers and API methods that may perform external operations are excluded within Transaction. The API base declaration and member implementations belong to the runtime. Source and compiled programs can declare subclasses and overrides using the existing class and member-call semantics.

### Collections

Collection utilities operate on typed, one-dimensional arrays. T means the element type of the particular array. Operations that create arrays return a distinct array of the same element type. Record values are copied with their value semantics; object and array references retain identity. The source array is never modified by these routines.

| Routine | Signature | Behaviour |
|---|---|---|
| ArrayCopy | (T[]) → T[] | Copies the elements into a new array |
| ArraySlice | (T[], Integer, Integer) → T[] | Extracts a zero-based start and count |
| ArrayAppend | (T[], T) → T[] | Adds one element at the end |
| ArrayInsert | (T[], Integer, T) → T[] | Inserts an element at a zero-based index |
| ArrayRemoveAt | (T[], Integer) → T[] | Removes the element at the given index |
| ArrayConcat | (T[], T[]) → T[] | Concatenates arrays of identical declared element type |
| ArrayReverse | (T[]) → T[] | Reverses the element order |
| ArraySort | (T[]) → T[] | Stable ascending sort for Integer, Double, Decimal, String, DateTime or Duration arrays |
| ArrayIndexOf | (T[], T) → Integer | First matching index, or -1 if absent |
| ArrayContains | (T[], T) → Boolean | Tests whether a matching element exists |
| Split | (String, String) → String[] | Splits literal text on a nonempty separator, preserving empty parts |
| Join | (String[], String) → String | Joins strings with the supplied separator |
| ArrayFilter | (T[], predicate) → T[] | Matching elements in source order |
| ArrayMap | (T[], transform) → U[] | One result per element in source order |
| ArrayAny, ArrayAll | (T[], predicate) → Boolean | Stop on the first decisive result. Empty input gives False for Any and True for All. |
| Sum, Average | (Decimal[]) → Decimal | Checked accumulation in order. Empty Sum returns 0D. Empty Average fails. |
| Sum | (Integer[] or Double[]) → Number | Sequential checked Integer sum or IEEE floating-point sum |
| Average | (Integer[] or Double[]) → Double | Arithmetic mean |

`Filter`, `Map`, `Any` and `All` are receiver forms of these four array routines. T and U stand for concrete array element types. The callback must be a delegate with one parameter of exactly T. A predicate returns Boolean. A transform returns U. Evaluate the receiver and delegate once, then take a shallow snapshot before the first invocation. Records copy by value and object references remain shared. A missing receiver or delegate fails even for an empty array. Exceptions propagate from the callback. No partial result is returned. Use `ToArray()` for a list. See the [typed callback example](GeoBook-0.53.md).

Array inserts, appended elements and search values follow the usual element assignment rules, including Integer-to-Double widening and compatible reference upcasts. ArraySlice requires non-negative start and count within the array's bounds, allowing an empty slice starting at Length. ArrayInsert accepts indices from 0 through Length. ArrayRemoveAt requires an existing index. Array operations on Nothing produce runtime errors. No returned array can exceed the 1,000,000-element limit.

String sorting and splitting use ordinal comparison. DateTime and Duration sorting follows chronological and interval order. Double sorting places NaN before ordered numeric values. Element search uses the language's equality rules, including structural equality for records and reference identity for objects, arrays and immutable structured data. Sum of an empty numeric array is its type's zero; Average of an empty array produces a runtime error.

### Temporal routines

DateTime and Duration are built-in immutable value types. They can appear in declarations, record fields, arrays and routine signatures, including declarations inside modules. Native time values use UTC consistently.

| Routine | Signature | Behaviour |
|---|---|---|
| UtcNow | () → DateTime | Current UTC instant |
| UtcToday | () → DateTime | Current UTC date at midnight |
| MakeDate | (Integer, Integer, Integer) → DateTime | Year, month and day at UTC midnight |
| MakeDateTime | (Integer, Integer, Integer, Integer, Integer, Integer) → DateTime | Year, month, day, hour, minute, second in UTC |
| ParseDateTime | (String) → DateTime | Parses an ISO calendar date or timestamp |
| FormatDateTime | (DateTime, String) → String | Invariant standard or custom date/time format |
| Year, Month, Day | (DateTime) → Integer | Calendar components in UTC |
| Hour, Minute, Second | (DateTime) → Integer | Clock components in UTC |
| DayOfWeek | (DateTime) → Integer | ISO weekday, Monday = 1 through Sunday = 7 |
| AddMonths, AddYears | (DateTime, Integer) → DateTime | Calendar arithmetic |
| Days, Hours, Minutes, Seconds | (Number) → Duration | Creates a signed elapsed interval |
| TotalDays, TotalHours, TotalMinutes, TotalSeconds | (Duration) → Double | Converts elapsed interval to total units |
| ToTimeZone | (DateTime, String) → DateTime | The date and time shown by a clock in the named time zone at a UTC moment (0.48) |
| FromTimeZone | (DateTime, String) → DateTime | The UTC moment at which a clock in the named time zone shows a date and time (0.48) |
| LocalTimeZone | () → String | Name of the time zone set on the computer (0.48) |
| ParseDuration | (String) → Duration | Invariant constant-format interval parser |
| FormatDuration | (Duration, String) → String | Invariant standard or custom duration format |

ParseDateTime accepts a date in yyyy-MM-dd form and timestamps in yyyy-MM-ddTHH:mm:ss form with optional fractional seconds of one to seven digits. A timestamp may end in Z or an offset of the form +HH:mm or -HH:mm. An absent offset is interpreted as UTC; an explicit offset is converted to UTC. Invalid calendar dates, out-of-range offsets, malformed inputs and invalid format strings produce language errors. AddMonths and AddYears use calendar arithmetic, clamping to the final day of the target month when necessary. Interval creation accepts finite Integer or Double values within the Duration range.

The following program produces 90.

```basic
Dim departure = ParseDateTime("2026-12-21T08:15:00Z")
Dim arrival = departure + Minutes(90)
Dim elapsed As Duration = arrival - departure
Print TotalMinutes(elapsed)
```

Today and Now continue to return formatted date/time Strings as documented in the previous table.

#### Local time

A DateTime does not record a time zone. ToTimeZone returns the date and time that a clock in the zone shows, ready for Hour, DayOfWeek or FormatDateTime, and FromTimeZone does the reverse. Summer time is included in both directions:

```basic
Dim departure = ParseDateTime("2026-07-01T07:30:00Z")
Dim clock = departure.ToTimeZone("Europe/London")
Print FormatDateTime(clock, "HH:mm")
Print FormatDateTime(departure.ToTimeZone(LocalTimeZone()), "yyyy-MM-dd HH:mm")
Dim moment = FromTimeZone(MakeDateTime(2026, 12, 1, 9, 0, 0), "America/New_York")
```

The first line printed is `08:30`, and moment is 14:00 in UTC. Keep, compare and subtract moments in UTC, and convert them for display. The difference between two clock readings is wrong when the clocks change between them. A clock reading converted to text with ToStr ends in +00:00 although it is not in UTC, so use FormatDateTime.

Zones have the names of the IANA time zone database, such as `Europe/London`, `Asia/Tokyo` and `UTC`. An unknown name is an error. The operating system supplies the rules, so a computer without recent updates may lack a recent change. Some small Linux installations have no time zone data. Install the `tzdata` package there.

When clocks go back, one hour happens twice, and FromTimeZone returns the first of the two moments. When clocks go forward, one hour is skipped, and FromTimeZone raises an error for a time within it.

### Additional file operations

| Routine | Signature | Behaviour |
|---|---|---|
| ReadLines | (String) → String[] | Reads text as lines without their line terminators |
| WriteLines | (String, String[]) → Sub | Replaces a text file, terminating each supplied line with LF |
| AppendText | (String, String) → Sub | Appends exact text, creating the file when necessary |
| FileSize | (String) → Integer | File length in bytes |
| DirectoryExists | (String) → Boolean | Tests for a directory; returns False when absent, invalid or inaccessible |
| ListFiles | (String [, String [, Boolean]]) → String[] | Files in a directory, as absolute paths sorted ordinally |
| CreateDirectory | (String) → Sub | Creates the directory and missing parents |

Paths are resolved relative to the process working directory. Text operations use UTF-8 by default and recognise Unicode byte-order marks on reads. Writes use UTF-8 without a byte-order mark and encode the text before opening a destination file, so an invalid Unicode string cannot truncate an existing file. ReadLines, ListFiles and ListDirectories respect the array length limit.

### Managing files and directories

Version 0.47 adds the routines in this section, together with the optional arguments of ListFiles. They behave in the same way on Windows and Linux except where stated. All of them can be called receiver-style, as in `path.DeleteFile()`.

| Routine | Signature | Behaviour |
|---|---|---|
| ListDirectories | (String [, String [, Boolean]]) → String[] | Directories in a directory, as absolute paths sorted ordinally |
| CopyFile | (String, String [, Boolean]) → Sub | Copies a file to a destination path |
| CopyDirectory | (String, String) → Sub | Copies a directory and its contents to a new path |
| MoveFile | (String, String [, Boolean]) → Sub | Moves a file to a destination path |
| MoveDirectory | (String, String) → Sub | Moves a directory to a new path on the same drive |
| RenameFile | (String, String) → String | Gives a file a new name in the same directory and returns its full path |
| RenameDirectory | (String, String) → String | Gives a directory a new name in the same parent and returns its full path |
| ReplaceFile | (String, String) → Sub | Replaces the second file with the first in one step |
| DeleteFile | (String) → Sub | Deletes a file permanently |
| DeleteDirectory | (String [, Boolean]) → Sub | Deletes an empty directory, or one with its contents when the second argument is True |
| CreateTempFile | ([String]) → String | Creates an empty file with a unique name and returns its full path |
| CreateTempDirectory | ([String]) → String | Creates a directory with a unique name and returns its full path |
| DateCreated | (String) → DateTime | UTC creation date of a file or directory |
| DateModified | (String) → DateTime | UTC date on which a file or directory was last modified |
| StopWatching | (String) → Sub | Ends the watches on a path, as described in section 6 |

```basic
For Each file In ListFiles("reports", "*.csv", True)
    file.CopyFile(JoinPath("archive", file.FileName()))
Next file

Dim draft = CreateTempFile(CurrentDirectory())
WriteText(draft, "Platform count confirmed")
draft.ReplaceFile("report.txt")
```

**Listing.** The second argument of ListFiles and ListDirectories is a pattern for the name, in which `*` matches any characters and `?` matches one. Patterns ignore case on every operating system, match names and not paths, and cannot be empty or contain a slash or backslash. When the third argument is True, subdirectories are searched too. Hidden entries are included. A link to a directory is listed, but its contents are not searched. A subdirectory which cannot be read is an error.

**Copying and moving.** The destination is the new path of the file or directory itself, so it must include the name. CopyFile and MoveFile raise an error if the destination exists, unless the third argument is True. CopyDirectory and MoveDirectory never replace or merge with an existing entry, and a directory cannot be placed inside itself. MoveFile can move a file to another drive, but MoveDirectory cannot. Copies keep read-only settings and Linux permissions. CopyDirectory copies links as links, which on Windows needs permission to create them. An error during CopyDirectory leaves the part already copied in place.

**Renaming.** The second argument is a plain name. An existing entry with that name is an error. A change of letter case alone is allowed.

**Replacing.** ReplaceFile gives an existing file new contents without a moment at which another program could find it missing or half written. Write the new contents to a temporary file in the same directory as the destination, then call ReplaceFile with both paths. It writes the contents to the disk before exchanging the files, keeps the destination's permissions, and removes the temporary file. If the destination does not exist, the temporary file takes its name and keeps its own permissions. The two files must be in the same directory.

**Deleting.** Deleted entries do not go to the Recycle Bin. A path which does not exist is an error, and so is using the routine for files on a directory or the reverse. DeleteFile, DeleteDirectory and the replacing forms refuse to remove anything for which Writable returns False. DeleteDirectory checks this for all its contents before it removes any of them. Deleting a link leaves the file or directory it points to unchanged. DeleteDirectory refuses a root directory, the current directory and any directory which contains the current directory.

**Temporary files.** CreateTempFile and CreateTempDirectory use the directory supplied, or the system's temporary directory. On Linux, only the user running the program can open them. On Windows, the permissions of the parent directory apply. They remain until the program deletes them.

**Dates.** DateCreated returns the oldest date recorded if a Linux file system does not keep a creation date. Copying a file keeps its modification date.

Windows drops dots and spaces from the end of a name, so a path containing such a name would reach a different file. The routines in this section, except the two for listing, treat it as an error on Windows.

### Paths and standard directories

These routines work with the text of a path or report where a directory is. They do not read or change any file, the entries they name may not exist, and they may be called within Transaction (0.47).

| Routine | Signature | Behaviour |
|---|---|---|
| JoinPath | (String, String) → String | Joins two parts of a path, adding a separator if neither has one there |
| FileName | (String) → String | Last name in a path |
| FileExtension | (String) → String | Extension of the last name, including its dot, or an empty String |
| ParentDirectory | (String) → String | Path without its last name, or an empty String if there is no more |
| CurrentDirectory | () → String | Directory against which relative paths are resolved |
| HomeDirectory | () → String | User's home directory |
| DocumentsDirectory | () → String | User's documents directory |
| AppDataDirectory | () → String | Directory in which programs keep the user's own data on this computer |
| TempDirectory | () → String | System's temporary directory |

JoinPath uses the separator of the operating system running the program, and does not resolve `..` in either part. FileName, FileExtension and ParentDirectory ignore a separator at the end of the path. On Linux, a backslash is an ordinary character in a name. FullPath resolves a relative path to an absolute one.

AppDataDirectory is the local application data directory on Windows, and `~/.local/share` on Linux unless the system sets another. Create a directory for the program within it. JoinPath does not restrict its result to the first directory, so check names which come from outside the program before joining them.

### Access rights

| Routine | Signature | Behaviour |
|---|---|---|
| Readable | (String) → Boolean | Whether the program can read a file or directory (0.47) |
| Readable | (String, Boolean) → Sub | Allows or prevents reading (0.47) |
| Writable | (String) → Boolean | Whether the program can change a file or directory (0.47) |
| Writable | (String, Boolean) → Sub | Allows or prevents changes (0.47) |

```basic
"report.txt".Writable(False)
Print "report.txt".Writable()     ' False
"report.txt".Writable(True)
```

With one argument, the routines return False if the entry does not exist. With two, a missing entry is an error, and asking for a setting which already applies has no effect. Links are followed.

| Call | Windows | Linux |
|---|---|---|
| Writable(path, False) | Sets the read-only attribute of a file | Removes write permission from everyone |
| Writable(path, True) | Clears the read-only attribute of a file | Gives write permission to the owner |
| Readable(path, False) | Error, because Windows has no such setting | Removes read permission from everyone |
| Readable(path, True) | Error, unless it is already readable | Gives read permission to the owner |

Windows applies its read-only attribute to files, so changing Writable for a directory is an error there. Neither routine changes Windows security permissions. If those still prevent changes after Writable(path, True), the call raises an error. The Linux administrator account can read and write everything, so for that account the routines report the owner's permission instead. Linux execute permission has no Windows equivalent, and there is no routine for it.

### CSV tables

CsvTable is an immutable reference type containing rectangular text fields. Rows and columns are zero-based. A CSV file with no content has no rows or columns. A blank row contains one empty field. Parsing supports comma-delimited fields, quoted fields including line breaks, and doubled quotation marks. Outside quoted fields, CRLF and LF terminate a row. Ragged rows, malformed quoted fields and invalid indices are errors. A table may contain at most 1,000,000 rows and total fields.

| Routine | Signature | Behaviour |
|---|---|---|
| ParseCsv | (String) → CsvTable | Parses CSV text |
| ReadCsv | (String) → CsvTable | Parses a CSV file |
| WriteCsv | (String, CsvTable) → Sub | Writes CSV as UTF-8 |
| CsvText | (CsvTable) → String | Serialises CSV text, with CRLF row endings |
| CsvCreate | (Integer) → CsvTable | Creates an empty table with specified positive column count |
| CsvAppendRow | (CsvTable, String[]) → CsvTable | Copies the table and appends a correctly sized row |
| CsvSetCell | (CsvTable, Integer, Integer, String) → CsvTable | Copies the table with one field replaced |
| CsvRows, CsvColumns | (CsvTable) → Integer | Reports table dimensions |
| CsvCell | (CsvTable, Integer, Integer) → String | Reads one field |
| CsvRow | (CsvTable, Integer) → String[] | Returns a copy of a row |

An append to a zero-column parsed empty table establishes its width using the first nonempty row. A table created with a known width retains that width in memory even before rows are added; a serialised empty CSV has no rows from which to infer width. CsvAppendRow and CsvSetCell return new immutable table values. CsvTable variables default to Nothing, and operations on a Nothing table produce runtime errors.

### XML documents

In GeoBasic 0.52, `Import Xml` resolves the [packaged GeoBasic module](../src/GeoBasic.Cli/modules/Xml.bas). `Xml.LoadDictionary` and `Xml.ParseDictionary` return a case-sensitive `Dictionary(Of String, String)` for a root containing distinct, plain text fields. They reject structures the dictionary cannot represent. `Xml.Load` and `Xml.Parse` return an `Xml.Document` with ordered children and native attribute dictionaries. `Xml.IndexBy` maps attribute values to the original `Xml.Node` objects. See [Editing XML](xml.md) for the editing operations and file format.

Three runtime routines provide the XML reader and writer used by the module. The event list has type `List(Of Dictionary(Of String, String))`. Each dictionary records `#kind`, optional `#name` and `#value` fields and any element attributes. `Element` and `End` delimit elements. `Text`, `Comment`, `ProcessingInstruction` and `Declaration` preserve the order of other content.

| Routine | Arguments | Result |
| --- | --- | --- |
| `XmlParseEvents` | XML text as `String` | Event list |
| `XmlReadEvents` | File path as `String` | Event list |
| `XmlEventsText` | Event list and `Boolean` indentation flag | XML text as `String` |

The reader disallows DTDs and external resolution. Both directions limit documents to 64 nested elements, 50,000 nodes and attributes combined, and 1,000,000 characters. `XmlReadEvents` is an external operation and cannot run in a `Transaction`. In-memory parsing and serialisation are permitted.

### JSON values

JsonValue is an immutable reference type representing a JSON object, array, string, number, Boolean or null. JSON object keys are case-sensitive. Duplicate keys within an object are rejected. JsonNull creates a valid JSON null value, which is distinct from a Nothing reference. The JSON parser rejects malformed JSON, invalid Unicode and excessive nesting.

| Routine | Signature | Behaviour |
|---|---|---|
| ParseJson | (String) → JsonValue | Parses JSON text |
| ReadJson | (String) → JsonValue | Parses a JSON file |
| WriteJson | (String, JsonValue) → Sub | Writes UTF-8 JSON |
| JsonText | (JsonValue) → String | Returns the JSON representation |
| JsonKind | (JsonValue) → String | Object, Array, String, Number, True, False or Null |
| JsonGet | (JsonValue, String) → JsonValue | Selects an object member by exact key |
| JsonAt | (JsonValue, Integer) → JsonValue | Selects a zero-based array element |
| JsonKeys | (JsonValue) → String[] | Returns the object's keys in document order |
| JsonLength | (JsonValue) → Integer | Number of object members or array elements |
| JsonString | (JsonValue) → String | Extracts a JSON string |
| JsonInt | (JsonValue) → Integer | Extracts a JSON integer representable as Int64 |
| JsonDbl | (JsonValue) → Double | Extracts a finite JSON number |
| JsonBool | (JsonValue) → Boolean | Extracts a JSON Boolean |
| JsonNull | () → JsonValue | Creates a JSON null |
| JsonFromString | (String) → JsonValue | Creates a JSON string |
| JsonFromInt | (Integer) → JsonValue | Creates a JSON integer |
| JsonFromDbl | (Number) → JsonValue | Creates a finite JSON number |
| JsonFromBool | (Boolean) → JsonValue | Creates a JSON Boolean |
| JsonObject, JsonArray | () → JsonValue | Create empty objects or arrays |
| JsonSet | (JsonValue, String, JsonValue) → JsonValue | Copies an object with the specified key added or replaced |
| JsonAppend | (JsonValue, JsonValue) → JsonValue | Copies an array with one value appended |

Extraction requires the corresponding JSON kind. JsonInt accepts integer number tokens within the Int64 range; fraction or exponent tokens are rejected. A missing key, invalid index, non-finite Double, wrong value kind or attempt to operate on a Nothing reference produces a runtime error. JsonValue objects are immutable; updates create new references while the original objects or arrays retain their contents.

### Typed JSON serialisation

The typed JSON routines map GeoBasic values to and from JSON text. The existing JsonValue routines continue to support untyped JSON documents.

| Routine | Signature | Behaviour |
|---|---|---|
| JsonSerialize | (T) → String | Serialises a supported value to JSON text |
| JsonDeserialize(Of T) | (String) → T | Parses JSON text and maps it to the specified type |
| JsonDeserialize(Of T) | (JsonValue) → T | Maps an existing JSON value to the specified type |

JsonDeserialize requires one explicit type argument. This may be a primitive type, a declared record or class, an array, a closed generic type or a supported constructed collection type. Its result participates in the usual static type checking and generic specialisation. Module-qualified types can be supplied as type arguments even when their declarations are available only in a compiled module. Both routines support receiver syntax, for example `value.JsonSerialize()` and `json.JsonDeserialize(Of T)()`.

| GeoBasic type | JSON representation |
|---|---|
| Integer, Integer?, Double | Number, or null for an absent nullable Integer |
| Boolean | Boolean |
| String, String? | String, or null for an absent nullable String |
| DateTime, Duration | ISO UTC round-trip timestamp or invariant duration String |
| Enum | String containing the declared member name |
| JsonValue | Its existing JSON representation |
| T[], List(Of T) | Array, or null for an absent reference |
| Dictionary(Of String,T) | Object whose property names are the dictionary's String keys |
| Record | Object containing its declared fields |
| Class | Object containing its public readable fields and properties |

Number conversion enforces the destination type and range. Double values must be finite. Enum deserialisation accepts a declared member name case-insensitively or its declared integer value. JSON strings and property names are represented using valid JSON escaping. JSON null maps to Nothing for compatible reference and nullable types. Deserialising JSON null as JsonValue preserves the distinct JSON null value. Null for a non-nullable destination is an error.

Class serialisation uses the runtime object's effective public members, including inherited members and overridden property accessors. Public readable properties are read using ordinary getter semantics. Private and protected members and methods are excluded. Records expose their declared data fields. Class deserialisation creates an instance of the concrete destination class using its implicit or public parameterless constructor. It assigns recognised fields and public writable properties through ordinary assignment and setter semantics. Abstract classes and interfaces cannot be instantiated from non-null JSON. The routine does not infer a concrete type from a JSON object or preserve object identity between repeated references.

JSON object member names match declared class and record members case-insensitively. Serialised member names use the declaration's spelling. Unrecognised fields and fields corresponding to read-only properties are ignored during deserialisation. Missing fields retain their default or constructor-initialised values. Multiple JSON keys matching the same writable member produce an error. String-keyed dictionaries retain the exact spelling and case of their JSON keys. Other dictionary key types cannot be mapped to JSON objects by these routines.

Serialisation traverses nested supported values. A reference cycle is an error. Repeated acyclic references can be serialised as separate JSON values. Invalid JSON, incompatible shapes, unsupported types, invalid Unicode, excessive nesting and collection sizes beyond the language's normal limits are runtime errors.

```basic
Class Station
    Public Property Name As String
    Public Property Platforms As Integer?
End Class

Dim stations = JsonDeserialize(Of List(Of Station))("[{""name"":""Bath"",""platforms"":2}]")
Print stations[0].Name
Print JsonSerialize(stations)
```

These routines can be combined directly with HTTP. An HttpResponse's Body is JSON text when supplied by a JSON endpoint, and JsonSerialize produces a compatible String body for HttpPost or HttpPut. Both routines participate in Async sender calls with the ordinary typed result rules.

### Model Context Protocol clients

`New MCPServer(url)` creates a client for a remote HTTP or HTTPS MCP endpoint. Alternatively, `New MCPServer(url, headers)` accepts a `Dictionary(Of String,String)` of HTTP request headers, including Authorization when supplied. The client uses the official MCP C# SDK and the Streamable HTTP transport with compatible protocol negotiation. Authentication credentials are provided by the program through the headers dictionary.

An MCPServer is a reference value whose server capabilities and tool schemas are obtained at runtime. Its public members are as follows.

| Member | Type or signature | Meaning |
|---|---|---|
| Url | String | Configured endpoint |
| ServerName | String | Server identity |
| IsClosed | Boolean | The connection has been closed |
| Tools | MCPTool[] | Advertised tool descriptors |
| Prompts, Skills | MCPPrompt[] | Advertised reusable prompts |
| Resources | MCPResource[] | Advertised resource descriptors |
| ListTools | () → MCPTool[] | Method form of tool discovery |
| ListPrompts, ListSkills | () → MCPPrompt[] | Method form of prompt discovery |
| ListResources | () → MCPResource[] | Method form of resource discovery |
| Call | (String [, JsonValue]) → JsonValue | Calls a tool and returns its complete MCP result |
| CallText | (String [, JsonValue]) → String | Calls a tool and returns its text or structured result as JSON text |
| CallBinary | (String [, JsonValue] [, Integer]) → BinaryData | Calls a tool and extracts a binary media item |
| GetPrompt | (String [, JsonValue]) → JsonValue | Retrieves an advertised prompt with optional argument object |
| ReadResource | (String) → JsonValue | Reads a resource by URI |
| ReadResourceBinary | (String [, Integer]) → BinaryData | Reads a resource and extracts a binary media item |
| Close | () → Sub | Closes the client connection |

The optional arguments for Call, CallText and GetPrompt are JSON objects. Tool descriptors contain read-only properties Name and Description of type String and InputSchema of type JsonValue. Prompt descriptors contain Name and Description of type String and Arguments of type JsonValue. Resource descriptors contain Name, Description, Uri and MimeType of type String. Skills and ListSkills are aliases for prompt discovery, which is the MCP standard mechanism for reusable prompt templates. Resource discovery and reading can also expose instruction documents published by a server.

An otherwise unknown method name on an MCPServer is interpreted as an advertised MCP tool invocation. The method's GeoBasic result type is String. At runtime the method name is resolved against the advertised tools. An explicit argument object or positional arguments are accepted. Positional values follow the order of properties in the tool's advertised input schema and use typed JSON mapping. For ambiguous schemas, tool names that cannot be written as GeoBasic identifiers or names that coincide with connection members, construct a JSON argument object and use Call or CallText by name. The explicit Call form preserves the complete result, including structured content and the tool error flag. CallText and named calls raise a language exception for a failed tool. Transport and protocol failures raise language exceptions.

```basic
Dim server = New MCPServer("https://example.invalid/mcp")

Try
    For Each tool In server.Tools
        Print tool.Name
    Next tool
    Print server.getStationData("BRI")
Finally
    server.Close()
End Try
```

MCP operations are synchronous on the calling execution and can participate in Async and Wait, including discovery through the List methods. Each connection serialises its own operations, while independent connections can run concurrently. Requests have a 60-second default deadline. A worker cancellation or a Wait timeout cancels a pending MCP request cooperatively. The client is closed explicitly or by its owning runtime when execution finishes. The editor can complete standard connection and descriptor members without contacting the remote server. Dynamic names and schemas are discovered during execution. GeoBasic performs client-initiated operations and does not provide model sampling, elicitation or unsolicited server-message handlers.

The transport and discovery model follow the [MCP C# SDK transport documentation](https://github.com/modelcontextprotocol/csharp-sdk/blob/main/docs/concepts/transports/transports.md) and the [MCP specification](https://modelcontextprotocol.io/specification/).

#### Binary media

MCP tool results may include image and audio content and embedded resource blobs alongside text and structured JSON. Resource reads and prompt messages may also contain binary data. `MCPBinaryCount(result)` counts binary items in a complete `JsonValue` returned by Call, ReadResource or GetPrompt. `MCPBinary(result [, index])` extracts one item, using zero-based binary item order and defaulting to index zero. Both operations work on the result already received. CallBinary and ReadResourceBinary provide the equivalent invocation-and-extraction shorthand. Extraction rejects invalid media and out-of-range indexes. Both routines raise a language exception when the tool result indicates failure.

`New BinaryData(base64 As String, mimeType As String)` creates an immutable reference to decoded bytes. The standard routine `ReadBinary(path As String [, mimeType As String])` reads a local file and defaults its MIME type to `application/octet-stream`. A general-purpose binary value is limited to 256 MiB. MCP binary extraction and encoded canvas image ingestion each retain their 64 MiB limits.

The following standard library routines construct immutable binary payloads with the MIME type `application/octet-stream`.

| Routine | Signature | Behaviour |
|---|---|---|
| BinaryByte | (Integer) → BinaryData | Encodes one byte, accepting values from 0 to 255 |
| BinaryInt32 | (Integer) → BinaryData | Encodes a signed 32-bit integer in four little-endian bytes |
| BinaryInt64 | (Integer) → BinaryData | Encodes a signed 64-bit integer in eight little-endian bytes |
| BinaryDouble | (Double) → BinaryData | Encodes an IEEE 754 Double in eight little-endian bytes |
| BinaryUtf8 | (String) → BinaryData | Encodes valid Unicode text as UTF-8 without a byte-order mark |
| BinaryConcat | (BinaryData[]) → BinaryData | Concatenates the array's payloads in order |
| BinaryPack | (String, Integer, Integer[], Double[], String?[]) → BinaryData | Encodes repeated record layouts from typed arrays |
| BinarySha256 | (BinaryData) → BinaryData | Computes the raw 32-byte SHA-256 digest |
| BinaryEquals | (BinaryData, BinaryData) → Boolean | Compares the bytes of two payloads independently of MIME type |
| BinaryByteAt | (BinaryData, Integer) → Integer | Reads an unsigned byte at a zero-based offset |
| BinaryInt32At | (BinaryData, Integer) → Integer | Reads a signed little-endian 32-bit integer at a zero-based offset |
| BinarySlice | (BinaryData, Integer, Integer) → BinaryData | Returns the specified immutable byte range |
| BinaryUtf8Text | (BinaryData) → String | Decodes strict UTF-8 text |

Out-of-range numeric arguments, invalid Unicode sequences and Nothing binary arguments raise errors. BinaryConcat accepts an allocated array of BinaryData references, creates an empty payload for an empty array and rejects Nothing elements. The combined payload cannot exceed 256 MiB. BinarySlice can share the original immutable storage without copying. The source values remain unchanged. These routines operate in memory and are permitted within Transaction.

BinaryPack accepts a nonempty, case-sensitive layout and a non-negative record count. Each record repeats the layout in order. The field codes `b`, `i` and `q` consume Integer values and encode an unsigned byte, a signed 32-bit integer and a signed 64-bit integer respectively. The field code `d` consumes a Double and encodes eight IEEE 754 bytes. The field code `s` consumes a nullable String and encodes its signed 32-bit UTF-8 byte length followed by the bytes, or a length of −1 for Nothing. All numeric fields use little-endian order. Each of the three input arrays must be allocated and contain exactly the values required by its field codes across all records. Zero records produce an empty payload when all three arrays are empty. The packed payload is limited to 256 MiB.

| BinaryData member | Type or signature | Meaning |
|---|---|---|
| MimeType | String | Media type |
| Length | Integer | Number of decoded bytes |
| Base64 | String | Base64 encoded bytes |
| Save | (path As String) → Void | Writes the original bytes |
| ToCanvas | () → UICanvas | Decodes a supported raster image into a new canvas |

To send binary data to a tool, construct a JsonValue using the advertised argument schema and the binary value's Base64 and MimeType properties. BinaryData creation and local extraction from existing JSON are permitted within Transaction. File reads and writes, ToCanvas and remote MCP operations are excluded. BinaryData starts as Nothing when declared without an initialiser and supports reference identity comparisons.

### Abstract user interfaces

The UI library describes windows and controls independently from a native toolkit. `New UIWindow(title)` constructs a window using the default Native backend. `New UIWindow(title, backend)` selects a named registered backend. `New UIElement(kind)` and `New UIElement(kind, name)` create abstract controls. UIEvent values are returned by NextEvent, ProposeEdit, ProposeInsert and ProposeDelete. They cannot be constructed directly.

The supported element kinds are Panel, StackPanel, Grid, Label, TextBox, Button, CheckBox, ListBox, ComboBox, DataGrid, Canvas, MenuBar, Menu, MenuItem and Separator. Their properties use the same names in program code and in UI markup, with the Canvas drawing surface assigned or bound programmatically. Controls have reference identity and are attached to one parent container at a time. A window owns a root container. Find searches its element tree by name.

| UIWindow member | Type or signature |
|---|---|
| Title | String (read/write) |
| Width, Height | Integer (read/write) |
| Responsive | Boolean (read/write, defaults to False) |
| TrackResize | Boolean (read/write, defaults to False) |
| Backend | String (read-only) |
| IsOpen | Boolean (read-only) |
| Root | UIElement (read-only) |
| Add | (UIElement) → Sub |
| Find | (String) → UIElement |
| LoadXml, LoadFile | (String) → Sub |
| Show, Close, Refresh | () → Sub |
| NextEvent | ([Duration or Number]) → UIEvent |
| ShowDialog | (String, String [, String]) → String |
| ShowSecret | (String, String [, String [, Boolean [, Boolean]]]) → String? |
| ShowTooltip | (UIEvent, String) → Sub |

| UIElement member | Type or signature |
|---|---|
| Kind, Name | String (read-only) |
| Children | UIElement[] (read-only snapshot) |
| Text, Orientation | String (read/write) |
| Enabled, Visible, Checked | Boolean (read/write) |
| Width, Height | Integer (read/write) |
| Row, Column, RowSpan, ColumnSpan, Spacing | Integer (read/write) |
| Responsive | Boolean (read/write, Panel, StackPanel and Grid) |
| Wrap | Boolean (read/write, Panel and StackPanel, defaults to False) |
| Items, Columns | String[] (read/write snapshot) |
| Data | CsvTable (read/write) |
| Canvas | UICanvas (read/write, Canvas controls) |
| TrackInput | Boolean (read/write, Canvas controls, defaults to False) |
| SelectedIndex | Integer (read/write) |
| SelectedText | String (read-only) |
| Editable | Boolean (read-only) |
| EditableColumns | String[] (read-only snapshot) |
| FormDirty | Boolean (read-only) |
| FormMode | String (read-only) |
| Add | (UIElement) → Sub |
| Remove | (UIElement) → Boolean |
| Find | (String) → UIElement |
| Bind | (class or interface reference, String [, String] [, Boolean]) → Sub |
| BindItems | (class or interface reference, String, String) → Sub |
| BindRows | (class or interface reference, String) → Sub |
| BindQuery | (Database, DBQuery [, Duration or Number]) → Sub |
| BindEditableQuery | (Database, DBQuery, DBTable, String[] [, Duration or Number]) → Sub |
| ProposeEdit | (Integer, Integer, String) → UIEvent |
| CommitEdit | (UIEvent [, DBValue]) → Boolean |
| BindDetail | (UIElement, String[], String[]) → Sub |
| BindForm | (UIElement, Dictionary(Of String,String)) → Sub |
| BeginInsert | (UIEvent) → Sub |
| ReloadForm | () → Sub |
| CommitForm | () → Boolean |
| ProposeInsert | () → UIEvent |
| ProposeDelete | (Integer) → UIEvent |
| InsertRecord | (UIEvent, Dictionary(Of String,DBValue)) → Boolean |
| DeleteRecord | (UIEvent) → Boolean |
| Unbind | (String) → Boolean |

| UIEvent member | Type |
|---|---|
| Kind, Name, Text | String (read-only) |
| Target | UIElement (read-only) |
| Checked | Boolean (read-only) |
| SelectedIndex | Integer (read-only) |
| RowIndex, ColumnIndex | Integer (read-only) |
| ColumnName, OldText | String (read-only) |
| OldValue | DBValue (read-only) |
| X, Y, CanvasRevision | Integer? (read-only) |
| Button, Key | String (read-only) |
| Shift, Control, Alt | Boolean (read-only) |
| DeltaX, DeltaY | Double (read-only, scroll events) |
| ClientWidth, ClientHeight | Integer? (read-only, Resize events) |

The general event kinds are Click, Change, CellEdit, RowInsert, RowDelete and Close. A Click event identifies a button, menu item or primary Canvas click. A Change event identifies an edited text box, check box or selection control and carries the updated text, Boolean value or selection index. Selection events include the selected item text or first cell of the selected grid row. A CellEdit event proposes a change to one cell of an editable DataGrid database binding. RowIndex and ColumnIndex contain its zero-based coordinates, ColumnName contains the projected output name, Text contains the proposed text, OldText contains the displayed previous value and OldValue contains the previous typed DBValue, including SQL NULL. RowInsert describes a new-record proposal, and RowDelete describes a deletion proposal with the captured zero-based RowIndex. ColumnIndex is -1 for non-cell events, ColumnName and OldText are empty and OldValue is Nothing. RowIndex is -1 for events without a specified row. A Close event identifies the window closing and has no target element. Find and NextEvent can return Nothing when no matching element or event exists. NextEvent defaults to a 60-second wait and accepts a Duration or numeric seconds. A zero timeout polls without blocking. Timeout returns Nothing. During a wait the toolkit continues processing its own events on its UI thread. The scheduling execution can dispatch ready Async handlers between polling intervals. The program receives events and runs binding code on its own execution thread. The owning execution disposes its windows at exit.

#### Markup and data binding

The XML format is a restricted XAML-like vocabulary, with element names identifying abstract control kinds and attributes identifying UI properties. It supports nested containers and control names. For example, the following markup defines a form independent of any toolkit.

```xml
<Window Title="Station" Width="480" Height="300">
  <StackPanel Name="form" Orientation="Vertical">
    <Label Text="Station name" />
    <TextBox Name="station" />
    <CheckBox Name="express" Text="Express service" />
    <Button Name="save" Text="Save" />
  </StackPanel>
</Window>
```

LoadXml accepts markup text and LoadFile accepts a path to a file containing the same markup. Unsupported elements or attributes and invalid descriptions raise language exceptions. XML document types and external entities are disallowed. Elements can also be constructed directly and added to the tree after loading markup.

Bind associates a control property with a public readable field or property on a class instance. The source member's declared type must be compatible with the control property. The UI property name defaults to Text, and the two-way flag defaults to False. Passing a Boolean as the third argument selects one-way or two-way binding for Text. A two-way binding must reference a public writable member and is supported for TextBox.Text, CheckBox.Checked and the SelectedIndex property of ListBox, ComboBox and DataGrid. Bindings are refreshed when the window is shown, on explicit Refresh calls and while processing UI events. An edited value in a two-way binding is assigned using the ordinary language setter or field assignment semantics.

#### Layouts and menus

Panel and StackPanel arrange their children according to Orientation. Grid arranges its children at zero-based Row and Column positions. RowSpan and ColumnSpan default to one and allow a control to span multiple tracks. Spacing sets the gap between children or tracks. Row, Column and the spans accept values up to 1000. A window may have one MenuBar directly under its root. MenuBar contains Menu elements, and a Menu may contain MenuItem, Separator and further Menu elements. Selecting an enabled menu item generates a Click event with the item's name and target. Menu visibility and enabled state are updated from the shared model.

#### Responsive containers

Set `Responsive` to True on a window, Panel, StackPanel or Grid to resize its contents with the space available to it. In XML, use `Responsive="True"`. Setting it on the window applies it to the whole layout.

```xml
<Window Title="Stations" Width="720" Height="440" Responsive="True">
  <StackPanel Spacing="10">
    <StackPanel Orientation="Horizontal">
      <Label Text="Find a station" />
      <TextBox Name="query" />
      <Button Name="find" Text="Find" Width="90" />
    </StackPanel>
    <StackPanel Orientation="Horizontal">
      <ListBox Name="routes" Width="180" />
      <DataGrid Name="stations" Width="480" Columns="Station|Code" />
    </StackPanel>
    <StackPanel Orientation="Horizontal" Responsive="False">
      <Button Name="clear" Text="Show all" />
      <Button Name="close" Text="Close" />
    </StackPanel>
  </StackPanel>
</Window>
```

In this window the text box widens beside its label and button. The list and table take the remaining height and divide the width in proportion to 180 and 480. The last row keeps its ordinary layout.

A container without its own setting uses that of its parent, and the outermost container uses that of the window. `Responsive="False"` keeps the ordinary layout for a container and everything inside it, except containers which set the property to True. Reading the property returns the setting in effect. LoadXml and LoadFile keep the window's current setting when the markup omits the attribute. The property can be changed while the window is open and can be the target of a one-way binding. Using it on any other element raises an error.

In a responsive container, Width and Height are starting sizes. Spare space is shared as follows.

| Direction | Controls that grow |
|---|---|
| Width | TextBox, ComboBox, ListBox, DataGrid and Canvas controls, and containers holding them. If there are none, Label, Button and CheckBox controls share the width. |
| Height | ListBox, DataGrid and Canvas controls, and containers holding them. If there are none, each Grid spreads its rows. |

Controls that grow in the same direction share the space in proportion to their starting sizes. In a Grid, the columns and rows that hold these controls grow and the others keep their size. Single-line controls keep their height. A Button fills its Grid cell unless the row holds a list, table or canvas.

When the window becomes smaller, the controls that grow give up space first, down to a small usable size. GTK and Qt stop the window from becoming smaller than its contents need. Windows and Tk clip controls which no longer fit. The Terminal backend uses the full terminal width and gives spare rows to lists and tables.

A responsive container inside an ordinary container takes the space its siblings leave. An ordinary container with an explicit Width or Height keeps that size. The window's Width and Height properties hold the dimensions requested by the program.

#### Wrapping rows and Resize events

From 0.49, set `Wrap="True"` on a horizontal Panel or StackPanel to start another row when the next visible child would exceed the available width. The container considers the children's preferred widths in declaration order and adds Spacing between neighbouring controls and between rows. A child too wide to fit on a row sits on its own. Its available width remains subject to the toolkit's minimum sizes and clipping rules. The width allocated to the stack determines how much height the rows require. Responsive controls can share spare space within their row. Controls keep their names, bindings, focus order and state during reflow. Wrap applies only to the stack itself and has no effect while its Orientation is Vertical. Grid retains its explicit row and column assignments.

Set `TrackResize="True"` on a Window or assign `window.TrackResize = True` to receive Resize events through NextEvent. TrackResize applies independently of Responsive and Wrap. LoadXml and LoadFile keep the window's current setting when the markup omits the attribute. A Resize event has no Target and an empty Name. ClientWidth and ClientHeight contain the actual client dimensions in logical pixels, or columns and rows under Terminal. Both properties are Nothing on other events. Headless has no client area.

The first client allocation, unchanged sizes, and minimised or zero-size allocations do not generate Resize events. User and programmatic changes can both generate an event after the backend applies the new size. Consecutive pending Resize events may be combined into the latest size. Ordinary input events keep their position in the queue.

#### Canvas drawing surfaces

`New UICanvas(width As Integer, height As Integer)` creates a transparent, independent raster surface. The same native canvas object can be displayed in one or more Canvas elements by assigning `UIElement.Canvas`, including through a one-way binding to a class member. A markup `<Canvas Name="picture" Width="640" Height="360"/>` defines the display control. UICanvas itself remains independent of the window and backend. An unattached canvas may be used for image creation or composition. Call `UIWindow.Refresh()` after drawing to display the latest immutable raster snapshot. The toolkit fits the image into the control while preserving aspect ratio. A Canvas click inside the displayed raster emits X and Y as zero-based logical raster coordinates, and CanvasRevision identifies the displayed raster. These properties are Nothing for unrelated events.

Set the Canvas element's `TrackInput` property to True, or use `TrackInput="True"` in XML, to receive additional raster input through `NextEvent()`. On graphical backends, click or Tab to focus the canvas for keyboard input. The browser handles input when the canvas displays a web page.

| Event kind | Input |
|---|---|
| PointerMove | Pointer movement within the displayed raster |
| Click | Primary mouse button |
| RightClick, MiddleClick | Right or middle mouse button |
| DoubleClick | Second click of a double-click recognised by the toolkit |
| KeyDown | Key pressed while the canvas has focus |
| DragStart | The primary pointer moves far enough from its press position to begin a drag |
| DragMove | The primary pointer moves within the raster during a drag |
| Drop | The primary pointer is released inside the displayed raster after dragging |
| DragCancel | A drag ends outside the displayed raster or loses pointer capture |
| Scroll | A wheel or touchpad scrolls over the raster |
| Hover | The pointer rests briefly at a point inside the raster with no mouse button pressed |

For movement and click events, X, Y and CanvasRevision describe the displayed raster at capture. Button is `Left`, `Right` or `Middle` on clicks and `Left` during a primary drag. When the toolkit recognises a double-click, the first click is delivered normally and the second is delivered as DoubleClick. Key holds a name such as `Left`, `Enter`, `Escape` or `A` on KeyDown and is empty otherwise. KeyDown leaves X, Y and CanvasRevision as Nothing. Shift, Control and Alt report the active modifiers and default to False. Tab and Shift+Tab move focus between controls.

DragStart reports the original press coordinates and raster revision. DragMove and Drop report the raster coordinates where they occur. Pointer capture lets a drag continue until release or cancellation, including when the pointer leaves the control. DragCancel may have no coordinates. Completing or cancelling a drag suppresses the corresponding primary Click. Adjacent movement events may be coalesced without changing the order of drag starts, drops and cancellations.

Scroll reports the raster coordinates under the pointer. DeltaX is positive for rightward scroll and DeltaY is positive for upward scroll. One wheel notch is one unit. High-resolution inputs may produce fractional values. DeltaX and DeltaY are zero on other events. The Terminal backend uses keyboard input for its canvas cursor.

Hover reports X, Y and CanvasRevision at the hovered point. The program can use its layout or drawing data to determine what is there. `window.ShowTooltip(event, text)` displays plain text near the pointer for a Hover event from that window. The tooltip leaves keyboard focus in place and disappears on pointer movement or interaction. An empty string dismisses the tooltip. If the pointer has already moved away from the hovered point, the request has no effect. Hover and tooltips apply to tracked graphical raster canvases.

Number denotes Integer or Double. Coordinates are pixels in the current drawing coordinate system, with the initial origin at the upper-left corner and downward-positive y. Colours are strings containing supported named colours, `#RRGGBB` RGB or `#AARRGGBB` alpha and RGB hexadecimal values.

| UICanvas member | Arguments | Result |
|---|---|---|
| Width, Height | property (read-only) | Integer |
| Revision | property (read-only) | Integer |
| IsWebPage | property (read-only) | Boolean |
| WebUrl | property (read-only) | String? |
| Clear | color As String | Void |
| DrawLine | x1, y1, x2, y2 As Number, color As String [, strokeWidth As Number] | Void |
| DrawRectangle, DrawEllipse | x, y, width, height As Number, color As String [, fill As Boolean [, strokeWidth As Number]] | Void |
| DrawPolygon | xs, ys As Integer[] or Double[], color As String [, fill As Boolean [, strokeWidth As Number]] | Void |
| DrawPolyline | xs, ys As Integer[] or Double[], color As String [, strokeWidth As Number] | Void |
| DrawText | text As String, x, y, size As Number, color As String [, font As String] | Void |
| DrawImage | source As UICanvas, x, y As Number [, width, height As Number] | Void |
| Resize | width, height As Integer [, resample As Boolean] | Void |
| Load, Save | path As String | Void |
| LoadWebPage | url As String | Void |
| LoadHtml | html As String | Void |
| CloseWebPage | () | Void |
| Translate, Scale | x, y As Number | Void |
| Rotate | degrees As Number | Void |
| PushTransform, PopTransform, ResetTransform | () | Void |
| Clone | () | UICanvas |
| GetPixel | x, y As Integer | String |

Line and shape strokes default to one pixel, and fill defaults to False. Polygon and polyline coordinates are paired numeric arrays of matching length. Text uses the supplied y coordinate as its baseline. Font family availability depends on installed system fonts. DrawImage composites another canvas using its native dimensions or a specified size. Drawing is antialiased, and the raster retains transparency. GetPixel reads an integer pixel as `#AARRGGBB`. Clone creates an independent copy of the raster and transform state.

Translate, Scale and Rotate concatenate the drawing transform for subsequent operations. For example, translate followed by scale scales local coordinates while retaining the translation. PushTransform and PopTransform save and restore transforms; ResetTransform restores the identity. Clear affects the entire raster independently of the transform. Resize defaults to resampling the whole image. Resample False retains original pixel scale and crops or extends the raster with transparent pixels. Resize retains the drawing transform. Load decodes a raster image, applies stored EXIF orientation where present, replaces the raster dimensions and resets drawing transforms. Save selects PNG, JPEG or WebP using the extension and atomically replaces the target image; JPEG composites transparent pixels on white. Relative paths use the process working directory.

The surface is limited to 8,192 pixels on any edge and 8,388,608 pixels in total. Encoded input images are bounded to 64 MiB, coordinate arrays to 100,000 points and saved transform depth to 256. A failed image load leaves the previous surface intact. The Revision identifies image changes and each immutable PNG snapshot is cached for unchanged contents. The execution owns native canvas resources. Canvas creation, drawing, mutation, cloning and file operations are excluded within Transaction; read-only properties and GetPixel may inspect the current raster. The shared renderer uses [SkiaSharp](https://github.com/mono/SkiaSharp) independently of UI toolkit rendering.

#### Live web presentation

`LoadWebPage` accepts an absolute HTTP, HTTPS or file URL. `LoadHtml` accepts an inline document of up to 500 KB in UTF-8. Both change the canvas presentation, including Revision, and retain its backing raster. After attaching the canvas and showing or refreshing the containing window, the native embedded web client renders the document, handles input, links and scripts, and sizes itself to the control. `IsWebPage` indicates the presentation mode. `WebUrl` returns the initial requested URL, or Nothing for an inline document or raster. User navigation within the client does not change the GeoBasic property. `CloseWebPage` restores the retained raster. Subsequent raster drawing also returns to raster presentation. Raster inspection and export continue to operate on the backing image. Web presentation changes are excluded inside Transaction.

The Windows adapter uses Microsoft Edge WebView2, GTK uses WebKitGTK 6.0 and Qt uses Qt WebEngine. Tk uses the optional `tkwry` native child web client (0.1.9 or later), which provides WebView2 on Windows, WKWebView on macOS and WebKitGTK 4.1 on Linux under X11 or XWayland. Each graphical adapter requires its corresponding installed engine. If a web engine is unavailable, the adapter reports a language error when displaying a web canvas. The Headless adapter carries the presentation state for tests. Browser input remains within the embedded client. Raster click coordinates are available when the raster is displayed.

For example, `canvas.LoadHtml(view.LeafletHtml())` displays a Map module's interactive Leaflet export in a native window. Large HTML exports can be saved to disk and opened through a file URL.

#### Collection controls

ListBox and ComboBox display the Strings in Items. Assign a String array or use Bind to obtain the choices from a String array or List(Of String). BindItems(target, member, displayMember) projects the named public field or property of each item in an array or typed List of objects or records to a display string. The order of the source collection is retained. ComboBox allows selection from its choices.

DataGrid displays cells from the immutable CsvTable assigned to Data. Cells are read-only unless the control has an editable database binding. Columns supplies optional heading strings. When headings are omitted, the grid generates headings from the table's column count. BindRows(target, member) reads an array or typed List of objects or records and uses the strings in Columns as public member names to project into Data. The collection and projected values are reevaluated on Refresh. If Columns and Data are both bound, their schema and contents are refreshed together, including a change to the number of columns. In XML, Items and Columns accept pipe-delimited strings, such as `Columns="Name|Code|Miles"`.

All three controls expose SelectedIndex, starting at zero. The value -1 represents no selection. A non-negative index outside the collection clears the selection. SelectedText returns the selected item or the first selected grid cell, and an empty string when nothing is selected. SelectedIndex can be bound to an Integer model member in both directions. Programmatic refreshes do not generate Change events. Unbind("Items") removes an item projection and Unbind("Data") removes a row projection.

#### Database query bindings

`BindQuery(database As Database, query As DBQuery [, interval])` reads a query on an existing open database connection and binds its result to a DataGrid, ListBox or ComboBox. The query must have explicit projected columns, with exactly one column for ListBox and ComboBox. DataGrid obtains its headings from the output column names or aliases and its cells from the result values. The order of the query result is retained. SQL NULL displays as an empty string, binary values as hexadecimal text prefixed with `0x`, and other scalar values use normal GeoBasic display formatting. Query binding is one-way. Applications change stored data through the portable database operations.

BindQuery reads the initial result immediately. Show, Refresh and UI event processing refresh the binding. The optional interval is a Duration or a number of seconds and defaults to one second. It must be finite and non-negative, with a maximum of 2147483.647 seconds. While NextEvent waits, the window also polls the database using this interval. Zero disables periodic polling during the wait. Changes to committed data on other connections become visible on subsequent successful refreshes. The program must continue processing UI events or call Refresh explicitly. Refreshes run on the calling execution and can take as long as the database read. A changed result updates the common UI model and its backend snapshot, preserving the selected index where valid and clearing it when it falls outside the new result. Refreshes leave the event queue free of synthetic Change events.

The binding requires a connection with no active or uncertain transaction. During event-driven polling, a busy connection or active transaction is skipped and can be tried again on the next refresh. Initial binding, Show and explicit Refresh raise an exception if the connection is busy or its transaction state is unsuitable. If the connection is closed or the read fails, the error propagates to the caller and the last materialised result remains displayed. Binding and live UI refresh calls are excluded inside a GeoBasic Transaction. Commit the database changes before refreshing the control.

Rebinding a control replaces the previous collection binding. A query binding owns Items on ListBox and ComboBox, or both Columns and Data on DataGrid. `Unbind("Items")`, `Unbind("Data")` or `Unbind("Columns")` detaches the corresponding binding. The last displayed result remains available. Existing bindings to other properties, including a two-way SelectedIndex binding, can operate independently.

#### Editable database grids

`BindEditableQuery(database As Database, query As DBQuery, schema As DBTable, editableColumns As String[] [, interval])` establishes a two-way database binding on a DataGrid. It accepts the same refresh interval and connection state as BindQuery. SQLite, PostgreSQL, MySQL and SQL Server provide the required primary-key inspection, write-compatible locking, transactions and savepoints.

The query and schema must describe one physical table. The query must explicitly project the physical columns by name, with optional aliases, and each projected physical column must occur at most once. Filters, ordering and pagination can determine the displayed subset and order. Joins, computed projections, grouping, subqueries, common table expressions, window functions and set operations are excluded from editing. The complete primary key from the DBTable must be projected and must match the actual database primary key. Primary-key columns must be non-nullable and composite primary keys are supported. Each projected value is checked against its declared DBColumn type and constraints, and result rows must have distinct primary keys.

The nonempty editableColumns array identifies projected output column names or aliases, without duplicates. Key and identity columns must be omitted. Editable returns True while the editable binding is active, and EditableColumns returns the eligible headings in displayed column order. Both properties are read-only. Columns and Data are owned by the binding and direct assignment to either raises an exception until the binding is detached. Unbind("Data"), Unbind("Columns") or another collection binding removes editing capability. An editable binding belongs to the particular open database connection and must be established again after that connection is closed and reopened.

In the native UI adapters, double-click an editable cell to open a single-line editor. F2 or Enter opens the editor for an editable column of the selected row. The editor includes a choice among the eligible columns, and selecting a column loads its existing cell value. Accepting the value queues a CellEdit event, including when the text is unchanged. Cancelling leaves the event queue free of edit proposals. The editor captures the row and its values and revision at its opening. If the data or binding changes before delivery, NextEvent raises an exception instead of applying the coordinates to a different result row. No database operation or provisional grid update occurs when the proposal is received.

`ProposeEdit(rowIndex As Integer, columnIndex As Integer, text As String) As UIEvent` constructs the equivalent CellEdit proposal from the current committed snapshot, including its original typed value and primary key. It is useful for Headless execution and programmatic editing. An out-of-range coordinate, read-only cell, disabled or hidden DataGrid, absent editable binding or NUL character in the text raises an exception.

`CommitEdit(edit As UIEvent [, value As DBValue]) As Boolean` validates and applies a proposal associated with the current binding on that grid. Without the optional value, the proposed text is converted according to the DBColumn declaration.

| Column type | Accepted edit text |
|---|---|
| String | Literal text, within the declared maximum length |
| Integer | Signed 64-bit decimal integer |
| Double | Finite number, with optional exponent |
| Boolean | True, False, 0 or 1 |
| DateTime | ISO date or timestamp, with an offset if supplied. UTC is assumed when the offset is absent. |
| Duration | Invariant constant TimeSpan format (`[-][d.]hh:mm:ss[.fffffff]`) |
| Blob | `0x` followed by an even number of hexadecimal digits |

Numeric and temporal parsing uses invariant culture. An empty edit for a nullable non-String column represents SQL NULL. For a String column, an empty edit stores an empty String. Pass `New DBValue(Nothing)` as the optional value to store SQL NULL in a nullable String column, including when its displayed value already appears empty. An explicit DBValue permits a typed replacement and is subject to the same declared type, length and nullability constraints. The database also enforces its own constraints. The event handler may perform application-specific validation, reject the proposal by omitting CommitEdit or supply a replacement DBValue.

CommitEdit addresses the row by its captured primary key and verifies the actual key metadata and original typed cell value while holding a write-compatible database lock. The target need not occupy its original display position when CommitEdit executes. A missing row, changed key or changed cell value raises an exception and preserves the current stored value. The runtime updates exactly one row and checks that the stored value matches the proposal, rolling back the edit if a constraint, conversion or affected-row check fails. CommitEdit returns True for an applied change and False when the validated proposal equals the current typed value.

Outside a GeoBasic Transaction, CommitEdit manages an atomic native database transaction. Inside a Transaction, it enlists the bound database and uses an operation savepoint so a failed edit can be rolled back independently if its exception is handled within the surrounding block. Multiple successful edits may be grouped into one Transaction and an exception escaping that block rolls them all back. CommitEdit never changes the committed UI snapshot or sends an update to the toolkit. The next successful window refresh or UI event pump observes committed database values. BindEditableQuery, NextEvent, Refresh and dialog calls remain excluded within Transaction blocks. ProposeEdit and CommitEdit may be called within a Transaction because they only read the existing snapshot or modify the enlisted database.

#### Master-detail query bindings

`BindDetail(master As UIElement, masterColumns As String[], detailColumns As String[])` adds a relationship to an existing database query binding. Master and detail require existing query-bound collection controls in the same UI tree, using the same open database connection. The arrays must be nonempty, of equal length and contain distinct column names. Master names are projected output labels. Detail names identify physical query columns, which may be qualified when the query uses aliases. The relationship adds equality predicates on the corresponding typed values from the selected master row to the detail's original query. Composite relationships use all the specified column pairs.

If the master has no selected record or a relationship value is SQL NULL, the detail result is empty. A selection change invalidates related displays before the next refresh, and UI event handling and Refresh update the relationship. The original detail query, including its own filters, projections, ordering and limits, remains immutable. Compound queries cannot be detail targets. Relationships may be chained, but cycles are rejected.

An editable detail must project each relationship column, and the column cannot be an identity field. Those projected fields become read-only for existing records. A RowInsert proposal captures and supplies the selected master's typed values as fixed foreign keys, even if the master selection changes before the insert commits. Supplying a conflicting value raises an exception. A related grid requires a current master selection and refreshed detail before proposing record or cell changes. Rebinding the detail removes its existing relationship. A replacement or detached master invalidates the relationship until it is explicitly bound again.

#### Database record forms

`BindForm(master As UIElement, fields As Dictionary(Of String,String))` binds a layout container to an editable DataGrid in its UI tree. Each dictionary key names a distinct descendant TextBox, CheckBox or Label and its value names a distinct projected output column in the DataGrid query. TextBox supports the ordinary typed text conversion rules for editable cells. CheckBox requires a non-nullable Boolean column and Label is a read-only display field. An existing ordinary binding to the control's corresponding Text or Checked property is replaced.

FormMode has the value Empty when no record is available, Edit when displaying a selected record, or Insert when preparing a new record. FormDirty is True while editable control values differ from the loaded record, or while a new record is being prepared. A clean form follows the DataGrid's current selection and committed query results. A dirty form retains its original row or insertion proposal even when selection or underlying results change. A subsequent commit uses the captured row's complete primary key or the captured insertion context.

`BeginInsert(proposal As UIEvent)` accepts a RowInsert proposal from the bound DataGrid. It presents the schema's declared defaults and blank fields for other values, and retains any fixed relationship fields. Nonidentity primary-key fields can be supplied during insertion. Identity fields, fixed relationship fields and Labels remain read-only. A form in edit mode can update only the editable output fields. Unmodified nullable and defaulted insert fields are omitted to allow the database to supply its value or SQL NULL. Required fields must be supplied and satisfy the declared type. An empty String field represents an empty String. To supply an explicit SQL NULL independently of text-entry conventions, use the typed InsertRecord or CommitEdit APIs.

`CommitForm() As Boolean` validates the changed editable controls and atomically updates all changed fields on the selected record. In Insert mode it adds one new record. Changes are checked first using the portable DBColumn definition and subsequently by the native database. A multi-field update compares the entire captured projected row with the current row under a write-compatible lock, verifies the primary key, updates exactly one row and checks that the stored values match the proposed fields. A missing or changed record raises an exception. A validated update with no changed fields returns False. A successful insert or changed update returns True.

CommitForm can be used inside an existing Transaction. Each record mutation uses an operation savepoint within an enlisted transaction or its own native transaction outside one. If validation or a database operation fails, the operation rolls back without publishing provisional UI data. The draft remains available for correction and retry. CommitForm leaves the form's draft and binding state intact, including when an enclosing Transaction subsequently rolls back. After a committed operation, Refresh the window and call `ReloadForm()` to accept the current committed record and release the draft. ReloadForm discards unsaved field changes and loads the selected row from the existing committed snapshot. BindForm, BeginInsert and ReloadForm perform UI state changes and are excluded inside a Transaction. `Unbind("Form")` detaches the editing form.

#### Inserting and deleting records from a DataGrid

In all four native toolkits, Insert in a focused editable DataGrid produces a RowInsert event. Delete produces a RowDelete event for the selected row. Programs can use `ProposeInsert() As UIEvent` and `ProposeDelete(rowIndex As Integer) As UIEvent` to create equivalent proposals, including in Headless execution or from a button handler. No database write occurs when a proposal is created. Incomplete or stale native edit coordinates are rejected. A recorded proposal is tied to its grid binding and original context; supplying one from an obsolete binding or a different grid raises an exception.

`InsertRecord(proposal As UIEvent, values As Dictionary(Of String,DBValue)) As Boolean` accepts a RowInsert proposal and a dictionary keyed by projected output column labels. Eligible columns include nonidentity primary-key fields. Supplied values must match the DBColumn type and constraints, and each required field without a default must be supplied or already fixed by a master-detail relationship. Omitted identity, defaulted and nullable fields are generated by the database, take their database defaults or become SQL NULL. A successful record insertion returns True. For a known primary key, the driver verifies the inserted values through a locked read of the record. Where the key is generated, drivers with SupportsReturning use native inserted-row results to obtain the key and verify the stored values. Other drivers confirm the exact affected row count.

`DeleteRecord(proposal As UIEvent) As Boolean` accepts a RowDelete proposal. The driver checks that the selected record's actual primary key and entire projected original row still match its captured values while holding a write-compatible lock. The delete must affect exactly one record, and the captured primary key must then be absent. A missing or changed record raises an exception, preserving its current database state. Native foreign-key constraints and configured actions such as Cascade or SetNull apply. A successful deletion returns True.

InsertRecord and DeleteRecord participate in GeoBasic Transactions using the same native transaction and operation-savepoint mechanism as CommitForm and CommitEdit. Successful changes remain invisible to database query bindings until the next refresh of committed data. Program handlers can confirm deletions or reject any proposed operation by declining to invoke its committing method.

#### Modal dialogs

ShowDialog(kind, title [, message]) shows a native modal dialog attached to an open window and waits for its response. Kind is case-insensitive.

| Kind | Third argument | Return value |
|---|---|---|
| Message | Message text | OK |
| Confirm | Question text | Yes, No or Cancel |
| OpenFile | Optional initial path | Selected file path or an empty string |
| SaveFile | Optional initial path | Selected file path or an empty string |
| Password, Secret | Prompt text | Accepted secret or an empty string on cancellation |
| MFA | Prompt text | Accepted verification code or an empty string on cancellation |

The file dialogs return a path for the caller to use with the file library. Cancelling the execution during a modal dialog dismisses it and closes its window. Headless returns OK for Message, Cancel for Confirm and an empty string for file and secret dialogs when invoked through ShowDialog.

`ShowSecret(title As String, message As String [, mask As String [, individualCells As Boolean [, conceal As Boolean]]]) As String?` presents a native secure-input modal dialog on an open window. A successful submission returns the complete formatted string, including literal mask characters. Cancellation returns Nothing, distinct from accepting an empty unrestricted value. A mask is case-sensitive for literals. Its tokens are `#` (ASCII digit), `@` (ASCII letter), `?` (ASCII letter or digit), `*` (any single non-control, non-surrogate BMP character), and `\` (escape the following character as a literal). Other non-control BMP characters are literals. A mask must match the entire value and may contain up to 256 positions. For example, `#####/abc` accepts `12345/abc` and rejects `abc/##/##`. Invalid input leaves the native modal open with a validation message. An empty mask permits a valid Unicode string of up to 4,096 UTF-16 code units without control characters.

IndividualCells defaults to False. True requires a mask with 1–32 editable positions and presents each as a separate character field, with literal positions displayed between them. Conceal defaults to True for ShowSecret and the Password and Secret dialog shortcuts; False displays input as ordinary text. The MFA shortcut defaults to the mask `######`, IndividualCells True and Conceal False. `ShowDialog(kind, title, message [, mask [, individualCells [, conceal]]])` permits these extra options for Password, Secret and MFA only and maintains its String return contract, using an empty string for cancellation. Headless ShowSecret returns Nothing. Secret dialog values travel directly to the calling execution and the native adapters exclude them from ordinary UI events. The returned String? is available to the program for subsequent processing. As with other native modal dialogs, the operation is excluded within Transaction.

```basic
Class FormModel
    Public Property Station As String
End Class

Dim model = New FormModel()
model.Station = "Bath Spa"
Dim window = New UIWindow("Station", "Native")
Dim field = New UIElement("TextBox", "station")
window.Add(field)
field.Bind(model, "Station", "Text", True)
window.Show()
```

#### Backends and portability

The bundled backends are selected by case-insensitive names. Windows uses native Win32 controls on Windows. Tk creates Tk controls using Python's tkinter library. GTK and its alias GNOME create GTK 4 controls using PyGObject. Qt and its alias KDE create Qt 6 Widgets using PySide6. The Headless backend provides a model and event-wait interface for nonvisual tests. Native selects Windows on Windows and Tk on other supported platforms.

Terminal renders the abstract window as character-cell controls in an interactive terminal, with one open window per process. It receives keyboard input and produces the standard Click, Change and Close events. Use Tab and Shift+Tab to move focus, Enter to activate a button, Space to toggle a check box, the arrow keys to change a selection and Escape to close the window. Page Up and Page Down scroll the contents. Layout sizes adapt to the terminal's character-cell dimensions.

Terminal provides read-only DataGrid display and row selection. Raster canvases render in character cells. With canvas focus, use the arrow keys to move the raster cursor and Enter to emit a canvas Click. With TrackInput enabled, arrow movement emits PointerMove and keys outside the terminal navigation commands emit KeyDown. Web canvases display a placeholder. OpenFile and SaveFile dialogs accept typed paths. Secret dialog requests raise a runtime error.

Tk, GTK and Qt require their corresponding Python toolkit dependencies. GeoBasic uses `python` on Windows and `python3` elsewhere by default. The `GEOBASIC_PYTHON` environment variable selects a shared alternative executable. `GEOBASIC_GTK_PYTHON` and `GEOBASIC_QT_PYTHON` take precedence for their respective adapters. A missing toolkit or failure to open a display produces a runtime error when showing the window.

All graphical backends receive the same abstract window and control tree, including layout orientation, visibility, enabled state, dimensions, text and checked state. They emit the same Click, Change and Close events. GeoBasic applies object bindings and dispatches event handling through its common UI model. Visual appearance and sizing follow the toolkit's conventions.

The public C# `IUiBackend` interface receives immutable window and control snapshots and returns toolkit events. An embedding host registers a backend factory with `UiBackends.Register(name, factory)` before running GeoBasic code. A program can use any registered toolkit with the same XML descriptions, element model, data bindings and event handlers.

### Optional Map module

`Import Map` enables geographic visualisation in source and compiled programs. MapView and MapLayer are native reference types, initially Nothing when declared without an initializer. Create them through the module and MapView methods. MapView uses an existing UICanvas or creates a canvas for display on any supported UI toolkit.

| Module routine | Arguments | Result |
| --- | --- | --- |
| Map.Create | width, height As Integer | MapView |
| Map.Attach | canvas As UICanvas | MapView |
| Map.Project | x, y As Number, source, target As String | Double[] |

Coordinates are x/y (longitude/latitude or easting/northing). CRS names include EPSG:4326 (WGS84), EPSG:3857 (Web Mercator), EPSG:27700 (British National Grid) and EPSG:32601–32660 / EPSG:32701–32760 (WGS84 UTM north and south). British National Grid uses a Helmert datum transformation, adequate for general visualisation. Applications requiring survey-grade accuracy should use authoritative grid-shift transformations. See the [Ordnance Survey guide to coordinate systems in Great Britain](https://www.ordnancesurvey.co.uk/documents/resources/guide-coordinate-systems-great-britain.pdf). Map.Project returns two elements in the target CRS. Geographic coordinates use decimal degrees and projected coordinates use metres.

| MapView property | Type |
| --- | --- |
| Canvas | UICanvas |
| Longitude, Latitude, Zoom | Double |
| Projection, Basemap, Attribution | String |
| Background | String (read/write) |
| LayerCount | Integer |
| Layers | MapLayer[] |
| Selection | JsonValue (Nothing when no feature is selected) |

| MapView method | Arguments | Result |
| --- | --- | --- |
| AddGeoJson | name As String, data As JsonValue [, sourceCrs As String] | MapLayer |
| LoadGeoJson | name, path As String [, sourceCrs As String] | MapLayer |
| Layer | name As String | MapLayer |
| RemoveLayer | name As String | Boolean |
| MoveLayer | name As String, index As Integer | Void |
| SetProjection | crs As String | Void |
| SetView | longitude, latitude, zoom As Number | Void |
| FitLayers | () | Void |
| FitBounds | west, south, east, north As Number | Void |
| Pan | dx, dy As Number | Void |
| ZoomBy | delta As Number [, x, y As Number] | Void |
| CoordinateToScreen | longitude, latitude As Number | Double[] |
| ScreenToCoordinate | x, y As Number | Double[] |
| SetBasemap | name As String | Void |
| SetTileBasemap | template, attribution As String [, userAgent As String] | Void |
| SetBackground | colour As String | Void |
| Render | () | Void |
| Select | x, y As Number [, tolerance As Number] | JsonValue |
| ClearSelection | () | Void |
| LeafletHtml | () | String |
| SaveLeaflet | path As String | Void |

Layers accept GeoJSON features, collections and bare geometries, including points, lines, polygons with holes, multi-geometries and geometry collections. GeoJSON inputs default to WGS84 according to RFC 7946. The optional sourceCrs argument explicitly identifies a projected input. Coordinates are normalised to geographic WGS84 when loaded. MapLayer.GeoJson exposes the normalised feature data. Layer names are case-insensitively unique within a map and layer order is zero-based, bottom to top. A map supports up to 64 layers, each with a maximum input of 16 MiB, 100,000 features and one million coordinate positions. Layer returns Nothing when the name is absent. Invisible layers are excluded from normal display and hit testing.

View centre, bounds, and coordinate conversion always use geographic longitude and latitude. Screen coordinates are logical raster pixels from the top-left. Pan uses pixel displacement, as when dragging the map. Zoom is in the range 0 to 22. Positive zoom deltas increase magnification. FitLayers uses visible layers, and FitBounds accepts west greater than east for regions crossing the antimeridian. The optional ZoomBy anchor holds the geographic position beneath that pixel. Select tests visible features from the uppermost layer down and returns a JSON object with the layer name, zero-based feature index and feature. It returns Nothing for a miss. Render paints the map into its canvas. Call UIWindow.Refresh after rendering to update a displayed Canvas control. UIEvent.X and UIEvent.Y provide logical click coordinates, and UIEvent.CanvasRevision identifies the displayed frame.

| MapLayer property | Type |
| --- | --- |
| Name, Fill, Stroke | String |
| Visible | Boolean (read/write) |
| Opacity | Double (read/write, 0 to 1) |
| StrokeWidth, PointRadius | Double |
| FeatureCount | Integer |
| GeoJson | JsonValue |

| MapLayer method | Arguments | Result |
| --- | --- | --- |
| SetStyle | fill, stroke As String, width, radius As Number | Void |
| SetFeatureStyle | index As Integer, fill, stroke As String, width, radius As Number | Void |
| ClearFeatureStyle | index As Integer | Void |

Colours use the UICanvas rules, including #RRGGBB and #AARRGGBB. Stroke widths and point radii use logical pixels. Feature overrides remain in effect until cleared.

SetBasemap accepts None or OSM. The default is None, allowing completely offline vector maps. OSM uses the public OpenStreetMap raster tile service with visible-tile requests, attribution and a bounded cache. SetTileBasemap selects a custom HTTP(S) or local XYZ tile template containing {z}, {x} and {y} with appropriate attribution. Unavailable tiles leave the background visible. Raster basemaps require EPSG:3857. For public OSM tiles, see the [OSMF tile usage policy](https://operations.osmfoundation.org/policies/tiles/).

LeafletHtml and SaveLeaflet create a self-contained HTML snapshot with the pinned Leaflet browser renderer, layers, styles, view and selection. The browser uses Web Mercator, supports panning, zooming, layer controls and selection and can render vector layers offline. An export opened directly from a file shows vector features and attribution; serve the document over HTTP(S) to enable public OSM tiles with a valid browser referrer. Native local tile paths are omitted from exported HTML. Custom browser tile URLs must be suitable for public HTTP(S) access and contain no credentials, query parameters or fragments. The browser maintains its own interactive state. A subsequent native embedded web-view bridge will allow two-way communication with a running GeoBasic program.

Map.Project, map property reads, Layer, CoordinateToScreen, ScreenToCoordinate and LeafletHtml may be called inside Transaction blocks. Native map creation, mutations, rendering and file operations are excluded from transactions.

### Optional Credentials module

`Import Credentials` lets a program keep passwords, keys and saved sign-ins in the credential store of the operating system, instead of in its source or in an ordinary file. The module is available from version 0.47. It uses Windows Credential Manager on Windows and the Secret Service, such as GNOME Keyring, on Linux. From 0.51, macOS stores generic passwords under the service `uk.geoshade.GeoBasic` in the signed-in user's default file-based keychain. Credential names identify accounts within that service.

| Routine | Arguments | Result | Meaning |
| --- | --- | --- | --- |
| Credentials.Read | name As String | String? | The saved secret, or Nothing if there is none with that name |
| Credentials.Save | name, secret As String | None | Saves the secret, and replaces any with the same name |
| Credentials.Remove | name As String | Boolean | Removes the secret. False if there was none with that name |

```basic
Import Credentials

Dim key = Credentials.Read("Timetable service")
If key = Nothing Then
    Throw "Save the key first: geobasic save-credential ""Timetable service"""
End If
```

The `geobasic save-credential <name>` command asks for a secret without showing it, and saves it for programs to read. If its input is redirected, it reads the first line instead. It does not accept the secret as an argument, because shells keep a history of commands.

A name has between 1 and 128 characters, with no spaces at either end and no control characters. Names are case-insensitive. A secret can have up to 2,560 bytes of UTF-8 text and cannot contain character code 0. The size limit is that of Windows, and applies on every system. The interactive macOS prompt rejects lines of 1,023 bytes or more to avoid saving truncated input. Use redirected standard input or `Credentials.Save` for longer values.

Secrets belong to the user who is signed in to the computer. The operating system encrypts them on disk and keeps them from other users. It does not keep them from other programs that the same user runs, including other GeoBasic programs. All GeoBasic programs share one set of names, so choose a name that says which program or service it is for.

Only a program can import Credentials. A named module that imports it produces an error, whether it is source or compiled. The program reads the secret and passes it to the module, which makes clear which modules receive it.

Read, Save and Remove raise an exception if the store cannot be used. They never save a secret anywhere else. Read returns Nothing only if the store has no such secret, and raises an exception if the store is locked. The usual causes are:

- **Linux without a desktop session.** Servers and containers often have no Secret Service, or one that nobody has unlocked. The libsecret library must also be installed. On a desktop, the system may ask the user to unlock the store, and the program waits for the answer.
- **Windows over SSH.** Windows does not provide Credential Manager to network sessions or to some services.
- **macOS Keychain.** A locked or unavailable default keychain raises an error. Unlock it in Keychain Access. macOS may require the user's permission for another executable to access a saved item. A session without an interactive desktop may be unable to obtain permission.

On such systems, supply the secret in another way, such as an environment variable that the program reads with [Environment](#environment-variables). The three routines are external operations, so they cannot be used inside a Transaction.

### Databases

The native `Database` type represents an explicitly opened connection to a database driver. `New Database(driver, source)` selects a registered driver by its case-insensitive name and passes a driver-specific connection string to it. The supplied relational names are `SQLite`, `PostgreSQL`, `MySQL` and `SQLServer`. SQLite's `Data Source=:memory:` creates a temporary database for the lifetime of that connection, while `Data Source=stations.sqlite` opens or creates a persistent file. Server drivers connect to an existing database using their respective ADO.NET connection strings. The `Spreadsheet` driver opens or creates an XLSX or ODS workbook and presents a materialised editable snapshot. Opening an already open connection is idempotent. Close releases its resources. The runtime also disposes connections at the end of execution. Drivers can be added by embedding hosts through the public C# `IDatabaseDriver`, `IDatabaseConnection` and `DatabaseDrivers.Register` APIs.

| Member | Type or signature | Behaviour |
|---|---|---|
| Driver | String | Registered driver name |
| IsOpen | Boolean | Whether the connection is open |
| SupportsTransactions | Boolean | Transaction capability of the open connection |
| SupportsSavepoints | Boolean | Nested transaction capability |
| SupportsReturning | Boolean | Capability to return inserted rows |
| SupportsTransactionalDdl | Boolean | Capability to commit or roll back schema operations atomically |
| SupportsJoinedQueries | Boolean | Capability to execute aliased and joined query shapes |
| SupportsAdvancedQueries | Boolean | Capability to execute expression-based filters, grouped queries and subqueries |
| SupportsAnalyticQueries | Boolean | Capability to execute common table expressions, window functions and set operations |
| SupportsFormulaEvaluation | Boolean | Capability to recalculate spreadsheet formulas |
| Open | () | Opens the connection |
| Close | () | Closes the connection |
| Tables | () → String[] | Names of tables |
| Columns | (table As String) → String[] | Names of a table's columns |
| Recalculate | () | Recalculates the workbook on a connection that supports formula evaluation |

`DBValue` represents a database scalar. `New DBValue(value)` accepts Integer, Integer?, Double, Boolean, String, String?, DateTime, Duration, an Enum, an Integer[] containing bytes from 0 through 255, another DBValue or Nothing. Nothing produces a DBValue representing SQL NULL. The value is immutable, including binary contents. The read-only `Kind` property returns Null, Integer, Double, Boolean, String, DateTime, Duration or Blob. `IsNull` tests for SQL NULL. `ToInt()`, `ToDbl()`, `ToStr()`, `ToBool()`, `ToDateTime()`, `ToDuration()` and `ToBytes()` request an explicit scalar conversion. A NULL or incompatible value raises an exception when converted to a non-nullable destination. SQLite stores Boolean and enumeration values as integers and temporal values in text representation. Its returned DBValue kind reflects SQLite's actual storage class.

`New DBQuery(table As String)` constructs an immutable table query. Every builder method returns a new query. Multiple predicates combine using logical AND. Identifiers are passed separately to the driver and values are bound as parameters.

| Member | Signature | Behaviour |
|---|---|---|
| Table | String | Query's table name |
| Where | (column As String, operation As String, value As DBValue) → DBQuery | Adds a comparison. Operators are `=`, `<>`, `!=`, `<`, `<=`, `>`, `>=`, `LIKE`, `NOT LIKE` |
| WhereNull | (column As String) → DBQuery | Filters for SQL NULL. Where with `=` or `<>` and a NULL value also tests for NULL or its absence |
| OrderBy | (column As String [, descending As Boolean]) → DBQuery | Appends a sort key, ascending by default |
| Project | (columns As String[]) → DBQuery | Selects named columns |
| Limit | (count As Integer [, offset As Integer]) → DBQuery | Restricts the result to a non-negative count and offset |
| AllRows | () → DBQuery | Explicitly authorises a write without a predicate |
| Alias | (alias As String) → DBQuery | Identifies the base table for qualified references |
| InnerJoin | (table As String, alias As String, leftColumn As String, rightColumn As String) → DBQuery | Adds rows whose join columns match |
| LeftJoin | (table As String, alias As String, leftColumn As String, rightColumn As String) → DBQuery | Includes unmatched left-side rows with SQL NULL right-side columns |
| ProjectAs | (column As String, alias As String) → DBQuery | Appends a projection with an explicit output column name |

A joined query requires a base alias before the first join. Aliases are unique case-insensitively and cannot contain a period. The left and right join columns are qualified names such as `s.operator_id` and `o.id`, with the left alias already present and the right alias identifying the new table. Joins combine in the order supplied and may join the same physical table multiple times using different aliases. Joined comparisons, sorts and projections use qualified names. `Project` replaces the projection and uses the physical column names as result labels. `ProjectAs` appends a qualified or single-table named projection. Joined Select and SelectOne require explicit projected columns, with distinct output names. Count and Exists can omit projections and respect predicates and limits. Join and alias queries support reads only. A custom adapter must implement the extended query shape and advertise SupportsJoinedQueries before it receives these reads.

Output names determine dictionary keys and typed mapping targets. In a LeftJoin, columns on an unmatched right-hand row produce SQL NULL, so a typed destination needs an appropriate nullable type. The ordinary column-to-member mapping remains available for joined results. Joined queries participate in native database transactions, including MySQL's requirement for transactional tables on each side of the join.

#### Database expressions, aggregation and subqueries

`New DBExpr(column As String)` constructs a column reference, `New DBExpr(value As DBValue)` a bound scalar value and `New DBExpr(query As DBQuery)` a subquery expression. DBExpr values are immutable. Their read-only Kind identifies the expression category. Expression builders return DBExpr and distinguish scalar expressions from predicates. Identifiers and operators are validated by the runtime, while values are bound in the native command, including those in nested queries.

| DBExpr builder | Arguments | Behaviour |
|---|---|---|
| Compare | operation As String, other As DBExpr or DBValue | Compares scalar expressions using the Where comparison operators |
| And, Or | predicate As DBExpr | Combines predicates with explicit grouping |
| Not | () | Negates a predicate |
| IsNull, IsNotNull | () | Tests a scalar for SQL NULL |
| Between | lower, upper As DBExpr or DBValue | Tests inclusive bounds |
| In, NotIn | values As DBValue[] or query As DBQuery | Tests membership in a list or single-column subquery |
| Aggregate | function As String [, distinct As Boolean] | Creates an aggregate scalar expression |
| Exists | () | Converts a DBExpr constructed from a DBQuery into an existence predicate |
| Outer | () | Marks a qualified column reference as belonging to the immediately enclosing query |

Compare accepts `=`, `<>`, `!=`, `<`, `<=`, `>`, `>=`, `LIKE` and `NOT LIKE`. Equality or inequality with an explicit SQL NULL value becomes an IS NULL or IS NOT NULL test. Other comparisons with an explicit NULL value raise an error. Predicates follow SQL three-valued logic, so comparisons against NULL data yield unknown and WHERE/HAVING retain only true results. IN with an empty list is false and NOT IN with an empty list is true. NULL elements in a membership list use ordinary SQL membership semantics. Values containing text that resembles SQL remain parameter values.

| Additional DBQuery builder | Arguments | Behaviour |
|---|---|---|
| Where | predicate As DBExpr | Appends a row filter, combined with prior filters using AND |
| GroupBy | column As String or columns As String[] | Appends grouping columns |
| Aggregate | function As String, column As String, alias As String [, distinct As Boolean] | Appends a named aggregate projection |
| Having | predicate As DBExpr | Appends a group filter, combined with prior group filters using AND |
| ProjectAs | expression As DBExpr, alias As String | Appends a named scalar or aggregate projection |
| OrderBy | expression As DBExpr [, descending As Boolean] | Appends a scalar or aggregate sort expression |

Supported aggregates are COUNT, SUM, AVG, MIN and MAX. The `*` operand is available for COUNT without DISTINCT and counts all input rows. An ordinary COUNT ignores NULL values; DISTINCT counts or aggregates distinct non-NULL values. COUNT returns Integer and AVG returns Double for a nonempty numeric aggregate. SUM of Integer columns returns Integer within its range, with the database's native numeric limits applying. SUM of Double columns returns a floating-point value. MIN and MAX preserve compatible native scalar values. SUM, AVG, MIN and MAX return SQL NULL where there are no non-NULL inputs. Use a nullable scalar or DBValue result when an aggregate may be absent. Aggregate input types, comparison collation and precision follow the database's supported operations.

Grouping requires explicit projected columns for Select and SelectOne. Every local nonaggregated column in a grouped or aggregate-only projection, HAVING predicate or sort must be included in GroupBy. Aggregate expressions are available in projection, HAVING and ordering; row filters precede grouping, so WHERE excludes local aggregate expressions. An aggregate-only query without GroupBy produces one row even with no matching input, unless a HAVING or limit condition excludes it. Count and Exists inspect the result rows or groups, respecting HAVING, filters and limits. A grouped Count or Exists can omit an explicit projection.

Subqueries can be used in scalar projections or comparisons, IN/NOT IN and EXISTS/NOT EXISTS predicates. Membership requires exactly one explicit projected column. Scalar subqueries also require exactly one projected column and a limit of at most one row or an ungrouped aggregate projection. EXISTS can omit its projection. A scalar subquery that returns zero rows evaluates to SQL NULL. For a correlated subquery, give the enclosing table an alias and apply Outer to a qualified DBExpr in the nested query. The reference resolves to the immediately enclosing query and cannot be shadowed by an inner alias. Ordinary references remain local to their own query. Nested queries share the same connection and parameter binding and are checked for transactional capabilities on every table.

Update and Delete may use composed Where predicates on an ordinary single-table query, including column comparisons, ranges, membership values and logical groups. An advanced write still requires a filter or AllRows. Joined, grouped, projected, ordered or limited queries and subquery expressions are read-only. Custom database adapters advertise SupportsAdvancedQueries before receiving extended queries so unsupported query shapes cannot be silently misinterpreted.

#### Common table expressions

`With(name As String, definition As DBQuery)` returns a query with a named common table expression (CTE). The definition must have explicit projected columns with unique output names. A reference to the CTE as a source table or joined table uses those names as columns. A query may declare several CTEs on its root. Their names must be unique within that query, compared case-insensitively. Definitions are available to subsequent definitions, the main query, its set operation branches and nested subqueries. A CTE name takes precedence over a physical table with the same name in its scope. Recursive definitions, forward references and nested With declarations raise an error. The CTE and its consumers share a single native SQL statement and connection, including any enlisted database transaction.

```basic
Dim totals = New DBQuery("stations").GroupBy("region").ProjectAs("region", "Region").Aggregate("SUM", "platforms", "Total")
Dim ranked = New DBQuery("totals").With("totals", totals).ProjectAs("Region", "Region").ProjectAs("Total", "Total").Window("RANK", "*", "Place", New DBWindow().OrderBy("Total", True))
Dim results = db.Select(ranked.OrderBy("Place"))
```

The definition's projection and filters determine its rows. A limit on a definition restricts those rows before they reach its consumers. Ordering without a limit on an intermediate result gives no guarantee of the final row order. Apply OrderBy to the consuming query to order its returned rows.

#### Window functions

`New DBWindow()` creates an immutable window definition with no partition columns, ordering or explicit row frame. Every builder returns a new DBWindow. Its read-only properties are PartitionColumns (String[]), OrderCount (Integer), HasFrame (Boolean) and FrameStart and FrameEnd (Integer?). Both bounds default to Nothing. Window partitioning and ordering accept local column names, including qualified names on joined queries.

| DBWindow builder | Arguments | Behaviour |
|---|---|---|
| PartitionBy | column As String or columns As String[] | Appends unique partition columns |
| OrderBy | column As String [, descending As Boolean] | Appends an ascending or descending ordering key |
| RowsBetween | start As Integer?, end As Integer? | Defines inclusive row-frame bounds |

Window functions operate over rows of the result after Where filtering and retain the individual rows. PartitionBy divides these rows into groups. An empty partition list treats all rows as one partition. OrderBy inside the window specifies the order used by the function within each partition. The containing query's own OrderBy determines output order.

RowsBetween allows a negative offset for preceding rows, zero for the current row and a positive offset for following rows. Nothing as the start represents unbounded preceding and Nothing as the end represents unbounded following. Finite offsets are limited to the interval -2147483647 through 2147483647 and the start must precede or equal the end. An explicit frame requires at least one window ordering column. When a frame is omitted the selected database applies its native default. Supply `RowsBetween(Nothing, Nothing)` with an ordered window to include the whole partition in frame-sensitive calculations.

| Window builder | Arguments | Result |
|---|---|---|
| DBQuery.Window | function As String, column As String, alias As String, window As DBWindow [, offset As Integer [, defaultValue As DBValue]] | DBQuery with a named window projection |
| DBExpr.Window | function As String, window As DBWindow [, offset As Integer [, defaultValue As DBValue]] | DBExpr containing a window function |
| DBExpr.Over | window As DBWindow | DBExpr applying a window to a non-distinct aggregate |

Function names are case-insensitive. DBExpr.Window accepts a local column or literal value as its operand. The Kind of a window expression is Window.

| Function | Result |
|---|---|
| ROW_NUMBER | Integer, the sequential position within a partition starting at one |
| RANK | Integer, the rank of the current row, with equal ordering values sharing a rank and gaps after ties |
| DENSE_RANK | Integer, rank with equal values sharing a rank and no gaps after ties |
| LAG, LEAD | Value of a preceding or following row in partition order |
| FIRST_VALUE, LAST_VALUE | Value in the first or last row of the current frame |
| COUNT | Integer, count of rows for `*` or non-NULL operand values |
| SUM, AVG, MIN, MAX | Aggregate over the current partition or frame, with the ordinary aggregate return types |

Ranking functions require the `*` operand. COUNT also supports `*`. Other window functions require a scalar operand. Ranking, LAG, LEAD, FIRST_VALUE and LAST_VALUE require a window ordering key. Ranking, LAG and LEAD cannot specify a row frame. Only LAG and LEAD accept an offset and a default. Their offset is a positive Integer up to 2147483647 and defaults to one. A missing preceding or following row produces SQL NULL unless a compatible default value is supplied. Choose nullable result members where a value may be absent. Native database comparison, NULL ordering and tie semantics apply.

```basic
Dim ordered = New DBWindow().PartitionBy("region").OrderBy("id")
Dim running = ordered.RowsBetween(Nothing, 0)
Dim calculations = New DBQuery("stations").ProjectAs("id", "Id").Window("ROW_NUMBER", "*", "Sequence", ordered).Window("LAG", "platforms", "Previous", ordered).ProjectAs(New DBExpr("platforms").Aggregate("SUM").Over(running), "RunningTotal")
Dim rows = db.Select(calculations.OrderBy("id"))
```

Window expressions can appear in projections and order expressions of ungrouped queries. OrderBy can refer to a named window projection using its output alias. WHERE, HAVING, aggregate operands, nested window operands and grouped queries reject local window functions. DISTINCT window aggregates are excluded. Use a CTE to filter or group window results in an outer query, or to apply a window function to the results of a grouped query. Window COUNT and rankings return Integer, window AVG returns Double and integral SUM retains the portable Integer result within range, including projections from CTEs and set operations.

#### Set operations

Set operations combine two query results by projection position. Each branch must explicitly project the same number of columns, and the corresponding columns must have compatible database types. The combined result retains the output names of the first branch.

| DBQuery builder | Argument | Behaviour |
|---|---|---|
| Union | query As DBQuery | Combines rows from both results and removes duplicates |
| UnionAll | query As DBQuery | Combines all rows, retaining duplicates |
| Intersect | query As DBQuery | Returns the distinct rows present in both results |
| Except | query As DBQuery | Returns the distinct rows present in the left result and absent from the right |

Builders associate from left to right. An explicitly nested operand has its own grouping. When set operations are present, OrderBy and Limit on the root query apply to the complete combined result. OrderBy accepts only the root's output column names or aliases. An operand may specify its own ordering and limit, including a further compound query. To limit the first branch independently, place that branch in a CTE and use it as the initial query source. Compound branches cannot refer directly to an enclosing row through Outer. A nested local subquery within a branch retains ordinary correlation rules.

```basic
Dim western = New DBQuery("stations").Where("region", "=", New DBValue("West")).ProjectAs("code", "Code")
Dim southern = New DBQuery("stations").Where("region", "=", New DBValue("South")).ProjectAs("code", "Code")
Dim codes = db.Select(Of String[])(western.Union(southern).OrderBy("Code").Limit(20))
```

Count and Exists operate on the rows of the final combined result, respecting duplicate removal and pagination. Select and SelectOne use the ordinary typed result mapping. CTEs, window functions and set operations are read-only query shapes and cannot target Update or Delete. Values remain native SQL parameters throughout definitions, branches and nested queries. The four relational drivers and Spreadsheet advertise SupportsAnalyticQueries. A custom driver must advertise the same capability before it receives these query shapes. The connected server must also support the native SQL operations. MySQL requires version 8.0.31 or later for Intersect and Except. See the [MySQL set operation documentation](https://dev.mysql.com/doc/refman/8.0/en/set-operations.html).

The portable operations below are synchronous. They operate on an open Database. A connection already executing an operation raises an exception on a concurrent or reentrant method call. Rows are materialised before being returned to GeoBasic and have no live reader. Count and Exists apply the query's filtering and limits. Update and Delete require at least one predicate or explicit AllRows, and reject projection, ordering and pagination.

| Member | Arguments | Result |
|---|---|---|
| Select | query | List(Of Dictionary(Of String,DBValue)) |
| Select(Of T) | query [, map] | T, an array or List of row values |
| SelectOne(Of T) | query [, map] | T, requiring exactly one row |
| Count | query | Integer |
| Exists | query | Boolean |
| Insert | table, values [, map] | Integer, affected rows |
| InsertMany | table, array or List of values [, map] | Integer, affected rows |
| InsertReturning(Of T) | table, values, columns [, map] | T, the single returned row |
| Update | query, values [, map] | Integer, affected rows |
| Delete | query | Integer, affected rows |

The optional mapping is a `Dictionary(Of String,String)` from database column names to GeoBasic member names. A row can be a `Dictionary(Of String,DBValue)`, scalar, class or record. Scalar projections require exactly one column. Typed entity projections require each selected column to identify a writable public field or property, or a record field, through the map or by name. Matching is case-insensitive. A concrete class is constructed using its implicit or public parameterless constructor. Ordinary assignment and property setter semantics apply. Unselected fields retain their constructed defaults. SQL NULL maps to Nothing for String?, Integer? and binary Integer[] destinations. A non-nullable String field rejects SQL NULL. A DBValue destination preserves the database value directly.

Insert and Update accept row dictionaries, concrete class instances or records. Without a map the public readable data members of an entity supply column names and values. A map explicitly selects and renames members. Nested entity and collection relationships require separate queries. InsertMany uses a database transaction or a nested savepoint to group the constituent inserts. InsertReturning requires driver support and a nonempty list of returned column names. The returned values can include a generated primary key.

For driver-specific SQL and schema management, `ExecuteSql(sql As String [, parameters As Dictionary(Of String,DBValue)])` returns the affected row count. `QuerySql(sql [, parameters])` returns the ordinary list of row dictionaries. `QuerySql(Of T)(sql [, parameters])` returns a typed array or list. SQLite named parameters can be supplied using names such as `code` for `@code` in SQL. Raw SQL is intended for schema setup and driver-specific operations. These methods and schema inspection are only available outside Transaction blocks. Raw commands cannot manage SQLite transactions or savepoints directly or disable foreign key enforcement. SQLite requires single quotes for text literals and uses double quotes for identifiers, so misspelled columns raise errors.

The server adapters accept named parameters using the `@name` convention. Raw server SQL accepts individual schema, data and inspection statements. Use ordinary quoted literals and identifiers, and bind values containing backslashes using parameters. Session and transaction control, executable comments and multiple semicolon-separated statements are excluded. The adapters also check native session state around raw execution. Database-specific DDL remains available within these rules.

#### Driver portability

The `Postgres` and `SQL Server` names also resolve to the PostgreSQL and SQLServer drivers respectively.

#### Spreadsheet driver

`New Database("Spreadsheet", source)` opens an XLSX or ODS workbook into a private materialised snapshot. The names XLSX and ODS also resolve to Spreadsheet. The source can be a file path such as `stations.ods`, or a connection string such as `Data Source=stations.xlsx;Header Row=2;Title Column=B`. Header Row is the physical one-based row containing column headings and defaults to 1. Title Column is an Excel-style column letter or one-based column number and defaults to A. These options apply to each worksheet. Close and reopen the connection to import later file changes. Opening an existing workbook evaluates its formulas in memory without writing the file. Opening a missing path creates a new workbook with a blank Sheet1 worksheet, provided the parent directory exists and the extension is XLSX or ODS.

`Tables` returns generated table identifiers. `_Sheets` has Name, TableName and CellsTableName columns, mapping each original worksheet name to the corresponding worksheet and cell-address table. A worksheet table exposes `_Row`, its physical one-based row number, `_RowTitle`, its title from the configured title column, and a column for each imported header. Rows strictly below Header Row form the worksheet data. Blank physical rows are omitted, and missing cells produce SQL NULL. Header and sheet names are converted into valid identifiers by replacing sequences of invalid characters with underscores and prefixing names beginning with digits. Empty header values use their column letters. Colliding names receive numeric suffixes, and generated names do not collide with reserved metadata names. `_Sheets` and `Columns` expose the actual generated identifiers.

Each worksheet has a corresponding address table, normally its data table name followed by `_Cells`. It exposes populated cells, including those in header rows and formula cells without cached values. The columns are as follows.

| Column | Meaning |
|---|---|
| Address | Cell reference such as `B3` |
| Row | Physical one-based row number |
| Column | Excel-style column letters such as `B` or `AA` |
| Value | Literal or calculated typed value, or SQL NULL |
| Kind | Spreadsheet value kind |
| Formula | Formula text where supplied by the workbook |
| RowTitle | Original row title from the configured title column |
| ColumnTitle | Original column title from Header Row |

An absent cell has no individual address-table record. Query it through the worksheet row to obtain SQL NULL for that cell. An explicit NULL write creates or retains an addressable blank cell with Kind Null. A row can contain explicit NULL cells. Numeric, text and Boolean values are provided using portable database scalars. Spreadsheet Boolean values use integer storage, and date serial numbers in XLSX remain numeric. Explicit ISO date and time values are exposed as text. ODS dates and times use textual values. Formula cells expose calculated values independently of their imported cache and retain their formula text.

The imported workbook is bounded by the Excel grid dimensions, 500,000 populated or formula cells in total, and 1,998 observed columns per worksheet data table. Generated identifier bases are capped at 128 characters before collision disambiguation. Imported XML parts are limited to 64 MiB each and 128 MiB in total. The driver also limits original text to 32 million characters and derived titles to 64 million characters.

Select, SelectOne, Count, Exists, typed mapping, joined queries, expression predicates, aggregation and analytic queries are supported. TableExists and Columns inspect the snapshot. Insert, InsertMany, InsertReturning, Update and Delete write to the worksheet and address tables. SupportsTransactions, SupportsSavepoints, SupportsReturning, SupportsJoinedQueries, SupportsAdvancedQueries, SupportsAnalyticQueries and SupportsFormulaEvaluation are True. SupportsTransactionalDdl is False. The worksheet-specific creation and formatting methods described below support transactions. Raw SQL, relational schema operations, migrations and worksheet renaming are unavailable.

##### Spreadsheet writes

On a worksheet table, Insert requires an explicit Integer `_Row` greater than Header Row, within the worksheet coordinate limits. The row must be absent and at least one known worksheet value must be supplied. An address-table Insert requires an explicit, canonical uppercase A1 `Address` key and at least one of `Value` and `Formula`. The cell must be absent. Both insertion forms support InsertReturning with an explicit projection. Update and Delete require a filtered ordinary single-table query or AllRows. The usual query shape restrictions for a database write apply. Update targets the currently mapped worksheet columns or the address table's Value and Formula fields. `_Sheets`, `_RowTitle`, Row, Column, Kind, RowTitle and ColumnTitle are derived or structural metadata and cannot be changed directly. `_Row` and Address are immutable keys once inserted.

Writing a worksheet-column value or address-table Value stores a literal and removes any existing formula in that cell. Formula is a nonempty String or SQL NULL. A non-NULL Formula assignment takes precedence over a supplied Value. A NULL Formula assignment removes the formula and stores the calculated value as a literal if Value is omitted. Delete on a worksheet table clears all cells of each selected physical row. Delete on the address table removes each selected cell record. No operation shifts other cell coordinates or rewrites their references. Writing a header cell through the address table regenerates the corresponding worksheet column identifiers. Subsequent queries and writes use that new mapping.

SQL NULL, Integer, Double, Boolean, String and DateTime can be written. Duration can be written to ODS workbooks. XLSX native Duration writes and binary Blob values are rejected. Cell text must be valid XML text. The package writer also limits XLSX cell text to 32,767 characters.

InsertMany batches workbook changes and recalculates the resulting model once for the batch. Its savepoint or transaction makes all constituent inserts atomic.

##### Worksheet creation and formatting

These methods on Database are available for Spreadsheet connections. Sheet names refer to the original physical worksheet names in `_Sheets.Name`. Ranges are one-based A1 addresses or rectangles such as `A1:C10`.

| Method | Arguments | Result |
|---|---|---|
| CreateWorksheet | name As String [, headers As String[]] | Void |
| FormatRange | sheet As String, range As String, options As Dictionary(Of String,String) | Void |
| SetSharedFormula | sheet As String, range As String, formula As String | Void |
| SetArrayFormula | sheet As String, range As String, formula As String | Void |
| ClearArrayFormula | sheet As String, range As String | Void |

CreateWorksheet adds a new worksheet and places the optional header strings in the configured Header Row, starting at column A. Names must be unique irrespective of case, contain 1–31 characters and comply with Excel worksheet-name restrictions. The generated data and cell-address tables become immediately queryable.

FormatRange applies the supplied cell style properties to every cell in the range, including empty cells. Keys and enumerated values are case-insensitive. Formatting is applied using the native style representation of each format. The maximum formatting range contains 500,000 cells.

| Formatting key | Value |
|---|---|
| Bold, Italic, Underline, WrapText | true or false |
| FontName | Font family name, 1–255 characters |
| FontSize | Points, 1–409 |
| FontColor, FillColor | Six-digit hexadecimal RGB, for example #DAE8F2 |
| HorizontalAlignment | left, center, right, general, justify |
| VerticalAlignment | top, center, bottom |
| NumberFormat | general, integer, decimal, percent, date, time |

NumberFormat sets display formatting while retaining the underlying database value. Formatting and worksheet creation commit or roll back alongside data and formula edits. A formatted blank cell may remain absent from the address table because its style is independent of its value.

##### Formula calculation

The engine recalculates the workbook after each mutation, including writes within an open transaction, and when Recalculate is called. Recalculate is a portable database operation for Spreadsheet connections and can enlist in a Transaction. It persists newly calculated caches when its enclosing operation or transaction commits. The calculation engine follows cell dependencies across worksheets and retains the formula text supplied to the connection. An Excel-style formula such as `=SUM(B2:B4)` can also be supplied when writing to ODS. The writer converts portable formulas to the target format's native representation. On reopening a workbook, formula text may therefore use native Excel syntax without the leading equals sign or native OpenFormula syntax such as `of:=SUM([.B2:.B4])`. The engine recognises both representations.

Supported expressions comprise numeric, text and Boolean literals, local and cross-sheet A1 references, `$` anchors, quoted worksheet names, rectangular ranges, unary signs, arithmetic `+`, `-`, `*`, `/`, `^` and postfix `%`, text concatenation `&`, and the comparisons `=`, `<>`, `<`, `<=`, `>` and `>=`. Parentheses control evaluation order. Excel-style references such as `'Other sheet'!$A$1` and OpenFormula bracketed references such as `[.A1]` and `[.A1:.B2]` are accepted. Function arguments can be separated with commas or semicolons. Numeric formulas use finite double-precision arithmetic and integral results within the Integer range are exposed as Integers. A direct blank reference produces zero where a scalar is required. Range aggregates ignore blank cells and nonnumeric referenced values where appropriate. Scalar IF and IFERROR evaluate the selected branches.

| Category | Functions |
|---|---|
| Aggregates | SUM, PRODUCT, AVERAGE, MIN, MAX, COUNT, COUNTA |
| Conditional aggregates | SUMIF, SUMIFS, COUNTIF, COUNTIFS, AVERAGEIF, AVERAGEIFS |
| Logic | IF, IFERROR, AND, OR, NOT, TRUE, FALSE |
| Mathematics | ABS, INT, ROUND, MOD, SQRT, POWER |
| Text | LEN, LOWER, UPPER, CONCAT, CONCATENATE |
| Arrays and matrices | TRANSPOSE, SEQUENCE, MMULT, SUMPRODUCT, ROWS, COLUMNS |
| Lookup | INDEX (one-based positions), MATCH (exact match), VLOOKUP, XLOOKUP |

Conditional aggregates select the cells of a range that satisfy a criterion. A number, Boolean or plain text criterion selects equal values. Criterion text can begin with `=`, `<>`, `<`, `<=`, `>` or `>=`, for example `=SUMIF(A2:A9,">="&D1,B2:B9)`. Numeric, Boolean and error-code text is compared as that type. Text comparisons ignore case. With equality and `<>`, `*` matches any text, `?` matches one character and `~` makes a following `*`, `?` or `~` literal. A wildcard pattern can contain up to 255 characters.

| Criterion | Cells selected |
|---|---|
| `10` or `"10"` | The number 10 and text that represents it |
| `">5"` | Numbers above 5, excluding text, Booleans and blank cells |
| `"B*"` | Text beginning with B |
| `""` | Blank cells and empty text |
| `"="` | Blank cells |
| `"<>"` | Cells that are not blank, including errors |
| `"<>x"` | Every cell other than the text x, including blank cells and errors |
| A reference to a blank cell | The number zero |

SUMIF and AVERAGEIF take the criteria range, the criterion and an optional value range. A referenced value range of another size is taken from its top-left cell with the shape of the criteria range. SUMIFS and AVERAGEIFS take the value range first, followed by pairs of criteria range and criterion. COUNTIFS takes only the pairs. All ranges of these plural forms must have the same shape, otherwise the result is `#VALUE!`. Errors in a criteria range do not propagate, whereas an error in a selected value does. An average without a selected number produces `#DIV/0!`.

VLOOKUP takes a search value, a table, a one-based result column and an optional approximate flag. The flag defaults to TRUE and requires a first column in ascending order, from which the last key not above the search value is selected. FALSE finds the first equal key and accepts wildcards in text. A result column beyond the table produces `#REF!`.

XLOOKUP takes a search value, a one-dimensional lookup range, a result range, an optional value for a missing key, a match mode and a search mode. Match mode 0 is exact, -1 and 1 accept the nearest smaller or larger key, and 2 accepts wildcards. Search mode 1 starts at the first key and -1 at the last. The binary search modes 2 and -2 are accepted and give the results of the corresponding scan. A result range with several columns, or several rows for a horizontal lookup, returns the complete matching row or column, which SetArrayFormula can place in a rectangle. Several search values require a result range of one column or row. The regular-expression match mode is unsupported and produces `#VALUE!`.

Lookups compare values of the same type, so text does not match an equal number. Blank and error keys are skipped, except that XLOOKUP with a blank search value finds a blank key. A missing key produces `#N/A`. Optional arguments of VLOOKUP and XLOOKUP can be left empty, as in `=XLOOKUP(D1,A2:A9,B2:B9,,-1)`.

XLOOKUP, SEQUENCE and CONCAT are saved with the reserved names each format requires, such as `_xlfn.XLOOKUP` in XLSX and `COM.MICROSOFT.XLOOKUP` in ODS. These names appear in formula text after reopening and are accepted in new formulas. An ODS workbook created by GeoBasic declares wildcard matching for other applications. An existing ODS workbook keeps its own setting, which other applications may use to interpret criteria differently. GeoBasic always applies the wildcard rules above.

SetSharedFormula copies the supplied formula from the top-left cell of the specified rectangle to every cell in the rectangle. Relative row and column references adjust by the displacement. Absolute references and quoted string literals are preserved. A reference displaced beyond the worksheet limits becomes `#REF!`. XLSX shared formula groups and repeated ODS formula rows and cells are expanded into individual formulas on import. Shared formulas may be written as equivalent independent formulas.

SetArrayFormula defines one formula for a fixed output rectangle, for example `SetArrayFormula("Calculations", "C2:C4", "=A2:A4*2")`. Only the first cell exposes formula text. All cells expose calculated results and can be used as dependencies in other formulas. Matrix constants use Excel syntax such as `{1,2;3,4}` or OpenFormula syntax such as `of:={1;2|3;4}`. Range arithmetic and comparisons operate elementwise, with a scalar or size-one axis broadcast across compatible dimensions. Array IF and IFERROR select elementwise results. TRANSPOSE exchanges axes. SEQUENCE takes rows, optional columns, starting value and step. MMULT multiplies compatible numerical matrices. SUMPRODUCT sums elementwise products of equal-shaped ranges or matrices. INDEX identifies a one-based row and optional column. MATCH supports exact matches with match type 0 or omitted.

Array formulas accept up to 100,000 result cells. The total array-formula extent is capped at 500,000 cells. A scalar result fills the declared output rectangle. A matrix result maps from the top-left, with surplus entries clipped and missing entries represented by `#N/A`. A matrix returned by an ordinary scalar formula yields its first element. XLSX array formula references and ODS matrix spans preserve the declared rectangle when saved. Array groups cannot overlap. To edit or delete individual result cells, first call ClearArrayFormula with the exact rectangle to retain the calculated results as independent literals.

Errors are exposed with Kind Error and a spreadsheet error code as Value. Unsupported function names produce `#NAME?`. Invalid expressions and incompatible values produce `#VALUE!`. Division by zero produces `#DIV/0!`. Missing worksheet references and circular dependencies produce `#REF!`. Invalid or nonfinite numeric results produce `#NUM!`. A missing lookup or unavailable array result produces `#N/A`. These errors propagate through dependent cells unless handled by a supported error-handling expression. The calculation engine applies bounds of 65,536 characters and 8,192 tokens per formula, a 128-level parse nesting limit, a 256-level calculation depth limit, a maximum of 100,000 cells per rectangular range and a budget of five million cell references or matrix operations per recalculation. Exceeding calculation bounds produces an error value. External workbook references, defined names, automatic dynamic spills, spreadsheet macros and unsupported functions remain outside the evaluator's scope. Formula support is a subset of [Microsoft Open XML spreadsheet formulas](https://learn.microsoft.com/en-us/office/open-xml/spreadsheet/working-with-formulas) and [OASIS OpenFormula 1.4](https://docs.oasis-open.org/office/OpenDocument/v1.4/OpenDocument-v1.4-part4-formula.html).

##### Workbook transactions and UI binding

Ordinary individual database mutations auto-commit. The driver stages edits in its in-memory workbook model until the outer transaction commits. A new candidate package containing changed cells and recalculated results is written beside the original workbook and atomically replaces it after successful preparation. The driver compares a fingerprint of the file with its opening or last committed state before replacement. A detected external change rejects the write and the caller must close and reopen the connection. Read-only transactions leave the file's bytes unchanged. A failed operation restores its pre-operation state, and transaction or nested savepoint rollback restores the corresponding data and calculated results. The transaction boundary covers a single enlisted connection and does not coordinate changes to separate workbook files.

The writer retains unrelated workbook package entries and patches worksheet cell data while retaining existing styles where possible. Edits to signed workbooks, protected worksheets, merged cells and XLSX data-table formulas are subject to writer restrictions. ODS nested tables and changes requiring unsupported manipulation of merged regions remain restricted. Workbook features beyond the supported cell-level operations are outside the calculation and editing contract.

Spreadsheet worksheet tables expose `_Row` (Integer) as their editable primary key. Address tables expose Address (String). BindEditableQuery requires the corresponding key in the DBTable definition and in the projected columns. The writable column list can include worksheet data columns, or Value and Formula on an address table. Derived metadata fields and primary keys are read-only. Spreadsheet views support the same DataGrid, master-detail and record-form interfaces as relational editable bindings. Formula-dependent values update after refreshing a committed grid or form. Keep formula-result columns out of the editable column list to preserve their formulas. Grid edits and CommitForm participate in the transaction without publishing provisional calculated values to the UI.

#### Relational storage types

Portable queries use unqualified table names visible through the selected database or default schema/search path. PostgreSQL and SQL Server resolve exact or uniquely case-insensitive column names through metadata, including names supplied by typed object mapping. MySQL table-name matching follows its server configuration. Column names in dictionary results retain their database spelling. Use consistent column names or typed mapping for portable results. The database's collation, NULL ordering, precision, isolation level and constraint behaviour apply to its query results. Specify OrderBy for deterministic ordering and pagination.

| GeoBasic type | SQLite | PostgreSQL | MySQL | SQL Server |
|---|---|---|---|---|
| Integer, Integer?, Enum | INTEGER | BIGINT | BIGINT | BIGINT |
| Double | REAL | DOUBLE PRECISION | DOUBLE | FLOAT(53) |
| String, String? | TEXT | TEXT or VARCHAR | VARCHAR or TEXT | NVARCHAR |
| Boolean | INTEGER (0 or 1) | BOOLEAN | BOOLEAN | BIT |
| DateTime | UTC text | TIMESTAMP WITH TIME ZONE | DATETIME(6) or TIMESTAMP(6) in UTC | DATETIMEOFFSET(7) |
| Duration | invariant text | INTERVAL | TIME(6) | invariant NVARCHAR text |
| Integer[] (bytes) | BLOB | BYTEA | BLOB | VARBINARY |

Nullable fields accept SQL NULL in each driver. The native storage type determines DBValue.Kind for raw queries. Numeric conversion checks the supported range and precision. PostgreSQL and MySQL temporal columns generally support microsecond precision. PostgreSQL intervals with calendar months or years cannot represent a fixed GeoBasic Duration. MySQL TIME has a finite signed range of approximately 839 hours. Use the types in the table to preserve portable mapped values. SQL Server's invariant duration text supports the full GeoBasic signed interval range.

`SupportsReturning` is true for SQLite versions with RETURNING, PostgreSQL and SQL Server. SQL Server uses OUTPUT INSERTED and inherits its restrictions, including tables with enabled insert triggers. MySQL reports false because it lacks general INSERT RETURNING support. Code that requires portable inserts can use explicit keys and ordinary Insert. Native identity and sequence allocation may leave gaps after rollback.

#### Schema definitions and relationships

`New DBColumn(name As String, type As String [, nullable As Boolean [, length As Integer]])` defines a portable column. Type names are Integer, Integer?, Double, Boolean, String, String?, DateTime, Duration and Blob (Integer[] is an alias for Blob). The nullable variants imply nullable SQL columns. Other definitions default to non-nullable unless nullable is True. String lengths default to 255 and accept values from 1 to 4000. Native index size, precision and storage constraints still apply. Portable schema identifiers have a maximum length of 63 UTF-8 bytes.

DBColumn has read-only properties Name, Type, Nullable, Length (Integer?, Nothing for non-String columns), HasDefault and IsIdentity. `WithDefault(value As DBValue)` returns a definition with a compatible literal default. SQL NULL defaults require nullable columns. `Identity()` defines a non-nullable Integer column with native generated values and requires it to be the table's sole primary-key column. Identity columns cannot have explicit defaults. All builder operations return new immutable definitions.

`New DBTable(name As String)` constructs a table definition with properties Name and Columns (DBColumn[]). Its builders return DBTable.

| Builder | Arguments | Behaviour |
|---|---|---|
| Column | DBColumn or name, type [, nullable [, length]] | Adds a uniquely named column |
| PrimaryKey | column or String[] | Defines a single or composite non-nullable primary key |
| Unique | column or String[] | Defines a unique constraint |
| ForeignKey | columns, referencedTable, referencedColumns [, onDelete] | Defines a native relationship with matching key arity |

ForeignKey accepts a String or String[] for the local and referenced column names. The referenced table's matching columns must form a valid candidate key according to the database. The deletion actions are NoAction (default), Cascade and SetNull. Restrict is accepted as a spelling of NoAction. SetNull requires nullable local columns. Define parent tables before dependent tables. Foreign keys support single and composite keys and self-references. Foreign-key changes on existing tables and schema differencing are outside this version's portable API.

The Database methods below execute individual portable schema changes. They require an open connection outside a GeoBasic Transaction. Definitions can be created inside Transaction because they are immutable language values. SQL is generated and identifiers and defaults are quoted according to the driver's dialect.

| Method | Arguments | Behaviour |
|---|---|---|
| CreateTable | table As DBTable | Creates a table and its native constraints |
| AddColumn | table As String, column As DBColumn | Adds a nullable column or non-nullable column with a default |
| CreateIndex | table As String, name As String, column or String[] [, unique As Boolean] | Creates an index |
| RenameTable | table As String, newName As String | Renames an existing table |
| RenameColumn | table As String, column As String, newName As String | Renames an existing column |
| DropColumn | table As String, column As String | Drops a column, subject to native dependency constraints |
| DropTable | table As String | Drops a table, subject to native dependency constraints |
| TableExists | table As String | Returns Boolean metadata for a visible table |

Schema operations act on the selected database and its visible schema. The native database checks dependencies, constraints and permissions. The adapters preserve existing data when adding or renaming columns. The optional C# `IDatabaseSchemaConnection` contract enables additional providers to implement portable schema changes and migration locking.

#### Versioned migrations

`New DBMigration(version As Integer, name As String)` creates an immutable ordered migration with a positive version and a nonempty name. Every schema change method above, except TableExists, is also a builder on DBMigration and returns a new definition with the operation appended. The Version, Name and StepCount properties are read-only.

`db.Migrate(migration)` applies a nonempty migration in the order defined and returns True. New version numbers must increase, and an identical previously applied version returns False. Each migration has a deterministic SHA-256 fingerprint of its definition, including column attributes and ordered changes. Reusing an applied version with a changed definition raises an error. `db.SchemaVersion()` returns the highest applied version, or zero when the database has no migration history. These methods execute outside Transaction blocks and serialise schema operations and migrations using native database or session locks.

The reserved table `__geobasic_migrations` records version, name, fingerprint, status and confirmed operation counts. On SQLite, PostgreSQL and SQL Server, the schema operations and journal changes use one native database transaction. A failed migration rolls back its changes and its journal record, so a corrected definition can be attempted. MySQL schema changes can implicitly commit even when the affected tables use InnoDB. Its journal records pending status before the first change and the confirmed count after each change. An incomplete migration blocks subsequent migration attempts and SchemaVersion. A database administrator must inspect the recorded progress and actual schema, restore the previous schema and remove the failed journal record, or finish the intended changes and reconcile the record before migrations continue. A lost connection or uncertain outcome is reported rather than automatically replaying schema changes. SupportsTransactionalDdl indicates whether the driver can guarantee atomic DDL.

The schema APIs concern schema objects in an existing database. Database provisioning, automatic schema differencing, arbitrary constraint rewrites, and provider-specific data migration scripts remain outside the portable operation set.

#### Transaction enlistment

Open the database before entering the GeoBasic Transaction. A portable database operation lazily enlists its connection in the outermost active GeoBasic transaction. A driver must support transactions for enlistment and savepoints for nested database operations. Nested GeoBasic Transaction blocks create corresponding native savepoints when database work first requires them. An escaping exception rolls back the matching database transaction or savepoint and restores the GeoBasic state and buffered output. An inner rollback can be handled within the enclosing block. A successful outer block commits the database before publishing buffered output. A commit failure restores the language state and attempts native rollback. If the driver's transaction outcome cannot be confirmed, the runtime invalidates the connection and reports the uncertain outcome. An unexpected native rollback dooms the outer transaction even if its original exception was handled within the block.

Only one open connection may be enlisted in an outer Transaction, including across nested blocks. Opening or closing databases, raw SQL, HTTP, MCP, ordinary file operations, live UI effects and asynchronous senders remain excluded inside transactions. Separate connections and database products are outside the atomicity guarantee.

PostgreSQL recovers a failed statement using an internal savepoint so a caught, recoverable database exception can leave its enclosing transaction usable. MySQL validates that managed operations target ordinary InnoDB tables, checks for native rollback and rejects nontransactional or temporary tables during a managed transaction. SQL Server uses native savepoints and checks native transaction state before committing. Successful inner scopes leave their SQL Server savepoints available until the outer transaction ends. Database triggers, functions and other server-side effects must themselves participate in the target database transaction for rollback to cover those effects. The public driver contract distinguishes a confirmed rollback on commit failure from an uncertain commit outcome. A confirmed rollback allows the connection to be reused, while an uncertain outcome invalidates it.

## 11. Diagnostics and execution

The interpreter performs lexical analysis, parsing and static semantic checking on the complete source before executing any statements. A lexical, syntactic or type error terminates the attempt before program output or other user operations occur. Runtime failures terminate execution at the failing operation. A diagnostic reports the relevant line and column and a human-readable message.

The CLI provides separate checking, execution, compilation and disassembly commands, as well as an interactive mode. Both run the same static checks. Successful execution returns status 0, or the code given to [SetExitCode](#program-arguments-and-exit-code). A language error returns status 1. Command usage and file-access errors return status 2. `geobasic --version` prints the name and version of the command, such as `GeoBasic 0.48.0`.

## 12. Interactive execution

The command `geobasic repl` starts an interactive BASIC session. It accepts complete statements, control-flow blocks, routine declarations and type declarations using the same syntax as a program file. When a block has an opening delimiter and awaits its closing delimiter, the shell continues reading lines until that block is complete.

For example, the following transcript creates a variable, changes its value and prints the result.

```text
geobasic> Dim seats As Integer = 4
geobasic> seats = seats + 3
geobasic> Print seats
7
```

A session has a persistent top-level scope. Values, objects, arrays, type declarations and routines remain available to subsequent submissions. Each submission undergoes lexical, syntactic and static semantic checking before any statements in it execute. Static checking also includes the accepted declarations and previously established variables so their types and bindings remain consistent. A submission that fails a static check has no effect on session state.

Successful submissions install their declarations and then execute new statements in source order. Completed statements and their effects persist. If execution fails, remaining statements in that submission are skipped; changes made before the failure, including I/O and object mutations, persist. A declaration of a local variable whose initializer fails is absent from the session. Previously executed statements are never replayed when a new submission is checked.

A top-level routine may use a library routine's name if that library routine has never been bound in the current session. Once the session has accepted a call to a library routine, introducing a routine that would change that binding produces a static error. All other name and scope rules are the same as in file mode.

Import submissions bring module qualifiers into the current session. A named Module block entered interactively or loaded with :load registers its declarations and makes that module visible. Named imports can also refer to an already registered inline module in the same session. Imports within loaded files resolve relative to those files. Compiled modules can be imported or loaded using :load in the same session as source modules. A standalone compiled program is run with the CLI execution command. Imports and module definitions are committed only after static checking succeeds; subsequent submissions can use the accepted declarations. Repeated imports share the already loaded declarations until :reset clears module state.

Interactive diagnostics identify the originating submission or loaded file together with line and column numbers. This includes failures inside routines and property accessors declared in earlier submissions.

### Session commands

Commands begin with a colon and are handled by the interactive shell.

| Command | Purpose |
|---|---|
| `:help` | Display interactive commands |
| `:load <path>` | Check and run a BASIC source file in the current session |
| `:reset` | Clear the session's declarations, values and previous bindings |
| `:abort` | Discard a pending multiline submission |
| `:quit`, `:exit` | End the session |

A path containing spaces may be enclosed in double quotation marks. The shell accepts commands between submissions; help, abort and quit can also be used while assembling a multiline submission. ReadLine consumes program input from the same input stream as the shell. When standard input is redirected the shell reads commands without displaying interactive prompts. End of input terminates the session; an unfinished block produces a diagnostic. Errors in redirected sessions produce exit status 1 while permitting subsequent complete submissions to run.

## 13. Compilation and bytecode

GeoBasic can compile a complete source program or an individual named module into a binary file conventionally using the extension .blc. The compiler lowers executable statements and expressions to an instruction sequence for a portable stack-based virtual machine.

### Compiling and running a program

```text
geobasic compile example.bas example.blc
geobasic check example.blc
geobasic disassemble example.blc
geobasic run example.blc
geobasic run example.blc "Bath Spa" 4
```

The run command passes the words after the file name to the program, which reads them with [Arguments](#program-arguments-and-exit-code) (0.48).

The compile command accepts a .bas source file and an optional .blc output path. If no output path is supplied, it replaces the source filename extension with .blc. Compilation performs the same complete dependency and static semantic checks used by source execution. The source file remains available for ordinary interpreted execution. A successful compilation publishes the new output atomically.

For an ordinary entry program the compiler links the entire dependency graph, including source and compiled modules, into a self-contained compiled program. Execution of that program requires the GeoBasic runtime and its bytecode file. The program's source and imported source or compiled module files are unnecessary at execution time. Ordinary application data files accessed by the program are still required. The compiled representation preserves object-oriented dispatch, constructors, properties, lexical scopes, control flow, value types, interfaces, arrays, temporal operations and standard library calls.

### Serving HTTP and MCP applications

GeoBasic 0.52 adds [server-rendered pages](http-server.md#serving-an-html-page). `HttpApi.Router.MapPage(path, handler)` registers a GET handler. `MapProtectedPage(path, scope, handler)` requires the existing OAuth checks. The first argument of the `HttpApi.Handler` is a JSON object of decoded query names and string arrays. `HttpApi.QueryValues(query, name)` returns the values in submission order or an empty array. The second argument remains the verified subject or an empty string.

`Xml.RenderHtml(doc)` renders a trusted [XML template](xml.md#rendering-a-page). A page handler sends HTML explicitly with `HttpApi.HtmlResponse(status, markup)` or `HttpApi.HtmlWithUpdates(status, markup)`. The latter adds the host's [browser script](http-server.md#updating-part-of-a-page) to a complete page. A GET form can name a same-origin JSON endpoint in `data-gb-get` and an output ID in `data-gb-target`. Its action remains the full-page fallback. Ordinary routes and MCP retain their JSON contract.

In GeoBasic 0.52, `geobasic serve <program.bas|program.blc> [--port PORT]` runs a trusted application on IPv4 loopback. The reference command `geobasic-cs` accepts the same arguments. Omitting the port or specifying zero requests a free port. An explicit port must be between 1 and 65535.

`Import HttpApi` resolves the [packaged GeoBasic module](../src/GeoBasic.Cli/modules/HttpApi.bas) through the ordinary module search order. An application registers public and protected routes and MCP tools with typed `HttpApi.Handler` references. The host loads the application, route policies and tool declarations before it listens. It applies [rate limits](http-server.md#rate-limits), authenticates protected requests and [validates MCP tool arguments](http-server.md#tool-input-schemas) before calling a handler.

The host runs up to four persistent worker processes. Each operation passed to a worker starts a fresh GeoBasic execution with its own variables, input, output and environment overrides. The linked program stays fixed until the host restarts. See the [server guide](http-server.md) for the request format, authentication settings and examples.

### Compiling and importing a module

Given a named module declared in Vehicles.bas, compile it using the same command.

```text
geobasic compile Vehicles.bas Vehicles.blc
```

An entry program can then use Import Vehicles or the explicit quoted path Import "Vehicles.blc". A compiled module exposes the same qualified type and routine names as its source declaration. It includes its own executable bodies, declarations and import requirements. Its dependencies remain separately resolvable relative to the location of the compiled module file. They can be source modules or compiled modules. A quoted import naming a .bas file continues to require that file; named imports prefer the compiled file automatically.

Compiled modules and source modules can coexist in a dependency graph and call each other's routines and members. Within a source program that imports a compiled module, the source's ordinary statements use the interpreter and the compiled module bodies use the virtual machine. A standalone compiled program executes its compiled top-level body and compiled routines throughout the linked program.

### Standalone executables

`geobasic link <program.blc> [output] [--rid RID] [--template PATH]` validates a compiled program and embeds the versioned bytecode payload in a matching self-contained GeoBasic native launcher. The launcher retains the embedded program and its complete linked dependency graph within one file, and executes it directly on process startup. Standard input, output and error streams have their ordinary meaning. The program receives all of its command-line arguments (0.48). A program ending normally returns exit status zero or the code given to SetExitCode, and an unhandled language error returns a nonzero status. Compiled module artifacts are rejected.

The linker supports Windows PE, Linux ELF and, from 0.51, single-architecture macOS Mach-O launcher templates for Apple silicon (`osx-arm64`) and Intel (`osx-x64`). The selected native binary determines the target platform and architecture. The linker validates the payload format and integrity before publishing the executable, and the embedded program is verified again during execution. External data files and platform toolkit installations remain external resources. The linked program may be deployed through platform installers without requiring a separate GeoBasic installation.

For macOS the linker writes the bytecode after the .NET bundle manifest, updates the Mach-O string table and link-edit segment, and applies an ad hoc signature covering the completed program. This works when linking on another operating system. The signature carries no publisher identity. Apply any distribution signature after linking.

### Compiled module symbols

The `geobasic symbols <module.blc>` command reads the module's validated compiled metadata and emits machine-readable JSON describing its declarations and import requirements. Its original source file is unnecessary. Editor completion, hover help and parameter hints can use these declarations following the same import-resolution rules as execution. Imported modules retain their separate namespaces and type identities.

### Generic bytecode

Closed generic declarations, including inferred specialisations, constrained generic interfaces and polymorphic generic methods, use the same instruction model as ordinary classes, interfaces and routines. The compiler specialises corresponding virtual, override and interface-dispatched bodies for the selected type arguments. Module metadata retains template declarations, constraints and open contracts for linking. A named compiled module retains its generic template declarations, permitting the linker to instantiate specialised bodies from metadata when an importing program supplies type arguments. A compiled standalone program contains its closed bodies and linked dependencies. Native collection operations use the same typed storage, indexing and method-call semantics in both execution modes.

### Instruction model

The virtual machine uses a stack of operand values and explicit instructions for scope transitions and calls. Instructions include operations that:

- Load literals, variables, members and array elements.
- Resolve assignment targets and perform writes.
- Evaluate arithmetic, logical operations and checked casts.
- Invoke routines, constructors, methods and property accessors.
- Branch conditionally or unconditionally, including short-circuit Boolean evaluation and structured loops.
- Allocate objects and arrays, declare variables, print values and return from routines.
- Enter protected instruction ranges, handle exceptions, raise or rethrow errors and execute cleanup ranges.
- Initialise a typed For Each sequence, advance its loop-local variable and dispose of the iteration scope.
- Schedule an asynchronous sender with its captured arguments, receiver when applicable, declared result type and completion handler, or a watch on a file or directory with its handler.

Each routine, constructor and property accessor has its own instruction body. Instructions carry original source positions for runtime diagnostics. Routine nesting, object identity, numeric overflow, array bounds and property semantics follow the same rules as interpreted execution.

For example, an assignment and a print compile to a sequence containing stack operations, a variable declaration, a load and a print. The disassemble command displays instruction indices, opcodes, operands and original source positions.

### File format and verification

Version 1 of the compiled format has a BLBC header, a format version and artifact kind, serialised program metadata, named binary instruction bodies and a SHA-256 checksum. A program artifact contains the linked metadata, whereas a module artifact contains its own source-shaped metadata and relative import declarations. Literal types and source locations are retained. The metadata enables static linking with source programs and preservation of the language's type system. The current container supports files up to 256 MiB and metadata nesting up to 256 levels.

Before executing compiled code, the runtime checks the artifact's format, checksum and static semantics. It deterministically derives the expected instruction bodies from the stored linked metadata and verifies that the supplied instructions agree with them before execution. A compiled module is verified against the currently resolved dependency graph when imported. A corrupted, mismatched or unsupported artifact produces a diagnostic. This release establishes executable bytecode and reproducible validation; loading an artifact still performs these compiler checks.

## 14. Source-level debugging

The runtime exposes source positions and suspended program state through a Debug Adapter Protocol server. The `geobasic debug-adapter` command starts the server using standard input and output for protocol messages. Program output is forwarded to the debug client. A debug launch may select a source entry program or a compiled program, with access to its imported source and compiled modules.

Breakpoints identify an executable source line. The debugger suspends before executing the corresponding statement. Step-in can enter a called routine, method, constructor or property accessor. Step-over executes a statement and its nested calls before suspending at the next statement in the current or a calling frame. Step-out resumes execution until control returns to a calling frame. Loop iterations can be suspended individually. The debugger presents the call stack and variables visible in each frame, including parameters and the current object in instance members.

Suspended values can be inspected, including array and list elements, dictionary key/value entries, For Each variables and specialised generic call frames, record fields and stored object members. Debug evaluation supports read-only inspection of variables, fields and array elements, including caught Exception properties. Try, Catch and Finally headers are executable breakpoint locations. Exception breakpoint filters can pause before unwinding on any raised exception or when no active Catch can handle the exception. A rethrow can trigger another stop while retaining the original diagnostic location. Each Async sender has its own debugger thread, with breakpoints, stepping, call stack and local-variable inspection. Threads can be suspended independently, so a shared object may continue to change while one execution is paused. Completion handlers run on the thread that scheduled their sender. Program input and program arguments can be provided through the `input` and `args` launch settings. Source paths in bytecode identify the source locations retained at compilation time, so source-level inspection of compiled code requires the matching source files.

## 15. Version compatibility

Version 0.53 keeps BLBC format 1. Earlier instruction numbers are unchanged. New images using PushDecimal or Decimal literal metadata require a 0.53 reader. New array callbacks and Data routines need the matching runtime. Decimal, DataSnapshot and DataCursor are now type names. See [migration](0.53-migration.md) for source and package checks.

The language version and interpreter version will advance as features are implemented. Existing valid source programs should retain their specified behaviour unless a deliberate, documented language revision changes it.

Version 0.2 introduces Type and Enum as reserved keywords. Programs that used those words as identifiers in version 0.1 must rename them. User-declared routines retain priority over library routines in complete program files. Version 0.3 renames the four explicit conversion routines to ToInt, ToDbl, ToBool and ToStr. Source using CInt, CDbl, CBool or CStr must use the new names, unless it declares routines of its own with those previous names.

Version 0.4 reserves Interface, Inherits, Implements, Protected, Overridable, Overrides and MyBase. Programs that previously used them as identifiers must rename them.

Version 0.5 reserves Abstract, Cast and TryCast. Programs using these identifiers in earlier versions must rename them.

Version 0.6 reserves Module and Import. Programs using them as identifiers in previous versions must rename them.

Version 0.7 introduces DateTime, Duration, CsvTable and JsonValue as built-in type names. Earlier declarations using these names as user-defined types must be renamed.

Version 0.10 renames the language and tools to GeoBasic and adds receiver-style calls. Existing functional routine calls, `.bas` files and version 1 `.blc` artifacts remain supported. The CLI command is now `geobasic`, and new VS Code launch configurations use the `geobasic` debugger type.

Version 0.11 reserves Try, Catch, Finally and Throw as keywords and introduces Exception as a built-in type name. Existing version 1 bytecode artifacts without these features remain executable; older runtimes cannot execute artifacts using the new exception instructions.

Version 0.12 reserves Of as a keyword, adds List and Dictionary built-in generic type names and introduces the nullable Integer? type. Existing strict array length operations retain their former behaviour.

Version 0.13 reserves Each and In as keywords and adds KeyValuePair as a built-in generic type name. Previously valid explicit generic calls remain valid.

Version 0.14 reserves Structure as a keyword in generic constraints. Generic interfaces and method constraints are retained in compiled module metadata. Previously compiled generic programs remain executable.

Version 0.15 reserves Async as a keyword. Earlier bytecode remains compatible with the new runtime.

Version 0.16 extends Async to parameterised calls and instance methods and introduces HttpGet and HttpPut. Previously compiled parameterless Async calls remain executable.

Version 0.17 introduces the HttpResponse native type name, HTTP POST and DELETE requests, custom headers, authentication and detailed response inspection. Existing HttpGet and HttpPut signatures and earlier compiled artifacts remain supported.

Version 0.18 introduces typed JSON serialisation and deserialisation. Existing JsonValue operations and earlier compiled artifacts remain supported.

Version 0.19 adds Wait with an optional completion timeout and reserves Wait as a keyword. Previously compiled Async calls remain executable.

Version 0.20 adds MCPServer, MCPTool, MCPPrompt and MCPResource native type names and remote MCP discovery and invocation. Earlier compiled artifacts remain supported.

Version 0.21 adds UIWindow, UIElement and UIEvent native type names, markup loading, UI events and object binding. Earlier compiled artifacts remain supported.

Version 0.22 adds the GTK/GNOME and Qt/KDE backend names. The UI API and bytecode format are compatible with version 0.21.

Version 0.23 adds menus, dialogs, grid layouts and collection controls. The extended UI methods and properties use the established native-object bytecode representation.

Version 0.24 adds structured Transaction regions and two appended bytecode opcodes. Earlier compiled artifacts remain supported.

Version 0.25 introduces the Database, DBQuery and DBValue native type names and nullable String?. Database operations use existing native construction, member and generic call bytecode. Earlier compiled artifacts remain supported.

Version 0.26 registers PostgreSQL, MySQL and SQLServer adapters without changing the source grammar or bytecode format. Existing database calls and compiled programs use the selected driver at runtime.

Version 0.27 introduces DBColumn, DBTable and DBMigration native types and DBQuery join builders. Native calls and immutable definitions use existing bytecode instructions. The Type keyword can appear as a member name after a dot. Earlier compiled programs remain supported.

Version 0.28 introduces the DBExpr native type and extends the DBQuery API. And, Or, Not and In can appear as member names after a dot. Existing native member-call bytecode supports the new operations, and earlier compiled programs remain supported.

Version 0.29 introduces the DBWindow native type, analytic DBQuery and DBExpr builders, and UIElement.BindQuery. The new types and operations use existing native object and member-call bytecode. Earlier compiled programs remain supported.

Version 0.30 introduces editable DataGrid query bindings, cell edit events and validated transactional database updates. They use existing native object and member-call bytecode. Earlier compiled programs remain supported.

Version 0.31 introduces database form and master-detail bindings, row insertion and deletion events and Spreadsheet driver registration. These operations use existing native object and member-call bytecode. Earlier compiled programs remain supported.

Version 0.32 extends the Spreadsheet driver with transactional CRUD, formula evaluation, Recalculate and editable database UI binding. The Recalculate routine and SupportsFormulaEvaluation property use existing native object and member-call bytecode. Earlier compiled programs remain supported.

Version 0.33 adds the Spreadsheet worksheet creation, formatting and shared/array formula methods using existing native object and member-call bytecode. Earlier compiled programs remain supported.

Versions 0.34–0.36 use the existing native routine and member-call bytecode for the Math and Inference modules and the API class. Native module calls are linked only from source units which import them. The trusted runtime supplies the API type declaration and execution methods when linking a program or a compiled module.

Version 0.37 introduces InferenceConversation and InferenceStream as native reference values and adds streaming, structured output and model discovery through the existing native routine and member-call bytecode.

Version 0.38 introduces UICanvas, Canvas controls, optional canvas coordinates on UIEvent and masked secret dialogs through existing native object and member-call bytecode.

Version 0.39 provides MapView and MapLayer through existing native object/member bytecode and adds Map to bundled module linking. Compiled modules may return these types without requiring their original source files.

Version 0.40 retains bytecode format 1 and adds installed module resolution at source linking time. An ordinary compiled program remains fully linked; the standalone linker embeds that same verified bytecode in a version-compatible native launcher.

Version 0.41 introduces BinaryData as a built-in type name, the ReadBinary, MCPBinary and MCPBinaryCount routines, the CallBinary and ReadResourceBinary methods on MCPServer, and web presentation members on UICanvas. It reserves no new keywords. Declarations using BinaryData as a user-defined type must be renamed, and compiled programs containing such a declaration must be recompiled from the renamed source. The new operations use existing native object, routine and member-call bytecode. Other earlier compiled programs remain supported.

Version 0.42 adds the CheckFile and CompileFile routines and uses the existing native routine-call bytecode for them and for local inference. A compiled program can call the new routines on the same supported architectures as the interpreted source. Standalone Arm64 launchers preserve the portable bytecode payload format.

Version 0.43 adds the InStrAny, InStrNotAny, CharCode, CharFromCode, CharIsLetter, CharIsDigit, CharIsWhitespace, FullPath and ModuleFile routines, together with routines which encode, pack, read, slice, compare and hash BinaryData values. It reserves no new keywords or type names, and user-declared routines with the same names retain priority in complete program files. The general BinaryData limit rises from 64 MiB to 256 MiB, while MCP binary extraction and encoded canvas image ingestion retain the 64 MiB limit. The self-hosted and C# compilers both produce bytecode format 1, and earlier compiled programs remain supported.

Version 0.44 adds the Terminal backend name, the TrackInput property on Canvas controls and the Button, Key, Shift, Control and Alt properties on UIEvent. It reserves no new keywords or type names. The PointerMove, RightClick, MiddleClick, DoubleClick and KeyDown event kinds are delivered only when TrackInput is True. It defaults to False, so canvases in existing programs continue to report only primary clicks. The new properties use existing native member-call bytecode. Earlier compiled programs remain supported.

Version 0.45 adds the Select Case statement, the ShowTooltip method on UIWindow and the DeltaX and DeltaY properties on UIEvent. Select and Case are recognised only in their statement contexts and remain valid identifiers elsewhere, so no words are newly reserved. Canvas controls with TrackInput set to True also deliver DragStart, DragMove, Drop, DragCancel, Scroll and Hover events, and a primary press which becomes a drag no longer produces a Click. Existing programs which enable TrackInput should ignore event kinds they do not handle. Canvases which never enable TrackInput are unaffected. Select Case is compiled to existing branch instructions, and the UI additions use existing native member-call bytecode. Spreadsheet formulas gain SUMIF, SUMIFS, COUNTIF, COUNTIFS, AVERAGEIF, AVERAGEIFS, VLOOKUP and XLOOKUP, which earlier versions evaluate as `#NAME?`. XLOOKUP, SEQUENCE and CONCAT are saved with the reserved names described in section 10, and formula text read after reopening a workbook includes those names. SEQUENCE and CONCAT formulas saved by earlier versions keep their stored text until they are set again. Earlier compiled programs remain supported.

Version 0.46 adds the Responsive property to UIWindow and to Panel, StackPanel and Grid elements. It defaults to False, so existing windows keep their layout. HttpPost, HttpPut and HttpRequest accept BinaryData bodies, and HttpResponse gains the Data property. Version 0.46 reserves no new keywords or type names and uses existing native member-call bytecode. Earlier compiled programs remain supported. Installing modules from the repository does not change import resolution or the bytecode format, and install-module and update-module continue to accept compiled files.

Version 0.47 adds the URLEncode, URLDecode, Environment, ListDirectories, CopyFile, CopyDirectory, MoveFile, MoveDirectory, RenameFile, RenameDirectory, ReplaceFile, DeleteFile, DeleteDirectory, CreateTempFile, CreateTempDirectory, DateCreated, DateModified, Readable, Writable, JoinPath, FileName, FileExtension, ParentDirectory, CurrentDirectory, HomeDirectory, DocumentsDirectory, AppDataDirectory, TempDirectory, Watch and StopWatching routines, optional arguments for ListFiles, and the Url property and QueryValues method on HttpResponse. It reserves no new keywords or type names, and user-declared routines with the same names retain priority in complete program files. Version 0.47 also adds Credentials to the bundled native module names. A local or already installed module named Credentials still takes precedence, but a module of that name can no longer be installed in the central store. ListFiles with one argument behaves as before. The additions use existing native routine and member-call bytecode, and Watch uses the existing asynchronous call instruction. Earlier compiled programs remain supported. Compiled programs which use the additions need version 0.47 or later to run.

Version 0.48 adds the ElseIf clause, the Exit For, Exit While, Continue For and Continue While statements, the Const declaration and the shorthand assignment operators `+=`, `-=`, `*=`, `/=` and `&=`. ElseIf, Exit, Continue and Const are recognised only in their statement contexts and remain valid identifiers elsewhere, so no words are newly reserved. ElseIf clauses, constants and shorthand assignments compile to existing instructions. Exit and Continue use one appended instruction, LeaveLoop. Compiled modules keep their constants in an additional metadata field, present only when the module declares some. The bytecode format is unchanged and earlier compiled programs remain supported. Compiled programs which use Exit or Continue, and compiled modules which use Exit, Continue or Const, need version 0.48 or later.

Version 0.48 also adds the Arguments, SetExitCode, RunProgram, RandomInteger, RandomDouble, RandomBytes, FormatNumber, ValueOr, ToTimeZone, FromTimeZone and LocalTimeZone routines, a second argument for Round, and the includeSubdirectories argument for Watch. Existing user-defined routines with these names retain their priority. Compiled programs that call them need version 0.48 or later. `geobasic run` reported an error for words after the program name in earlier versions and now passes them to the program.

Version 0.48 also adds string literals that begin with `$`, which had no meaning in earlier versions. They compile to existing instructions, so compiled programs that use them do not need version 0.48 for that reason alone. ProgramResult becomes the name of a native type. A program that declares a type of its own with that name must rename it before it is compiled with version 0.48.

Version 0.49 adds SetEnvironment with existing native call instructions. Existing user-defined routines with this name retain their priority. Compiled programs that use the new routine need version 0.49 or later.

Version 0.49 adds RegexMatch, RegexReplace and GlobMatch, and reserves RegexMatchResult as a native type name. Rename any user-defined type called RegexMatchResult and recompile it for this runtime. The calls use existing bytecode instructions. Programs that use the additions need GeoBasic 0.49 or later.

The 0.49 source syntax and bytecode format 1 apply in version 0.50. Parallel lexing and parsing of eligible source imports preserve depth-first module resolution, import precedence and diagnostic order. Asynchronous workers can run eligible native routines with cooperative cancellation checks at routine entry and at loop headers.

Version 0.51 adds `Delegate Function`, `AddressOf` and anonymous functions with explicit `Captures` without reserving new words. Fully linked programs use existing interface, object creation, cast and call instructions in bytecode format 1. A compiled module that contains a function reference or closure retains its expression in its metadata for binding at import. Reading that module requires a 0.51 compiler and runtime.

Version 0.52 keeps bytecode format 1. Programs that use `XmlParseEvents`, `XmlReadEvents` or `XmlEventsText` require the 0.52 runtime. Use the matching packaged `Xml` and `HttpApi` modules when compiling. Recompile a service to link the new page handlers and serve it with the 0.52 host. Keep XML data files and templates with the application.
