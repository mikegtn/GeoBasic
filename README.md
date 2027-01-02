# GeoBasic

GeoBasic is a structured, statically typed BASIC dialect with a compiler written in GeoBasic and a shared runtime implemented in C# on .NET 10. It supports class-based object-oriented programming, generic collections, asynchronous execution, modules and portable compiled bytecode with verified CLR execution paths.

Development for 0.54 is under way on `0.54dev`. Read the [plan](docs/0.54-development-plan.md) and [M3 results](docs/0.54-m3-results.md) for a [spending review](experiments/browser/README.md) that binds the map, legend and grid to one typed report on desktop and in the browser. The current stable release is 0.53.0.

[GeoBasic 0.53.0 release notes](docs/0.53-release-notes.md). Start with the [Data guide](docs/data.md), [migration notes](docs/0.53-migration.md) and [results](docs/0.53-m4-results.md). The [new GeoBook chapter](docs/GeoBook-0.53.md) and [Appendix A additions](docs/GeoBook-0.53-Appendix-A.md) cover Decimal, array callbacks and direct binding.

Run `geobasic run examples/data-summary/summary.bas Terminal` from the repository root with GeoBasic 0.53. Select a supplier to see the original payments below the summary. The grid shows unpriced records separately.

The [payment review](examples/data-review/README.md) imports CSV or XLSX, keeps exact Decimal amounts and binds accepted rows and diagnostics to a form. See the [M2 binding guide and test results](docs/0.53-m2-results.md). The [M3 walkthrough](docs/0.53-m3-results.md) shows how to bind grouped totals, inspect the original payments and export a report. Both examples need the supplied Data module.

In [GeoBasic 0.52](docs/0.52-release-notes.md), [Import Xml](docs/xml.md) reads and writes flat XML files as native dictionaries and more complex documents as ordered trees. The [Canvas Designer](#canvas-designer) edits layouts with that tree. The [departure board](docs/http-server.md#serving-an-html-page) and [packing list](examples/packing-list.bas) use the same [browser script](docs/http-server.md#updating-part-of-a-page) to update one result in place. Both forms also work with JavaScript disabled. See the [0.52 roadmap](docs/0.52-development-plan.md).

Download [GeoBasic 0.53.0](https://github.com/mikegtn/GeoBasic/releases/tag/v0.53.0) for Windows, Linux or macOS on x64 and Arm64. Each portable package includes both compilers, the runtime and the Data, Xml and HttpApi modules. The release also includes Windows MSIX installers, the VS Code extension, the [GeoBook 0.53](docs/GeoBook-0.53.pdf) and [technical reference](docs/GeoBook-0.53-Appendix-A.pdf), the GeoBasic language skill and an installation guide.

[GeoBasic 0.51](docs/0.51-release-notes.md) adds [typed function references and closures](#function-references-and-closures-in-051), [HTTP and MCP services](docs/http-server.md) and native macOS commands for Apple silicon and Intel.

[GeoBasic 0.50](docs/0.50-release-notes.md) improves compiler performance. The self-hosted compiler can lex and parse eligible source imports in parallel, with cooperative cancellation in native worker routines.

GeoBasic 0.49 added [wrapping rows and resize events](docs/language-specification.md#wrapping-rows-and-resize-events), a redesigned [Canvas Designer](#canvas-designer), pattern matching, and environment overrides for [child programs](#running-other-programs). It also incorporated the syntax and library work from 0.48, including [`ElseIf`, loop control and constants](#conditions-loops-and-constants), [text interpolation](#text-with-values), [command-line arguments](#arguments-numbers-and-local-time) and `RunProgram`. See the [language specification](docs/language-specification.md#15-version-compatibility) for version compatibility.

The [self-hosted compiler written in GeoBasic](compiler/README.md) can compile its own source, source modules and compiled module imports into the existing portable bytecode format. Both compilers support inheritance, interfaces, properties, value types, user-defined generics, asynchronous calls, transactions and native library contracts.

## Released compiler commands

| Command | Compiler for `compile` and source-file `check` |
| --- | --- |
| `geobasic` | GeoBasic self-hosted compiler |
| `geobasic-cs` | Original C# reference compiler |

Both commands use the same runtime and verified `.blc` format and support execution, interactive sessions, debugging, module management and standalone linking. Bytecode produced by either compiler runs under either executable. Source execution, stdin checking, interactive sessions, debugging and the programmatic `CheckFile` and `CompileFile` routines retain the shared runtime's reference frontend. For example:

```powershell
geobasic compile main.bas main.blc
geobasic-cs compile main.bas reference.blc
geobasic run main.blc
```

## Run locally

Install the .NET 10 SDK and use the following commands from the project's root. The 0.52 DLLs need both .NET Runtime 10 and ASP.NET Core Runtime 10, which the SDK includes. Native packages include their own runtimes. Ordinary source-tree builds use the reference compiler for bootstrapping. See [compiler development and release builds](compiler/README.md) for the self-hosted command.

```powershell
dotnet build GeoBasic.sln
dotnet run --project src/GeoBasic.Cli -- run examples/counter.bas
dotnet run --project src/GeoBasic.Cli -- run examples/everyday-language.bas
dotnet run --project src/GeoBasic.Cli -- run examples/timetable.bas
dotnet run --project src/GeoBasic.Cli -- run examples/rolling-stock.bas
dotnet run --project src/GeoBasic.Cli -- run examples/abstract-fleet.bas
dotnet run --project src/GeoBasic.Cli -- run examples/modules/main.bas
dotnet run --project src/GeoBasic.Cli -- run examples/extended-library.bas
dotnet run --project src/GeoBasic.Cli -- run examples/receiver-routines.bas
dotnet run --project src/GeoBasic.Cli -- run examples/exceptions.bas
dotnet run --project src/GeoBasic.Cli -- run examples/generic-collections.bas
dotnet run --project src/GeoBasic.Cli -- run examples/generic-methods-and-iteration.bas
dotnet run --project src/GeoBasic.Cli -- run examples/generic-interfaces.bas
dotnet run --project src/GeoBasic.Cli -- run examples/async.bas
dotnet run --project src/GeoBasic.Cli -- run examples/file-operations.bas
dotnet run --project src/GeoBasic.Cli -- run examples/file-watch.bas
dotnet run --project src/GeoBasic.Cli -- check examples/counter.bas
dotnet run --project tests/GeoBasic.Tests
dotnet run --project src/GeoBasic.Cli -- repl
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
dotnet run --project src/GeoBasic.Cli -- compile examples/modules/main.bas fleet.blc
dotnet run --project src/GeoBasic.Cli -- run fleet.blc
dotnet run --project src/GeoBasic.Cli -- disassemble fleet.blc
```

A named module can also be compiled to a .blc file. Named imports prefer a local .blc module, then a local .bas module, followed by the central compiled-module store. Quoted import paths select the specified file directly. A compiled module retains its relative dependencies, while an ordinary compiled program contains the full linked dependency graph. Use `geobasic symbols <module.blc>` to inspect the declarations and imports in a compiled module as JSON.

### Graphical compiler

Run the graphical compiler from this checkout using the current runtime.

```powershell
dotnet run --project src/GeoBasic.Cli -- run examples/compiler-gui.bas
```

With an installed or portable runtime, download [compiler-gui.bas](examples/compiler-gui.bas) and run `geobasic run compiler-gui.bas`.

Choose a `.bas` source file and optionally specify a `.blc` destination. An empty destination uses the source filename with a `.blc` extension. **Check source** validates syntax, types and imports. **Compile to bytecode** creates the compiled program or module after checking it. Compiler errors appear in the output panel with their source locations, and an existing bytecode destination requires confirmation before compilation.

The application is written entirely in GeoBasic and uses the native UI and the `CheckFile` and `CompileFile` library routines in this checkout.

### Optimised bytecode execution

GeoBasic prepares an in-memory execution plan after checking the program metadata and verifying its bytecode. The plan caches local variable bindings and routine targets, predecodes numeric operators and omits empty scopes. The VM also reuses routine frames and stores primitive operands and numeric locals directly. Existing version 1 `.blc` files use the same persisted instructions and verification rules.

Verified standalone, side-effect-free Integer and Boolean functions can compile to CLR IL. The native block backend also compiles eligible `While`, `For` and object-array `For Each` regions in ordinary compiled programs, along with standalone routines containing typed locals, assignments, comparisons, conditionals, loops and supported calls. Eligible main-loop regions are prepared before the program begins, without changing the persisted bytecode or executing BASIC statements during preparation.

Native blocks preserve array identity, perform element writes against live storage, and commit completed surrounding scalar assignments when a block exits or faults. Compiled arrays of non-nullable Integer, Boolean and Double elements use compact contiguous storage, with stable element cells created on demand for callers that require addresses. Checked array addresses capture the array and index before evaluation of the assigned value. Atomic primitive reads and writes preserve shared array semantics.

Native blocks can inline small, verified, side-effect-free primitive functions. Arguments are evaluated once in the caller's lexical scope, and the inlined function uses its own locals and original source locations. Inlining has bounded code-size and call-depth requirements. Larger functions use the existing native delegate path.

Native blocks also support String expressions, ordinal comparisons, typed string built-ins and String arrays. Split and Join use compact string-array storage with stable element addresses. Typed collections retain compact values, insertion order and stable cells for captured element addresses. Eligible Integer lists and Integer-to-Integer dictionaries use direct CLR operations in native blocks, while other collection signatures use the typed VM operations.

Class instances share a member layout and dispatch table. Primitive fields and class or interface arrays use compact storage with stable element and field cells created when an address is needed. The native compiler can use a constant field slot when every compatible concrete layout resolves to that same stored member position. Other member sites cache resolved declarations and method targets for two concrete layouts.

Native routines and loops can allocate objects, access fields and properties, cast class and interface references, call virtual methods and execute nested counted, conditional and object-array iteration loops. Constructor chaining preserves the verified base-call order. Object-array iteration captures a snapshot of references before the first iteration. The compiler checks reachable object methods, accessors, constructors and potential dynamic implementations for synchronous in-memory effects before admitting calls in a native block. Unsupported method bodies and complex accessors can execute through the canonical VM when their effects meet that requirement. Native activations have distinct argument buffers and reusable contexts, including recursive calls.

An additional CLR class backend can compile a standalone verified routine whose object graph is entirely confined to that invocation, with scalar arguments and results. It generates collectible CLR classes with typed fields, actual inheritance, constructors, virtual methods and managed arrays. Small non-recursive leaf methods and constructors receive CLR inlining hints. The compiler checks all referenced class bodies, constructor chains and possible virtual targets before entry, bounds the call depth and prepares all generated methods for JIT compilation. Recursion, escaping object references, unsupported class features and calls with external effects retain the existing native block or VM path. Generated assemblies are in-memory execution metadata and are excluded from the portable `.blc` format.

The same backend compiles confined arrays and scalar-typed `List` and `Dictionary` collections, including collections held in generated class fields. It uses CLR arrays and generic lists, and selects ordered dictionaries whenever the verified routine graph observes key or value order. Eligible counted array and list loops use a guarded fast path that retains CLR bounds checks. Updates of existing unordered dictionary entries can use a single lookup when the key and receiver are stable and the calculation cannot mutate the dictionary. Assignments that could invalidate a captured list element address and dictionary iteration requiring BASIC pair references retain the established execution paths.

Confined routines can execute string built-ins against CLR strings and keep `Split` results in managed `String[]` storage. `Join` reads that storage directly, and checked string operations preserve the ordinary diagnostics and source locations. Builtin resolution respects user-defined routine shadowing. A counted insertion loop with an unchanged Integer key and one `Add` per iteration can reserve bounded capacity on an empty unordered dictionary, then use direct CLR insertion. The original checked loop handles any receiver or range that does not meet the guard.

Guarded indexed loops use a 32-bit CLR index within proved array or list bounds and preserve the BASIC Integer counter. A confined list can reserve capacity before a bounded append loop, and a guarded indexed list loop can access its backing storage while the compiler proves that no operation can resize or rebind that list. Straight-line object code can reuse a successful null check until the local reference changes. Constant-step native loops, remainder operations with safe literal divisors and single-character ordinal searches use specialised CLR instructions.

Arithmetic and bounds failures retain their source locations. Eligible native routines on cancellable workers check for cancellation at routine entry and at loop headers. Debugging, pending asynchronous work, transactions on cancellable workers and unsupported constructs use the VM. A native block can fall back before entry if dynamic code generation is unavailable. Once execution starts, completed effects and faults are preserved. Only side-effect-free primitive functions may be replayed through bytecode to recover an exact diagnostic.

On Windows, build the Release programs and run the graphical benchmark to compare the first 500 primes across GeoBasic, Python and C#. The benchmark validates the complete output for every run and reports median calculation, display and process times.

```powershell
dotnet build GeoBasic.sln -c Release
dotnet build examples/primes-csharp/Primes.csproj -c Release
python tests/benchmark_primes.py
```

For a warmed calculation-only test, `examples/primes-benchmark.bas` performs ten warm-up calculations and times 300 calculations, printing the checksum and mean milliseconds per calculation. The CPU benchmark runner compares these timings with Python, the C# Int32 example and C# using checked Int64 arithmetic, which matches GeoBasic's Integer width.

```powershell
python tests/benchmark_primes_cpu.py
```

Supply `--previous-runtime` to include an earlier GeoBasic runtime in the same warmed comparison. The benchmark runners accept `--runtime` to select a separately built GeoBasic executable.

The hotspot benchmark measures allocation of a 500-element primitive array, allocation with indexed writes, and arithmetic with and without primitive function calls. It validates the checksum of each run and uses the same portable bytecode for all compared runtimes.

```powershell
python tests/benchmark_native_hotspots.py --previous-runtime path/to/previous/geobasic.exe
```

The cross-language runtime suite measures nine workloads covering integer arithmetic, primitive arrays, string operations, splitting and joining strings, lists, dictionaries, object allocation, virtual method calls and complex instance methods with internal loops and virtual dispatch. The runner checks each workload against an independent reference checksum, warms each runtime and reports the median time per complete workload, excluding process startup and compilation. The C# implementation uses checked 64-bit integer arithmetic.

```powershell
dotnet build tests/runtime_benchmarks/csharp/RuntimeBenchmarks.csproj -c Release
python tests/benchmark_runtime.py --runtime path/to/geobasic.exe --baseline-runtime path/to/baseline/geobasic.exe --json artifacts/runtime-benchmark-results.json
```

The baseline and `--previous-runtime` comparisons are optional and run the same portable bytecode. Use `--compiler-runtime` to generate these bytecode files with an earlier GeoBasic version and verify their compatibility with the current runtime. Use `--case` and `--mode` to select workloads and runtimes, and `--runs` and `--target-ms` to adjust the number and duration of timing batches.

Use `--disable-tiered-jit --steady-calibration` to compare CLR runtimes with tiered compilation disabled and calibrate longer batches after initial execution preparation. The JSON report records the JIT setting, calibration timings and executable paths alongside the samples.

### Milestone performance benchmarks

Native SQLite and ADO result readers share an immutable column schema and retain their owned row values. Repeated typed projections can reuse a previously validated schema, and SQLite batch insertion can reuse a validated command shape. Spreadsheet recalculation avoids building a dependency index when the workbook contains only literals, and array formulas avoid per-element delegate allocation. Numeric list statistics capture typed values under the collection lock. Map rendering projects bounds in one pass and allocates drawing resources for visible primitives. Module discovery compares directory-entry names before constructing matching paths.

Class projections into arrays use compact object storage and reuse verified member bindings. Freshly projected records can be adopted into their result array while retaining ordinary value-copy and stable-address semantics. Database dictionary inputs are captured under the collection lock. Array formula results use range-indexed storage, numeric matrix multiplication can use typed operands, and worksheet coordinate names and immutable snapshot metadata are reused. Integer sums and means operate directly over their verified numeric collections; integer quantiles use bounded rank selection with exact interpolation. Ordinary map points use an allocation-free visible-world-copy calculation for rendering and hit testing.

Typed SQLite projections buffer validated, detached scalars before invoking any GeoBasic constructor or setter. Complete repeated row shapes can initialize verified record fields and implicit-root class storage directly. Spreadsheet array formulas retain homogeneous numeric and Boolean intermediates in typed buffers and materialise cell values at the result boundary. Mixed values, per-cell errors, calculation limits, and ordinary member and transaction semantics continue through the existing checks.

The following local benchmarks compare database, Math and Map workloads using the same bytecode from the preceding runtime. The module and spreadsheet benchmarks measure the underlying CLR operations and their allocations. All use local data.

```powershell
python tests/benchmark_database_runtime.py --previous-runtime path/to/previous/geobasic.exe --runtime path/to/current/geobasic.exe --disable-tiered-jit
python tests/benchmark_math_map.py --baseline-runtime path/to/previous/geobasic.exe --runtime path/to/current/geobasic.exe
$env:DOTNET_TieredCompilation = '0'
dotnet run -c Release --file tests/benchmark_module_lookup.cs -- path/to/previous/GeoBasic.Core.dll path/to/current/GeoBasic.Core.dll
dotnet run --project tests/milestone_benchmarks/spreadsheet/SpreadsheetBenchmarks.csproj -c Release -p:GeoBasicCorePath=path/to/GeoBasic.Core.dll
```

For a cross-language comparison, build the Release reference executables and supply their paths to the runners above. The Python Map reference uses Pillow. Both database references access the same in-memory SQLite data directly and materialise the projected rows. GeoBasic also performs provider-neutral mapping and language-level validation. The Math references use integer sums and median calculations. The Map references project the same points and check invariant pixels, using Pillow in Python and SkiaSharp in C# and GeoBasic.

```powershell
dotnet build tests/milestone_benchmarks/database/DatabaseBenchmarks.csproj -c Release
dotnet build tests/milestone_benchmarks/math_map/MathMapBenchmarks.csproj -c Release
python tests/benchmark_database_runtime.py --previous-runtime path/to/previous/geobasic.exe --runtime path/to/current/geobasic.exe --csharp path/to/DatabaseBenchmarks.exe --disable-tiered-jit
python tests/benchmark_math_map.py --baseline-runtime path/to/previous/geobasic.exe --runtime path/to/current/geobasic.exe --csharp path/to/MathMapBenchmarks.exe --python --target-ms 120
```

The spreadsheet references materialise the same cells and SQLite views. Their formula workloads use direct typed arithmetic, which establishes a lower bound for the work performed by GeoBasic's general formula parser, dependency evaluator and error handling. Build the GeoBasic fixture against each Core assembly into separate artifact directories, then compare the warmed, checksum-validated results with the references.

```powershell
dotnet build tests/milestone_benchmarks/spreadsheet_reference/SpreadsheetReference.csproj -c Release
dotnet build tests/milestone_benchmarks/spreadsheet/SpreadsheetBenchmarks.csproj -c Release -p:GeoBasicCorePath=path/to/previous/GeoBasic.Core.dll --artifacts-path artifacts/sheet-before
dotnet build tests/milestone_benchmarks/spreadsheet/SpreadsheetBenchmarks.csproj -c Release -p:GeoBasicCorePath=path/to/current/GeoBasic.Core.dll --artifacts-path artifacts/sheet-after
python tests/benchmark_spreadsheet_crosslang.py --baseline path/to/baseline/GeoBasic.Tests.exe --runtime path/to/current/GeoBasic.Tests.exe --csharp path/to/SpreadsheetReference.exe
```

## Build on macOS

GeoBasic 0.52 supports Apple silicon (`osx-arm64`) and Intel (`osx-x64`). With the [.NET 10 SDK](https://learn.microsoft.com/en-us/dotnet/core/install/macos) installed, run `dotnet run --project src/GeoBasic.Cli -- run examples/counter.bas` from the repository root.

For both compiler commands and a self-contained launcher, install PowerShell 7 and run these commands in Terminal. The script selects the architecture of the running .NET host. Use a native shell on Apple silicon.

```sh
pwsh -NoProfile -File scripts/Publish-Standalone.ps1 -OutputDirectory "$PWD/artifacts/mac"
./artifacts/mac/geobasic compile examples/counter.bas artifacts/counter.blc
./artifacts/mac/geobasic link artifacts/counter.blc artifacts/counter
./artifacts/counter
codesign --verify --strict artifacts/counter
```

The [macOS tests](.github/workflows/macos-conformance.yml) build and unpack a portable archive on each architecture. They check both compilers, linked applications and Keychain access. The [HTTP and MCP tests](.github/workflows/http-conformance.yml) also run on both Macs. Optional graphical toolkits require a separate installation.

## Distribute standalone programs

Use the self-contained GeoBasic executable supplied with the Windows installer, or publish one for the target platform. The linker validates an ordinary compiled program, embeds its complete bytecode and creates a native executable containing the .NET runtime and GeoBasic. The resulting program can run without GeoBasic, a separately installed .NET runtime or its original source and module files.

```powershell
geobasic compile examples/counter.bas counter.blc
geobasic link counter.blc counter.exe
.\counter.exe
```

The linker accepts an explicit runtime identifier and launcher template:

```powershell
geobasic link counter.blc counter --rid linux-x64 --template /path/to/linux-x64/geobasic
```

A matching self-contained GeoBasic launcher must exist for the selected target. The linker accepts Windows PE, Linux ELF and single-architecture macOS Mach-O executables. A self-contained CLI can link for its own platform without a separate template. For additional targets, publish GeoBasic with the .NET SDK and specify the launcher using `--template` or place it in `linker-templates/<rid>/` alongside the CLI. The optional `GEOBASIC_LINKER_TEMPLATES` environment variable selects a template directory. The output defaults to the program's filename stem with the target's executable extension. Linux and macOS executables created on Windows may need executable permission after transfer (`chmod +x`).

```powershell
dotnet publish src/GeoBasic.Cli -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:DebugSymbols=false -o native/win-x64
```

For example, `geobasic link counter.blc counter --rid osx-arm64 --template /path/to/osx-arm64/geobasic` creates an Apple silicon program. The linker applies a fresh ad hoc signature for local execution. The template's signing identity does not transfer to the program. For wider distribution, apply your own Developer ID signature to the finished executable and follow [Apple's notarisation guidance](https://developer.apple.com/documentation/security/notarizing-macos-software-before-distribution).

The repository's `scripts/Publish-Standalone.ps1` also collects the dependency licence notices alongside each template. Include these notices when distributing linked applications.

Self-contained programs retain their console input and output and may be copied into other installer packages. Application data files, external services and optional native UI toolkits remain the application's responsibility. Link the program before applying an Authenticode signature.

## Install modules from the online repository

From 0.46, GeoBasic can find and install modules from [modules.geoshade.uk](https://modules.geoshade.uk):

```powershell
geobasic search-module Railway
geobasic search-module "Rail*"
geobasic install-module Railway
geobasic search-updates
geobasic update-module Railway
geobasic remove-module Railway
```

A search matches any part of a name in either case. With the wildcards `*` and `?`, it matches the whole name. Put quotation marks around a wildcard on Linux, so that the shell does not replace it with file names. Add `--json` to `search-module` or `search-updates` for output that a program can read.

`install-module` checks that the module has its publisher's signature, downloads the source, checks it against the signed SHA-256 checksum, compiles it with your version of GeoBasic and installs it in the central store. If the module needs others that are not installed, or does not compile with your version, nothing is installed and the message lists the commands that fix it. `update-module` does the same when the repository has a newer version, and keeps the installed version if any step fails. `search-updates` lists every installed module with a newer version.

The `GEOBASIC_MODULE_REPOSITORY` environment variable selects a different repository. The [repository folder](repository/README.md) holds the published modules and explains how to publish one.

The repository has these modules:

- [CloudDrive](docs/cloud-drive.md) reads and writes files on OneDrive, Dropbox and iCloud Drive with the same methods. CloudDrive 1.1.0 requires GeoBasic 0.48 or later and ships with 0.49. An installed copy of CloudDrive 1.0.1 can still run on GeoBasic 0.47.
- [JsonUtils](docs/json-utils.md) pretty-prints JSON, builds and resolves JSON Pointers and applies JSON Merge Patch.
- [SharePoint](docs/sharepoint.md) reads and writes files and lists on SharePoint Online sites.

## Install and manage compiled modules

```powershell
geobasic compile examples/modules/Contracts.bas Contracts.blc
geobasic install-module Contracts.blc
geobasic query-modules
geobasic query-modules --json
geobasic update-module Contracts.blc
geobasic remove-module Contracts
```

After installation, `Import Contracts` resolves the module from the shared store whenever no local module matches. The original source file is unnecessary. Existing named dependencies must be available before installation. Install validates the compiled module and Update validates the replacement before publishing it. Updates and removals that would invalidate an existing working installed module are rejected. Native Math, Inference and Map are maintained with the runtime and are shown as bundled modules by the query.

The per-user store is `%LOCALAPPDATA%\GeoBasic\modules` on Windows and `$XDG_DATA_HOME/geobasic/modules` (or `~/.local/share/geobasic/modules`) on Unix systems. Query or installation creates the store when necessary. A read-only `modules` directory alongside the runtime can also supply compiled modules. The absolute `GEOBASIC_MODULE_STORE` environment variable overrides the writable location. The compiler, interpreter, REPL and VS Code extension use the same search rules.

## Windows MSIX installer

Windows x64 and Arm64 packages target Windows 11 and register both the `geobasic.exe` and `geobasic-cs.exe` command aliases. Native optional libraries are available immediately through named imports. A scoped AppData exemption keeps the module store available to the installed CLI and VS Code, including across package upgrades. Portable Linux packages are available for x64 and Arm64.

The locally signed sideload package requires trust in its public signing certificate. See the [installer documentation](installer/README.md) for package creation, certificate trust and installation.

## Interactive BASIC

Start `geobasic repl` (or the equivalent dotnet run command above). Variables and declarations remain available between entries.

```text
geobasic> Dim passengers As Integer = 15
geobasic> passengers = passengers + 5
geobasic> Print ToStr(passengers)
20
```

Enter multiline control-flow blocks, routines and classes as ordinary BASIC. Use `:help` for shell commands, `:load examples/timetable.bas` to load a program into the session, `:reset` to clear state, and `:quit` to leave. Compiled modules can also be loaded or imported in a session.

The standard library conversion functions are `ToInt`, `ToDbl`, `ToBool` and `ToStr`. The extended-library example reads a CSV timetable, calculates elapsed times using DateTime and Duration, uses typed array utilities, and constructs a JSON report.

### Settings and secrets

From 0.47, `Environment` reads an environment variable, so API keys and passwords can stay out of source files:

```basic
Dim key = Environment("TIMETABLE_KEY")
If key = Nothing Then
    Throw New Exception("Set the TIMETABLE_KEY environment variable.")
End If
Dim authorization = HttpBearerAuth(ToStr(key))
Dim port = ToInt(Environment("TIMETABLE_PORT", "8080"))
```

It returns Nothing if the variable is not set, or the second argument if you supply one. Check for Nothing before using `ToStr`, which would otherwise return the text `Nothing`. Values are read when the program runs and are never stored in a compiled program. Names ignore case on Windows but not on Linux.

To set a secret for the current terminal without leaving it in the command history, use PowerShell 7.1 or later:

```powershell
$env:TIMETABLE_KEY = Read-Host "Timetable key" -MaskInput
geobasic run environment.bas
```

On Linux with Bash, use `read -rs TIMETABLE_KEY && export TIMETABLE_KEY`. A terminal or editor that is already open does not see variables you add in Windows Settings, so restart it, including VS Code. Programs started from the same terminal and modules your program imports can read these variables too. See the [environment example](examples/environment.bas). To keep a secret between runs on your own computer, see [Keep secrets out of programs](#keep-secrets-out-of-programs).

## Function references and closures in 0.51

Use a function reference when the caller will supply the arguments later. For example, a timetable program can choose how to format a delay before it reads the next train.

```basic
Delegate Function DelayLabel(minutes As Integer) As String

Function DescribeDelay(n As Integer) As String
    If n = 0 Then
        Return "On time"
    End If
    Return ToStr(n) & " min late"
End Function

Dim label = AddressOf DescribeDelay As DelayLabel
Print label.Invoke(5)
```

Both compilers check the parameter types and result when the reference is created. Use `AddressOf` with a named, non-generic function in the program or an imported module.

When a function needs a local value later, name it in `Captures`. This closure keeps the original station name even after the variable changes.

```basic
Delegate Function Announcement(minutes As Integer) As String
Dim station = "Bath Spa"
Dim announce = Function(delay) Captures(station As String) As Announcement
    Return station & " delayed by " & ToStr(delay) & " minutes"
End Function
station = "Westbury"
Print announce.Invoke(5)
```

This prints `Bath Spa delayed by 5 minutes`. Each capture is a read-only copy of a scalar value. See the [language rules](docs/language-specification.md#closures), the [fare calculator](examples/closures.bas) and the [MCP tool registry](prototypes/routine-values.md#registering-mcp-tools).

## Receiver-style routine calls

The first argument of a routine can be written as a receiver, using the same syntax as a method call.

```basic
Dim station = "Bath Spa"
Print station.Len()
Print Len(station)
Dim names = station.Split(" ")
Dim extended = names.Append("Station")
Print extended.Join(" ")
```

Both forms use the same typed routine. Array routines can also be called without the `Array` prefix following an array receiver. `Append` adds a single element and `Concat` combines two arrays. Existing calls such as `ArrayAppend(names, "Station")` remain valid.

## Files and folders

From 0.47, a program can list, search, copy, move, rename and delete files and folders with the same calls on Windows and Linux:

```basic
Dim reports = DocumentsDirectory().JoinPath("reports")
For Each file In reports.ListFiles("*.csv", True)
    Print file.FileName() & " was changed on " & ToStr(file.DateModified())
Next file

Dim report = reports.JoinPath("summary.txt")
Dim draft = CreateTempFile(reports)
WriteText(draft, "Platform count confirmed")
draft.ReplaceFile(report)
report.Writable(False)
```

| Task | Routines |
|---|---|
| List and search | `ListFiles`, `ListDirectories`, with an optional name pattern and `True` to include subfolders |
| Copy, move and rename | `CopyFile`, `CopyDirectory`, `MoveFile`, `MoveDirectory`, `RenameFile`, `RenameDirectory` |
| Replace a file in one step | `ReplaceFile` |
| Delete | `DeleteFile`, `DeleteDirectory` |
| Create temporary files | `CreateTempFile`, `CreateTempDirectory` |
| Read dates | `DateCreated`, `DateModified` |
| Read or change access rights | `Readable`, `Writable` |
| Work with paths | `JoinPath`, `FileName`, `FileExtension`, `ParentDirectory`, `FullPath` |
| Find standard folders | `CurrentDirectory`, `HomeDirectory`, `DocumentsDirectory`, `AppDataDirectory`, `TempDirectory` |

Nothing is replaced unless you ask for it: `CopyFile` and `MoveFile` raise an error if the destination exists, unless you pass `True` as the third argument. `DeleteDirectory` deletes only an empty folder unless you pass `True` as the second. Deletions are permanent and do not use the Recycle Bin.

`path.Writable(False)` sets the read-only flag on Windows and removes write permission on Linux. The deleting and replacing routines refuse a protected file until you call `path.Writable(True)`. `path.Readable(False)` works only on Linux, because Windows has no equivalent flag.

See the [file operations example](examples/file-operations.bas) and the [language specification](docs/language-specification.md#managing-files-and-directories).

## Optional mathematics and statistics library

Import the bundled `Math` module when a program needs additional mathematical and statistical routines. Its functions accept Integer or Double arguments, and the statistical routines work with numeric arrays and typed Lists.

```basic
Import Math

Dim distances = New List(Of Double)()
distances.Add(12.4)
distances.Add(15.1)
distances.Add(13.8)
Print Math.Mean(distances)
Print Math.StdDev(distances)
Print Math.Percentile(distances, 95)
Print Math.NormalCdf(1.96)
```

The module includes trigonometry and logarithms, descriptive statistics, sample and population variance, covariance, correlation, linear regression, combinatorics, special functions and normal, Student-t, chi-square, binomial and Poisson distributions. Numerical routines use compensated calculation, exact integer accumulation where applicable, and Math.NET Numerics for advanced special functions. Invalid parameters and nonfinite results raise catchable language exceptions.

See the [mathematics example](examples/math-library.bas) and [optional Math module specification](docs/language-specification.md#optional-math-module).

## Structured exception handling

A `Try` block can handle runtime exceptions with `Catch` and execute cleanup with `Finally`. Use `Throw` with a message or an `Exception` value to raise an error. Bare `Throw` inside a catch rethrows the original error.

```basic
Try
    Throw New Exception("Invalid timetable")
Catch err As Exception
    Print err.Message
Finally
    Print "Finished"
End Try
```

`Finally` also runs when a routine returns from a protected block. Exceptions that escape a procedure propagate to the calling procedure, including across source and compiled module boundaries.

## Transactions

A `Transaction` block commits changes to GeoBasic-owned state when it completes successfully. An escaping exception or cancellation restores existing values and reference identities before reaching the surrounding handler. Print output is buffered until the outermost transaction commits.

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

The output is the error message, then 1 and 0. An inner transaction creates a savepoint, so its rollback can be handled inside the enclosing transaction. Its successful output remains buffered until the outer transaction succeeds.

Transactions support local variables, classes, records, arrays, typed lists and dictionaries, and data models used by UI bindings. HTTP, MCP, file and directory operations, input, RunProgram, Async, Wait, Watch and live UI effects are excluded inside transactions. Update bound windows with Refresh after commit. A transaction requires exclusive GeoBasic execution with no active background senders. See the [nested transaction example](examples/transactions.bas).

## Databases

`Database`, `DBQuery` and `DBValue` provide parameterised, driver-neutral CRUD. The relational drivers support SQLite, PostgreSQL, MySQL and SQL Server. Select the driver and its connection string when constructing a Database. The query, mapping and transaction API is shared across those drivers and the Spreadsheet driver, which adapts worksheet rows and cell addresses to database tables.

```basic
Class Station
    Public Code As String
    Public Name As String?
End Class

Dim db = New Database("SQLite", "Data Source=:memory:")
db.Open()
db.ExecuteSql("CREATE TABLE stations (code TEXT PRIMARY KEY, name TEXT)")

Dim station = New Station()
station.Code = "BRI"
station.Name = "Bristol Temple Meads"
Transaction
    db.Insert("stations", station)
End Transaction

Dim query = New DBQuery("stations").Where("code", "=", New DBValue("BRI"))
Dim rows = db.Select(Of Station[])(query)
Print rows[0].Name
db.Close()
```

`Select` can produce a list of dictionaries, typed arrays or lists. `SelectOne(Of T)` maps exactly one row to a scalar, record or concrete class. A column-to-member dictionary provides explicit mappings when names differ. Insert, Update, Delete, Count, Exists, InsertMany and InsertReturning support the same portable API. `String?` defaults to Nothing, allowing SQL NULL and JSON null to round-trip distinctly from an empty String.

An outer Transaction can enlist one open database connection. Nested transactions use native savepoints, with database writes, GeoBasic state changes and buffered output committed or rolled back together. Raw SQL, schema operations and connection lifecycle calls are used outside Transaction blocks. Use `Data Source=stations.sqlite` for a persistent SQLite database.

| Driver | Example connection string |
|---|---|
| SQLite | `Data Source=stations.sqlite` |
| PostgreSQL | `Host=localhost;Database=stations;Username=app;Password=...` |
| MySQL | `Server=localhost;Database=stations;User ID=app;Password=...` |
| SQLServer | `Server=localhost;Database=stations;User ID=app;Password=...;Encrypt=True` |
| Spreadsheet | `Data Source=stations.xlsx;Header Row=1;Title Column=A` |

The application supplies its own connection string and credentials. Portable schema creation, migration steps, queries and typed mapping code work across the four drivers. MySQL managed transactions require InnoDB tables. MySQL reports `SupportsReturning = False`; the other drivers support native inserted-row results subject to their database capabilities.

### Schema, migrations and joins

Build immutable schema definitions with `DBColumn` and `DBTable`. Primary and unique keys, generated integer identities, column defaults and foreign keys become native database constraints. Apply an ordered migration using `DBMigration` and `db.Migrate`. A matching applied migration is skipped, while an altered or incomplete migration is rejected.

```basic
Dim operators = New DBTable("operators").Column("id", "Integer").Column("name", "String").PrimaryKey("id")
Dim stations = New DBTable("stations").Column("code", "String").Column("operator_id", "Integer?").PrimaryKey("code").ForeignKey("operator_id", "operators", "id", "SetNull")
Dim initial = New DBMigration(1, "railway schema").CreateTable(operators).CreateTable(stations)
db.Migrate(initial)

Dim query = New DBQuery("stations").Alias("s").LeftJoin("operators", "o", "s.operator_id", "o.id").ProjectAs("s.code", "Code").ProjectAs("o.name", "OperatorName")
Dim rows = db.Select(query)
```

Joined queries also support typed results, predicates, ordering and limits. A left join can produce SQL NULL for an unmatched relationship, which maps to `String?` or `Integer?` as appropriate. Use `ProjectAs` to identify each member in the result.

Schema operations run outside GeoBasic Transaction blocks. SQLite, PostgreSQL and SQL Server apply migration changes and history atomically using native transactions. MySQL DDL can commit independently, so the migration journal records completed steps and blocks further migrations after failure until the schema is inspected and repaired. `SupportsTransactionalDdl` exposes this distinction.

See the [portable schema and migration example](examples/database-schema.bas), which runs against any of the four drivers using the same source program.

### Aggregates, grouped queries and subqueries

`DBExpr` constructs immutable database expressions from column names, DBValue parameters and nested DBQuery objects. Compose comparisons with `And`, `Or`, `Not`, `Between`, `In`, `NotIn` and NULL tests. Group rows with `GroupBy` and project `COUNT`, `SUM`, `AVG`, `MIN` and `MAX`, including DISTINCT aggregates. Apply group predicates with Having.

```basic
Dim platforms = New DBExpr("platforms")
Dim summary = New DBQuery("stations").GroupBy("region").ProjectAs("region", "Region").Aggregate("COUNT", "*", "Stations").Aggregate("AVG", "platforms", "MeanPlatforms").Having(platforms.Aggregate("COUNT").Compare(">", New DBValue(0)))
Dim results = db.Select(summary)
```

The same expression API supports scalar subqueries, IN and EXISTS predicates, and correlated subqueries through qualified Outer references. Results can be mapped to typed classes, records, arrays or lists. Where filters composed from ordinary expressions are also available for transactional Update and Delete. Aggregates and subqueries are emitted as parameterised native SQL.

See the [portable database analytics example](examples/database-analytics.bas) for grouped station results and scalar subqueries.

### Common table expressions, window functions and set operations

Use `With` to give intermediate query results a name and refer to their projected columns in another query. A `DBWindow` defines partition columns, ordering and an optional frame of rows around the current row. Window functions calculate ranks, running totals and values in neighbouring rows while retaining each row of the query. For example, group stations by region, calculate total platforms and rank the regions using a single database query.

```basic
Dim totals = New DBQuery("stations").GroupBy("region").ProjectAs("region", "Region").Aggregate("SUM", "platforms", "Total")
Dim byTotal = New DBWindow().OrderBy("Total", True)
Dim ranked = New DBQuery("totals").With("totals", totals).ProjectAs("Region", "Region").ProjectAs("Total", "Total").Window("RANK", "*", "Place", byTotal).OrderBy("Place")
Dim results = db.Select(ranked)
```

Use `RowsBetween(Nothing, 0)` on an ordered window for a running aggregate and `RowsBetween(-1, 0)` for a two-row rolling calculation. `DBExpr.Aggregate(...).Over(window)` creates a window aggregate. LAG and LEAD retrieve values before or after the current row. A CTE can give an outer query access to these calculated columns for further filtering and grouping.

Set operations combine compatible query projections by column position. `Union` and `UnionAll` combine rows, `Intersect` returns common rows, and `Except` returns rows present in the first result and absent from the second. All branches require explicit projections. The first branch supplies the result column names, and the combined result supports typed mapping, ordering, pagination, Count and Exists.

```basic
Dim west = New DBQuery("stations").Where("region", "=", New DBValue("West")).ProjectAs("code", "Code")
Dim south = New DBQuery("stations").Where("region", "=", New DBValue("South")).ProjectAs("code", "Code")
Dim stationCodes = db.Select(Of String[])(west.Union(south).OrderBy("Code"))
```

All four relational drivers expose `SupportsAnalyticQueries`. These query builders also work in compiled GeoBasic and participate in native database transactions. MySQL 8.0.31 or later is required for Intersect and Except. The [language specification](docs/language-specification.md#common-table-expressions) describes the supported expressions and scope rules.

The [database dashboard example](examples/database-dashboard.bas) combines a grouped CTE, regional ranking and a DataGrid query binding. Supply the database driver, connection string and UI backend on three input lines. Run this Headless example to display the recalculated regional totals after a committed insert.

```powershell
@('SQLite', 'Data Source=:memory:', 'Headless') | dotnet run --project src/GeoBasic.Cli -- run examples/database-dashboard.bas
```

Choose Native, Windows, Tk, GTK or Qt to open the interactive dashboard. Use a dedicated sample database when specifying a persistent connection string. The example creates and retains its `dashboard_observations` table.

### Spreadsheet queries, edits and formulas

Open an Excel `.xlsx` or OpenDocument `.ods` workbook using `New Database("Spreadsheet", "stations.xlsx")`. The driver materialises a private, editable snapshot of the workbook. If the path does not exist, Open creates a workbook with one blank worksheet named Sheet1. `XLSX` and `ODS` are alternative driver names. The optional connection string `Data Source=stations.xlsx;Header Row=2;Title Column=B` uses row 2 for column headers and column B for row titles throughout the workbook. Row 1 and column A are the defaults.

`db.Tables()` lists the generated table names. The `_Sheets` table maps original sheet names to their data and cell-address table names. The data table follows the header line and presents rows below it, using generated identifiers from the headers. `_Row` contains the physical row number and `_RowTitle` contains the row title. The corresponding `_Cells` table exposes individual populated cells by address, row, column letter and title, together with their values, types and formula text.

```basic
Dim workbook = New Database("Spreadsheet", "stations.xlsx")
workbook.Open()
Dim sheets = workbook.Select(New DBQuery("_Sheets"))
' A sheet named Stations exposes Stations and Stations_Cells.
Dim cell = New DBQuery("Stations_Cells").Where("Address", "=", New DBValue("B3"))
Print workbook.SelectOne(Of String)(cell.Project(Split("Value", ",")))
workbook.Close()
```

Portable selection, filtering, joins and analytical queries work on the snapshot. Insert a worksheet row using its explicit `_Row` number below the header and one or more worksheet column values. Insert a cell through the address table using its explicit `Address` such as `B3`, together with `Value` or `Formula`. Update and Delete use the usual filtered DBQuery. Deleting a row or cell clears its physical position and leaves all other addresses and formula references in place. `_Sheets` and computed metadata columns are read-only. Header values can be changed through the address table, which regenerates worksheet column identifiers.

Use `Value` to write a literal or `Formula` to write a formula. A literal write clears any existing formula in that cell. `Formula` with a NULL value removes the formula and retains its current calculated value as a literal when no replacement `Value` is supplied. A nonempty formula takes precedence when both fields are supplied.

```basic
workbook.Open()
Dim changes = New Dictionary(Of String,DBValue)()
changes.Add("Value", New DBValue(4))
Dim formulas = New Dictionary(Of String,DBValue)()
formulas.Add("Formula", New DBValue("=B3*2"))
Dim cells = New DBQuery("Stations_Cells")
Transaction
    workbook.Update(cells.Where("Address", "=", New DBValue("B3")), changes)
    workbook.Update(cells.Where("Address", "=", New DBValue("C3")), formulas)
End Transaction
Print workbook.SelectOne(Of Integer)(cells.Where("Address", "=", New DBValue("C3")).Project(Split("Value", ",")))
workbook.Close()
```

GeoBasic recalculates formulas in memory when opening a workbook and after each edit. `workbook.Recalculate()` explicitly recalculates and saves caches. An outer Transaction stages all workbook changes and saves them by atomic replacement at commit. A rollback restores the previous in-memory data and calculations without changing the file. Nested savepoints restore the corresponding provisional data. Each write checks the file against its opening or last committed fingerprint and rejects a detected external change. Close and reopen the connection before editing when another application has modified the workbook.

Formula evaluation supports a defined subset of Excel and OpenFormula syntax including cell references, ranges, cross-sheet references, arithmetic, comparisons, concatenation and functions such as `SUM`, `AVERAGE`, `IF`, `COUNT`, `MIN`, `MAX` and `ROUND`. Array formulas add matrix constants, elementwise calculation, `TRANSPOSE`, `SEQUENCE`, `MMULT` and `SUMPRODUCT`. Conditional aggregates such as `SUMIFS` and `COUNTIF` and the lookups `VLOOKUP` and `XLOOKUP` are also available. Unsupported expressions and calculation failures have spreadsheet error values. Formulas entered in a portable Excel-style syntax such as `=SUM(B2:B4)` are written using the workbook's native formula representation. The [language specification](docs/language-specification.md#spreadsheet-driver) gives the supported function list and limits. Raw SQL, relational migrations and schema operations are unavailable for Spreadsheet connections.

The worksheet methods take original sheet names and A1 addresses or rectangular ranges. They participate in transactions and savepoints.

```basic
workbook.CreateWorksheet("Calculations", Split("Input,Double,Triple", ","))
Dim style = New Dictionary(Of String,String)()
style.Add("Bold", "true")
style.Add("FillColor", "#DAE8F2")
workbook.FormatRange("Calculations", "A1:C1", style)
workbook.SetSharedFormula("Calculations", "B2:B4", "=A2*2")
workbook.SetArrayFormula("Calculations", "C2:C4", "=A2:A4*3")
```

`CreateWorksheet` accepts an optional array of headers. `FormatRange` supports fonts, colours, alignment, wrapping and number formats. `SetSharedFormula` copies a formula across a rectangle, adjusting relative references and retaining absolute references. `SetArrayFormula` calculates a fixed rectangle using one formula and preserves its native array metadata. `ClearArrayFormula` takes the exact rectangle and converts its calculated cells to literals so they can be edited individually.

Run the [workbook creation example](examples/spreadsheet-create.bas) with a new XLSX or ODS path to create a workbook, format a worksheet, insert several rows in one operation and calculate shared and array formulas.

```powershell
'calculations.xlsx' | dotnet run --project src/GeoBasic.Cli -- run examples/spreadsheet-create.bas
```

An editable worksheet grid uses a DBTable mapping with `_Row` as its primary key; an editable address grid uses `Address`. `BindEditableQuery`, form bindings and committed-value refreshes work with spreadsheet tables. Include formula-derived columns in the query for display and keep those columns out of the editable column list unless the intention is to replace their formulas with literals. The [spreadsheet editor example](examples/spreadsheet-editor.bas) demonstrates rollback and formula-dependent refresh in the grid and form.

Create a workbook with a sheet named `Stations`, headers `Station`, `Platforms` and `Total` in the first row, and `Bath`, `3`, `=B2*2` in the second. Use a copy of this workbook for the example, which saves the successful edits.

```powershell
@('stations.xlsx', 'Headless') | dotnet run --project src/GeoBasic.Cli -- run examples/spreadsheet-editor.bas
```

See the [SQLite example](examples/database.bas), [portable database example](examples/database-portable.bas) and [database language specification](docs/language-specification.md#databases). The portable example reads the driver name and connection string on separate input lines and creates a demonstration table in a dedicated database. The adapters use [Microsoft.Data.Sqlite](https://learn.microsoft.com/en-us/dotnet/standard/data/sqlite/), [Npgsql](https://www.npgsql.org/), [MySqlConnector](https://mysqlconnector.net/) and [Microsoft.Data.SqlClient](https://learn.microsoft.com/en-us/sql/connect/ado-net/introduction-microsoft-data-sqlclient-namespace).

Run the shared conformance suite against SQLite and any configured server databases. Supply disposable test databases using `GEOBASIC_POSTGRESQL_CONNECTION`, `GEOBASIC_MYSQL_CONNECTION` and `GEOBASIC_SQLSERVER_CONNECTION` in the environment and allow the test account to create and drop fixture tables. The test runs the same source and bytecode program for each configured driver. Unconfigured servers are reported as skipped. The repository's database conformance workflow provisions all three server databases in service containers.

```powershell
dotnet run --project tests/GeoBasic.Tests -c Release -- --database-conformance
```

## Generics and collections

`Of` declares a type parameter or supplies a concrete type argument. Generic classes, interfaces, standalone routines and methods can be used from both source and compiled modules. Virtual and abstract generic methods retain ordinary polymorphic dispatch. Type arguments can also be inferred from the static types of routine, method and constructor arguments.

```basic
Function First(Of T)(items As List(Of T)) As T
    Return items[0]
End Function

Dim stations = New List(Of String)()
stations.Add("Bath Spa")
Print First(stations)

Dim platforms = New Dictionary(Of String,Integer)()
platforms.Add("Bath Spa", 2)
Print platforms["Bath Spa"]
```

Lists and dictionaries are mutable and retain their declared element, key and value types. The `ArrayLen(array)` routine and `array.Len` property return `Integer?`. An allocated empty array returns zero and an absent array returns Nothing. Existing `Length` and `Len()` operations continue to require an allocated array.

## Generic interfaces and type constraints

Generic interfaces define contracts for specific types. Methods can introduce their own type parameters and impose constraints on the types they accept. Generic abstract methods require matching concrete implementations, and overrides preserve the generic signature and constraints.

```basic
Interface IProvider(Of T)
    Function GetValue() As T
    Function Echo(Of U As Structure)(value As U) As U
End Interface

Function Describe(Of T As IProvider(Of String))(item As T) As String
    Return item.GetValue()
End Function
```

Use `As Class`, `As Structure`, `As New`, or a named type bound when defining a generic parameter. Enclose multiple requirements in braces, for example `Of T As {Class, IProvider(Of String), New}`. Constraints are checked for explicit and inferred type arguments.

## Conditions, loops and constants

From 0.48, an `If` block can test several conditions in turn with `ElseIf`. `Exit For` and `Exit While` leave a loop, and `Continue For` and `Continue While` go to its next pass. `Const` names a fixed value, and `+=`, `-=`, `*=`, `/=` and `&=` update a variable, member or array element:

```basic
Const MaximumTries = 5
Dim tries = 0
While tries < MaximumTries
    tries += 1
    If tries = 2 Then
        Continue While
    ElseIf tries = 4 Then
        Exit While
    Else
        Print "Try " & ToStr(tries)
    End If
End While
```

`For` in `Exit For` and `Continue For` includes `For Each`. A constant in a module is available to importing programs, for example as `Units.MetresPerMile`. See [everyday-language.bas](examples/everyday-language.bas) for a complete program, and the [language specification](docs/language-specification.md#constants) for the rules.

## Text with values

From 0.48, text that begins with `$` can show values in braces:

```basic
Dim number = 9
Dim fare = 12.5
Print $"Platform {number}"
Print $"Two tickets cost {(fare * 2).FormatNumber("0.00")}"
```

Any value that `ToStr` accepts can go in the braces, without calling `ToStr`. Write `{{` and `}}` to show braces. See the [language specification](docs/language-specification.md#text-with-values) for the rules.

## Arguments, numbers and local time

From 0.48, a program can read the words after its name on the command line, and tell a script or scheduled task how it ended:

```basic
Dim words = Arguments()
If words.Length = 0 Then
    Print "Give the name of a station."
    SetExitCode(2)
Else
    Print $"Trains to {words[0]}"
End If
```

```powershell
geobasic run timetable.bas "Bath Spa"
```

More routines cover everyday jobs that needed extra code before:

| To do this | Use |
| --- | --- |
| Show a price or a large number | `fare.FormatNumber("0.00")`, `count.FormatNumber("N0")` |
| Round to decimal places | `Round(fare, 2)` |
| Pick a random number, or make a key | `RandomInteger(1, 6)`, `RandomDouble()`, `RandomBytes(32)` |
| Show a UTC time on a local clock, and back | `departure.ToTimeZone("Europe/London")`, `clock.FromTimeZone("Europe/London")` |
| Find the time zone of the computer | `LocalTimeZone()` |
| Replace a missing value | `Environment("TIMETABLE_OPERATOR").ValueOr("Great Western")` |

The random routines use the secure generator of the operating system, so they are suitable for passwords and keys. Number formats give the same text on every computer. Time zones include summer time. `ValueOr` accepts a `String?` or an `Integer?`, such as the result of `ArrayLen`. Use `geobasic --version` to see which version is installed.

The [sample program](examples/everyday-language.bas) uses each of them. See the specification for [arguments and exit codes](docs/language-specification.md#program-arguments-and-exit-code), [numbers](docs/language-specification.md#mathematics), [local time](docs/language-specification.md#local-time) and [optional values](docs/language-specification.md#optional-values).

## Running other programs

From 0.48, `RunProgram` runs another program, waits for it, and returns its output and exit code:

```basic
Dim result = RunProgram("git", Split("status --short", " "), Seconds(10))
If result.ExitCode = 0 Then
    Print result.Output
Else
    Print $"git ended with {result.ExitCode}: {result.ErrorOutput}"
End If
```

- Each element of the array reaches the program as one argument. No shell reads it, so spaces and characters such as `|` are safe.
- A program that takes longer than the time limit is stopped, and your program gets an error that it can catch. The limit is 60 seconds if you leave it out.
- A name on its own is looked for in `PATH` only. Use a path such as `./tool` for a program in the current folder.
- Only your program can use `RunProgram`. A module that it imports cannot.

Use `Async(RunProgram(program, arguments) As ProgramResult, Finished)` to keep handling window events while the child runs, or `Wait` to handle its result before continuing.

From 0.49, the entry program can use `SetEnvironment("REPORT_MODE", "preview")` before launching a child. `Environment` and subsequent `RunProgram` children see the value for this execution. Pass `Nothing` to remove the variable from that environment.

A batch worker can take the path of a JSON request file as one argument, return one JSON response on standard output and log to standard error. Check `ExitCode` before calling `ParseJson(result.Output)`. The child receives end-of-file on standard input, and its output becomes available as one result after it exits.

See the [language specification](docs/language-specification.md#running-another-program) for timeouts, output limits and environment handling.

## For Each loops

Use For Each to iterate an array, List or Dictionary. The loop variable is declared for the duration of the loop, with its type inferred from the collection unless an explicit As clause supplies a compatible type.

```basic
For Each station In stations
    Print station
Next station

For Each entry In platforms
    Print entry.Key & ": " & ToStr(entry.Value)
Next entry
```

Dictionary iteration exposes immutable `KeyValuePair(Of K,V)` entries in insertion order. The sequence is captured when the loop begins, so mutating the collection during iteration does not change the sequence of the current loop.

## Asynchronous routines

`Async(Sender(arguments) As Type, Handler)` schedules a Function, Sub or instance method on a background worker. The program continues while the sender runs. When it completes, the handler receives the result using the declared type. Parentheses may be omitted for a parameterless sender.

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

A Sub supplies Nothing to a compatible nullable or reference result type. A Function can also return Nothing when its declared result type permits it. The handler may be a standalone routine or a bound instance method taking one compatible parameter. Sender arguments and method receivers are evaluated when the call is scheduled. Completion handlers run serially on the scheduling execution thread. Pending completions are processed before the program exits or the interactive prompt returns. Sender errors propagate as language exceptions.

`Wait(Sender(arguments) As Type, Handler[, timeout])` uses the same sender and handler rules. It pauses the scheduling execution until the sender has completed and its handler returns. The default timeout is 60 seconds. Supply a Duration such as `Seconds(10)` or a positive number of seconds to override it.

```basic
Try
    Wait(Sender(21) As Integer?, Handler, Seconds(10))
    Print "Completed"
Catch error
    Print error.Message
End Try
```

A timed-out sender is cancelled and its handler is suppressed. The deadline also covers handler execution at cooperative cancellation boundaries. Sender and handler failures propagate through ordinary exception handling.

### Watching files and folders

From 0.47, `Watch(path, Handler[, timeout][, includeSubdirectories])` or `path.Watch(Handler[, timeout][, includeSubdirectories])` calls a handler each time a file changes, or each time something directly inside a folder is created, changed or deleted. It uses the same queue as Async, so the program continues while it watches.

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
Print "Main program continues"
```

The timeout is the total time to watch, as a number of seconds or a Duration. The watch then ends without an error. If you leave the timeout out, the program keeps running and watching until it calls `StopWatching(path)` or you stop it. The handler is also told about changes the program makes itself. From 0.48, add `True` as the last argument to watch the subfolders too, as in `inbox.Watch(Arrived, True)`. See the [file watch example](examples/file-watch.bas).

## HTTP requests

The text-returning HTTP functions support GET, POST, PUT and DELETE over HTTP or HTTPS. Each accepts an optional `Dictionary(Of String,String)` containing request headers. POST and PUT send UTF-8 text, with `text/plain` as the default content type.

| Routine | Arguments |
|---|---|
| `HttpGet` | `url [, headers]` |
| `HttpDelete` | `url [, headers]` |
| `HttpPost` | `url, body [, contentType] [, headers]` |
| `HttpPut` | `url, body [, contentType] [, headers]` |

The convenience functions return the successful response body as a String and raise a language exception for unsuccessful HTTP responses. `HttpRequest(method, url, ...)` returns an immutable `HttpResponse` containing the status code, reason phrase, body and headers, including for unsuccessful status codes.

```basic
Sub ShowResponse(response As HttpResponse)
    Print response.StatusCode
    Print response.Body
    For Each value In response.HeaderValues("Content-Type")
        Print value
    Next value
End Sub

Dim headers = New Dictionary(Of String,String)()
headers.Add("Accept", "application/json")
Async(HttpRequest("GET", "http://localhost:8080/status", headers) As HttpResponse, ShowResponse)
```

From 0.47, `response.Url` is the address that was requested, and `response.QueryValues()` returns the decoded names and values in its query string. Use `URLEncode` on each name or value before you add it to an address:

```basic
Dim place = "Bath & Wells"
Dim response = HttpRequest("GET", "https://example.com/search?near=Bristol&near=Bath&place=" & place.URLEncode())
Print response.Url
Print response.QueryValues()["place"][0]
Print response.QueryValues()["near"].Join(", ")
```

`URLDecode` reverses the encoding. See [url-query.bas](examples/url-query.bas) for a complete program.

Use the URL of your own service. Supply an `Authorization` header with `HttpBasicAuth(username, password)` or `HttpBearerAuth(token)` for Basic or Bearer authentication. Use the dictionary to supply other authentication schemes or API-key headers. `HttpPost` and `HttpPut` can send JSON by supplying `"application/json"` as the content type.

The `examples/http.bas` program prompts for a URL. The `examples/http-local-status.bas` and `examples/http-local-status-inferred.bas` programs demonstrate explicit and inferred header dictionary types against a service at `http://localhost:8080/status`.

## API clients

The native `API` class stores connection configuration and provides authenticated HTTP requests, OpenAPI discovery and MCP connections. It can be inherited by ordinary GeoBasic classes, allowing a service to expose its own named methods.

```basic
Class StationService Inherits API
    Public Function GetStation(code As String) As HttpResponse
        Return Me.Get("stations/" & code)
    End Function

    Protected Overrides Function Call(method As String, requestPath As String, body As String?, contentType As String?) As HttpResponse
        Me.SetHeader("Accept", "application/json")
        Return MyBase.Call(method, requestPath, body, contentType)
    End Function
End Class

Dim rail = New StationService()
rail.Endpoint = "https://example.invalid/api/"
rail.AuthType = "Bearer"
rail.AuthToken = ReadLine()
Dim station = rail.GetStation("BRI")
Print station.StatusCode
Print station.Body
```

`New API()` or `New API(endpoint)` also creates a direct client. `Get`, `Delete`, `Post`, `Put`, `Patch` and `Request` return an `HttpResponse`. `Discover()` retrieves an OpenAPI or Swagger definition, and `ConnectMCP(path)` creates an MCP client using the same endpoint and authentication configuration. See the [API example](examples/api.bas) and the [API specification](docs/language-specification.md#api-clients).

Credentials can be supplied through Bearer, Basic or API-key authentication, or through custom headers. `AuthToken` is write-only. Requests stay within the configured origin. Calls are synchronous and can be scheduled with `Async` or `Wait`. API requests, discovery, MCP connections and configuration changes are excluded inside `Transaction`.

## Typed JSON

`JsonDeserialize(Of T)(source)` converts JSON text or a `JsonValue` into the specified GeoBasic type. `JsonSerialize(value)` produces JSON text from a typed value, including nested objects, records, arrays, lists and string-keyed dictionaries.

```basic
Class Station
    Public Property Name As String
    Public Property Platforms As Integer?
End Class

Class SearchResult
    Public Property Stations As List(Of Station)
End Class

Sub Complete(response As HttpResponse)
    Dim result = JsonDeserialize(Of SearchResult)(response.Body)
    For Each station In result.Stations
        Print station.Name
    Next station
    Print JsonSerialize(result)
End Sub

Async(HttpRequest("GET", "http://localhost:8080/stations") As HttpResponse, Complete)
```

Class mapping uses public readable members for serialisation and public writable members for deserialisation. JSON names match GeoBasic members case-insensitively. Unknown fields in an incoming object are ignored, and missing fields retain the constructed object's defaults. A concrete class needs an accessible parameterless constructor or its implicit constructor.

## MCP servers

In GeoBasic 0.52, [`geobasic serve`](docs/http-server.md) runs an HTTP and MCP application from source or compiled bytecode. The [sample](examples/http-api.bas) registers one closure for both a protected HTTP route and the `greet` tool. Set `GEOBASIC_HTTP_GREETING` before starting the server to change the default greeting from `Hello`.

```sh
geobasic serve examples/http-api.bas --port 8080
```

The command listens on `127.0.0.1`. Try `GET /health` first. Up to four [persistent workers](docs/http-server.md#workers-and-request-isolation) run handlers with fresh GeoBasic state. Restart the host to pick up code changes. Both commands ship with [HttpApi](src/GeoBasic.Cli/modules/HttpApi.bas) in the `modules` directory. An application only needs `Import HttpApi`.

The host [limits requests](docs/http-server.md#rate-limits) per caller and across the server. It [checks each MCP call](docs/http-server.md#tool-input-schemas) against the tool's advertised input schema before running the function. The [server guide](docs/http-server.md#authentication) explains how to enable authenticated routes, OAuth discovery and Streamable HTTP.

Run `geobasic serve examples/departure-board.bas --port 8080` and open [the departure board](http://127.0.0.1:8080/board). Select **Bath via Bristol at 10:20** and press **Show departure**. The [GeoBasic handler](examples/departure-board.bas) reads the timetable and applies the platform change. The board shows platform 4 and you can bookmark the result. The [XML file example](examples/xml-board.bas) writes the same amendment to disk.

`MCPServer` connects to a remote HTTP or HTTPS Model Context Protocol server. It exposes server-advertised tools, prompts and resources through typed metadata and supports direct named tool invocations.

```basic
Dim railinfo = New MCPServer("https://example.invalid/mcp")

Try
    For Each tool In railinfo.Tools
        Print tool.Name
        Print tool.Description
    Next tool

    ' Invoke a named tool advertised by this server.
    Print railinfo.getStationData("BRI")
Finally
    railinfo.Close()
End Try
```

Use the endpoint of the service you intend to call. Positional tool arguments are mapped using its advertised JSON input schema. To pass arguments by name, use a JsonValue object and `server.Call(name, arguments)`. Call returns the full tool result as a JsonValue. CallText and dynamic named methods return text or structured result JSON text as a String. Use `server.Prompts` (also available as `server.Skills`) and `server.Resources` to discover reusable instructions and resources. The MCP protocol calls its standard reusable instruction facility prompts.

Methods execute synchronously and can be scheduled with either Async or Wait. For a waiting tool call, use `Wait(server.CallText(name, arguments) As String, Completed, Seconds(30))`. An optional request-header dictionary supports HTTP authentication.

### Binary tool and resource results

Use `Call` when a tool returns text, structured data and binary media together. Inspect and extract media from that result without invoking the tool again.

```basic
Dim result = railinfo.Call("getMap", ParseJson("{""station"":""BRI""}"))
If MCPBinaryCount(result) > 0 Then
    Dim image = MCPBinary(result, 0)
    Print image.MimeType
    Print image.Length
    Dim drawing = image.ToCanvas()
    window.Find("map").Canvas = drawing
    window.Refresh()
End If
```

`CallBinary(name [, arguments] [, index])` and `ReadResourceBinary(uri [, index])` return a typed `BinaryData` object directly. Save the original bytes using `image.Save(path)`, or decode supported raster formats with `ToCanvas()`. For tools accepting binary inputs, use `ReadBinary(path, mimeType)` and send its Base64 and MimeType properties as JSON arguments according to the tool's advertised schema. General-purpose binary values are immutable and support up to 256 MiB. MCP binary extraction and canvas image ingestion are limited to 64 MiB.

For a tool with `data` and `mimeType` string arguments, the request would look like this.

```basic
Dim image = ReadBinary("map.png", "image/png")
Dim arguments = ParseJson("{}")
arguments = JsonSet(arguments, "data", JsonFromString(image.Base64))
arguments = JsonSet(arguments, "mimeType", JsonFromString(image.MimeType))
Print railinfo.CallText("uploadMap", arguments)
```

## Inference

`Import Inference` makes text generation and chat available through the same interface for OpenAI, OpenAI Responses, Anthropic, Gemini and compatible services such as Ollama. The caller supplies the model name and credential. Use an `At` routine to select a particular HTTP API base endpoint.

```basic
Import Inference

Dim model = ReadLine()
Dim token = ReadLine()
Dim answer = Inference.Query("OpenAIResponses", model, token, "Explain the significance of railway gradients.")
Print answer
```

`Inference.Chat` takes a JSON array of messages with `role` and `content` strings. It returns a JsonValue containing the generated text, model, finish reason, token usage, executed tool calls and the final provider response. Use `Inference.ChatAt` to specify an alternative base endpoint. As with HTTP, `Async` and `Wait` can schedule inference calls, and a Transaction cannot perform them.

`Inference.ChatWithTools` and `Inference.ChatWithToolsAt` additionally accept an MCPServer and a `String[]` of explicitly allowed tool names. GeoBasic discovers their input schemas, passes the permitted declarations to the model, executes its tool requests and submits the results for the next response. The returned JSON includes the calls that were executed. Existing MCP facilities remain available, including authenticated connections created through `API.ConnectMCP`.

The [inference example](examples/inference-example.bas) reads a provider, base endpoint, model, credential and prompt from standard input. It accepts any model supporting the selected provider's text and tool protocol.

### Streaming and conversation context

`Inference.Stream` and `Inference.StreamAt` open a live text response from either a prompt or a JSON array of chat messages. `InferenceConversation` retains successful turns and can start a stream with its existing history.

```basic
Import Inference

Dim conversation = Inference.Conversation("OpenAIResponses", ReadLine(), ReadLine(), "Be concise.")
Dim stream = conversation.Stream("Explain railway gradients.")
Try
    Dim delta As String? = stream.Read()
    While delta <> Nothing
        Print delta
        delta = stream.Read()
    End While
    Print stream.Result.JsonGet("finishReason").JsonString()
Finally
    stream.Close()
End Try

WriteJson("conversation.json", conversation.History)
```

`Read()` yields the next visible text delta as the HTTP response arrives and returns Nothing upon successful completion. It can be scheduled with `Async` or `Wait`. The final normalised response is available through `Result`. Closing or failing an unfinished stream leaves conversation history unchanged.

Use `conversation.Ask`, `AskJson` or `AskWithTools` for subsequent turns. `History` returns an immutable portable snapshot of the conversation, including the tool audit of successful MCP turns. Save it using `WriteJson` and reload with `Inference.RestoreConversation(provider, model, token, ReadJson(path))` or `RestoreConversationAt`. The caller supplies the connection details and credentials when restoring. `Reset()` clears completed turns and retains any original system instructions.

### Structured output and model discovery

`Inference.QueryJson` and `Inference.ChatJson`, their `At` variants and `conversation.AskJson` accept a JSON Schema and return the validated JSON value itself. The engine sends provider-native structured-output settings and checks the result against the requested schema. Invalid or incomplete responses raise a catchable exception.

`Inference.Models(provider, token)` and `Inference.ModelsAt(provider, endpoint, token)` discover available models using the provider's model API, follow continuation cursors where applicable, and return a JSON array of normalised descriptors with the original metadata. The [conversation example](examples/inference-conversation.bas) demonstrates streaming, saving and restoring history, schema-validated replies and model discovery.

### Hardware-aware local inference

GeoBasic can run a model on the local device through Microsoft Foundry Local. On Windows, the WinML edition of the SDK discovers registered execution providers and available model variants. The Foundry runtime executes the selected model on a compatible NPU, GPU or CPU. The model catalogue and hardware drivers determine which variants are available on a particular device. [Foundry Local SDK reference](https://learn.microsoft.com/en-us/azure/foundry-local/reference/reference-sdk-current).

Install the optional Python SDK into a dedicated environment and point `GEOBASIC_INFERENCE_PYTHON` at its interpreter. On Windows 11 24H2 or later, use `python -m pip install foundry-local-sdk-winml==1.2.4`. On supported Linux and macOS environments use `python3 -m pip install foundry-local-sdk==1.2.4`. Use a native Python interpreter for your platform. The SDK API is evolving, so these commands pin the supported version. The runtime uses `GEOBASIC_INFERENCE_CACHE` if set to select its local model cache.

```basic
Import Inference

Print JsonText(Inference.LocalHardware())
Print JsonText(Inference.LocalModels())

Dim model = ReadLine()
Dim device = ReadLine()
Print JsonText(Inference.LocalDownload(model, device))
Dim messages = ParseJson("[{""role"":""user"",""content"":""Why do railway gradients matter?""}]")
Dim answer = Inference.LocalChat(model, messages, device, 100)
Print answer.JsonGet("text").JsonString()
Print JsonText(answer.JsonGet("local"))
```

`Auto` selects a compatible local variant, and explicit `CPU`, `GPU` and `NPU` requests require a matching variant. `LocalDownload` explicitly acquires the model. Once cached, it can be used without a cloud inference service. `LocalPrepare()` explicitly downloads and registers available Windows ML execution providers, or accepts a specific provider name from `LocalHardware()`. Hardware preparation and model downloads can require internet access. Local inference retains its Foundry SDK session between successful operations. Each completed inference unloads the model, and a cancelled or failed session may require preparing its providers again. The chat result exposes the selected device and execution provider. A program can use `LocalQuery` for a text-only result or `LocalStream` to read incremental text using `InferenceStream`.

## User interfaces

GeoBasic describes windows, containers and controls using toolkit-independent native types. Select a backend through the second argument to `New UIWindow(title, backend)`. The same XML descriptions, data bindings, controls and event handlers work with all four graphical adapters.

| Backend | Toolkit | Runtime requirements |
| --- | --- | --- |
| `Windows` | Win32 | Windows |
| `Tk` | Tk | Python with tkinter |
| `GTK` or `GNOME` | GTK 4 | Python with [PyGObject and GTK 4](https://pygobject.gnome.org/getting_started.html) |
| `Qt` or `KDE` | Qt 6 Widgets | Python with [PySide6](https://doc.qt.io/qtforpython-6/gettingstarted.html) |
| `Terminal` | Character-cell controls | Interactive terminal |

Backend names are case-insensitive. `Native` chooses Windows on Windows and Tk on other supported hosts. The `Headless` adapter supports testing without displaying a window.

Controls use the selected toolkit's native themes, system fonts, palettes and widgets. Presentation follows the host desktop and user theme, while the GeoBasic XML and data-binding API remain consistent across toolkits.

On Windows, the adapter activates Common Controls v6 and uses the system UI font and DPI metrics. GTK and Qt inherit the desktop's native widget themes, and Tk derives fonts and colours from its active ttk theme.

```basic
Class FormModel
    Public Property Station As String
End Class

Dim model = New FormModel()
model.Station = "Bath Spa"
Dim window = New UIWindow("Station", "Native")
window.LoadXml("<StackPanel><Label Text=""Station""/><TextBox Name=""station""/></StackPanel>")

Dim submit = New UIElement("Button", "submit")
submit.Text = "Save"
window.Root.Add(submit)
window.Find("station").Bind(model, "Station", "Text", True)

Try
    window.Show()
    While window.IsOpen
        Dim event = window.NextEvent()
        If event <> Nothing Then
            If event.Kind = "Click" And event.Name = "submit" Then
                Print model.Station
            End If
        End If
    End While
Finally
    window.Close()
End Try
```

`LoadFile(path)` loads the same XML vocabulary from disk. `Bind` connects a public class member to a control property. TextBox.Text and CheckBox.Checked support two-way binding. `Refresh` updates one-way bindings from the data model, while `NextEvent` receives control events and processes queued Async completions.

The abstraction includes panels, labels, text boxes, buttons, check boxes, menus and collection controls. Each graphical adapter creates native toolkit controls. Run the [station form example](examples/ui.bas) or the [collection-bound station browser](examples/ui-controls.bas) with any of the four backends by changing the backend argument.

Grid layouts position children using Row and Column, with RowSpan and ColumnSpan for larger controls. MenuBar contains menus and their commands, and `window.ShowDialog("Confirm", "Exit", "Close the form?")` returns Yes, No or Cancel. Message, OpenFile and SaveFile dialogs are also available.

### Responsive windows

From 0.46, add `Responsive="True"` to a window, Panel, StackPanel or Grid to resize its contents with the window. Text boxes, lists, tables and canvases take the spare space, while buttons and labels beside them keep their size.

```xml
<Window Title="Stations" Width="720" Height="440" Responsive="True">
  <StackPanel>
    <StackPanel Orientation="Horizontal">
      <Label Text="Find a station" />
      <TextBox Name="query" />
      <Button Name="find" Text="Find" />
    </StackPanel>
    <DataGrid Name="stations" Columns="Station|Code|Route" />
  </StackPanel>
</Window>
```

Containers inside a responsive window follow its setting. Use `Responsive="False"` on a container, such as a row of buttons, to keep its ordinary layout. The specification lists [which controls grow](docs/language-specification.md#responsive-containers).

With GeoBasic 0.49, add `Wrap="True"` to a horizontal Panel or StackPanel to move controls to the next row when their starting widths exceed the available space. Add `TrackResize="True"` to the Window to receive `Resize` through `NextEvent()`. Read `event.ClientWidth` and `event.ClientHeight` for the allocated dimensions. [Wrapping rows and Resize events](docs/language-specification.md#wrapping-rows-and-resize-events)

Run the [station finder](examples/ui-responsive.bas) from the repository root and resize its window.

```powershell
dotnet run --project src/GeoBasic.Cli -- run examples/ui-responsive.bas
```

### Canvas Designer

Run the [Canvas Designer](examples/ui-canvas-designer.bas) with the 0.52 runtime and its packaged [Xml module](docs/xml.md).

```powershell
geobasic run examples/ui-canvas-designer.bas
```

Use Tab and the arrow keys to navigate the native controls. Select a container in the layout outline and choose a control in the palette, then use **Add child**. **Add beside** inserts a sibling after the selected control. **Move up**, **Move down** and **Move to parent** change the hierarchy. Choose a property in the inspector and use **Apply property** or **Use default**. **Undo** and **Redo** restore edits. With the canvas focused, Up and Down also move the outline selection.

Drag a visible canvas row near a sibling's top or bottom edge to reorder it. Drop in the centre of an eligible container to move the control inside. A line marks a proposed sibling position, and an outline marks a container or rejected target. The status text explains the proposed move or why it is blocked. Cancel with Escape or release outside the canvas.

**Sample layout** opens a form with a wrapping toolbar, a menu, collection controls and a canvas. **Preview layout** opens a second toolkit window with sample data. Resize either window to see the actual client dimensions. Preview uses the current layout and does not run a separate BASIC program.

**Open XML** accepts supported UIWindow layouts with a Window root, including the earlier designer's fixed grid. When you edit a layout, the designer writes normalised XML and retains explicit UI property settings. Saving a design without changes preserves its original XML. **Export BASIC** can create a companion skeleton or insert missing event stubs at the existing designer marker. It leaves unrelated BASIC files and existing handlers intact.

Pass `--self-test` to check editing, preview bindings and export without opening a graphical window. Pass `--windows-test` to exercise resizing in the Win32 editor and preview.

### Terminal windows

Select `New UIWindow("Station enquiry", "Terminal")` to draw a window in the current terminal. Use the same XML layout and `NextEvent()` loop as a graphical application. The Terminal backend requires interactive input and output.

Run the station enquiry example from the repository root with the source-built CLI. [Example source](examples/ui-terminal.bas)

```powershell
dotnet run --project src/GeoBasic.Cli -- run examples/ui-terminal.bas
```

Use Tab or Shift+Tab to move focus. Type in the station field, with Ctrl+U to clear it. Use the arrow keys to choose a direction and press Space to toggle the express checkbox. Press Enter on **Show selection** to display the current choices, or Esc to close the window. Page Up and Page Down scroll a form that extends beyond the terminal.

### Canvas and image drawing

`New UICanvas(width, height)` creates an independent drawing surface for graphs, pictures and map layers. Attach it to a Canvas control and refresh the window after a sequence of drawing operations. A canvas can also be bound to a public member of a data-model object.

```basic
Dim drawing = New UICanvas(640, 360)
drawing.Clear("#FFFFFF")
drawing.DrawRectangle(20, 20, 600, 320, "#F2F5F4", True)
drawing.DrawLine(40, 300, 590, 60, "#267163", 3)
drawing.DrawText("Route diagram", 40, 50, 20, "#243B45")
window.Find("drawing").Canvas = drawing
window.Refresh()
drawing.Save("route.png")
```

The surface supports lines, rectangles, ellipses, polygons, polylines, text and composition of other canvases. Translate, Scale, Rotate, PushTransform, PopTransform and ResetTransform control the coordinates of subsequent drawing. Load imports raster images, Resize scales or crops/extends the surface, Clone makes an independent copy, and Save exports PNG, JPEG or WebP. Canvas clicks provide logical image coordinates and the displayed raster revision, independent of the native widget's size. All four toolkits use the same image data and coordinate model.

Set `window.Find("drawing").TrackInput = True` to receive `PointerMove`, `RightClick`, `MiddleClick`, `DoubleClick` and focused `KeyDown` events on a raster canvas. Read pointer coordinates from `event.X` and `event.Y`, the mouse button from `event.Button` and the key name from `event.Key`. `event.Shift`, `event.Control` and `event.Alt` report modifiers. In a terminal, use the arrow keys on the focused canvas to move its cursor and Enter to click. [Canvas input example](examples/ui-canvas-input.bas)

Version 0.45 adds `DragStart`, `DragMove`, `Drop`, `DragCancel` and `Scroll` on graphical canvases with input tracking enabled. The designer reorders outline rows and moves controls into eligible containers by drag and drop. The map viewer uses fractional scroll deltas to zoom around the pointer. [Canvas designer](examples/ui-canvas-designer.bas) · [Map viewer](examples/map-viewer.bas)

When the pointer rests on a tracked raster, the window receives a `Hover` event. Use its logical coordinates to identify the item under the pointer and call `window.ShowTooltip(event, text)` to display a tooltip.

```powershell
dotnet run --project src/GeoBasic.Cli -- run examples/ui-canvas-input.bas
```

### Live web canvases

Use `LoadWebPage` to display an absolute URL with an embedded interactive browser, or `LoadHtml` for a document generated by the program. Attach the canvas to a UI element as usual and refresh the window.

```basic
Dim canvas = New UICanvas(800, 480)
canvas.LoadWebPage("https://example.com/")
window.Find("drawing").Canvas = canvas
window.Refresh()
```

`CloseWebPage()` restores the underlying raster. `IsWebPage` indicates the current mode and `WebUrl` exposes the requested URL. Inline HTML supports up to 500 KB of UTF-8 text. For example, load `view.LeafletHtml()` to display the Map module's interactive Leaflet export in the program's canvas. Larger HTML files can be opened using an absolute file URL.

| Backend | Embedded browser requirement |
| --- | --- |
| Windows | Microsoft Edge WebView2 Runtime |
| GTK / GNOME | WebKitGTK 6.0 with Python GI bindings |
| Qt / KDE | PySide6 QtWebEngineWidgets |
| Tk | Optional `tkwry` 0.1.9 native web client (WebView2 on Windows, WKWebView on macOS, WebKitGTK 4.1 on Linux with X11/XWayland) |

The [web canvas example](examples/web-canvas.bas) uses inline HTML and demonstrates switching to a URL and back to raster mode. For Tk on Windows or macOS, install the optional alpha-stage client into the Python environment used by GeoBasic with `python -m pip install tkwry==0.1.9`. Linux requires the package's GTK 3 and WebKitGTK 4.1 build dependencies. A missing web engine produces a diagnostic when the web presentation is requested. Ordinary raster controls continue to use all four native toolkits without the optional browser packages.

### Passwords, secrets and verification codes

```basic
Dim password = window.ShowSecret("Password", "Enter your password")
Dim code = window.ShowSecret("Verification", "Enter code", "#####/abc", True, False)
```

`ShowSecret(title, message [, mask [, individualCells [, conceal]]])` returns a String? value. Nothing identifies cancellation, while an accepted empty unrestricted password is an empty string. Masks validate the complete input in the modal dialog, allowing the caller to continue with an accepted value. The `#####/abc` mask accepts `12345/abc` and rejects `abc/##/##`.

| Mask token | Meaning |
| --- | --- |
| `#` | ASCII digit |
| `@` | ASCII letter |
| `?` | ASCII letter or digit |
| `*` | One non-control BMP character |
| `\` | Escape the following literal |
| Other characters | Literal text |

Individual cells display one input per editable mask position, with literals displayed between them. Conceal defaults to True, and False is appropriate for visible verification codes. `ShowDialog("Password", ...)`, `ShowDialog("Secret", ...)` and `ShowDialog("MFA", ...)` also work. The MFA shortcut defaults to six visible digit cells. Secret values are returned directly to the requesting routine. The UI event queue and adapter diagnostics exclude their contents.

Run the [canvas and secret-dialog example](examples/ui-canvas.bas) with the [shared XML layout](examples/ui-canvas.xml) to try drawing, opening and saving images and both styles of secret input.

ListBox and ComboBox can bind a String array or typed List of Strings directly. Use BindItems to display a member of each object in a collection. DataGrid displays read-only cells from a CsvTable or a typed object collection projected through BindRows. All three controls support two-way binding to an Integer selection index and emit Change events when the user selects an item.

```basic
window.Find("stations").BindItems(model, "Stations", "Name")
window.Find("details").BindRows(model, "Stations")
window.Find("stations").Bind(model, "Selection", "SelectedIndex", True)
window.Find("details").Bind(model, "Selection", "SelectedIndex", True)
```

The example's [XML description](examples/ui-controls.xml) gives the DataGrid its column member names and lays out the controls and menus.

`BindQuery` connects a DataGrid, ListBox or ComboBox directly to an open database and a DBQuery. A DataGrid takes its headings and rows from an explicit query projection. ListBox and ComboBox require a single projected column.

```basic
Dim stationRows = New DBQuery("stations").ProjectAs("code", "Code").ProjectAs("name", "Station").OrderBy("name")
window.Find("details").BindQuery(db, stationRows)
```

The binding refreshes on Show, Refresh and while NextEvent processes UI events. By default it polls once a second during an event wait. Pass a number of seconds or a Duration as the third argument to choose a polling interval, or zero to use event-driven and explicit refreshes only. Committed changes made through GeoBasic or another database connection become visible at the next successful refresh. The binding displays query results read-only, while application event handlers can use ordinary database operations to amend the stored data. Call `window.Refresh()` after a transaction commits to update the display immediately.

### Editable database grids

`BindEditableQuery` connects a DataGrid to a single database table with an explicit primary key and a `DBTable` schema. The query must project every key column. Supply the output names of the columns the user can edit, which may be aliases. Key and identity columns remain read-only.

```basic
Dim schema = New DBTable("stations").Column("id", "Integer").Column("name", "String", False, 80).PrimaryKey("id")
Dim query = New DBQuery("stations").ProjectAs("id", "Id").ProjectAs("name", "Station")
Dim grid = window.Find("details")
grid.BindEditableQuery(db, query, schema, Split("Station", ","))
```

Double-click an editable cell or press F2 or Enter on a selected row to open the cell editor. The editor allows any eligible column in that row to be selected. Accepting a value produces a `CellEdit` event containing the proposed text, the previous typed database value and the row and column indices. The program can reject the edit, apply its own validation or pass an explicit `DBValue` override to `CommitEdit`.

```basic
Dim edit = window.NextEvent()
If edit <> Nothing Then
    If edit.Kind = "CellEdit" Then
        Transaction
            If Trim(edit.Text) = "" Then
                Throw "A station name is required."
            End If
            grid.CommitEdit(edit)
        End Transaction
        window.Refresh()
    End If
End If
```

CommitEdit checks the declared column type, length and nullability. The driver verifies the primary key and checks the stored cell value under a database lock before updating it. A concurrent change to the cell raises an exception and preserves the newer data. Each edit is atomic, including when it participates in a larger GeoBasic Transaction. The DataGrid continues to display committed data until its next refresh.

Run the [editable station grid example](examples/database-editable-grid.bas) using a dedicated sample database. The Headless form demonstrates an unsuccessful two-cell transaction followed by a successful transaction in source or bytecode. Supply the same driver, connection string and backend used by the database dashboard example.

```powershell
@('SQLite', 'Data Source=:memory:', 'Headless') | dotnet run --project src/GeoBasic.Cli -- run examples/database-editable-grid.bas
```

Choose Windows, Tk, GTK or Qt for the interactive editor. The example creates and retains its `editable_stations` table.

### Database forms and master-detail relationships

Bind a detail collection to the selection in another database-bound collection. `BindDetail` takes the master control, projected master column names and physical detail query columns. Composite relationships use corresponding column names in arrays. The controls must share a UI tree and database connection.

```basic
master.BindQuery(db, routes)
detail.BindEditableQuery(db, stations, stationsSchema, Split("Station,Platforms", ","))
detail.BindDetail(master, Split("Id", ","), Split("route_id", ","))

Dim fields = New Dictionary(Of String,String)()
fields.Add("station_id", "Id")
fields.Add("station_name", "Station")
fields.Add("platforms", "Platforms")
editor.BindForm(detail, fields)
```

The detail query follows the selected master. A related insertion automatically receives the captured master key as its foreign key. Relationship fields are protected from editing. A form binds named TextBox, CheckBox and Label controls to projected fields in an editable DataGrid. Clean forms follow selection and refresh automatically. A dirty draft retains its original record if the selection changes, and concurrent database changes are checked when the form commits.

Use `FormMode` (Empty, Edit or Insert) and `FormDirty` to interrogate the form's state. `CommitForm()` validates and writes the draft atomically. It can participate in a larger Transaction. After a successful transaction, call `window.Refresh()` and `editor.ReloadForm()` to accept the committed state. `ReloadForm()` also discards an unwanted draft and loads the currently selected record.

On an editable DataGrid, Insert opens a RowInsert proposal and Delete proposes deletion of the selected row. Applications can also use `ProposeInsert()` and `ProposeDelete(rowIndex)` from a button handler. `BeginInsert` places a form into insert mode for the captured proposal. A program can supply a dictionary of `DBValue` fields directly to `InsertRecord` or use `DeleteRecord` with the deletion proposal. Confirm destructive actions in the event handler and commit them only when accepted.

```basic
Dim insertion = detail.ProposeInsert()
editor.BeginInsert(insertion)
' The user completes the form and the Save handler commits it.
Transaction
    editor.CommitForm()
End Transaction
window.Refresh()
editor.ReloadForm()
```

The [master-detail station editor](examples/database-master-detail.bas) demonstrates related routes and stations, transactional updates, form insertion and deletion. The Headless form demonstrates rollback of a draft followed by a successful save, a related insert, a delete and a master selection change. Use a dedicated sample database; the two example tables are retained.

```powershell
@('SQLite', 'Data Source=:memory:', 'Headless') | dotnet run --project src/GeoBasic.Cli -- run examples/database-master-detail.bas
```

The Python adapters use `python` on Windows and `python3` on other platforms by default. Set `GEOBASIC_PYTHON` to select another executable. `GEOBASIC_GTK_PYTHON` and `GEOBASIC_QT_PYTHON` override that setting for their respective toolkits, allowing each to use a separate Python environment.

Embedding hosts can integrate further toolkits through the public C# `IUiBackend` adapter interface and `UiBackends.Register` factory registry.

With the toolkit dependencies available, run the shared form conformance test against a built CLI. The test opens and closes the same form in source and bytecode modes. Use repeated `--backend` arguments to select individual toolkits.

```powershell
python tests/ui_toolkit_conformance.py --runtime src/GeoBasic.Cli/bin/Release/net10.0/geobasic.dll
```

The Tk, GTK and Qt adapters also have native widget tests in `tests/tk_ui_bridge_test.py`, `tests/gtk_ui_bridge.py` and `tests/qt_ui_bridge_test.py`. Run each with its toolkit's Python executable. The Qt tests use an offscreen display, while Tk and GTK require a graphical or virtual display. To run the shared Qt conformance test without opening a desktop window, set `QT_QPA_PLATFORM=offscreen`.

Run `tests/ui_cell_editor_conformance.py --backend GTK` or `--backend Qt` with the corresponding Python environment to exercise the native cell editors, including cancellation and changes to the underlying model while the editor is open.

On Windows, the executable language test suite accepts `--native-win32` to exercise native menus and controls, selection events, modal dialog results and cancellation.

## Maps

`Import Map` enables a geographic map model that runs on any of the four UI toolkits. Create a new canvas or attach an existing UICanvas, then add named GeoJSON layers.

```basic
Import Map

Dim view = Map.Create(800, 420)
Dim stations = view.LoadGeoJson("Stations", "examples/map-stations.geojson")
stations.SetStyle("#FFFFFF", "#24547D", 3, 7)
view.FitLayers()
view.Render()
view.Canvas.Save("stations.png")
view.SaveLeaflet("stations.html")
```

- Load points, lines, polygons and multi-geometries, style individual features and control visibility, opacity and layer order.
- Project between WGS84, Web Mercator, British National Grid and WGS84 UTM coordinate systems.
- Fit bounds, pan, zoom and select features using logical canvas coordinates.
- Enable OpenStreetMap with `view.SetBasemap("OSM")` or use an attributed XYZ tile provider. Vector-only rendering works offline.
- Export interactive Leaflet HTML with embedded JavaScript and CSS. Serve the file over HTTP(S) to enable public OSM basemaps. An embedded, two-way browser view is a subsequent development step.

Run `examples/map-viewer.bas` from the repository root and enter Windows, Tk, GTK or Qt when prompted. This example uses a schematic route and station points, and includes layer visibility, zoom, pan, selection and browser export.

## Keep secrets out of programs

Import the bundled `Credentials` module to keep passwords, keys and saved sign-ins in Windows Credential Manager, the Linux Secret Service or the macOS Keychain. The following command prompts for the secret with terminal echo disabled.

```powershell
geobasic save-credential "Timetable service"
```

A program can then read it:

```basic
Import Credentials

Dim key = Credentials.Read("Timetable service")    ' Nothing if it isn't saved
```

`Credentials.Save` and `Credentials.Remove` let a program keep a value that changes, such as a sign-in that is renewed on each run. Other programs that you run can read the same secrets. Imported modules cannot use `Credentials`, so your program decides which secrets to pass to them. A Linux server without a desktop session usually has no credential store, and the routines then raise an error. Use [`Environment`](#settings-and-secrets) there.

On macOS, GeoBasic uses the signed-in user's default keychain. Unlock it before saving or reading credentials. macOS may ask for permission when a different executable accesses an existing item. GeoBasic reports a failure if access is denied.

See the [credentials example](examples/credentials.bas) and the [Credentials module specification](docs/language-specification.md#optional-credentials-module).

## Visual Studio Code

The [GeoBasic extension](vscode-extension/README.md) recognises `.bas` files and provides syntax highlighting, completion, contextual help, signature hints, diagnostics and source-level debugging. It reads declarations directly from imported `.blc` files through the bundled runtime, so editor help works even when their original source files are unavailable. Generic and inferred type arguments, generic interfaces, constraints, polymorphic methods, For Each variables, collection members, Async sender/handler references, analytic database queries and UI query bindings participate in completion, signature hints and hover help.

Build and package the extension from the repository root with .NET 10, Node.js and npm installed.

```powershell
Push-Location vscode-extension
npm test
Pop-Location
./scripts/Build-VSIX.ps1 -OutputDirectory artifacts/geobasic-0.53.0/editor
code --install-extension artifacts/geobasic-0.53.0/editor/geobasic-0.53.0.vsix
```

The extension runs its included GeoBasic DLLs with `dotnet`. For 0.52, install the [required runtimes](#run-locally) or select a self-contained command in the extension settings. Open `examples/counter.bas`, place a breakpoint on a statement in `Increment` and press F5 to debug. The Variables and Call Stack panels show the suspended program state. In the Breakpoints section, enable **All Exceptions** to stop when an exception is raised or **Uncaught Exceptions** to stop when no active catch can handle it. Use F10 to step over a statement, F11 to step into a routine or method, and Shift+F11 to step out. The Command Palette also provides **GeoBasic: Run Active File** and **GeoBasic: Check Active File**.

A debug launch can target either `.bas` source or a compiled `.blc` program, including imported source and bytecode modules. Keep the original source files available when debugging compiled code. For programs that call `ReadLine()`, supply lines through the launch configuration's `input` array or `inputFile` path. Its `args` array supplies the words that `Arguments()` returns.

Async and Wait senders appear as individual threads in the debugger. Select a suspended sender in Call Stack to inspect its arguments and local variables, and step through its statements.

After building the CLI, run the independent Debug Adapter Protocol integration tests with Python 3.

```powershell
python tests/debug_adapter_protocol.py --runtime src/GeoBasic.Cli/bin/Release/net10.0/geobasic.dll
```

## Pattern matching

Use `RegexMatch` to find the first regular expression match and read its numbered or named captures. `RegexReplace` rewrites all matches and can reuse their captured text. `GlobMatch` checks a whole string with `*` and `?`. [Runnable example](examples/patterns.bas) · [Pattern matching specification](docs/language-specification.md#pattern-matching)

## Current language

- Typed declarations, optional inference and numeric, Boolean and String expressions.
- Assignment and shorthand assignment, constants, Print, If with ElseIf, Select Case, While, For, Exit, Continue, Sub and Function.
- Classes, constructors, typed fields, methods, properties, read-only properties and custom accessors.
- Single inheritance, protected members, virtual method and property overrides, base constructors and multiple interface contracts.
- Abstract classes and members, multiple interface inheritance, Cast and TryCast.
- Named modules, qualified references and file-relative imports with dependency checking.
- Stack bytecode compilation, virtual machine execution and compiled modules.
- Fixed-length, zero-based typed arrays, Type value records and Enum declarations.
- Program arguments and exit codes.
- Standard library routines for strings, explicit conversions, mathematics, random values, number formats, time zones, input and files, array utilities, native DateTime/Duration values, file and directory management, access rights and structured CSV/JSON.
- Receiver-style calls to standard library and visible standalone routines, including short names for array methods.
- Structured error handling with Try, Catch, Finally, Throw and the immutable Exception type, plus nested Transaction blocks with state rollback and buffered output.
- Generic classes, interfaces, routines and virtual or abstract generic methods, with type argument inference and type constraints.
- Typed List and Dictionary collections, nullable Integer array lengths and For Each iteration.
- Background Sub, Function and instance-method execution with typed Async completion handlers, handlers for file and directory changes, and native HTTP requests with text or binary bodies, headers, authentication and response inspection.
- Typed JSON serialisation and deserialisation of classes, records, arrays, lists and dictionaries with String keys.
- MCP tool, prompt and resource discovery, direct named tool calls, and typed JSON and binary media results.
- Backend-neutral UI windows, menus, dialogs, grid and responsive layouts, object and database query bindings for ListBox, ComboBox and DataGrid, validated transactional DataGrid editing, XML descriptions and events with Win32, Tk, GTK 4 and Qt 6 adapters.
- Portable database connections, parameterised CRUD, typed result mapping, schema and migrations, joins, aggregate and window functions, common table expressions, set operations, SQLite, PostgreSQL, MySQL, SQL Server and automatic native transaction enlistment.
- Case-insensitive names, lexical scopes, static type checking and source-located errors.

The [language specification](docs/language-specification.md) defines the grammar and behaviour and identifies planned extensions.

[The GeoBook 0.52](docs/GeoBook-0.52.pdf) is the twelfth edition of the language handbook. Chapter 5 uses a departure board to show how to edit XML, serve HTML and update one part of a page. The separate [Appendix A](docs/GeoBook-0.52-Appendix-A.pdf) includes the Xml and HttpApi interfaces alongside the standard library and [JsonUtils](docs/json-utils.md).

Previous editions for [0.51](docs/GeoBook-0.51.pdf), [0.50](docs/GeoBook-0.50.pdf), [0.48](docs/GeoBook-0.48.pdf), [0.47](docs/GeoBook-0.47.pdf), [0.46](docs/GeoBook-0.46.pdf), [0.45](docs/GeoBook-0.45.pdf), [0.44](docs/GeoBook-0.44.pdf), [0.43](docs/GeoBook-0.43.pdf), [0.42](docs/GeoBook-0.42.pdf) and [0.40](docs/GeoBook-0.40.pdf) remain available.

## Project layout

| Directory | Purpose |
|---|---|
| `src/GeoBasic.Core` | Syntax, parser, semantic checker, interpreter, compiler, bytecode VM and debug inspection |
| `src/GeoBasic.Cli` | Command-line runner, checker, compiler and debug adapter |
| `vscode-extension` | VS Code language support and debugger integration |
| `tests/GeoBasic.Tests` | Automated executable language-conformance tests |
| `examples` | Example BASIC programs |
| `docs` | Language specification, The GeoBook and its technical reference appendix |

The VS Code extension packages the GeoBasic runtime. Python-backed UI toolkits are installed separately. Packaging the extension uses the VS Code extension manager (`vsce`).
