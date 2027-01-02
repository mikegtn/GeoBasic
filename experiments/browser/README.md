# GeoBasic browser probe

Can a desktop-compiled GeoBasic program run locally in a browser tab using the existing VM? This [0.53 experiment](../../docs/0.53-development-plan.md#7-browser-execution-in-parallel) is independent of the server-rendered examples and the normal SDK build. The page can select only these reviewed cases.

| Fixture | Expected result |
| --- | --- |
| [Array sum](probe.bas) | `9007199254740993`, one above 2⁵³, sent as text |
| [Closure](closure.bas) | `15` using the value captured before reassignment |
| [Decimal and array callback](amounts.bas) | `0.30` from two accepted amounts and one filtered out |
| [Bound payment review](review.bas) | Bind a grouped Decimal total and then the diagnostic to one headless grid. Print `001 0.30` and `3 TBC invalid_decimal`. |
| [Runtime error](fault.bas) | `fault.bas:2:9 Division by zero.` |
| Damaged checksum | Reject a copy of the first image with one checksum bit flipped |
| [Loop](loop.bas) | Signal from Print inside the loop, then **Stop** or a five-second timeout. Never run this one on the desktop. |

[First run and timings](M0-results.md) · [Extended checks](M1-results.md) · [M3 binding and transfer measurements](../../docs/0.53-m3-results.md#browser)

## Reproduce from the repository root

Use Python 3 and the .NET 10 SDK. Capture `dotnet --info` and `dotnet workload list`. These experiments use the WebAssembly SDK directly. If the SDK requests extra tools, record the precise diagnostic and install them only on the experiment machine.

1. Build the desktop CLI with the checkout’s reference compiler. Compile the six reviewed source files. The script checks desktop transcripts and the location of the deliberate runtime error. It only compiles the infinite loop.

   ```sh
   dotnet build src/GeoBasic.Cli -c Release
   python experiments/browser/fixtures.py dotnet src/GeoBasic.Cli/bin/Release/net10.0/geobasic.dll
   ```

   To test an installed 0.53 candidate, replace the complete `dotnet …dll` argument list with `geobasic` or `geobasic-cs`. Use the same source paths. Record compiler identity with `--help` and compare images before republishing. Version 0.52 cannot compile the new Decimal fixture. The generated `.blc` files are ignored by Git. Always recompile before publishing to avoid stale inputs.

2. Publish the worker. Save the complete log including any restore or trimming warnings. Serve only the published static assets over loopback.

   ```sh
   dotnet publish experiments/browser/GeoBasic.BrowserProbe.csproj -c Release -o artifacts/browser-m3
   python -m http.server 8765 --bind 127.0.0.1 --directory artifacts/browser-m3/wwwroot
   ```

3. Open [the local probe](http://127.0.0.1:8765/), start recording requests and press **Run**. Expect **PASS** and the exact desktop digits. Set the browser network offline after the first output. Run again without refreshing the page and try the closure, amounts, review, error and checksum cases. Check for new requests. Restore connectivity before restarting the worker. For the loop, wait until **Loop active** appears, then press **Stop**. Choose the array sum and run again. Repeat the loop without pressing Stop to check the timeout.

4. For automated checks use Python with Playwright, installed Chrome and the matching Playwright Firefox binary. The script runs its own uncached loopback server and uses isolated browser contexts. Run once with plain assets and once with the SDK gzip files where available.

   ```sh
   python experiments/browser/smoke.py artifacts/browser-m3/wwwroot chrome firefox
   python experiments/browser/smoke.py artifacts/browser-m3/wwwroot chrome firefox --gzip
   ```

## Execution and limits

A dedicated [WebAssembly worker](https://learn.microsoft.com/en-us/aspnet/core/client-side/dotnet-on-webworkers?view=aspnetcore-10.0) starts .NET. The worker calls one JS export with the selected fixture identifier. On first use, [the host](Program.cs) loads an embedded image and calls [BasicEngine.PrepareCompiledProgram](../../src/GeoBasic.Core/BasicEngine.cs). Later calls reuse the verified image with fresh execution state, text streams and command object. The checksum case uses a separate copy and calls the checker only.

The page compares the full output including the newline, accepting CRLF or LF. It gives startup 60 seconds and each execution 5 seconds. **Stop** terminates the worker. Output is capped at 4,096 UTF-16 code units. Timers depend on browser scheduling and there is no memory quota.

No uploads or user-supplied programs are accepted. The fixed fixtures use no native services. The full [Core project](../../src/GeoBasic.Core/GeoBasic.Core.csproj) still references databases, SkiaSharp, WebView2, MCP and Python bridges. This experiment does not sandbox arbitrary programs. Keep it local.

## Evidence

Record the commit, compiler, SDK, workloads, OS, hardware, browser version and build mode. Keep desktop transcripts, build warnings and the first failing command if any. Record the exact output, console errors, offline requests, cancellation and restart results.

The harness takes five new-worker timings with caching disabled, then ten offline repeats of the integer sum and two passes each over six cases. Retain raw timings and medians. Click-to-output includes verification on first use. The server counts response body bytes served through first output, excluding HTTP headers. Separate these from on-disk compressed sizes and record peak memory if observable. Identify unmeasured items explicitly.
