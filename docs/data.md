# Working with Data in GeoBasic 0.53

Use `Import Data` when the original spelling or location of a cell matters. For example, a payment review needs both the subtotal of priced rows and an explanation of the rest. Check `geobasic query-modules` for the packaged Data module before you start. A 0.52 installation cannot run these programs.

## Start with a visible discrepancy

Run from the repository root. The first data record is 10p, the second 20p and the last says TBC.

```basic
Import Data

Dim rows = Data.ReadCsv("tests/fixtures/m0-data/small.csv")
Dim result = rows.ConvertColumn("Amount", Data.ColumnKind.Decimal)
Print result.Accepted.Sum("Amount")
For Each issue In result.Diagnostics
    Print $"{issue.Record} {issue.Column} {issue.Raw} {issue.Code}"
Next
```

The output is

```text
0.30
3 Amount TBC invalid_decimal
```

The subtotal covers two of three records. `Rejected.RowCount` counts records. Diagnostics count issues, so use accepted plus rejected for the reconciliation. Access an original rejected row with `result.RejectedRow(i)`. Keep identifier columns as text. Use `IsMissing` before asking for a potentially absent value. Empty text and zero are present values.

For an Excel source, replace the read with `Data.ReadExcel("tests/fixtures/m0-data/tokens-1900.xlsx", "Small", 1)`. The rejected amount is at `Small!B4`. Choose the worksheet and one-based header row explicitly. For numeric cells, conversion starts from the stored token. A displayed currency value can conceal extra decimal places. A formula is rejected even when a cached value exists. ODS and the existing Spreadsheet driver have separate contracts.

## Put the data on the form

```sh
geobasic run examples/data-summary/summary.bas Terminal
geobasic run examples/data-review/review.bas xlsx Terminal
```

The [supplier example](../examples/data-summary/summary.bas) binds three tables. Select East Paper to see a 15.00 payment and a −1.25 credit. The supplier subtotal is 13.75. The accepted subtotal for the whole file stays at 16.55, with one unpriced record. The [source form](../examples/data-summary/summary.xml) contains only layout. The following lines show the essential calls from the program.

```basic
Dim groups = result.Accepted.GroupBy("Supplier")
Dim totals = groups.Sum("Amount")
Data.BindTable(grid, totals)
Data.BindTable(window.Find("entries"), groups.Members(index).SortBy("Amount", True))
Data.BindTable(window.Find("issues"), result.DiagnosticsTable)
```

Here the summary is in first-seen order, so the selected row index is also the group index. If you reorder or filter the summary, resolve the selected key against the original groups. Row indexes are zero-based. Recorded source positions are one-based.

Choose the binding according to what the user can change.

| Interaction | Interface |
| --- | --- |
| Show a table, a summary or diagnostics | `Data.BindTable(grid, view)` accepts a `Data.Table` or an implementation of `Data.ITableView` supplying `Headings As String[]` and `Cells As CsvTable`. |
| Limit the display to one page | Bind `table.Preview(offset, limit)`. Calculate the full total before taking the page. |
| Share a typed selection between a list, a grid and a detail label | Use `BindRows`, `BindItems` and property binding. Preserve a stable record key when changing order. See [payment review](../examples/data-review/review.bas). |
| Edit database rows | Use the existing query binding and transaction model. Detach the previous owner first. |

A table binding takes a read-only snapshot. Call it again for new data, then refresh the window. Refresh alone does not reopen the source. An invalid replacement preserves the previous view. Unbind either `"Data"` or `"Columns"` to release the pair. Replacing the data can clear selection. Supply a model binding for selection when the model owns it.

## Transform without losing the evidence

`SelectColumns` and `Rename` preserve the original cell information. A typed `Data.RowPredicate` supplies a filter. Convert columns before numeric comparisons. `SortBy` keeps ties in input order and places missing values last in either direction.

`Lookup` matches one key to a unique present key on the right. Inspect the Boolean `Matched` field. Unknown left keys keep their row. Use `GroupBy` for first-seen groups, `Count()` for sizes and `Sum(name)` for checked Decimal totals. Inspect `Members(i)` to explain a subtotal. A missing amount needs a decision before summation. The [transformation test](../tests/data_transforms.bas) covers collisions, missing groups, sorting and original source positions.

## Process a CSV in batches

```basic
Import Data

Dim reader = Data.OpenCsv("tests/fixtures/m0-data/small.csv", 1)
Dim total As Decimal
Dim rejects = 0
Try
    Dim batch = reader.ReadBatch()
    While batch <> Nothing
        Dim part = batch.ConvertColumn("Amount", Data.ColumnKind.Decimal)
        For Each amount In part.Accepted.DecimalValues("Amount")
            total += amount
        Next
        rejects += part.Rejected.RowCount
        batch = reader.ReadBatch()
    End While
Finally
    reader.Close()
End Try
Print $"{total} accepted, {rejects} unpriced"
```

Expect `0.30 accepted, 1 unpriced`. A malformed late record can make the whole file unusable. Commit staged data only after successful end of file. Keep only the group state you need and store detail externally when it must remain available for review. [The scale example](../tests/data_scale.bas) preserves addition order across batches. Holding every batch defeats the memory benefit.

## Choose an export

Use `WriteCsv` for an invariant machine extract and `WriteDisplayCsv` to reduce spreadsheet formula interpretation of text. Typed negative values stay numeric. Preserve the original extract separately. The CSV writer distinguishes a missing field from quoted empty text. Do not assume that every CSV reader preserves this distinction or type metadata. For already parsed text in memory, `Data.FromCsv` uses the first row as headings and cannot recover physical file locations.

[Method contract](0.53-data-contract.md) · [GeoBook chapter](GeoBook-0.53.md) · [Appendix A](GeoBook-0.53-Appendix-A.md) · [Rehearsal results](0.53-m4-results.md)
