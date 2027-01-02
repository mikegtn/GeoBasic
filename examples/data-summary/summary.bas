' Run from the repository root. Select a supplier with the arrow keys.
Import Data

Sub Detail(window As UIWindow, groups As Data.Groups, totals As Data.Table, index As Integer)
    If index < 0 Or index >= totals.RowCount Then
        Return
    End If
    Dim key = totals.Row(index).Text("Supplier")
    Dim entries = groups.Members(index).SortBy("Amount", True)
    Data.BindTable(window.Find("entries"), entries)
    Dim unit = "payments"
    If entries.RowCount = 1 Then
        unit = "payment"
    End If
    window.Find("caption").Text = $"{key} | {entries.RowCount} {unit} | Largest first"
End Sub

Dim args = Arguments()
Dim backend = "Headless"
If args.Length > 0 Then
    backend = args[0]
End If
Dim result = Data.ReadCsv("examples/data-summary/payments.csv").ConvertColumn("Amount", Data.ColumnKind.Decimal)
Dim groups = result.Accepted.GroupBy("Supplier")
Dim totals = groups.Sum("Amount")
Dim window = New UIWindow("Supplier totals", backend)
window.LoadFile("examples/data-summary/summary.xml")
Dim grid = window.Find("totals")
Data.BindTable(grid, totals)
Dim status = $"Accepted GBP {FormatNumber(result.Accepted.Sum("Amount"), "0.00")}"
If result.Rejected.RowCount > 0 Then
    status &= $" | Incomplete | {result.Rejected.RowCount} unpriced"
End If
window.Find("summary").Text = status
Data.BindTable(window.Find("issues"), result.DiagnosticsTable)
If totals.RowCount > 0 Then
    grid.SelectedIndex = 0
    Detail(window, groups, totals, 0)
End If

Try
    window.Show()
    If LCase(window.Backend) = "headless" Then
        Print window.Find("summary").Text
        For i As Integer = 0 To totals.RowCount - 1
            grid.SelectedIndex = i
            Detail(window, groups, totals, grid.SelectedIndex)
            window.Refresh()
            Print window.Find("caption").Text & " | " & CsvCell(grid.Data, i, 1) & " | " & CsvCell(window.Find("entries").Data, 0, 0)
        Next
        Print CsvRows(window.Find("issues").Data)
    Else
        While window.IsOpen
            Dim evt = window.NextEvent()
            If evt = Nothing Then
                Continue While
            End If
            If evt.Kind = "Click" And evt.Name = "close" Then
                Exit While
            End If
            If evt.Kind = "Change" And evt.Name = "totals" Then
                Detail(window, groups, totals, grid.SelectedIndex)
                window.Refresh()
            End If
        End While
    End If
Finally
    window.Close()
End Try
