# GeoBasic compiler — milestone 43

This directory contains the self-hosting compiler written in GeoBasic. The existing C# compiler provides the initial bootstrap compiler and the runtime checks generated `.blc` files with its existing bytecode verifier.

## Use the released compilers

Since 0.43, GeoBasic distributes both `geobasic`, which uses the self-hosted compiler for source-file checking and bytecode compilation, and `geobasic-cs`, which uses the C# reference compiler. Both commands execute the same verified bytecode and support the common runtime and linker commands.

```powershell
geobasic check main.bas
geobasic compile main.bas main.blc
geobasic-cs compile main.bas reference.blc
geobasic run main.blc
```

The shared runtime handles `run`, `repl`, debugging, stdin checks and validation of existing `.blc` artifacts. The standard library file-compilation routines retain their runtime implementation. The two-compilers distinction applies to the released CLI's source-file `compile` and `check` commands.

Use the distribution build script to reproduce both native commands for a target architecture. It builds and verifies three identical generations of the non-interactive `command.bas` compiler entry before embedding the artifact in `geobasic`.

```powershell
pwsh -File scripts/Publish-Standalone.ps1 -Runtime win-x64
```

The available target RIDs are `win-x64`, `win-arm64`, `linux-x64` and `linux-arm64`.

## Run the development compiler

Build the development runtime from the repository root.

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
| `main.bas` | Interactive development compiler entry point. |
| `command.bas` | Non-interactive command adapter embedded in the released compiler. |

The implementation uses general-purpose binary data routines for little-endian numbers, UTF-8, concatenation and SHA-256. The same routines are available to any GeoBasic program. The bytecode format and native runtime are shared with the original compiler.

### Function references and closures in 0.51

Both parsers represent a `Delegate Function` declaration as an interface with an `Invoke` signature. A module retains each `AddressOf` expression as a `FunctionRefExpr` in its metadata. Once the linker has qualified the declarations, it compares the target's parameter and result types with the requested signature. It emits one stateless forwarding class per function and signature pair in that source unit. Each binding creates an instance and casts it to the declared interface.

An anonymous function is a `ClosureExpr` in module metadata. Both linkers check the capture list against the surrounding scope, then link the body in a new scope containing the parameter and capture names. Each expression contributes one class. Its constructor copies the listed scalars into private fields. Its `Invoke` method takes its parameter types and result from the delegate and reads the fields into read-only locals before executing the body.

The linker names each class by source position within its module and reserves the name before visiting nested closures. This gives both compilers the same declaration order. The interactive session adds a numeric suffix if a previous submission used that position.

Generated classes stay out of the module's public symbol list. The linker rebuilds them when checking a compiled module. Fully linked programs use the existing instructions and carry no unresolved function references or closure expressions. Run `tests/compiler_conformance.py --runtime <path> --function-references` to compare bytecode, execution and diagnostics.

## Verification

Run the independent comparison against the bootstrap compiler and bytecode verifier.

```powershell
python tests/compiler_conformance.py --runtime $runtime
```

Add `--function-references` to run just the reference, diagnostic and module tests for this feature.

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

### Larger syntax-intensive programs

The next optimisation pass scans tokens into bounded typed buffers before constructing syntax objects. The parser dispatches on the token's existing normalised key and avoids repeating case conversion at each grammar alternative. The lexer retains the Unicode character rules, original token spelling, UTF-16 columns and exact source locations across buffer boundaries.

The linker memoizes successful type name rewrites within a module when no generic type parameters are in scope. Semantic checking reuses resolved class and interface members, avoids a second traversal of assignment receivers and creates lexical symbol dictionaries on demand. Metadata serialization reuses the encoded source-location suffix, emits the fixed syntax discriminators directly and uses arrays of known size for joined JSON sequences. The writer continues to emit the same portable bytecode representation.

Runtime scopes store up to four bindings inline, preserving case-insensitive lookup, shadowing and declaration order. Larger scopes use a dictionary. An isolated experiment reduced elapsed self-compilation time by approximately 6%. Collection locking and constructor dispatch alternatives were also tested and excluded after they increased elapsed time on one or more of the large workloads.

The paired three-sample comparison against `98163a5` used the same fixed source snapshot and alternated both compiler revisions and their C# reference runtimes. All 60 timed artifacts were identical.

| Workload | GeoBasic before | GeoBasic after | C# after | GeoBasic time change |
| --- | ---: | ---: | ---: | ---: |
| Procedural example | 0.520 s | 0.552 s | 0.184 s | +6.1% |
| Generic interfaces | 0.598 s | 0.610 s | 0.189 s | +2.0% |
| 5,000 statements | 2.128 s | 1.824 s | 0.260 s | −14.3% |
| 70 MiB artifact | 1.465 s | 1.239 s | 0.562 s | −15.4% |
| Fixed compiler source | 3.458 s | 2.659 s | 0.403 s | −23.1% |

Seven additional paired samples measured procedural compilation at 509 / 517 ms and generic-interface compilation at 572 / 587 ms before and after. The C# controls also increased from 171 to 174 ms and 191 to 195 ms respectively. The relative performance of the two compilers on these small fixtures remained close to the preceding revision, with overlapping ranges of elapsed times. The internal phase profile of the procedural example measured 526 / 522 ms in total elapsed process time.

The separate three-sample profile of the same fixed targets measured internal phase timings as follows.

| Phase | Generated 5,000 statements before/after | Fixed compiler source before/after |
| --- | ---: | ---: |
| Lexing (dependency lexing for self-compilation) | 615 / 383 ms | 941 / 532 ms |
| Parsing (dependency parsing for self-compilation) | 302 / 293 ms | 579 / 537 ms |
| Semantic checking | 170 / 165 ms | 479 / 300 ms |
| Metadata serialization | 239 / 161 ms | 482 / 394 ms |
| Instruction encoding | 123 / 126 ms | 172 / 185 ms |
| Total internal compilation | 1,678 / 1,348 ms | 3,103 / 2,415 ms |

Lexing, semantic checking and metadata construction accounted for the largest improvements. The C# compiler remains approximately 6.6 times faster for the fixed compiler source and seven times faster for the generated statements in the uninstrumented paired comparison.

On the 16-logical-processor test machine, three additional pairs compiled the fixed compiler source with both implementations and produced identical artifacts. Median process CPU time was 391 ms for C# across 397 ms of elapsed time, and 3,016 ms for GeoBasic across 2,727 ms of elapsed time. Both implementations consumed approximately one logical processor on average, with occasional use of additional runtime threads. Compilation phases and imported source modules currently run in sequence. Independent module lexing and parsing could use more processors if imports, diagnostics and linked declaration order are reconciled deterministically.

### Runtime allocation

An allocation profile of self-compilation attributed about 1.5 GB of 2.4 GB to one compiler-generated closure. A lambda for transaction regions, written inside the virtual machine's instruction loop, captured the loop's locals and created an environment object for every instruction executed. The lambda now lives in its own method. `OptimizedExecutionTests` fails if the instruction loop allocates again.

Reference fields of objects are now stored in the object, as scalar fields already were. A `Cell` is created only when a caller captures a field's address. Syntax nodes have many reference fields, so this reduces both the retained syntax tree and the time spent collecting it. The compiler source and bytecode format are unchanged.

The seven-sample paired comparison ran on 24 December 2026 on the Intel Core Ultra 7 356H Windows 11 x64 machine used above. It compares the 0.45 development code (`5f16408`) with and without this change, using the 0.45 compiler source as the fixed target. All 140 timed artifacts were identical across the two compilers and revisions.

| Workload | GeoBasic before | GeoBasic after | C# before | C# after | GeoBasic time change |
| --- | ---: | ---: | ---: | ---: | ---: |
| Procedural example | 0.495 s | 0.477 s | 0.159 s | 0.158 s | −3.6% |
| Generic interfaces | 0.564 s | 0.531 s | 0.173 s | 0.176 s | −6.0% |
| 5,000 statements | 1.733 s | 1.534 s | 0.246 s | 0.248 s | −11.5% |
| 70 MiB artifact | 1.292 s | 1.279 s | 0.588 s | 0.609 s | −1.0% |
| Fixed compiler source | 2.803 s | 2.329 s | 0.392 s | 0.390 s | −16.9% |

Every paired self-compilation sample was faster. The 70 MiB artifact shows no change clear of the noise, and one of the seven 5,000-statement pairs was slower. The C# compiler remains approximately six times faster for the fixed compiler source.

The gain depends on the host. The same comparison of the 0.44 code (`5def34e`) on a four-processor Linux x64 cloud machine reduced self-compilation from 3.848 s to 2.834 s (−26.4%) and the 5,000 statements from 2.479 s to 1.775 s (−28.4%).

A three-sample phase profile on the Windows machine measured the following median internal timings for the fixed compiler source.

| Phase | Before | After |
| --- | ---: | ---: |
| Dependency lexing | 458 ms | 358 ms |
| Dependency parsing | 493 ms | 427 ms |
| Semantic checking | 282 ms | 235 ms |
| Metadata serialization | 332 ms | 306 ms |
| Instruction encoding | 180 ms | 136 ms |
| Total internal compilation | 2,160 ms | 1,768 ms |

### Filtered imports and named-module tokens

For ASCII identifier keys, `ListFiles` filters out unrelated filenames before the existing exact comparison and duplicate checks. Other keys and the POSIX path cases where the filename rules differ retain the full scan. The token-reuse change used one token stream to build two independent trees for linking and artifact metadata.

Five interleaved fresh-process samples per case compared the changes with `v0.49.0` on Windows x64 using the same released runtime. Times include startup and output writes. Every timed artifact matched the C# reference SHA-256 for its input. The two targeted workloads are opt-in cases for `tests/benchmark_compiler_pair.py`.

| Change | Workload | GeoBasic 0.49 | Modified compiler | Elapsed time change |
| --- | --- | ---: | ---: | ---: |
| Filtered lookup only | `wide-imports`, 24 imports and 1,600 unrelated files | 1,038.1 ms | 765.2 ms | -26.3% |
| Token reuse only | `named-module-large`, 3,000 assignments | 1,740.3 ms | 1,616.1 ms | -7.1% |
| Combined | `wide-imports` | 1,115.5 ms | 813.7 ms | -27.1% |
| Combined | `named-module-large` | 1,930.7 ms | 1,761.8 ms | -8.7% |
| Combined | Procedural example | 742.7 ms | 760.6 ms | +2.4% |
| Combined | Fixed compiler source | 3,400.7 ms | 3,573.1 ms | +5.1% |

An eight-pair repeat reversed the direction of both control results. The procedural example went from 671.2 to 665.8 ms and the fixed compiler source from 3,466.1 to 3,273.7 ms. These controls showed no repeatable slowdown.

The conformance suite compared artifacts byte for byte and covered case-sensitive import collisions, compiled-module precedence and generic compiled imports. The interactive and embedded compilers each produced byte-identical stages 0, 1 and 2.

### Single-character slices and parser keyword keys

`Mid` reuses strings for ASCII slices when the requested count is one. Other slices use the existing UTF-16 substring path. The parser compares grammar keywords with the normalised keys the lexer already supplies, while using the existing spellings in diagnostics.

Six balanced fresh-process rounds on Windows x64 compared both changes with `ea6971a` independently and together. The two Release runtime builds used the same SDK. Each round ran all four self-hosted combinations and both C# reference controls on the same source, with byte-for-byte comparison outside the timing.

| Workload | Baseline | ASCII `Mid` only | Keyword keys only | Combined |
| --- | ---: | ---: | ---: | ---: |
| Procedural example | 563.9 ms | 572.6 ms | 567.3 ms | 566.6 ms |
| Generic interfaces example | 637.9 ms | 630.5 ms | 626.4 ms | 630.4 ms |
| Generated 5,000 statements | 1,820.0 ms | 1,837.7 ms | 1,836.4 ms | 1,844.8 ms |
| Named module with 3,000 assignments | 1,585.9 ms | 1,577.6 ms | 1,645.9 ms | 1,645.1 ms |
| Fixed compiler source | 3,180.0 ms | 3,128.3 ms | 3,192.6 ms | 3,205.3 ms |

The combined small-program medians moved by +0.5% and -1.2%. The fixed compiler source took 1.6% less time with the `Mid` change alone and 0.8% longer with both changes. A twelve-round repeat on the named module measured 1,548.6 ms at baseline, 1,574.9 ms with `Mid`, 1,640.0 ms with keyword keys and 1,682.4 ms combined. The keyword-only slowdown was 5.9% and the combined slowdown was 8.6% in that repeat. Separate instrumentation measured higher medians across both parse passes and several other phases on that workload.

All 252 timed artifacts matched the C# reference byte for byte. The 492 runtime tests and full compiler conformance suite passed. The interactive and embedded compiler bootstraps each produced identical artifacts at stages 0, 1 and 2. The native Windows x64 CLI pair and 255 MiB capacity checks also passed.

### Named-module metadata snapshot

Named modules now parse once. The compiler serialises the original syntax into module metadata before linking rewrites the tree. A snapshot error defers to any linking or instruction-emission error, preserving diagnostic order and leaving any existing destination intact.

Eight balanced fresh-process rounds on Windows x64 used the same runtime with the ASCII `Mid` cache for every compiler variant. The ASCII-only control uses the parser from `ea6971a`. The previous compiler is `a00fbab`, which also uses canonical keyword keys. All 160 timed artifacts matched the C# reference byte for byte.

| Workload | ASCII-only control | Previous compiler | Metadata snapshot | Change from previous |
| --- | ---: | ---: | ---: | ---: |
| Procedural example | 647.3 ms | 655.3 ms | 626.4 ms | -4.4% |
| Generic interfaces example | 643.4 ms | 667.8 ms | 663.6 ms | -0.6% |
| Generated 5,000 statements | 1,849.9 ms | 1,893.8 ms | 1,888.9 ms | -0.3% |
| Named module with 3,000 assignments | 1,630.3 ms | 1,692.3 ms | 1,578.3 ms | -6.7% |
| Fixed compiler source | 3,209.7 ms | 3,215.6 ms | 3,195.2 ms | -0.6% |

In a separate six-pair phase profile, the previous compiler spent a median 146.5 ms on the second parse and 107.0 ms on metadata. The new compiler serialised metadata in 135.2 ms and reduced the internal total from 1,200.1 to 1,120.6 ms. The phase profiler follows the appropriate path for both compiler versions.

The full compiler conformance suite and all 492 runtime tests passed. The interactive and embedded compiler bootstraps each produced identical artifacts at stages 0, 1 and 2. The Windows x64 CLI interoperability and 255 MiB capacity checks also passed.

### Buffered metadata serialisation

The compiler writes ordered JSON fragments into batches of 512. It joins each batch into a chunk and assembles the document from those chunks, so enclosing syntax nodes can reuse the fragments their children have already written. Property order, escaping, numeric tags and source spans use the same bytecode format.

Eight interleaved fresh-process samples compared this compiler with `665f87a` on Windows x64 using the same runtime. The medians include startup and the output write. Both C# controls and both GeoBasic builds produced matching artifact lengths and SHA-256 digests for each input.

| Workload | Baseline | Buffered writer | Elapsed time change |
| --- | ---: | ---: | ---: |
| Procedural example | 598.3 ms | 623.2 ms | +4.2% |
| Generic interfaces example | 699.7 ms | 679.9 ms | -2.8% |
| Generated 5,000 statements | 1,895.0 ms | 1,900.9 ms | +0.3% |
| Named module with 3,000 assignments | 1,734.6 ms | 1,728.2 ms | -0.4% |
| 70 MiB artifact | 1,302.3 ms | 1,179.4 ms | -9.4% |
| Fixed compiler source | 3,352.2 ms | 3,336.1 ms | -0.5% |

The small-program repeat measured 638.6 to 648.7 ms for procedural (+1.6%) and 734.5 to 780.7 ms for generic interfaces (+6.3%). The C# controls in that repeat moved by +2.9% and +4.8% respectively. All 256 timed outputs in the main comparison and repeat matched the reference fingerprints.

In a separate five-pair phase profile, metadata serialisation for the 70 MiB artifact fell from 376.9 to 232.3 ms, a reduction of 38.4%. The generated program's metadata phase went from 162.7 to 157.3 ms. The 20 profiled artifacts matched the C# reference byte for byte.

The full compiler conformance suite and all 492 runtime tests passed. The interactive and embedded compiler bootstraps each produced identical artifacts at stages 0, 1 and 2. The Windows x64 CLI interoperability and 255 MiB capacity checks passed.

### Cold compiler loading

Phase timings on the small fixtures showed that loading and verifying the embedded compiler took far longer than serialising their output metadata. The bytecode reader now decodes canonical tagged literals directly, with the existing document reader handling other shapes. A bounded per-read cache reuses short instruction strings after strictly decoding their exact UTF-8 bytes.

On the same 12.9 MB embedded compiler artifact, eight fresh-process rounds measured bytecode decoding at 251.7 ms before the reader changes and 230.7 ms afterwards. Median managed allocation for that phase fell by 1.07 MB. The compiler artifact used in the native CLI was byte-identical to the previous release build.

| Workload | Before buffering (`665f87a`) | Buffered (`e98d2b4`) | Faster reader |
| --- | ---: | ---: | ---: |
| One-line program | 690.7 ms | 757.6 ms | 735.0 ms |
| Procedural example | 776.7 ms | 784.8 ms | 769.3 ms |
| Generic interfaces example | 750.1 ms | 773.0 ms | 769.4 ms |
| Generated 5,000 statements | 2,127.5 ms | 2,084.7 ms | 2,101.4 ms |
| Named module with 3,000 assignments | 1,794.8 ms | 1,813.1 ms | 1,801.6 ms |
| 70 MiB artifact | 1,458.0 ms | 1,313.2 ms | 1,356.8 ms |
| Fixed compiler source | 3,283.2 ms | 3,236.5 ms | 3,102.0 ms |

These are fresh-process medians for the packaged Windows x64 `geobasic compile` command. Small workloads used eight balanced rounds, including an identical-build control that measured 731.4, 775.6 and 781.7 ms respectively on the three small fixtures. These shifts put the small end-to-end changes in the range of ordinary run-to-run variation. Larger workloads used six rounds. All 168 timed native artifacts matched the C# reference byte for byte.

An independent eight-pair comparison held the new runtime fixed and changed only the metadata writer. The 70 MiB artifact fell from 1,313.4 to 1,172.4 ms with buffering, a 10.7% reduction. All 32 timed artifacts matched the reference fingerprints.

All 494 runtime tests and full compiler conformance passed. Both three-stage bootstraps produced identical artifacts. The native CLI interoperability and 255 MiB capacity checks passed.

### Parallel lexing and parsing of source imports

The self-hosted compiler can read, lex and parse independent source imports on worker threads. It considers up to eight adjacent imports at a time. A batch requires at least two distinct `.bas` files of 96 KiB to 2 MiB each, with at least 384 KiB of source in total. The default is four workers. Set `GEOBASIC_COMPILER_JOBS` to a value from 1 to 8 to change the limit. A value of 1 makes all source parsing serial.

The linker consumes parsed trees in its existing depth-first import order. It resolves each import and rereads the source at that point, using a prepared tree only when the path and text match. This preserves compiled-module precedence, declaration order and the first diagnostic. Small imports, imports without an eligible sibling and failed speculative parses follow the ordinary source path.

The benchmark harness includes two opt-in workloads. `large-source-imports` gives the entry point eight large sibling imports. `layered-source-imports` gives it four large siblings, each with a large feeder module and a common dependency.

Six interleaved fresh-process rounds compared the Windows x64 `geobasic compile` command from `9e7c38d` with the initial parallel build (`b6ec975`) in serial mode and with the default worker limit. The tests ran on an Intel Core Ultra 7 356H with 16 logical processors. Median times include startup and the output write. Every timed artifact matched the C# compiler output byte for byte.

| Workload | Baseline | One worker | Default |
| --- | ---: | ---: | ---: |
| One-line program | 913.1 ms | 864.6 ms | 711.5 ms |
| Procedural example | 703.7 ms | 721.0 ms | 722.0 ms |
| Generic interfaces example | 950.9 ms | 939.5 ms | 958.9 ms |
| Source-module example | 946.4 ms | 921.5 ms | 865.2 ms |
| 24 small named imports | 858.6 ms | 904.2 ms | 926.4 ms |
| Eight large sibling imports | 6,360.8 ms | 5,623.3 ms | 5,260.4 ms |
| Four large siblings with feeders | 4,537.8 ms | 4,677.4 ms | 4,951.5 ms |
| Fixed compiler source | 3,126.3 ms | 3,269.5 ms | 3,036.5 ms |

The eight-sibling build took 17.3% less wall time than the baseline and 6.5% less than this build with one worker. Its median CPU time rose from 6,382.8 to 9,656.2 ms with workers enabled. The layered build took 5.9% longer than with one worker. Only its four direct siblings could share a batch. Each feeder was the sole large import of its parent.

An eight-round repeat measured 669.9 to 665.6 ms on the one-line program, 755.0 to 709.5 ms on the procedural example, and 718.2 to 713.7 ms on the generic interfaces example. Those results show no consistent slowdown across the two comparisons. The 24 small named imports took 693.8 ms on the baseline, 702.6 ms with one worker, and 707.3 ms with the default. The identical default control took 721.1 ms. All 272 timed artifacts in the main comparison and repeat matched the C# reference byte for byte.

Full compiler conformance passed, including 61 exact example artifacts and six import-order and diagnostic cases for parallel parsing. All 494 runtime tests passed. The interactive and embedded bootstraps each produced byte-identical artifacts at stages 0, 1 and 2. The native CLI interoperability and 255 MiB capacity checks also passed.

#### Minimum source batch size

A phase profile of the initial parallel build timed the layered import walk at 2.27 s with one worker, 2.41 s with two and 2.32 s with four. Median process CPU time rose from 5.97 s with one worker to 8.39 s with four. Cancellable workers use the interpreted lexer path. Their extra work on the four sibling roots offset the concurrency, and the linker parsed each feeder serially after the join.

The 512 KiB minimum in `020df93` counted only distinct source files that qualified for the current batch. In the trace, the layered fixture's four roots totalled 470 KiB and ran serially. The eight large siblings totalled 914 KiB and ran in one four-worker batch. Both traced builds produced the same bytes as the C# compiler.

Six interleaved rounds on the same Windows x64 machine measured these fresh-process wall times.

| Workload | Initial parallel build (`b6ec975`) | New default | New build with one worker |
| --- | ---: | ---: | ---: |
| One-line program | 637.4 ms | 641.2 ms | 632.5 ms |
| Procedural example | 662.7 ms | 664.7 ms | 665.8 ms |
| Generic interfaces example | 718.0 ms | 718.6 ms | 709.8 ms |
| Source-module example | 730.9 ms | 741.1 ms | 727.2 ms |
| 24 small named imports | 735.4 ms | 715.5 ms | 707.0 ms |
| Four large siblings with feeders | 4,269.4 ms | 4,250.7 ms | 4,284.2 ms |
| Eight large sibling imports | 3,701.3 ms | 3,727.9 ms | 4,218.2 ms |
| Fixed compiler source | 3,256.4 ms | 3,071.0 ms | 3,111.0 ms |

The layered build used 31.5% less CPU time, falling from 7.04 s to 4.82 s. Its wall time was within 19 ms of the previous default and 34 ms of the one-worker control. The eight-sibling build took 11.6% less wall time than the one-worker control and was within 27 ms of the previous default.

All 144 timed native artifacts matched the C# compiler byte for byte. Full compiler and runtime conformance, the 255 MiB capacity checks and the native CLI interoperability suite passed. Both three-stage bootstraps again reproduced identical bytecode at every stage.

#### Native lexing in cancellable workers

The native routine emitter can compile a worker's lexer batch with checks of the active cancellation token at routine entry and at each loop header. The worker variant supports direct field access, typed arrays and collections, and the existing string intrinsics. Routines that dispatch dynamic object members or call other user routines use the VM in cancellable workers. Debugger, pending callback and transaction checks still apply. Wait retains its cooperative timeout and suppresses the success handler after expiry.

The scanner stops before an interpolation delimiter, which the lexer handles using the ordinary text routine before resuming the batch scan. The batch coordinator starts all shards on child executions and joins them through Wait. Each shard can use native code with its own empty callback queue. The batch minimum is now 384 KiB, so the layered fixture's 470 KiB group qualifies.

Four interleaved profiling rounds compared the same compiler with worker-native execution enabled, disabled and with one worker. Every native run entered the native lexer on four workers. All 32 timed artifacts, including the `020df93` control, matched the C# reference byte for byte.

| Workload | `020df93` | Native workers | Interpreted workers | One worker |
| --- | ---: | ---: | ---: | ---: |
| Four large siblings with feeders | 4,191.5 ms | 3,439.0 ms | 3,837.6 ms | 3,767.5 ms |
| Eight large sibling imports | 3,756.1 ms | 3,207.3 ms | 3,543.2 ms | 3,629.2 ms |

Six further rounds measured the packaged Windows x64 executable in fresh processes. Medians include startup and the artifact write.

| Workload | `020df93` | New default | New build with one worker |
| --- | ---: | ---: | ---: |
| One-line program | 638.7 ms | 639.1 ms | 649.9 ms |
| Procedural example | 709.3 ms | 732.9 ms | 695.1 ms |
| Generic interfaces example | 760.0 ms | 767.0 ms | 752.9 ms |
| Source-module example | 729.7 ms | 723.5 ms | 719.5 ms |
| 24 small named imports | 703.4 ms | 714.1 ms | 714.7 ms |
| Four large siblings with feeders | 4,231.9 ms | 3,531.4 ms | 3,686.1 ms |
| Eight large sibling imports | 4,033.0 ms | 3,655.7 ms | 4,067.5 ms |
| Fixed compiler source | 3,179.2 ms | 2,771.3 ms | 2,809.0 ms |

The layered build took 16.6% less wall time than `020df93` and 4.2% less than the same build with one worker. Its CPU time rose from 4.84 s to 5.43 s compared with `020df93`. The eight-sibling build took 9.4% less wall time and 14.8% less CPU time than `020df93`. All 144 timed artifacts matched the C# compiler byte for byte.

An eight-round small-program repeat measured 640.8 to 661.5 ms for the one-line program, 675.1 to 665.8 ms for procedural and 756.6 to 757.9 ms for generic interfaces. The identical new-build control measured 664.4, 661.6 and 737.9 ms respectively. All 96 repeat artifacts matched the C# reference byte for byte.

Full compiler conformance, all 494 runtime tests, the 255 MiB capacity checks and native CLI interoperability passed. The runtime tests cover cancellation before native entry, cancellation in a running native loop and Wait timeout handling. The interactive and embedded bootstraps each produced identical stage 0, 1 and 2 artifacts.

## Language coverage

The compiler supports the following language features.

- Scalar values and nullable String and Integer types, expressions, declarations, assignments, Print and routine calls.
- If/ElseIf/Else, Select Case, While, For, For Each, Exit and Continue, constants, shorthand assignment, typed Sub and Function declarations, recursive calls and Return.
- Named and quoted-path imports of source and compiled modules, central module store discovery, bundled module imports and separate named `.blc` module artifacts.
- Classes with fields, constructors, methods, properties, abstract and virtual members, inheritance and interface implementation.
- Records, enums, arrays, generic collections and user-defined generic classes, interfaces, routines and methods, with explicit and inferred type arguments.
- Try/Catch/Finally, Throw including rethrow, Cast and TryCast, Async, Wait, Watch and Transaction.
- Native routine and member type contracts covering the standard library, HTTP, binary data, API classes, MCP, mathematics, inference, maps, GUI and database types.

The compiler checks types and scopes independently. Source and compiled modules are linked into a standalone program. A named module builds an artifact with its original declaration metadata and ordinary compiled routine bodies, preserving generic templates for specialization by importing programs. Compiled imports are validated against their checksums and re-emitted instruction bodies.

The compiler supports the same 256 MiB container limit as the reference compiler, including the header and SHA-256 digest. It uses immutable binary slices and direct byte comparison when validating imported modules. The reference C# compiler remains the independent bootstrap and language-conformance implementation and is available in the release as `geobasic-cs`.
