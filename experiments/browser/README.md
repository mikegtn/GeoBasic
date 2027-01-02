# GeoBasic in the browser

The 0.54 M2 experiment runs a [spending review](spending.bas) in the desktop VM and in a .NET WebAssembly worker. Both load the same [form](spending.xml). The worker accepts events from a visible read-only grid and buttons. It runs locally from static files. The [original probe](wwwroot/index.html) still runs the headless checks.

[M2 results](../../docs/0.54-m2-results.md) · [M1 results](../../docs/0.54-m1-results.md) · [M0 runtime audit](M0-054-runtime.md) · [0.54 plan](../../docs/0.54-development-plan.md) · [M0 results](../../docs/0.54-m0-results.md)

## Try the form

After publishing and starting the local server below, open [Spending by authority](http://127.0.0.1:8765/review.html). Select **Adjusted**. TEST-B moves to second place and falls to £850. It remains incomplete. Toggle **Highest first**, then **Refresh**. Choose **Complete only** to remove B and clear selection. **Show all** brings B back without selecting it. Click a row or focus its authority button and use the arrow keys, Home or End.

![Adjusted review showing TEST-B still selected in second place](../../docs/0.54-m2-review.png)

On desktop, run from the repository root with GeoBasic 0.53.0 and the packaged Data module. The first command runs a non-interactive initial check. The second opens the form in the terminal. You can also name a supported desktop UI backend.

~~~sh
geobasic run experiments/browser/spending.bas
geobasic run experiments/browser/spending.bas Terminal
~~~

### Direct binding

[GeoTable](../geo/README.md#binding-by-feature-key) retains source features, typed attributes and stable keys. `SpendingView` implements `Data.ITableView` over the sorted and filtered typed rows. It formats pence and coverage for display. `Data.BindTable` binds that view to the grid. The model's `Position` has a two-way binding to `SelectedIndex`, and one-way bindings supply totals and detail labels.

A grid change resolves the typed row at the new position, then looks up the original geographical record by key. A rebind finds the same key in the new order or clears it. Totals cover the full report even when the grid is filtered. The source data is synthetic and immutable. Refresh repeats the binding with the same inputs.

## Reviewed cases

| Case | Expected result |
| --- | --- |
| [Interactive review](spending.bas) | Open the form at `review.html`. The headless desktop check prints `TEST-B £1,450.00 Incomplete`. |
| [Array sum](probe.bas) | `9007199254740993`, one above 2⁵³, sent as text |
| [Closure](closure.bas) | `15` using the value captured before reassignment |
| [Decimal and array callback](amounts.bas) | `0.30` from two accepted amounts and one filtered out |
| [Bound payment review](review.bas) | Rebind a grouped Decimal total and the diagnostic to a headless grid. Print `001 0.30` and `3 TBC invalid_decimal`. |
| [Prepared areas and bound expenditure](areas.bas) | Compare prepared and uncached classifications. Select B by its island. Expect B at row 1, then row 2, still incomplete. Totals are 285000p and 225000p with 0p unmatched. |
| [Unavailable desktop services](hosts.bas) | Reject all 14 operations with the browser diagnostic. Compile this case only on the desktop and execute it only inside the restricted worker. |
| [Runtime error](fault.bas) | `fault.bas:2:9 Division by zero.` |
| Damaged checksum | Reject a copy of the first image with one checksum bit flipped. |
| [Loop](loop.bas) | Signal from Print inside the loop, then **Stop** or a five-second timeout. Never run this one on the desktop. |

The area fixture accepts exactly three JSON strings on standard input. The desktop harness and the worker supply the contents of [areas.geojson](../geo/areas.geojson), [accepted.csv](../geo/accepted.csv) and [adjusted.csv](../geo/adjusted.csv), one string per line in that order. The worker embeds these synthetic inputs at build time. The program calls [PointChecks.Run](../geo/PointChecks.bas) and [AreaReports.Attach](../geo/AreaReports.bas). [PointRelation.Prepare](../geo/PointRelation.bas) retains feature identity across repeated queries. The program obtains the reporting code from the island at (6.5, 5.5). A point on a shared edge or inside a hole returns no unique code. Each review sorts by typed amount, uses `Data.BindTable`, selects the row by code and verifies the selected typed value after refresh. The page and desktop harness use the same [expected transcripts](wwwroot/expected.json).

## Reproduce from the repository root

Use Python 3.9 or later, the .NET 10 SDK and the two [0.53.0 commands](https://github.com/mikegtn/GeoBasic/releases/tag/v0.53.0) with their packaged Data module. Record compiler identities with `--help`, the SDK with `dotnet --info` and any installed workloads with `dotnet workload list`. The normal CLI build needs no browser workload.

1. Rebuild all nine reviewed images. The script runs the area program and the initial review from source and bytecode with each compiler. It verifies the location of the deliberate fault. It compiles the loop and host refusal checks without executing either on desktop. It compares the compiler outputs before writing the ignored `.blc` files. Stop on any failure.

   ```sh
   python experiments/browser/fixtures.py geobasic --compare geobasic-cs
   ```

   For a single compiler, omit `--compare geobasic-cs`. A local reference build also works with `python experiments/browser/fixtures.py dotnet src/GeoBasic.Cli/bin/Release/net10.0/geobasic.dll` after building the CLI in Release mode.

2. Publish into fresh directories, saving the complete log. Create the parent folder for the logs first. For manual checks serve only the static assets on loopback.

   ```sh
   python -c "from pathlib import Path; Path('artifacts').mkdir(exist_ok=True)"
   dotnet publish experiments/browser/GeoBasic.BrowserProbe.csproj -c Release --tl:off --artifacts-path artifacts/m254/build -o artifacts/m254/out > artifacts/m254-publish.log 2>&1
   python -m http.server 8765 --bind 127.0.0.1 --directory artifacts/m254/out/wwwroot
   ```

3. Open [the local probe](http://127.0.0.1:8765/), start recording requests and press **Run**. Expect **PASS** and the exact desktop digits. Set the browser network offline after the first output. Without refreshing, run **Prepared areas and bound expenditure** twice. Check that B moves from row 1 to row 2 and remains incomplete as its amount changes from 145000p to 85000p. C should have no observation. Run **Unavailable desktop services**. Verify all 14 refusals and no requests. Restore connectivity before restarting the worker. For the loop, wait until **Loop active** appears and press **Stop**. Run the array sum again. Repeat the loop without pressing Stop to test the timeout.

4. The automated harness runs its own loopback server. It uses Playwright for Python, installed Chrome and the matching Playwright Firefox binary. Run it in an isolated test environment. Check every command's exit status.

   ```sh
   python -u experiments/browser/smoke.py artifacts/m254/out/wwwroot chrome firefox --review > artifacts/m254-plain.log
   python -u experiments/browser/smoke.py artifacts/m254/out/wwwroot chrome firefox --gzip --review > artifacts/m254-gzip.log
   python -B experiments/browser/audit_test.py
   python -B experiments/browser/audit.py artifacts/m254/out/wwwroot artifacts/m254-publish.log --smoke-log artifacts/m254-plain.log --check-hosts
   python -B experiments/browser/audit.py artifacts/m254/out/wwwroot artifacts/m254-publish.log --smoke-log artifacts/m254-gzip.log --check-m1
   ```

   With `--review` the harness builds [DesktopChecks](DesktopChecks/Program.cs) in a temporary folder, runs the actual desktop event loop, and compares 18 snapshots with the rendered form in each browser. It changes the DOM text before selecting a row, checks keyboard navigation and exercises seven invalid messages followed by recovery. Add `--capture <path.png>` for an adjusted-view screenshot from Chrome. Omit `--review` to run only the original probe.

   The probe records five fresh workers, ten offline integer repeats and two offline runs each of eight cases per browser and encoding. It checks cancellation during startup and execution, timeout and recovery. The first-load log includes actual bytes sent by file. `--check-hosts` checks the desktop dependency list and native SQLite warning. `--check-m1` includes those checks and requires a clean linker log and completed gzip measurements of at most 5,800,000 body bytes in both Chrome and Firefox. Use `--json` for the inventory.

5. Run the [adapter checks](RuntimeChecks/README.md) against both commands.

   ~~~sh
   dotnet run --project experiments/browser/RuntimeChecks -c Release -- geobasic geobasic-cs
   ~~~

## Browser runtime

[GeoBasic.BrowserRuntime.csproj](Runtime/GeoBasic.BrowserRuntime.csproj) compiles an explicit list of [Core](../../src/GeoBasic.Core/) sources with `GEOBASIC_BROWSER` defined. Its assembly is called `GeoBasic.Core` so it can use the same program model. It has no desktop package references. Keep its output separate from the desktop build.

Verification uses the shared language declarations. At execution the worker dispatches in-memory operations, including JSON and CSV parsing, typed Data transformations, `Map.Project` and restricted form controls. Unsupported calls raise a [located GeoBasic error](Runtime/BrowserHost.cs). The [host fixture](hosts.bas) checks file and CSV access, compilation, environment variables, random binary data, HTTP, database, MCP, inference, credentials, map creation, terminal windows, loading markup from disk and canvas creation. The next sum checks that ordinary execution still works.

## Execution limits

The [worker](wwwroot/worker.js) has two entry points. The probe chooses a reviewed fixture. The form sends a revision, a control name and a zero-based row index or a button click to [the host](Program.cs). Only the worker holds the saved basis, sort direction, filter and feature key. Both paths use embedded inputs. On first use it calls [BasicEngine.PrepareCompiledProgram](../../src/GeoBasic.Core/BasicEngine.cs). Later calls reuse the verified image with fresh execution state, text streams and command object. The checksum case uses a separate copy and calls the checker only.

The [Browser backend](Runtime/BrowserUi.cs) is active for one synchronous invocation at a time. A fresh execution rebinds from the saved state and polls one event with `NextEvent(0)`. The host commits the next state only after GeoBasic finishes successfully. The [presentation snapshot](ReviewFrame.cs) includes display values, columns, row order and selection. The [page](wwwroot/review.js) renders that snapshot and sends the next event. It never sends amounts, keys, paths, markup or code. The window is reconstructed per event, so this experiment targets small tables. The initial worker startup has a 60-second limit, and the form allows 10 seconds for each response.

The original probe compares the full output including the newline, accepting CRLF or LF. It gives startup 60 seconds and each execution 5 seconds. **Stop** terminates the worker. Output is capped at 4,096 UTF-16 code units. Timers depend on browser scheduling and there is no memory quota. The experiment tests offline execution after loading. Restarting the worker may fetch resources again.

Keep the experiment local. It accepts no uploads or user-supplied programs. The worker provides no general-purpose sandbox.

## Earlier evidence

[0.53 first run](M0-results.md) · [Extended checks](M1-results.md) · [M3 binding and transfer measurements](../../docs/0.53-m3-results.md#browser) · [Release rehearsal](../../docs/0.53-m4-results.md)
