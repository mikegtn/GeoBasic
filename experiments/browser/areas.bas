' One program for the two desktop compilers and the reviewed WebAssembly worker.
' The host supplies three JSON strings on stdin from the same committed fixtures.
Import Data
Import "../geo/AreaReports.bas"
Import "../geo/PointChecks.bas"
Import "../geo/PointRelation.bas"

' A point in the detached island identifies B. Keep that identity across
' both reviews. Ambiguous points never allocate or duplicate spending.
Function AreaAt(layer As PointRelation.PreparedLayer, x As Decimal, y As Decimal) As String
    Dim hits = layer.ClassifyAll(x, y)
    Dim found As String = ""
    For i As Integer = 0 To layer.Count - 1
        If hits[i] = PointRelation.Location.Boundary Then
            Return ""
        End If
        If hits[i] = PointRelation.Location.Inside Then
            If found <> "" Then
                Return ""
            End If
            Dim props = JsonGet(layer.Source(i), "properties")
            found = JsonString(JsonGet(props, "authority_code"))
        End If
    Next
    Return found
End Function

Sub Review(window As UIWindow, features As JsonValue, basis As String, selected As String)
    Dim raw = Data.FromCsv(ParseCsv(JsonString(ParseJson(ReadLine()))))
    Dim totals = AreaReports.Attach(features, raw, basis)
    Dim columns = Split("authority_code,amount_pence,coverage_status", ",")
    Dim grid = window.Find("grid")
    Dim ordered = totals.ByFeature.SortBy("amount_pence", True)
    Data.BindTable(grid, ordered.SelectColumns(columns))
    grid.SelectedIndex = -1
    Print basis
    For i As Integer = 0 To ordered.RowCount - 1
        Dim row = ordered.Row(i)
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
            If row.Text("authority_code") = selected Then
                grid.SelectedIndex = i
            End If
        Else
            If pence <> "" Or coverage <> "" Then
                Throw "No observation must remain empty"
            End If
            Print code & " no observation"
        End If
    Next
    window.Refresh()
    If grid.SelectedIndex < 0 Or grid.SelectedText <> selected Then
        Throw "Selected area lost its observation"
    End If
    Dim focus = ordered.Row(grid.SelectedIndex)
    Print "Island " & focus.Text("authority_code") & " row " & ToStr(grid.SelectedIndex + 1) & " " & ToStr(focus.IntegerValue("amount_pence")) & "p " & focus.Text("coverage_status")
    Print $"Mapped {totals.Mapped}p, unmatched {totals.Unmatched}p, input {totals.InputTotal}p"
End Sub

Dim features = JsonGet(ParseJson(JsonString(ParseJson(ReadLine()))), "features")
PointChecks.Run(features)
Dim layer = PointRelation.Prepare(features)
Dim selected = AreaAt(layer, 6.5D, 5.5D)
If selected <> "TEST-B" Or AreaAt(layer, 4D, 2D) <> "" Or AreaAt(layer, 1.5D, 1.5D) <> "" Then
    Throw "Expected a unique island, ambiguous border and empty hole"
End If
Dim window = New UIWindow("Area review", "Headless")
window.LoadXml("<DataGrid Name=""grid""/>")
window.Show()
Review(window, features, "accepted", selected)
Review(window, features, "adjusted", selected)
window.Close()
