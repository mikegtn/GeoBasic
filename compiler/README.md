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

To test the old capacity boundary and the new container limit, run the larger opt-in fixtures.

```powershell
python tests/compiler_capacity.py --runtime $runtime --artifact-mib 70
python tests/compiler_capacity.py --runtime $runtime --artifact-mib 255 --oversize-output
```

The capacity test compares both named module and linked program artifacts byte for byte, verifies them using the runtime and executes the consumer after removing the module source. It also checks that oversized inputs and outputs are rejected while preserving an existing destination file.

## Compiler performance

```powershell
python tests/benchmark_compiler.py --runtime $runtime --runs 3 --json compiler-benchmark.json
```

The benchmark uses the same runtime and source files for both compilers. It pre-builds the GeoBasic compiler, launches a fresh process for each timed compile and alternates the order of the two compilers. Recorded times include process startup, loading and verification of the compiler bytecode where applicable, compilation and output writing. Each sample is checked for artifact equality. The JSON report records individual samples, median timings, input and output sizes and host information.

Use the phase profiler to measure time spent within the GeoBasic compiler itself.

```powershell
python tests/profile_compiler.py --runtime $runtime --runs 3 --case generated-large --case self-compiler --json compiler-profile.json
```

The profiler instruments a temporary copy of the compiler and checks the resulting target bytecode against the reference. It measures lexing, parsing, linking, static checks, imported-module verification, instruction generation, container encoding and writing. Both scripts accept a `--compiler-source` directory and a fixed `--target-compiler-source` directory, so different compiler implementations can process the same source snapshot.

The milestone 43 baseline measured on 23 December 2026 used Windows 11 x64, an Intel Core Ultra 7 356H and three timed samples per compiler and workload. All 48 timed artifacts matched their reference artifacts byte for byte.

| Workload | C# compiler | GeoBasic compiler | GeoBasic / C# |
| --- | ---: | ---: | ---: |
| Procedural example | 0.34 s | 1.05 s | 3.12× |
| Generic interfaces | 0.50 s | 1.39 s | 2.78× |
| Source modules | 0.44 s | 0.99 s | 2.25× |
| Compiled modules | 0.34 s | 0.89 s | 2.63× |
| 1,000 generated statements | 0.26 s | 1.94 s | 7.31× |
| 5,000 generated statements | 0.39 s | 4.61 s | 11.82× |
| 70 MiB literal-heavy artifact | 0.63 s | 1.73 s | 2.74× |
| Compiler source | 0.52 s | 7.58 s | 14.62× |

These are elapsed medians for this machine and the supplied workloads. The larger ratios occur in programs containing many syntax nodes. The large literal workload exercises the binary container with relatively few declarations and expressions.

### Profile-guided optimisation

The optimised compiler reduces repeated token-key calculation and lexer dispatch, indexes class members and canonical types, caches parsed generic arguments and routine signatures, and reuses encoded strings and common instruction fields. Compiled-module validation regenerates only the code section for comparison. Character and delimiter routines also use the runtime's existing native execution paths.

The paired benchmark interleaved the old and new compilers and their respective C# reference runtimes with three timed samples per variant on the same machine. Each workload used the same source path throughout, including a fixed snapshot for the full compiler source. All 48 timed artifacts matched exactly.

| Workload | GeoBasic before | GeoBasic optimised | Optimised C# | Time change |
| --- | ---: | ---: | ---: | ---: |
| Procedural example | 0.79 s | 0.86 s | 0.29 s | +8% |
| 5,000 statements | 5.09 s | 2.94 s | 0.40 s | −42% |
| 70 MiB artifact | 1.69 s | 1.67 s | 0.76 s | −1% |
| Fixed compiler source | 16.22 s | 9.23 s | 0.95 s | −43% |

The separate stage profiler measured internal compilation of 5,000 statements at 6.59 s before and 3.25 s afterwards. The parser's median fell from 2.92 s to 0.53 s. For the fixed compiler source, dependency parsing fell from 2.20 s to 1.11 s and static checking from 1.42 s to 0.62 s. Host timing varied during this session, so the paired workload comparison and the instrumented phase profile are reported independently.

### Lexer, instruction encoding and startup

The lexer keeps its cursor and source location in local variables and scans runs of ASCII identifiers, digits and whitespace with `InStrNotAny`. The Unicode character classification and source location rules still apply. Instruction encoding uses the general-purpose `BinaryPack` routine to emit batches of up to 512 instructions from typed arrays. This removes per-field binary objects and cache construction. The runtime reads the checksummed container directly from a bounded span, uses generated JSON metadata contracts and decodes standard source locations without repeated property lookup. It reuses source names only when their encoded bytes match. The general metadata reader handles alternative property orders. All existing container and instruction verification remains in place.

The revision comparison can be repeated with a saved baseline runtime and compiler source snapshot, a candidate runtime, and a fixed target source directory.

```powershell
python tests/benchmark_compiler_pair.py --baseline-runtime $oldRuntime --baseline-compiler-source $oldCompiler --runtime $runtime --target-compiler-source $fixedTarget --runs 3 --json compiler-paired.json
```

Seven paired fresh-process samples on the two small workloads checked the earlier procedural regression separately. Median timings against the original capacity-enabled compiler (`fdee81d`) and the first optimised compiler (`360eb97`) were as follows. Each comparison used its own interleaved session and C# controls.

| Workload | Original milestone 43 | Current in original comparison | First optimisation | Current in first-optimisation comparison |
| --- | ---: | ---: | ---: | ---: |
| Procedural example | 565 ms | 550 ms | 575 ms | 514 ms |
| Generic interfaces | 605 ms | 590 ms | 654 ms | 597 ms |

Both median regressions against the original compiler have been recovered on these fixtures. The individual samples vary, so the result establishes an improvement in the observed medians for these workloads.

The three-sample paired comparison against `360eb97` produced 60 identical timed artifacts across both revisions and both compilers. The median elapsed times were as follows.

| Workload | GeoBasic before | GeoBasic after | C# after | GeoBasic time change |
| --- | ---: | ---: | ---: | ---: |
| Procedural example | 0.588 s | 0.514 s | 0.189 s | −12.6% |
| Generic interfaces | 0.664 s | 0.677 s | 0.200 s | +1.9% |
| 5,000 statements | 2.494 s | 2.252 s | 0.257 s | −9.7% |
| 70 MiB artifact | 1.531 s | 1.381 s | 0.589 s | −9.8% |
| Fixed compiler source | 3.941 s | 3.617 s | 0.418 s | −8.2% |

The generic-interface result varied across sessions. The seven-sample comparison above showed an improvement in all seven of its paired GeoBasic timings against `360eb97`. A separate five-pair startup probe on the same compiled compiler artifact measured median validated loading at 351 ms before and 289 ms afterwards, including metadata, static and instruction verification.

A separate 74-case artifact differential compared the revised reader with the previous runtime. Five artifacts were accepted and executed identically by both, including alternative metadata property ordering and escaped property names. The remaining 69 artifacts were rejected by both, including malformed metadata, invalid UTF-8, inconsistent instruction data and a damaged checksum.

The three-sample phase profile yielded the following median internal timings on identical targets. Dependency lexing applies to the imported source files of the compiler.

| Phase and workload | Before | After | Time change |
| --- | ---: | ---: | ---: |
| Generated 5,000 statements, lexing | 681 ms | 657 ms | −3.5% |
| Generated 5,000 statements, instruction encoding | 206 ms | 136 ms | −34.0% |
| Fixed compiler source, dependency lexing | 1,215 ms | 985 ms | −18.9% |
| Fixed compiler source, instruction encoding | 323 ms | 180 ms | −44.2% |

The profile measured phase timings within instrumented compiler copies. The separate elapsed-time benchmark includes uninstrumented compilation and process startup.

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

The compiler supports the same 256 MiB container limit as the reference compiler, including the header and SHA-256 digest. It uses immutable binary slices and direct byte comparison when validating imported modules. The reference C# compiler remains the primary CLI compiler during milestone 43 development and provides the independent comparison for language conformance.
