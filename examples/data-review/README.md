# Payment review

The [GeoBasic example](review.bas) shows what happens when one payment cannot be priced. Two records share the key `001`, with amounts of GBP 0.10 and GBP 0.20. A third record says `TBC`. The subtotal of GBP 0.30 is incomplete. The diagnostic stays available even when the preview changes.

## Run the example

Use a 0.53 development package with `Data.blc` installed beside the other packaged modules. Run from the repository root so the [layout](review.xml) and [synthetic inputs](../../tests/fixtures/m0-data/) resolve. The default backend is Headless.

```sh
geobasic run examples/data-review/review.bas
geobasic run examples/data-review/review.bas xlsx Headless
geobasic run examples/data-review/review.bas csv Terminal
geobasic run examples/data-review/review.bas xlsx Windows
```

The optional third argument is a local file path. Use a CSV with `Key` and `Amount` headings or an XLSX workbook with those headings in row 1 of the `Small` sheet. Keep keys as text. The example assumes GBP and displays amounts to two places. It does not normalise currency symbols or implement the accounting rules of LA Spend.

## Follow one record

1. Select the second payment. The detail shows record 2, key 001, GBP 0.20 and either CSV line 3 or cell Small!B3. In Terminal, use Down in the grid, Tab to the picker, and Up and Down to switch between its two identical labels.
2. Choose **Largest first**. The second record moves to the top and stays selected. **Below GBP 0.20** removes it, so the selection and detail clear. **Reset preview** restores the source order. These actions affect only the first ten accepted rows. The subtotal covers all accepted records.
3. Choose **Accepted rows** to replace the diagnostic grid with the original two-column accepted view. **Diagnostics** restores the nine diagnostic columns, including the original token, code and location. The unpriced value is on CSV line 4 or at Small!B4.

Tab moves between controls in Terminal. Enter activates a button and Escape closes the review.

## Two ways to supply a grid

`Data.BindTable(grid, view)` takes a read-only snapshot of headings and cells. The example explicitly requests a preview before binding. Changing the selected view replaces the two properties together. Refreshing the window does not reread the file. To change the properties manually, detach the pair with `grid.Unbind("Data")` or `grid.Unbind("Columns")`.

The upper grid uses `BindRows` with a `List(Of IPayment)`. The picker projects each payment’s Key using `BindItems`. Both controls share the model’s current index. When ordering or filtering changes, the example remaps that index by source record. The record number suffices here because there is only one source and one sheet per run. Across publications, include the revision and sheet in the identity.

## Verify

Run the [test harness](../../tests/data_review.py) with one or both installed commands, including their paths. It also accepts DLL paths. It runs in a temporary directory with an empty module store and copies only the necessary example, layout, checks and fixtures.

```sh
python tests/data_review.py path/to/geobasic path/to/geobasic-cs
```

The [binding checks](../../tests/data_review_bindings.bas) exercise invalid widths and headings, failed input, an empty page, worksheet precision and missing cells, detaching either property, and conflicts with an editable SQLite grid. The harness also checks an all-rejected file and eleven accepted payments with a ten-row preview.

For an interactive Windows check, install `pywinpty` and `pyte` in a test environment and append `--terminal`. The harness starts a private pseudoterminal and checks the rendered cells and detail text after real keyboard events.

### M2 check on 2 January 2027

The Windows x64 M2 development package passed all eight Terminal runs across the two native commands, CSV and XLSX, source and linked bytecode. The same combinations passed Headless. Both compilers emitted identical linked images for the example and the binding checks. The test used Python 3.14, pywinpty 3.1.2 and pyte 0.8.2. These checks cover keyboard operation in Terminal. Graphical toolkits have not been exercised by this test.
