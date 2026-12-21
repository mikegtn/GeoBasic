# BasicLang language specification

**Language version 0.1 (prototype)**

BasicLang is a structured, statically typed dialect of BASIC. The first version supports a procedural core and classes with encapsulated instance state. This specification defines the source language independently of its C# implementation.

## 1. Source text

A program is a UTF-8 text file, conventionally using the extension `.bas`. The first line is line 1 and the first character of a line is column 1. CRLF and LF line endings are equivalent. A final newline is optional.

Keywords and identifiers are case-insensitive. Identifier spelling can be preserved in diagnostics. Spaces and tabs separate tokens. Indentation is optional. Newlines terminate statements. An apostrophe begins a comment extending to the end of the line, except inside a string literal. Blank lines and comment-only lines are permitted throughout the program.

An identifier consists of a letter or underscore followed by letters, digits or underscores. Language keywords are reserved. Type names, member names, parameter names and variable names are identifiers, with the exceptions for the constructor name `New` and the current object `Me`.

### Literals

| Literal | Type | Meaning |
|---|---|---|
| `42` | Integer | Base-ten whole number |
| `3.14` | Double | Floating-point number |
| `True`, `False` | Boolean | Truth values |
| `"hello"` | String | Text |
| `"He said ""hello"""` | String | Text containing quotation marks |
| `Nothing` | Special literal | Absence of an object reference |

A leading sign is a unary operator. A Double literal contains a fractional part or an exponent. Digits must follow a decimal point, so .5 and 1.5 are valid while 1. is incomplete. Exponents use e or E followed by an optional sign and one or more digits. Numeric literal parsing is culture-independent. Integer literals must fit the signed 64-bit range, including -9223372036854775808. Double literals must be finite when parsed. String literals cannot span multiple lines.

## 2. Types and values

Every expression has a type determined before execution. The compiler resolves class names, members, parameter types, variables and function return types without evaluating expressions or executing code.

| Type | Representation | Default |
|---|---|---|
| Integer | Signed 64-bit whole number | 0 |
| Double | IEEE 754 binary64 floating point | 0.0 |
| Boolean | Logical truth value | False |
| String | Immutable Unicode text | Empty string |
| Any declared class | Reference to an instance of that class | Nothing |

Class types are nominal. Two classes with identical member declarations still define distinct types.

Integer values convert implicitly to Double in numeric expressions and when assigned to Double variables, parameters, fields, properties or return values. This conversion can lose precision for large integers. Other conversions require an explicitly defined language operation. Version 0.1 provides no general cast expressions.

Nothing is assignable to class references. Accessing a member through Nothing produces a runtime error. Nothing cannot initialise a variable with an inferred type.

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

An assignment evaluates its value and stores it in an accessible variable, field or writable property. `Let` is optional before an assignment. Assignment uses a single equals sign in statement position. In an expression, the same token means equality comparison.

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
| `.`, `(...)` | Member selection and calls |

Arithmetic requires numeric operands. Addition, subtraction and multiplication yield Integer when both operands are Integer, and Double otherwise. The division operator `/` always yields Double. Integer division (`\`) and remainder (`Mod`) require Integer operands. Integer division truncates towards zero. Integer arithmetic reports overflow and division by zero at runtime. Double division by zero also reports a runtime error.

The concatenation operator requires two Strings and returns a String. The logical operators require Boolean operands. And evaluates its right operand only when the left operand is True. Or evaluates its right operand only when the left operand is False.

Numeric values can be compared with other numeric values. String comparisons use ordinal character ordering. Boolean equality and inequality compare truth values. Class reference equality and inequality compare object identity, including Nothing. Comparisons involving class values require compatible reference types. All comparisons yield Boolean.

Expressions and argument lists evaluate from left to right, subject to operator precedence and the short-circuit rules.

## 5. Control flow

Statements normally execute in order.

```basic
If occupied < seats Then
    Print "Seats available"
Else
    Print "Full"
End If

While occupied < seats
    occupied = occupied + 1
End While

For i As Integer = 1 To 10
    Print i
Next i
```

If and While require a Boolean condition. The Else block is optional. The condition of a While statement is evaluated before each iteration.

The For statement requires an Integer loop variable, Integer initial and final bounds, and an optional Integer Step. The start, end and step expressions are evaluated once in the surrounding scope before iteration. The default step is 1. The final bound is inclusive. A negative Step traverses the range in descending order. A zero Step is a runtime error. With an As clause, the loop declares a new variable local to the loop. Without an As clause, a previously declared mutable Integer must be available. The optional name after Next must match the control variable. The control variable is incremented after each iteration, including the last. When the next value exceeds the representable Integer range, the loop terminates with the last representable control value.

Print evaluates one expression and writes its text representation, followed by a newline. String text is written as-is. Numeric text uses culture-independent formatting. Booleans are printed as True or False. Objects are printed using their declared class name and a null reference as Nothing.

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

A Sub executes a sequence of statements and has no return value. A Function declares a result type and must return a compatible value on every control-flow path. The prototype can establish definite return from a Return statement or an If whose Then and Else branches both definitely return.

Arguments are evaluated before the call and bound to the parameters by value. For class objects, the copied value is the reference, so the called routine can modify the referenced object. Parameter declarations are typed and names must be unique. Calls require the declared argument count and compatible types. Routines can call themselves and other top-level routines, including declarations later in the source file. Class and top-level routine names occupy distinct namespaces from local variables. The prototype supports at most 256 nested routine, constructor or property-accessor bodies. An attempted further call produces a source-located runtime error.

Return exits the current routine immediately. In a Sub, it has no value. In a Function, its value is required. A routine call may be used as a statement. A Sub call cannot supply a value in an expression.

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

Each member has an explicit Public or Private access modifier. Public members can be accessed by other code. Private member access is permitted inside the declaring class, including access to another instance of the same class. The member namespace of each class is case-insensitive and unique across fields, properties and routines.

### Fields

A field declares a type and holds independent state in each instance of the class.

```basic
Private count As Integer
```

Fields initialise to their declared type's default. Class routines refer to fields through Me or an explicit object receiver.

### Constructors

A constructor is declared as Sub New. A class can declare one constructor. The caller supplies its arguments in the New expression. A class with no declared constructor has an implicit public constructor requiring zero arguments. Constructors initialise the newly allocated object and are not ordinary callable members.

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

## 8. Formal grammar

The following EBNF describes version 0.1. Keywords in quoted strings are recognised regardless of case. Uppercase EOL and EOF represent the line terminator and end of file. Empty lines may appear between statements, declarations and block delimiters. The lexical token `identifier` excludes reserved keywords. The type checker imposes the additional constraints listed in earlier sections.

```ebnf
program       = { class | routine | statement | EOL }, EOF ;
class         = "Class", identifier, EOL,
                { member | EOL }, "End", "Class", EOL ;
member        = access, ( field | property | routine ) ;
access        = "Public" | "Private" ;
field         = identifier, "As", type, EOL ;
property      = [ "ReadOnly" ], "Property", identifier, "As", type, EOL,
                [ ( getBlock, [ setBlock ] | setBlock, getBlock ),
                  "End", "Property", EOL ] ;
getBlock      = "Get", EOL, block, "End", "Get", EOL ;
setBlock      = "Set", EOL, block, "End", "Set", EOL ;
routine       = "Sub", ( identifier | "New" ), parameters, EOL,
                block, "End", "Sub", EOL
              | "Function", identifier, parameters, "As", type, EOL,
                block, "End", "Function", EOL ;
parameters    = "(", [ parameter, { ",", parameter } ], ")" ;
parameter     = identifier, "As", type ;
type          = identifier ;

block         = { statement | EOL } ;
statement     = simple, EOL | ifStatement | whileStatement | forStatement ;
simple        = declaration | assignment | print | return | callStatement ;
declaration   = "Dim", identifier, [ "As", type ], [ "=", expression ] ;
assignment    = [ "Let" ], target, "=", expression ;
target        = identifier | memberExpression ;
print         = "Print", expression ;
return        = "Return", [ expression ] ;
callStatement = callExpression ;
ifStatement   = "If", expression, "Then", EOL, block,
                [ "Else", EOL, block ], "End", "If", EOL ;
whileStatement = "While", expression, EOL, block, "End", "While", EOL ;
forStatement  = "For", identifier, [ "As", type ], "=", expression,
                "To", expression, [ "Step", expression ], EOL,
                block, "Next", [ identifier ], EOL ;

expression    = disjunction ;
disjunction   = conjunction, { "Or", conjunction } ;
conjunction   = comparison, { "And", comparison } ;
comparison    = concatenate, { comparisonOp, concatenate } ;
comparisonOp  = "=" | "<>" | "<" | ">" | "<=" | ">=" ;
concatenate   = sum, { "&", sum } ;
sum           = product, { ( "+" | "-" ), product } ;
product       = unary, { ( "*" | "/" | "\" | "Mod" ), unary } ;
unary         = ( "+" | "-" | "Not" ), unary | postfix ;
postfix       = primary, { "." , identifier | arguments } ;
primary       = literal | identifier | "Me"
              | "New", identifier, arguments | "(", expression, ")" ;
arguments     = "(", [ expression, { ",", expression } ], ")" ;
literal       = integerLiteral | doubleLiteral | stringLiteral
              | "True" | "False" | "Nothing" ;

identifier    = identifierStart, { identifierPart } ;
identifierStart = letter | "_" ;
identifierPart  = letter | identifierDigit | "_" ;
integerLiteral  = digits ;
doubleLiteral   = ( digits, ".", digits | ".", digits ),
                  [ exponent ]
                | digits, exponent ;
exponent      = ( "e" | "E" ), [ "+" | "-" ], digits ;
digits        = digit, { digit } ;
digit         = "0" | "1" | "2" | "3" | "4" | "5"
              | "6" | "7" | "8" | "9" ;
stringLiteral = quote, { nonQuoteCharacter | quote, quote }, quote ;
```

The lexical grammar uses Unicode letters for letter and Unicode decimal digits for identifierDigit. The quote terminal is U+0022. A nonQuoteCharacter is any character except a quotation mark or line terminator. Integer and Double literal range constraints apply after parsing.

Here memberExpression and callExpression are postfix expressions terminating in a member selection and a call respectively. End-of-file may substitute for the last EOL. Routine declarations are permitted at top level and as class members; constructors require class scope. Dim requires a type or initializer. The type checker restricts assignment targets, constructor calls, use of Me, property modes and return statements.

## 9. Diagnostics and execution

The interpreter performs lexical analysis, parsing and static semantic checking on the complete source before executing any statements. A lexical, syntactic or type error terminates the attempt before program output or other user operations occur. Runtime failures terminate execution at the failing operation. A diagnostic reports the relevant line and column and a human-readable message.

The CLI provides separate checking and execution commands. Both run the same static checks. Successful execution returns status 0. A language error returns status 1. Command usage and file-access errors return status 2.

## 10. Planned language extensions

The following features are the proposed direction for later language versions. Their detailed grammar and semantics will be added to a versioned specification during implementation.

| Feature | Proposed behaviour |
|---|---|
| Arrays | Fixed-length, typed, zero-based collections with bounds checking |
| Type | Named record value types with copy semantics |
| Enum | Named sets of enumerated values |
| Modules | Named units of source organisation and import |
| Standard library | Input, conversion, strings, mathematics, dates, files and collections |
| Inheritance | Single base class, virtual methods and explicit overrides |
| Interfaces | Named contracts for polymorphic use of objects |
| Interactive execution | A REPL with retained declarations and program state |
| Compilation | Bytecode or a .NET code generator implementing the same source semantics |

The language version and interpreter version will advance as these features are implemented. Existing valid source programs should retain their specified behaviour unless a deliberate, documented language revision changes it.
