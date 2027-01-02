' Exercise the installed Data operations and bind derived tables without
' rebuilding strings in the application. Inputs are supplied by data_module_test.py.
Import Data

Function FailOnCredit(item As Data.Row) As Boolean
    If item.DecimalValue("Amount") < 0D Then
        Throw "credit found"
    End If
    Return True
End Function

Dim prices = Data.ReadCsv("prices.csv").ConvertColumn("Amount", Data.ColumnKind.Decimal).Accepted
Dim labels = Data.ReadCsv("labels.csv")
Dim selected = prices.SelectColumns(Split("Key|Amount|Note", "|")).Rename("Amount", "Cost")
Dim joined = selected.Lookup(labels, "Key", "Code")
If Join(joined.Headings, "|") <> "Key|Cost|Note|Team|Matched" Or joined.RowCount <> 5 Then
    Throw "Lookup changed shape or lost rows"
End If
If joined.Row(0).Raw("Cost").Column <> "Amount" Or joined.Row(0).Raw("Team").Source <> "labels.csv" Then
    Throw "Projection lost original headings or right provenance"
End If
If joined.Row(2).BooleanValue("Matched") Or Not joined.Row(2).IsMissing("Team") Or joined.Row(2).Text("Note") <> "" Then
    Throw "Unknown key or present empty string"
End If
If Not joined.Row(3).BooleanValue("Matched") Or joined.Row(3).Text("Team") <> "South" Then
    Throw "Repeated left key"
End If
Dim groups = joined.GroupBy("Team")
Dim counts = groups.Count()
Dim totals = groups.Sum("Cost")
If groups.GroupCount <> 3 Or counts.Row(0).Text("Team") <> "South" Or counts.Row(0).IntegerValue("Count") <> 2 Then
    Throw "Groups must use first encounter order"
End If
If totals.Row(0).DecimalValue("Cost") <> 0.20D Or totals.Row(1).DecimalValue("Cost") <> -2.50D Or totals.Row(2).DecimalValue("Cost") <> 0.50D Then
    Throw "Wrong group total"
End If
If Not totals.Row(2).IsMissing("Team") Or groups.Members(2).Row(1).Raw("Key").Record <> 5 Or groups.Members(0).Row(1).Raw("Key").Record <> 4 Then
    Throw "Missing keys or member order"
End If

Dim minimum = 0.10D
Dim above = Function(item) Captures(minimum As Decimal) As Data.RowPredicate
    Return item.DecimalValue("Cost") >= minimum
End Function
minimum = 0.50D
Dim positive = joined.Filter(above)
If positive.RowCount <> 4 Or positive.Sum("Cost") <> 0.70D Or joined.RowCount <> 5 Then
    Throw "Predicate captured the wrong threshold or changed its input"
End If
Dim thrown = False
Try
    Dim unused = prices.Filter(AddressOf FailOnCredit As Data.RowPredicate)
Catch err As Exception
    thrown = InStr(err.Message, "credit found") > 0
End Try
If Not thrown Or prices.RowCount <> 5 Then
    Throw "Predicate failure did not escape intact"
End If

Dim largest = joined.SortBy("Cost", True)
If largest.Row(0).Raw("Key").Record <> 5 Or largest.Row(2).Raw("Key").Record <> 1 Or largest.Row(3).Raw("Key").Record <> 4 Then
    Throw "Sort must be numeric, descending and stable"
End If
Dim ordered = joined.SortBy("Team", False)
Dim reversed = joined.SortBy("Team", True)
If ordered.Row(0).Text("Team") <> "North" Or reversed.Row(0).Text("Team") <> "South" Or reversed.Row(1).Raw("Key").Record <> 4 Then
    Throw "Ordinal text sort or tie order"
End If
If Not ordered.Row(3).IsMissing("Team") Or Not reversed.Row(3).IsMissing("Team") Or reversed.Row(4).Raw("Key").Record <> 5 Then
    Throw "Missing keys must be last in both directions"
End If
Dim second = joined.SelectColumns(Split("Key|Team", "|")).Lookup(Data.ReadCsv("teams.csv"), "Team", "Name")
If second.Row(2).BooleanValue("Matched") Or Not second.Row(2).IsMissing("Region") Then
    Throw "A missing left key must retain its row"
End If

Dim window = New UIWindow("Summary", "Headless")
window.LoadXml("<DataGrid Name=""entries""/>")
Dim grid = window.Find("entries")
Try
    Data.BindTable(grid, totals)
    window.Show()
    If CsvCell(grid.Data, 0, 1) <> "0.20" Or CsvRows(grid.Data) <> 3 Then
        Throw "Group totals are not bindable"
    End If
    Data.BindTable(grid, groups.Members(0).SortBy("Key", True))
    window.Refresh()
    If CsvRows(grid.Data) <> 2 Or CsvColumns(grid.Data) <> 5 Or grid.Columns[1] <> "Cost" Then
        Throw "Drill-down lost columns or rows"
    End If
Finally
    window.Close()
End Try
joined.WriteCsv("machine.csv")
joined.WriteDisplayCsv("display.csv")
Data.ReadCsv("risk.csv").WriteDisplayCsv("safe.csv")
If joined.Row(0).Text("Note") <> "=1+1" Or joined.Row(1).DecimalValue("Cost") <> -2.50D Then
    Throw "Display escaping changed the evidence"
End If
Print "PASS transforms, summary binding and exports"
