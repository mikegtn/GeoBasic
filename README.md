# BasicLang

BasicLang is a new structured, statically typed BASIC dialect with a class-based object model. Version 0.2 is implemented in C# on .NET 10 and extends the prototype with typed arrays, value records, enums and the standard library.

## Run locally

Install the .NET 10 SDK and use the following commands from the project's root.

```powershell
dotnet build BasicLang.sln
dotnet run --project src/BasicLang.Cli -- run examples/counter.bas
dotnet run --project src/BasicLang.Cli -- run examples/timetable.bas
dotnet run --project src/BasicLang.Cli -- check examples/counter.bas
dotnet run --project tests/BasicLang.Tests
```

The counter example prints:

```text
Website visits
15
0
```

The timetable example demonstrates an array of structured service records with enum status and library calls.

For an example of a diagnostic, run `check examples/type-error.bas` through the same CLI.

## Current language

- Typed declarations, optional inference and numeric, Boolean and String expressions.
- Assignment, Print, If, While, For, Sub and Function.
- Classes, constructors, typed fields, methods, properties, read-only properties and custom accessors.
- Fixed-length, zero-based typed arrays, Type value records and Enum declarations.
- Standard library routines for strings, explicit conversions, mathematics, input, files and date strings.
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
