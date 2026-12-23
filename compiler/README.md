# GeoBasic compiler — milestone 43

This directory contains the compiler being developed in GeoBasic itself. The existing C# compiler remains available as the bootstrap compiler and the runtime checks the generated `.blc` files with its existing bytecode verifier.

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

The bootstrap compiler can also compile the development compiler itself to bytecode. Running that bytecode executes the same GeoBasic compiler implementation.

```powershell
$compiler = Join-Path $env:TEMP 'compiler.blc'
dotnet $runtime compile compiler/main.bas $compiler
@('examples/procedural.bas', $output) | dotnet $runtime run $compiler
```

## Compiler stages

| Module | Responsibility |
| --- | --- |
| `CompilerSyntax.bas` | Source coordinates, syntax tree, declarations and checked static types. |
| `CompilerFrontend.bas` | Tokenisation and parsing. |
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

The initial compiler targets a standalone procedural subset of GeoBasic. It supports Integer, Double, Boolean and String values, scalar expressions and declarations, assignments, Print, If/Else, While, For, typed Sub and Function declarations, recursive calls and Return. It includes a selection of scalar standard-library routines such as Len, ToStr, Min and CharCode. The compiler checks types and scopes independently and rejects constructs outside the supported subset.

Its output uses the existing in-memory `BinaryData` representation, which has a 64 MiB payload limit. The native compiler remains the primary CLI compiler while the replacement reaches language conformance.

The next bootstrap targets are named module imports, linked declarations, class construction and members, nullable types, arrays, typed collections and `For Each`, along with the standard-library signatures used by the compiler. These features are present in the compiler's own source. Once they are implemented, the bootstrap test will use the C# compiler to create the first executable compiler, then use the GeoBasic compiler to compile its own source and repeat that compilation with the resulting executable. Both stages must pass the existing bytecode verifier and agree on the generated program.
