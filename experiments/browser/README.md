# GeoBasic browser probe

Can a desktop-compiled GeoBasic program run locally in an ordinary tab using the existing VM? This is the [0.53 M0 experiment](../../docs/0.53-development-plan.md#7-browser-execution-in-parallel). It is separate from the server-rendered examples and the normal build. Only the reviewed [array sum](probe.bas) is bundled.

[M0 results and raw timings](M0-results.md) cover the first fixed fixture in Chrome and Firefox.

## Reproduce from the repository root

Use the .NET 10 SDK. The browser project uses the WebAssembly SDK directly, with no template scaffolding. Capture `dotnet --info` and `dotnet workload list`. If the SDK requests a workload, record the precise diagnostic and restore the indicated tooling on the experiment machine only. No browser workload is required to build GeoBasic itself.

1. Build the desktop baseline with the checkout's default reference compiler. Check the output before publishing.

   ```sh
   dotnet run --project src/GeoBasic.Cli -- compile experiments/browser/probe.bas experiments/browser/probe.blc
   dotnet run --project src/GeoBasic.Cli -- run experiments/browser/probe.blc
   ```

   The only program output should be `9007199254740993` followed by a newline. This is 2⁵³ + 1. JavaScript must receive the digits as text. The generated `.blc` is ignored by Git. Always recompile after changing the fixture or switching compilers.

2. Publish the standalone worker host. Save the full build log including any restore or trimming warnings.

   ```sh
   dotnet publish experiments/browser/GeoBasic.BrowserProbe.csproj -c Release
   ```

3. Serve only the published static assets on loopback. The directory should contain `index.html`, `worker.js` and `_framework/dotnet.js`. Use Python 3 or another local server which serves `.wasm` as `application/wasm`.

   ```sh
   python -m http.server 8765 --bind 127.0.0.1 --directory experiments/browser/bin/Release/net10.0/publish/wwwroot
   ```

4. Open [the local probe](http://127.0.0.1:8765/), start recording network requests and press **Run**. Expect **PASS** and the exact desktop digits. After that first output, set the browser network offline or stop the server. Press **Run** again without refreshing the page. Check the same output and no new requests. Restore connectivity to the static server before testing **Stop** and restarting the worker.

For the release compiler comparison, repeat with the [0.52.0 tools](https://github.com/mikegtn/GeoBasic/releases/tag/v0.52.0) on PATH. First run `geobasic compile experiments/browser/probe.bas experiments/browser/probe.blc` and `geobasic run experiments/browser/probe.blc`. Republish, reload without the cache and repeat the checks. Do the same with `geobasic-cs`. Record both compiler identities from `--help` and compare images compiled from the same source path. The runtime in the tab comes from the checkout's Core project in every case.

## What this tests

* A dedicated [WebAssembly worker](https://learn.microsoft.com/en-us/aspnet/core/client-side/dotnet-on-webworkers?view=aspnetcore-10.0) starts .NET and calls one parameterless JS export. The first call reads the embedded image and invokes [BasicEngine.PrepareCompiledProgram](../../src/GeoBasic.Core/BasicEngine.cs). Later calls use the same verified image with fresh execution state, text streams and command object.
* The host compares the full output including its newline, allowing CRLF or LF. The array sum checks iteration, signed arithmetic, exact Integer handling and fresh state. Stale replies from terminated workers are ignored.
* The page gives startup 60 seconds and each run 5 seconds. **Stop** terminates the worker. Output is capped at 4,096 UTF-16 code units. Timers depend on browser scheduling. There is no memory quota.
* No executable input, uploads, remote service or writable storage are needed. The fixed fixture invokes no host services. The full [Core project](../../src/GeoBasic.Core/GeoBasic.Core.csproj) still references databases, SkiaSharp, WebView2, MCP and Python bridges. This experiment does not sandbox arbitrary programs. Keep it local and restrict the build to reviewed fixtures.

## Evidence and next decision

Record failures at the first step where they appear. Distinguish an SDK setup problem from a Core publish failure, worker startup failure or VM mismatch. Save the smallest reproducer. If Core dependencies block publishing, budget one isolated build with host services excluded before proposing a runtime split. Keep the desktop defaults intact.

| Evidence | Record for each run |
| --- | --- |
| Environment | Commit, compiler identity, SDK and workloads, OS, hardware, browser version, build mode |
| Build | Desktop transcript, first failing command if any, warnings, published size |
| Browser | Chromium and Firefox, exact output, console errors, offline request log, restart result |
| Timing | Five new-worker runs with cache disabled and ten repeats in a loaded worker. Keep raw values and median. The page measures click to output receipt, including verification on first use. |
| Resources | Network transfer and content encoding, separate compressed size if measured, peak memory where observable. A plain static server may send uncompressed files. Mark unavailable observations explicitly. |

Follow up with a closure, located runtime failure, invalid bytecode, a controlled looping fixture for cancellation and a Decimal case when available. Keep each fixture fixed at build time. At the five-day review, choose a restricted VM trial, cost a runtime split or park the work with a reproducible blocker. Source compilation and a public playground require separate decisions.
