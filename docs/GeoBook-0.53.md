# The GeoBook 0.53 • Chapter 16

**Candidate chapter and edition notes** · [Appendix A additions](GeoBook-0.53-Appendix-A.md) · [Payment review example](../examples/data-review/README.md)

## Keep the last penny

A supplier has sent two priced items and a third marked TBC. The first two cost 10p and 20p. The subtotal is exactly £0.30. It is also incomplete. This chapter builds a review that shows both facts and lets the reader find the third item.

### Decide what the numbers mean

Use Integer for a count of pennies. Use Decimal for amounts in pounds. The D suffix makes the scale factor a Decimal, so division stays in decimal arithmetic. The named function below describes one payment. Map applies it to each element and returns a new Decimal array.

```basic
Delegate Function Price(pence As Integer) As Decimal

Function Pounds(pence As Integer) As Decimal
    Return pence / 100D
End Function

Dim pennies = New Integer[2]
pennies[0] = 10
pennies[1] = 20
Dim prices = pennies.Map(AddressOf Pounds As Price)
Print FormatNumber(prices.Sum(), "0.00")
Print prices.Average()
Print pennies[0]
```

```text
0.30
0.15
10
```

### Choose a rule for fractions of a penny

Conversion and presentation answer different questions. The text 0.005 represents a valid Decimal. If the contract permits only whole pennies, check that `Round(amount, 2) = amount` before calling `ToInt(amount * 100D)`. Multiplication can overflow and the result must fit in an Integer. Handle either error as a failed conversion.

For a calculation that explicitly calls for rounding, Round takes the even neighbour at a tie. For display, FormatNumber can show two places without changing the amount. Keep the value for arithmetic and format it at the point of presentation.

## Find the unpriced item

Each complete example in this chapter can be saved as a separate BASIC file. Run the file examples from the GeoBasic repository root with the 0.53 candidate. The small CSV and the Small worksheet use identical headings and values.

```basic
Import Data

Dim file = "tests/fixtures/m0-data/small.csv"
Dim rows = Data.ReadCsv(file)
Dim checked = rows.ConvertColumn("Amount", Data.ColumnKind.Decimal)
Print checked.Accepted.RowCount
Print FormatNumber(checked.Accepted.Sum("Amount"), "0.00")
For Each issue In checked.Diagnostics
    Print $"{issue.Record} {issue.FirstLine} {issue.Raw} {issue.Code}"
Next
If checked.Rejected.RowCount > 0 Then
    Print checked.RejectedRow(0).Text("Key")
End If
```

```text
2
0.30
3 4 TBC invalid_decimal
002
```

The first record follows the header. Record 3 is on line 4. A quoted line break in an earlier field would move the physical line while leaving the record number unchanged. Use FirstLine and LastLine to find the original text.

### Read the same records from a worksheet

```basic
Import Data

Dim file = "tests/fixtures/m0-data/tokens-1900.xlsx"
Dim rows = Data.ReadExcel(file, "Small", 1)
Dim checked = rows.ConvertColumn("Amount", Data.ColumnKind.Decimal)
Print checked.Accepted.Row(0).Text("Key")
For Each issue In checked.Diagnostics
    Print issue.Sheet & "!" & issue.Cell & " " & issue.Raw
Next
```

```text
001
Small!B4 TBC
```

The worksheet reader preserves the stored number spelling for conversion. It cannot restore digits already lost when a workbook was saved. Keep identifier columns as text so 001 remains distinct from 1.

## Bind the result to a grid

A Data.Table already supplies the headings and cells needed by a DataGrid. Use the table directly. Here the same grid first shows totals, then the two rows behind the first total, then the conversion problems. The Headless backend makes the displayed cells available to a test.

```basic
Import Data

Dim file = "tests/fixtures/m0-data/small.csv"
Dim source = Data.ReadCsv(file)
Dim result = source.ConvertColumn("Amount", Data.ColumnKind.Decimal)
Dim groups = result.Accepted.GroupBy("Key")
Dim window = New UIWindow("Payment review", "Headless")
window.LoadXml("<DataGrid Name=""review""/>")
Dim grid = window.Find("review")
Try
    Data.BindTable(grid, groups.Sum("Amount"))
    window.Show()
    If groups.GroupCount > 0 Then
        Print CsvCell(grid.Data, 0, 0) & " " & CsvCell(grid.Data, 0, 1)
        Dim detail = groups.Members(0).SortBy("Amount", True)
        Data.BindTable(grid, detail)
        window.Refresh()
        Print detail.Row(0).Raw("Amount").Record
    End If
    Data.BindTable(grid, result.DiagnosticsTable)
    window.Refresh()
    Print CsvRows(grid.Data)
Finally
    window.Close()
End Try
```

```text
001 0.30
2
1
```

The larger payment appears first in the detail. Its source record is still 2. The last line counts the single diagnostic. The original conversion remains available throughout.

### Keep selection meaningful

Groups follow first appearance. If the user sorts the summary, resolve the selected key back to its group before calling Members. Two payments can share a key. To follow one payment through a reorder, use its publication, revision, sheet and source record. Clear the selection when that identity leaves the view.

## Attach labels without losing rows

A category file may be incomplete. Lookup retains every payment and supplies a Boolean Matched column. Here the application counts uncategorised rows first. Only then does it choose which rows to report.

```basic
Import Data

Function Known(item As Data.Row) As Boolean
    Return item.BooleanValue("Matched")
End Function

Dim lf = CharFromCode(10)
Dim csv = "Key,Amount" & lf & "001,0.30" & lf & "002,-0.10"
Dim input = Data.FromCsv(ParseCsv(csv))
Dim labels = Data.FromCsv(ParseCsv("Code,Team" & lf & "001,North"))
Dim result = input.ConvertColumn("Amount", Data.ColumnKind.Decimal)
Dim joined = result.Accepted.Lookup(labels, "Key", "Code")
Dim knownRows = joined.Filter(AddressOf Known As Data.RowPredicate)
Print joined.RowCount - knownRows.RowCount
Print FormatNumber(joined.Sum("Amount"), "0.00")
Print FormatNumber(knownRows.Sum("Amount"), "0.00")
Print joined.Row(1).IsMissing("Team")
```

```text
1
0.20
0.30
True
```

A missing label concealed a credit in the filtered view. Reporting the known rows alone would overstate the subtotal by 10p. This is why the program keeps both tables. A duplicate label key causes Lookup to fail before it can multiply a payment.

### Choose the export for the reader

Use `joined.WriteCsv("all.csv")` for an invariant extract and `joined.WriteDisplayCsv("display.csv")` for a spreadsheet. Both calls write files. Use new paths if earlier exports must be retained. The display writer prefixes risky text with an apostrophe. It preserves the typed negative amount as a number.

A present empty string and a missing field have different CSV spellings. A spreadsheet may collapse the distinction or turn 001 into 1. Keep the original source and specify text columns explicitly in any spreadsheet import.

## Read a publication in batches

ReadBatch returns a table for each batch and Nothing at the end of the file. A size of one forces this small example to cross two boundaries. Each accepted payment enters the running total in source order.

```basic
Import Data

Dim file = "tests/fixtures/m0-data/small.csv"
Dim reader = Data.OpenCsv(file, 1)
Dim amount As Decimal
Dim unpriced = 0
Try
    Dim batch = reader.ReadBatch()
    While batch <> Nothing
        Dim kind = Data.ColumnKind.Decimal
        Dim result = batch.ConvertColumn("Amount", kind)
        For Each value In result.Accepted.DecimalValues("Amount")
            amount += value
        Next
        unpriced += result.Rejected.RowCount
        batch = reader.ReadBatch()
    End While
Finally
    reader.Close()
End Try
Print FormatNumber(amount, "0.00")
Print unpriced
```

```text
0.30
1
```

### Decide when to publish

This example prints only after the read finishes. If a late quoted field is malformed, the read fails and Finally closes the reader. A database application can stage accepted rows and diagnostics under a new revision and make that revision active only after successful end of file. Keep the previous active revision if reading fails.

Keep a dictionary of running Decimal totals and a list of first-seen keys when grouping across batches. Add the individual values in order. Summing batch totals can change a finite-precision calculation.

### Bound the display separately

For a preview, bind `result.Accepted.Preview(0, 10)` to a grid. Compute the subtotal over every accepted row. A preview bounds the work of the control. A CSV reader bounds the input batch. Retaining every batch, keeping every member for drill-down or accumulating unlimited keys can still exhaust memory.

## Notes on the 0.53 candidate

This chapter extends the 0.52 handbook. Chapter 4 introduces function values, Chapter 6 covers forms and Chapter 8 covers spreadsheets. Appendix A.88 onwards describes Decimal, array callbacks and the packaged Data module. The older Number shorthand covers Integer and Double where an entry has no Decimal overload.

### Check the environment

Use the compiler commands, runtime and packaged modules from the same distribution. Confirm that Data is listed as packaged. A compiled program using Decimal needs the updated runtime. Rebuild linked programs when adopting a changed module. Check existing user types for conflicts with Decimal, DataSnapshot and DataCursor.

```sh
geobasic --help
geobasic query-modules
geobasic check review.bas
geobasic run review.bas
geobasic compile review.bas review.blc
geobasic run review.blc
```

Repeat the checks with geobasic-cs to compare the two compilers. Use the same files, working directory and application arguments in each run.

### Author a review form

Start with a read-only table whenever the control needs only headings and values. For an editable business model or shared selection, use typed objects and the existing BindRows, BindItems and property bindings. Give the model a stable key and test selection after reordering and filtering. Use the complete example from the repository root.

```sh
geobasic run examples/data-review/review.bas csv Terminal
geobasic run examples/data-review/review.bas xlsx Terminal
```

Select the 20p item and choose Largest first. The record should follow its new position. Choose Below GBP 0.20 and check that the selection clears. The 30p subtotal and incomplete status should remain.

### Author a reliable import

Keep the input path, sheet and header row explicit. Choose the amount grammar and rounding policy before conversion. Check that accepted and rejected counts reconcile to the source. Exercise missing cells, empty text, zeroes, credits, duplicate keys, a late parse error and an empty result. Only replace the visible table once the replacement has passed validation.

See [the Data contract](0.53-data-contract.md), [the binding guide](0.53-m2-results.md) and [the transformation checks](0.53-m3-results.md).
