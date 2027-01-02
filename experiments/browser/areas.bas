' One program for the two desktop compilers and the reviewed WebAssembly worker.
' The host supplies three JSON strings on stdin from the same committed fixtures.
Import Data
Import "../geo/AreaReports.bas"
Import "../geo/PointChecks.bas"

Sub Review(grid As UIElement, features As JsonValue, basis As String)
    Dim raw = Data.FromCsv(ParseCsv(JsonString(ParseJson(ReadLine()))))
    Dim totals = AreaReports.Attach(features, raw, basis)
    Dim columns = Split("authority_code,amount_pence,coverage_status", ",")
    Data.BindTable(grid, totals.ByFeature.SelectColumns(columns))
    Print basis
    For i As Integer = 0 To totals.ByFeature.RowCount - 1
        Dim row = totals.ByFeature.Row(i)
        Dim code = CsvCell(grid.Data, i, 0)
        Dim pence = CsvCell(grid.Data, i, 1)
        Dim coverage = CsvCell(grid.Data, i, 2)
        If code <> row.Text("authority_code") Then
            Throw "Area identity changed during binding"
        End If
        If row.BooleanValue("Matched") Then
            If pence <> ToStr(row.IntegerValue("amount_pence")) Or coverage <> row.Text("coverage_status") Then
                Throw "Grid lost a reported amount or its coverage"
            End If
            Print code & " " & pence & " " & coverage
        Else
            If pence <> "" Or coverage <> "" Then
                Throw "No observation must remain empty"
            End If
            Print code & " no observation"
        End If
    Next
    Print $"Mapped {totals.Mapped}p, unmatched {totals.Unmatched}p, input {totals.InputTotal}p"
End Sub

Dim features = JsonGet(ParseJson(JsonString(ParseJson(ReadLine()))), "features")
PointChecks.Run(features)
Dim window = New UIWindow("Area review", "Headless")
window.LoadXml("<DataGrid Name=""grid""/>")
Dim grid = window.Find("grid")
Review(grid, features, "accepted")
Review(grid, features, "adjusted")
window.Close()
