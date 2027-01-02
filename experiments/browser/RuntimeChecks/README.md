# Browser event adapter checks

Run from the repository root with the .NET 10 SDK and the two GeoBasic commands on the path. Absolute executable paths also work. The commands need their Data module.

~~~sh
dotnet run --project experiments/browser/RuntimeChecks -c Release -- geobasic geobasic-cs
~~~

The console check compiles [events.bas](events.bas) once per supplied command, verifies the resulting image and runs it against the [restricted Core assembly](../Runtime/GeoBasic.BrowserRuntime.csproj) locally. It needs no browser workload or display. Follow the [browser instructions](../README.md) to test the published WebAssembly worker and rendered form.

## Event contract

A host opens one [BrowserUi](../Runtime/BrowserUi.cs) scope per synchronous invocation of a reviewed form. The program binds its data before showing a `Browser` window. It polls once with `NextEvent(0)`. The adapter supplies one of four inputs.

| Begin arguments | Result |
| --- | --- |
| No arguments | No input. The poll returns `Nothing`. |
| Control name, `"Click"` | A button click. |
| Control name, `"Click"`, -1, x, y | A click inside a visible canvas in logical pixels. |
| Control name, `"Change"`, zero-based row index | A grid selection applied through the ordinary UI binding path. |

The host validates the page revision between invocations. Within the invocation the adapter checks the target against the original and refreshed snapshots. Rebinding with `Data.BindTable` changes the grid revision even when the displayed cells are identical. A selection writes through a two-way `SelectedIndex` binding before the program reads the event. The fixture uses that position to look up a typed row and add one penny to the integer amount. It checks the leading zeroes in the code and the final selection in the window snapshot.

A scoped Browser form can declare a Canvas element for vector input. Its width and height bound the click. Both coordinates must be present and non-negative. The test verifies a click in the final column of the first row and rejects an out-of-range, missing, resized or hidden target. Native UICanvas allocation stays unavailable.

The test also rejects blocked waits, a headless poll, hidden or disabled controls and ancestors, unknown controls, the wrong event kind, an invalid row, control replacement, changed and identical-cell rebinds, duplicate delivery and access after scope disposal. It verifies an empty poll and a button click after those failures.
