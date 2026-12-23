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
| `CompilerLinker.bas` | Source module discovery, dependency ordering and qualification of declared names and references. |
| `CompilerSemantic.bas` | Static type checking, symbol resolution and routine checking. |
| `CompilerBackend.bas` | Syntax metadata, instruction emission, branch resolution, binary container and checksum. |
| `Compiler.bas` | Source and output paths, and coordination of the compiler stages. |
| `main.bas` | Command-line entry point. |

The implementation uses general-purpose binary data routines for little-endian numbers, UTF-8, concatenation and SHA-256. The same routines are available to any GeoBasic program. The bytecode format and native runtime are shared with the original compiler.

## Verification

Run the independent comparison against the bootstrap compiler and bytecode verifier.

```powershell
python tests/compiler_conformance.py --runtime $runtime
```

The comparison checks the emitted program, compares the entire bytecode file, disassembled instructions and execution results with the reference compiler, and exercises invalid inputs and existing output files. It runs the development compiler from both source and bootstrap-compiled bytecode.

## Development scope

The compiler supports the following standalone program features.

- Scalar values and nullable String and Integer types, expressions, declarations, assignments, Print and routine calls.
- If/Else, While, For, For Each, typed Sub and Function declarations, recursive calls and Return.
- Named and quoted-path source module imports, linked declarations and qualified references.
- Classes with fields, constructors and methods, enums, arrays, `List(Of T)`, `Dictionary(Of K,V)` and nested native generic collection types.
- Try/Catch/Finally, Throw and a selection of standard-library routines and native members used by the compiler itself.

The compiler checks types and scopes independently and reports unsupported constructs. Source modules are linked into a standalone program. Compiling separate named module artifacts, importing compiled modules or bundled modules, and resolving the central module store remain future work. User-defined generic declarations, records, interfaces, inheritance, properties, asynchronous routines and transaction blocks are also outside this bootstrap subset.

Its output uses the existing in-memory `BinaryData` representation, which has a 64 MiB payload limit. The native compiler remains the primary CLI compiler while the replacement reaches full language conformance.
