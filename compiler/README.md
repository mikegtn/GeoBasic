# GeoBasic compiler — milestone 43

This directory contains the self-hosting compiler written in GeoBasic. The existing C# compiler provides the initial bootstrap compiler and the runtime checks generated `.blc` files with its existing bytecode verifier.

## Run the development compiler

Build the 0.43 development runtime from the repository root.

```powershell
dotnet build src/GeoBasic.Cli -c Release
$runtime = 'src/GeoBasic.Cli/bin/Release/net10.0/geobasic.dll'
$output = Join-Path $env:TEMP 'procedural.blc'
@('examples/procedural.bas', $output) | dotnet $runtime run compiler/main.bas
dotnet $runtime check $output
dotnet $runtime run $output
```

The compiler reads a source path and an output path on separate lines. An empty output path uses the source filename with a `.blc` extension. The compile step does not invoke the runtime's source checker or compiler routines. It tokenises the target, parses and checks the syntax tree, emits instructions and serialises the portable bytecode container. The output is replaced atomically after successful encoding.

The reference compiler can first compile the GeoBasic compiler to bytecode. The resulting compiler can compile its own source, including all of its named module dependencies.

```powershell
$compiler = Join-Path $env:TEMP 'compiler.blc'
dotnet $runtime compile compiler/main.bas $compiler
@('examples/procedural.bas', $output) | dotnet $runtime run $compiler
```

## Bootstrap the compiler

Run the reproducible two-generation bootstrap test from the repository root.

```powershell
python tests/compiler_conformance.py --runtime $runtime --bootstrap-only
```

The reference compiler builds stage 0. Stage 0 compiles the GeoBasic compiler's own source into stage 1, then stage 1 compiles the same entry program into stage 2. The test verifies both artifacts using the existing bytecode checker and requires stage 0, stage 1 and stage 2 to be byte-for-byte identical. Stage 2 also compiles and executes a separate modular program containing classes, arrays, enums and nested generic collections.

## Compiler stages

| Module | Responsibility |
| --- | --- |
| `CompilerSyntax.bas` | Source coordinates, syntax tree, declarations and checked static types. |
| `CompilerFrontend.bas` | Tokenisation and parsing. |
| `CompilerArtifact.bas` | Reading compiled module metadata, validating container integrity and checking linked instruction bodies. |
| `CompilerLinker.bas` | Source and compiled module discovery, dependency ordering and qualification of declarations and references. |
| `CompilerSemantic.bas` | Static type checking, symbol resolution and routine checking. |
| `CompilerGeneric.bas` | Generic type and routine specialization, argument inference and constraint validation. |
| `CompilerLibrary.bas`, `CompilerNative.bas`, `CompilerApi.bas` | Native routine, object and API class type contracts. |
| `CompilerBackend.bas` | Syntax metadata, instruction emission, branch resolution, binary container and checksum. |
| `Compiler.bas` | Source and output paths, and coordination of the compiler stages. |
| `main.bas` | Command-line entry point. |

The implementation uses general-purpose binary data routines for little-endian numbers, UTF-8, concatenation and SHA-256. The same routines are available to any GeoBasic program. The bytecode format and native runtime are shared with the original compiler.

## Verification

Run the independent comparison against the bootstrap compiler and bytecode verifier.

```powershell
python tests/compiler_conformance.py --runtime $runtime
```

The comparison checks the entire bytecode file, disassembled instructions and execution results against the reference compiler. It exercises invalid inputs, existing output files, source-less compiled modules, module-store resolution, import precedence and altered compiled instructions. It runs the development compiler from both source and bootstrap-compiled bytecode, and compares compilation of every repository example without executing their external operations.

## Language coverage

The compiler supports the following language features.

- Scalar values and nullable String and Integer types, expressions, declarations, assignments, Print and routine calls.
- If/Else, While, For, For Each, typed Sub and Function declarations, recursive calls and Return.
- Named and quoted-path imports of source and compiled modules, central module store discovery, bundled module imports and separate named `.blc` module artifacts.
- Classes with fields, constructors, methods, properties, abstract and virtual members, inheritance and interface implementation.
- Records, enums, arrays, generic collections and user-defined generic classes, interfaces, routines and methods, with explicit and inferred type arguments.
- Try/Catch/Finally, Throw including rethrow, Cast and TryCast, Async, Wait and Transaction.
- Native routine and member type contracts covering the standard library, HTTP, binary data, API classes, MCP, mathematics, inference, maps, GUI and database types.

The compiler checks types and scopes independently. Source and compiled modules are linked into a standalone program. A named module builds an artifact with its original declaration metadata and ordinary compiled routine bodies, preserving generic templates for specialization by importing programs. Compiled imports are validated against their checksums and re-emitted instruction bodies.

Its output uses the existing in-memory `BinaryData` representation, which has a 64 MiB payload limit. The reference C# compiler remains the primary CLI compiler during milestone 43 development and provides the independent comparison for language conformance.
