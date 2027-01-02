# The GeoBook 0.53 • Appendix A additions

**Candidate technical reference** · [Chapter 16](GeoBook-0.53.md) · [Module source](../src/GeoBasic.Cli/modules/Data.bas)

## A.88 Decimal values

Decimal stores a sign, a 96-bit coefficient and a scale from 0 to 28. The largest absolute value is 79228162514264337593543950335. An uninitialised Decimal is zero. The nullable type Decimal? can hold Nothing.

| Syntax and result | Behaviour |
| --- | --- |
| `12D`, `0.10d` | Use ASCII digits with an optional point between digits. Apply the sign as a unary operator. The suffix distinguishes Decimal from Integer and Double. |
| `ToDecimal(String) → Decimal` | Optional leading sign, digits and optional fractional part. Omit the suffix. Whitespace, grouping, currency, exponents and excess precision fail. Trailing zeroes count towards scale. |
| `ToDecimal(Integer) → Decimal` | Exact. An Integer can also widen implicitly to Decimal. |
| `ToDecimal(Decimal?) → Decimal` | Unwrap the value. Nothing raises an error. |
| `ValueOr(Decimal?, Decimal) → Decimal` | Use the fallback for Nothing. Both arguments are evaluated. |
| `ToInt(Decimal) → Integer` | Truncate towards zero. A result outside the signed 64-bit range fails. |
| `ToDbl(Decimal) → Double` | Explicit conversion. Precision can be lost. |
| `Round(Decimal [, Integer]) → Decimal` | Round to 0 through 28 fractional places, default zero. Ties go to the even neighbour. |
| `ToStr(Decimal) → String` | Invariant fixed-point text retaining the stored scale. Print and interpolation use the same representation. |
| `FormatNumber(Decimal, String) → String` | Apply the display pattern. Fixed-place display rounds a midpoint away from zero. The underlying value stays unchanged. |

### Operators

Use +, -, * and / with a Decimal and either a Decimal or an Integer. A Decimal and a Double cannot mix implicitly. Integer-only expressions keep their earlier meanings. Decimal arithmetic has finite precision. Overflow and division by zero fail. Numeric comparisons ignore trailing fractional zeroes.

```basic
Print 0.10D + 0.20D = 0.30D
Print Round(1.005D, 2)
Print FormatNumber(1.005D, "0.00")
```

```text
True
1.00
1.01
```

## A.89 Array callbacks and totals

In these signatures, items is a T array. The predicate p is a named delegate taking one T and returning Boolean. The transformation f accepts one T and returns an allowed array element type U. Use the exact parameter type. The letters describe the signature.

| Function and receiver form | Result |
| --- | --- |
| `ArrayFilter(items, p)` or `items.Filter(p)` | Fresh T array containing the elements for which p returned True, in input order. |
| `ArrayMap(items, f)` or `items.Map(f)` | Fresh U array in input order. An empty result keeps its declared element type. |
| `ArrayAny(items, p)` or `items.Any(p)` | Boolean. Stop on the first True. Empty gives False. |
| `ArrayAll(items, p)` or `items.All(p)` | Boolean. Stop on the first False. Empty gives True. |
| `Sum(values)` or `values.Sum()` | For a Decimal array, return the checked Decimal total in input order. Empty gives zero. |
| `Average(values)` or `values.Average()` | For a Decimal array, divide the checked total by the element count. Empty raises an error. |
| `ArraySort(values)` or `values.Sort()` | For a Decimal array, return an ascending sorted copy. Equal values retain their order. |

### Passing a function

```basic
Delegate Function Test(value As Decimal) As Boolean

Function Credit(value As Decimal) As Boolean
    Return value < 0D
End Function

Dim values = New Decimal[2]
values[0] = 2.00D
values[1] = -0.15D
Dim isCredit = AddressOf Credit As Test
Print values.Any(isCredit)
Print values.All(isCredit)
Print values.Filter(isCredit).Sum()
```

```text
True
False
-0.15
```

The input and callback are evaluated once. A missing array or callback fails even for an empty sequence. Callback traversal uses a snapshot. Records are copied and object references are shared. Exceptions leave the operation through the normal handler. Use ToArray() to start from a list.

## A.90 Input and source cells

Write `Import Data` once. The signatures in A.90 to A.93 use module-local type names. Qualify those types with Data in application declarations. Header names match exactly and must be distinct and non-empty. A table row index starts at zero. Source records, physical lines and worksheet rows start at one.

| Entry point | Meaning |
| --- | --- |
| `Data.ReadCsv(path As String) → Table` | Read a bounded UTF-8 snapshot. An initial BOM is permitted. The first logical record supplies headings. Quoted line breaks and leading zeroes survive. |
| `Data.FromCsv(source As CsvTable) → Table` | Use the first row as headings. Positions are logical in-memory positions. Physical file locations are unavailable. |
| `Data.ReadExcel(path As String, sheet As String, headerRow As Integer) → Table` | Select an XLSX sheet by exact name and a positive header row. Wholly absent rows are skipped. Source row numbers survive. Populated cells beyond the header width fail. |
| `Data.OpenCsv(path As String, batchSize As Integer) → CsvReader` | Validate the header and positive batch size. A later malformed record can still fail the read. |
| `CsvReader.ReadBatch() → Table` | Return at most batchSize records, then Nothing at end of file. Earlier batches remain valid. Reading a closed reader fails. |
| `CsvReader.Close()` | Close in Finally. Repeated calls are safe. |

### RawCell properties

Call `row.Raw("Amount")` for the original cell in a source column. Conversion and renaming preserve the original heading. A computed total has no single source cell. Use group members to find its inputs.

| Property and type | Meaning |
| --- | --- |
| `Source, Sheet, Column As String` | Source path, worksheet name and original heading. CSV has no worksheet name. |
| `Record As Integer` | Logical data record, excluding the header. |
| `FirstLine, LastLine As Integer` | Physical lines spanned by a CSV field's record, or the worksheet row. |
| `Cell As String` | A1 worksheet address. Empty for CSV. |
| `Kind As CellKind` | Missing, Text, Number, Boolean, Date, Formula or Error. |
| `Raw As String` | Decoded text, stored number spelling, formula text without the opening equals sign or error. Missing also uses empty text. Check Kind. |
| `Date1904 As Boolean` | True for a workbook using the 1904 date system. |

## A.91 Tables, rows and conversion

A Table holds an immutable snapshot. Each column argument below is a String. Use the accessor that matches the converted column. A missing value or the wrong type raises an error.

| Member | Result |
| --- | --- |
| `Table.RowCount → Integer` | Number of data rows, excluding headings. |
| `Table.Row(index As Integer) → Row` | Row at a zero-based position in this snapshot. |
| `Table.Preview(offset As Integer, limit As Integer) → Table` | Non-negative offset, positive limit. A page beyond the end retains headings. |
| `Row.Raw(column) → RawCell` | Original source evidence, where available. |
| `Row.IsMissing(column) → Boolean` | Distinguish a missing field from an empty string or zero. |
| `Row.Text(column) → String` | Read a text value. |
| `Row.IntegerValue(column) → Integer` | Read a signed whole number. |
| `Row.DecimalValue(column) → Decimal` | Read a Decimal without a Double conversion. |
| `Row.BooleanValue(column) → Boolean` | Read a Boolean. |
| `Row.DateValue(column) → DateTime` | Read a converted date or time. |

### Convert one column

```text
Table.ConvertColumn(name As String, kind As Data.ColumnKind) → Data.Conversion
```

Conversion examines the original token. String permits present empty text. Integer accepts signed invariant whole numbers. Decimal accepts the grammar in A.88. Numeric XLSX tokens can also use exponents. Boolean accepts True and False without regard to case. DateTime accepts ISO text or a valid integral worksheet serial. The fictitious 29 February 1900 fails. Formulae and error cells fail even with cached results.

| Conversion member | Contents |
| --- | --- |
| `Accepted → Table` | Successful rows with the converted column typed. |
| `Rejected → Table` and `DiagnosticsTable → Table` | Diagnostic projection with one row per failed record for this conversion. |
| `RejectedRow(index As Integer) → Row` | Original row behind the zero-based rejection index. |
| `Diagnostics → Diagnostic[]` | Copy of the diagnostic records in source order. |

Diagnostic has the String fields Source, Sheet, Cell, Column, Raw and Code and the Integer fields Record, FirstLine and LastLine. Typical codes include missing, empty, invalid_decimal, overflow, formula and cell_error. A structural file error fails the read.

## A.92 Transformations and groups

The operations in this section leave the input table intact. Column names use ordinal spelling. Unknown names and conflicting output headings fail.

| Table member | Result |
| --- | --- |
| `SelectColumns(names As String[]) → Table` | Project the requested columns in the specified order. |
| `Rename(oldName As String, newName As String) → Table` | Replace a heading. Raw source columns retain their original names. |
| `Filter(predicate As RowPredicate) → Table` | Keep rows where the callback returns True, in input order. A missing callback or a thrown error fails the operation. |
| `SortBy(name As String, descending As Boolean) → Table` | Stable typed sort. Strings compare ordinally. Missing values come last in either direction. |
| `Lookup(other As Table, leftKey As String, rightKey As String) → Table` | Match one key of the same type. The right key must be present and unique. Append the other table's non-key columns and a Boolean Matched field. Every left row survives. |
| `DecimalValues(name As String) → Decimal[]` | Read present Decimal values in row order. |
| `Sum(name As String) → Decimal` | Total a present Decimal column in row order. An empty column totals zero. |
| `GroupBy(name As String) → Groups` | Use first-seen key order and one group for missing keys. |

```text
Delegate Function Data.RowPredicate(item As Data.Row) As Boolean
```

### Groups

| Groups member | Result |
| --- | --- |
| `GroupCount → Integer` | Number of distinct groups. |
| `Members(index As Integer) → Table` | Rows in one zero-based group in their original order within the input. |
| `Count() → Table` | Key and Integer Count. A key named Count would collide. |
| `Sum(column As String) → Table` | Key and same-named Decimal total. Use a separate Decimal column. Missing amounts and overflow fail. |

When a lookup fails to find a key, Matched is False and the appended values are missing. Resolve those rows before treating a subtotal as complete. A subsequent lookup may require renaming Matched to avoid a collision.

## A.93 Direct binding and CSV output

The read-only ITableView interface supplies a matching pair of headings and cells. Data.Table implements it. A custom view may also implement the interface. Cells are a display projection. Keep the typed rows for calculations.

```text
Data.BindTable(grid As UIElement, view As Data.ITableView)
Data.ITableView.Headings → String[]
Data.ITableView.Cells → CsvTable
```

### Change the display

| Action | Effect |
| --- | --- |
| `Data.BindTable(grid, view)` | Read the view once. Replace Columns and Data together. The binding owns both grid properties. |
| `window.Refresh()` | Redraw the current state. A refresh does not reopen the file or fetch a new table. |
| `Data.BindTable(grid, nextView)` | Validate and install the replacement. A different table clears the ordinary grid selection. A separate SelectedIndex binding remains under model control. |
| `grid.Unbind("Data")` or `grid.Unbind("Columns")` | Release both properties. The current values remain visible. |

The control validates the headings, row width and display cells. An existing query binding conflicts with this binding. Detach the query before switching roles. If a replacement fails, the old data and selection survive. For two controls that share a selection, see the model bindings in Chapter 16 and the payment review example.

### Write a CSV file

| Table procedure | Output |
| --- | --- |
| `WriteCsv(path As String)` | Invariant extract. A missing value is an unquoted empty field. A present empty string is written as two quotation marks. |
| `WriteDisplayCsv(path As String)` | Spreadsheet presentation. Prefix potentially active text and headings with an apostrophe. A typed negative amount retains its sign and numeric spelling. |

Both writers use UTF-8 without a BOM and terminate records with CRLF, including the last record. They quote fields containing commas, quotation marks or line breaks and double embedded quotation marks.

Display protection covers tab, carriage return and line feed, and the characters =, +, - and @ after leading whitespace. The display file can differ from the evidence. Keep the invariant extract separate and retain the source file for review.
