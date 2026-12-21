# BasicLang

BasicLang is a new structured, statically typed BASIC dialect with a class-based object model. Version 0.8 is implemented in C# on .NET 10 and adds portable stack bytecode, self-contained compiled programs and mixed source/compiled module imports.

## Run locally

Install the .NET 10 SDK and use the following commands from the project's root.

```powershell
dotnet build BasicLang.sln
dotnet run --project src/BasicLang.Cli -- run examples/counter.bas
dotnet run --project src/BasicLang.Cli -- run examples/timetable.bas
dotnet run --project src/BasicLang.Cli -- run examples/rolling-stock.bas
dotnet run --project src/BasicLang.Cli -- run examples/abstract-fleet.bas
dotnet run --project src/BasicLang.Cli -- run examples/modules/main.bas
dotnet run --project src/BasicLang.Cli -- run examples/extended-library.bas
dotnet run --project src/BasicLang.Cli -- check examples/counter.bas
dotnet run --project tests/BasicLang.Tests
dotnet run --project src/BasicLang.Cli -- repl
```

The counter example prints:

```text
Website visits
15
0
```

The timetable example demonstrates an array of structured service records with enum status and library calls. The rolling-stock example demonstrates a mixed fleet through an interface-typed array and overridden methods. The abstract-fleet example extends that model with abstract vehicle contracts, multiple interface inheritance and checked casts. The examples/modules directory splits a railway program across a main program and three imported modules.

For an example of a diagnostic, run `check examples/type-error.bas` through the same CLI.

## Compile to bytecode

Compile and execute a self-contained program using the same runtime.

```powershell
dotnet run --project src/BasicLang.Cli -- compile examples/modules/main.bas fleet.blc
dotnet run --project src/BasicLang.Cli -- run fleet.blc
dotnet run --project src/BasicLang.Cli -- disassemble fleet.blc
```

A named module can also be compiled to a .blc file. An import by name will prefer a .blc module before its .bas counterpart. Quoted import paths select the specified file directly. A compiled module retains its relative dependencies, while an ordinary compiled program contains the full linked dependency graph.

## Interactive BASIC

Start `basic repl` (or the equivalent dotnet run command above). Variables and declarations remain available between entries.

```text
basic> Dim passengers As Integer = 15
basic> passengers = passengers + 5
basic> Print ToStr(passengers)
20
```

Enter multiline control-flow blocks, routines and classes as ordinary BASIC. Use `:help` for shell commands, `:load examples/timetable.bas` to load a program into the session, `:reset` to clear state, and `:quit` to leave. Compiled modules can also be loaded or imported in a session.

The standard library conversion functions are `ToInt`, `ToDbl`, `ToBool` and `ToStr`. The extended-library example reads a CSV timetable, calculates elapsed times using DateTime and Duration, uses typed array utilities, and constructs a JSON report.

## Current language

- Typed declarations, optional inference and numeric, Boolean and String expressions.
- Assignment, Print, If, While, For, Sub and Function.
- Classes, constructors, typed fields, methods, properties, read-only properties and custom accessors.
- Single inheritance, protected members, virtual method and property overrides, base constructors and multiple interface contracts.
- Abstract classes and members, multiple interface inheritance, Cast and TryCast.
- Named modules, qualified references and file-relative imports with dependency checking.
- Stack bytecode compilation, virtual machine execution and compiled modules.
- Fixed-length, zero-based typed arrays, Type value records and Enum declarations.
- Standard library routines for strings, explicit conversions, mathematics, input and files, array utilities, native DateTime/Duration values, directory operations and structured CSV/JSON.
- Case-insensitive names, lexical scopes, static type checking and source-located errors.

The [language specification](docs/language-specification.md) defines the grammar and behaviour and identifies planned extensions.

## Project layout

| Directory | Purpose |
|---|---|
| `src/BasicLang.Core` | Syntax, parser, semantic checker and interpreter |
| `src/BasicLang.Cli` | Command-line runner and checker |
| `tests/BasicLang.Tests` | Automated executable language-conformance tests |
| `examples` | Example BASIC programs |
| `docs` | Language specification |

The code has no external package dependencies.
