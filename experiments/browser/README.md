# GeoBasic browser probe

The 0.54 M0 experiment runs desktop-compiled bytecode in a dedicated .NET WebAssembly worker. It shares a point-classification suite and an expenditure join with the [geography experiment](../geo/README.md). It uses the existing VM, a headless grid and static files. The page displays a transcript. No GeoBasic web server is required.

[Runtime audit](M0-054-runtime.md) · [0.54 plan](../../docs/0.54-development-plan.md) · [M0 results](../../docs/0.54-m0-results.md)

## Reviewed cases

| Case | Expected result |
| --- | --- |
| [Array sum](probe.bas) | `9007199254740993`, one above 2⁵³, sent as text |
| [Closure](closure.bas) | `15` using the value captured before reassignment |
| [Decimal and array callback](amounts.bas) | `0.30` from two accepted amounts and one filtered out |
| [Bound payment review](review.bas) | Rebind a grouped Decimal total and the diagnostic to a headless grid. Print `001 0.30` and `3 TBC invalid_decimal`. |
| [Point tests and bound expenditure](areas.bas) | Check 42 spatial cases, then use one grid for accepted and adjusted spending. Expect 285000p and 225000p with 0p unmatched, incomplete coverage for B and no observation for C. |
| [Runtime error](fault.bas) | `fault.bas:2:9 Division by zero.` |
| Damaged checksum | Reject a copy of the first image with one checksum bit flipped. |
| [Loop](loop.bas) | Signal from Print inside the loop, then **Stop** or a five-second timeout. Never run this one on the desktop. |

The area fixture accepts exactly three JSON strings on standard input. The desktop harness and the worker supply the contents of [areas.geojson](../geo/areas.geojson), [accepted.csv](../geo/accepted.csv) and [adjusted.csv](../geo/adjusted.csv), one string per line in that order. The worker embeds these synthetic inputs at build time. The program calls [PointChecks.Run](../geo/PointChecks.bas) and [AreaReports.Attach](../geo/AreaReports.bas). GeoBasic checks the typed values against the bound cells. The page and desktop harness use the same [expected transcripts](wwwroot/expected.json).

## Reproduce from the repository root

Use Python 3.9 or later, the .NET 10 SDK and the two [0.53.0 commands](https://github.com/mikegtn/GeoBasic/releases/tag/v0.53.0) with their packaged Data module. Record compiler identities with `--help`, the SDK with `dotnet --info` and any installed workloads with `dotnet workload list`. The normal CLI build needs no browser workload.

1. Rebuild all seven reviewed images. The script runs the area program from source and bytecode with each compiler. It checks the other terminating images, verifies the location of the deliberate fault and only compiles the infinite loop. It compares the compiler outputs before writing the ignored `.blc` files. Stop on any failure.

   ```sh
   python experiments/browser/fixtures.py geobasic --compare geobasic-cs
   ```

   For a single compiler, omit `--compare geobasic-cs`. A local reference build also works with `python experiments/browser/fixtures.py dotnet src/GeoBasic.Cli/bin/Release/net10.0/geobasic.dll` after building the CLI in Release mode.

2. Publish into fresh directories, saving the complete log. Serve only the resulting static assets on loopback.

   ```sh
   dotnet publish experiments/browser/GeoBasic.BrowserProbe.csproj -c Release --tl:off --artifacts-path artifacts/m054/build -o artifacts/m054/out > artifacts/m054-publish.log 2>&1
   python -m http.server 8765 --bind 127.0.0.1 --directory artifacts/m054/out/wwwroot
   ```

3. Open [the local probe](http://127.0.0.1:8765/), start recording requests and press **Run**. Expect **PASS** and the exact desktop digits. Set the browser network offline after the first output. Without refreshing, run **Point tests and bound expenditure** twice. Check that B changes from 145000p to 85000p and remains incomplete, C stays unpriced and no requests occur. Restore connectivity before restarting the worker. For the loop, wait until **Loop active** appears and press **Stop**. Run the array sum again. Repeat the loop without pressing Stop to test the timeout.

4. The automated harness runs its own loopback server. It uses Playwright for Python, installed Chrome and the matching Playwright Firefox binary. Run it in an isolated test environment. Check every command's exit status.

   ```sh
   python -u experiments/browser/smoke.py artifacts/m054/out/wwwroot chrome firefox > artifacts/m054-plain.log
   python -u experiments/browser/smoke.py artifacts/m054/out/wwwroot chrome firefox --gzip > artifacts/m054-gzip.log
   python -B experiments/browser/audit_test.py
   python -B experiments/browser/audit.py artifacts/m054/out/wwwroot artifacts/m054-publish.log --smoke-log artifacts/m054-gzip.log
   ```

   Repeat the audit with the plain log. The harness records five fresh workers, ten offline integer repeats and two offline runs each of seven cases per browser and encoding. It checks cancellation during startup and execution, timeout and recovery. The first-load log includes actual bytes sent by file. See the [dependency inventory and warning analysis](M0-054-runtime.md) for the distinction between published size and transfer.

## Execution limits

The [worker](wwwroot/worker.js) calls one JS export using a fixture name. The [host](Program.cs) accepts only reviewed cases. On first use it calls [BasicEngine.PrepareCompiledProgram](../../src/GeoBasic.Core/BasicEngine.cs). Later calls reuse the verified image with fresh execution state, text streams and command object. The checksum case uses a separate copy and calls the checker only.

The page compares the full output including the newline, accepting CRLF or LF. It gives startup 60 seconds and each execution 5 seconds. **Stop** terminates the worker. Output is capped at 4,096 UTF-16 code units. Timers depend on browser scheduling and there is no memory quota. The experiment tests offline execution after loading. Restarting the worker may fetch resources again.

Keep the experiment local. It accepts no uploads or user-supplied programs. The full [Core project](../../src/GeoBasic.Core/GeoBasic.Core.csproj) still references desktop services. The worker provides no general-purpose sandbox.

## Earlier evidence

[0.53 first run](M0-results.md) · [Extended checks](M1-results.md) · [M3 binding and transfer measurements](../../docs/0.53-m3-results.md#browser) · [Release rehearsal](../../docs/0.53-m4-results.md)
