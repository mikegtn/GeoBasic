' A fixed, in-memory payment review. No filesystem, network or native window.
Import Data

Dim newline = CharFromCode(10)
Dim inputTable = Data.FromCsv(ParseCsv("Key,Amount" & newline & "001,0.10" & newline & "001,0.20" & newline & "002,TBC"))
Dim result = inputTable.ConvertColumn("Amount", Data.ColumnKind.Decimal)
Dim summary = result.Accepted.GroupBy("Key").Sum("Amount")
Dim window = New UIWindow("Local review", "Headless")
window.LoadXml("<DataGrid Name=""grid""/>")
Dim grid = window.Find("grid")
Data.BindTable(grid, summary)
Print CsvCell(grid.Data, 0, 0) & " " & CsvCell(grid.Data, 0, 1)
Data.BindTable(grid, result.DiagnosticsTable)
Print CsvCell(grid.Data, 0, 2) & " " & CsvCell(grid.Data, 0, 7) & " " & CsvCell(grid.Data, 0, 8)
window.Close()
