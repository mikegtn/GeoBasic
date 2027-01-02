# GeoBasic 0.54 M0 browser runtime audit

The [worker](Program.cs) ran seven reviewed images built with GeoBasic 0.53.0, including the [geography and bound expenditure review](areas.bas). Chrome and Firefox each received **6,880,068 body bytes** through first output with gzip available. Database, MCP, AI and graphics assemblies accounted for **1,630,310 bytes (23.7%)**. Start the runtime split with those dependencies. Keep the existing bytecode verifier, VM and headless grid.

## Reproduce

These measurements refer to the [M0 implementation](https://github.com/mikegtn/GeoBasic/tree/1d5e108f37aababeb2443eaa2a6dc9c17a96ec23). Use that revision to reproduce the baseline. The [M1 results](../../docs/0.54-m1-results.md) describe the restricted runtime and the new audit outcome.

Use the [browser prerequisites](README.md) and a fresh output and build directory. Run from the repository root. The audit and its unit tests use Python 3.9+ with the standard library. The browser tests also need Playwright, Chrome and Firefox.

```sh
python -B experiments/browser/audit_test.py
python experiments/browser/fixtures.py geobasic --compare geobasic-cs
dotnet publish experiments/browser/GeoBasic.BrowserProbe.csproj -c Release --tl:off --artifacts-path artifacts/m054/build -o artifacts/m054/out > artifacts/m054-publish.log 2>&1
python -u experiments/browser/smoke.py artifacts/m054/out/wwwroot chrome firefox --gzip > artifacts/m054-gzip.log
python -B experiments/browser/audit.py artifacts/m054/out/wwwroot artifacts/m054-publish.log --smoke-log artifacts/m054-gzip.log
```

Repeat the last two commands with `--gzip` removed and a separate log to measure identity responses. Add `--json` to the audit for a per-file host inventory and warning counts. Omit `--smoke-log` to inspect a publish without running browsers. Check every command's exit status. The audit checks each recorded response against the published file size, handles repeated full responses, reconciles the totals and requires a completion marker for each reported browser. A truncated or failed smoke run must be repeated.

## Measurements on 2 January 2027

Windows x64, SDK 10.0.405, Release WebAssembly build, Chrome 159.0.8154.113 and Firefox 159.0. Both browsers used the same body bytes for each encoding. The first run executes the integer sum after loading the worker and embedded images. The later offline runs include the geography fixture. The grid runs headlessly and the page displays its transcript.

| Group | Uncompressed bytes on disk | Gzip where available on disk | First output body bytes with gzip |
| --- | ---: | ---: | ---: |
| Worker assembly and fixtures | 814,357 | 63,760 | 63,760 |
| GeoBasic.Core | 2,312,473 | 792,072 | 792,072 |
| Database providers and resources | 4,970,740 | 1,702,854 | 1,196,798 |
| MCP and AI | 1,345,578 | 400,719 | 400,719 |
| Graphics | 73,493 | 32,793 | 32,793 |
| Native runtime | 3,002,854 | 1,208,193 | 1,208,193 |
| ICU data | 2,614,416 | 927,617 | 220,093 |
| Other assemblies | 6,552,770 | 2,849,706 | 2,849,706 |
| Page, scripts and other | 415,602 | 113,407 | 115,934 |
| **Total** | **22,102,283** | **8,091,121** | **6,880,068** |

Counting all copies, including Brotli and gzip, `wwwroot` contains 36,391,942 bytes. The first two columns choose one copy of every asset. The final column uses actual loopback HTTP response bodies, excluding headers. The server delivered the root HTML uncompressed and the browsers fetched a subset of localisation files. Identity responses totalled **18,224,137 bytes** through first output. Locale, compiler paths and SDK version can change these measurements. Peak memory remains unmeasured.

The publish log contains 46 linker warning lines. Of 43 IL2026 warnings, 17 concern inference, six database migrations, five bytecode metadata, five JSON schema validation, four SQL Client, three map export or tile caching, two Python UI and one MCP. Three IL2104 summaries identify SQL Client, Configuration Manager and CoreLib. A separate warning concerns an unlinked native SQLite archive. Count warnings from a clean publish. An incremental build can skip the linker.

## Proposed M1 work and acceptance

1. Keep [BasicEngine.PrepareCompiledProgram](../../src/GeoBasic.Core/BasicEngine.cs), type checking and bytecode verification. [BytecodeFile](../../src/GeoBasic.Core/BytecodeFile.cs) still constructs metadata options for both reading and writing. Isolate the generated reader from reflection-based options and verify checksums, error locations and desktop parity.
2. Separate the browser dispatch table from the desktop implementations in [StandardLibrary.Invoke](../../src/GeoBasic.Core/StandardLibrary.cs) and [Interpreter](../../src/GeoBasic.Core/Interpreter.cs) member access, calls and construction. Test that unavailable operations fail before invoking host services. Move the corresponding dependencies out of the browser build of [Core](../../src/GeoBasic.Core/GeoBasic.Core.csproj).
3. Keep projection arithmetic in [Map.Project](../../src/GeoBasic.Core/MapBindings.cs) independent of canvas creation. Keep the headless backend and Data binding while separating native toolkit registration in [UiBackends](../../src/GeoBasic.Core/UiBackend.cs).
4. Aim for **at most 5,800,000 first-output body bytes** per browser with gzip under the same test conditions. This allows about 550 KB above the current transfer minus the three named host groups. Remeasure after splitting. Require no new warning sources and retain both compiler checks, all offline results, Stop, timeout and restart.

The optional `--check-hosts` switch should exit 1 at M0 and 0 after the split. It flags the named assemblies and the unlinked SQLite warning. It cannot prove that a program is safe or detect every service embedded in Core. Continue to accept only reviewed bundled images. The worker has no memory quota, and this experiment provides no general-purpose sandbox.
