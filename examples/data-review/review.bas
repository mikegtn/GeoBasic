' From the repository root, try geobasic run examples/data-review/review.bas csv Terminal
Import Data

Const PreviewLimit = 10

Interface IPayment
    ReadOnly Property Key As String
    ReadOnly Property Amount As Decimal
    ReadOnly Property SourceRecord As Integer
    ReadOnly Property Location As String
End Interface

Class Payment Implements IPayment
    Public Property Key As String
    Public Property Amount As Decimal
    Public Property SourceRecord As Integer
    Public Property Location As String

    Public Sub New(row As Data.Row)
        Dim original = row.Raw("Amount")
        Me.Key = row.Text("Key")
        Me.Amount = row.DecimalValue("Amount")
        Me.SourceRecord = original.Record
        Me.Location = $"line {original.FirstLine}"
        If original.Sheet <> "" Then
            Me.Location = original.Sheet & "!" & original.Cell
        End If
    End Sub
End Class

Class Review
    Public Payments As List(Of IPayment)
    Public Selection As Integer
    Public Summary As String
    Public Detail As String
    Public Visible As String
End Class

Function LoadSource(format As String, path As String) As Data.Table
    If format = "csv" Then
        Return Data.ReadCsv(path)
    ElseIf format = "xlsx" Then
        Return Data.ReadExcel(path, "Small", 1)
    End If
    Throw "Choose csv or xlsx."
End Function

Function Summary(accepted As Data.Table, rejected As Integer) As String
    ' Sum all accepted amounts, including rows outside the preview.
    Dim total = accepted.Sum("Amount")
    Dim text = $"Accepted {accepted.RowCount} | GBP {FormatNumber(total, "0.00")} | Rejected {rejected}"
    If rejected > 0 Then
        text &= " | Incomplete"
    End If
    Return text
End Function

Sub UpdateDetail(model As Review)
    model.Detail = "No payment selected"
    If model.Selection >= 0 And model.Selection < model.Payments.Count Then
        Dim item = model.Payments[model.Selection]
        model.Detail = $"Record {item.SourceRecord} | Key {item.Key} | GBP {FormatNumber(item.Amount, "0.00")} | {item.Location}"
    End If
End Sub

Sub SetView(model As Review, page As List(Of IPayment), mode As String)
    ' This review holds one publication and sheet. Its source record identifies a row.
    Dim selectedRecord = -1
    If model.Selection >= 0 And model.Selection < model.Payments.Count Then
        selectedRecord = model.Payments[model.Selection].SourceRecord
    End If

    Dim items = New List(Of IPayment)()
    For Each item In page
        If mode = "below" And item.Amount >= 0.20D Then
            Continue For
        End If
        ' Stable insertion sort on the small preview, never on the entire import.
        Dim position = items.Count
        If mode = "largest" Then
            While position > 0 And items[position - 1].Amount < item.Amount
                position -= 1
            End While
        End If
        items.Insert(position, item)
    Next

    model.Payments = items
    model.Selection = -1
    For i As Integer = 0 To items.Count - 1
        If items[i].SourceRecord = selectedRecord Then
            model.Selection = i
            Exit For
        End If
    Next
    model.Visible = $"Showing {items.Count} of {page.Count} preview payments"
    UpdateDetail(model)
End Sub

Sub ShowSnapshot(window As UIWindow, title As String, source As Data.Table)
    Dim rows = source.Preview(0, PreviewLimit)
    Data.BindTable(window.Find("evidence"), rows)
    window.Find("caption").Text = $"{title} | Showing {rows.RowCount} of {source.RowCount}"
End Sub

Dim args = Arguments()
Dim format = "csv"
Dim backend = "Headless"
If args.Length > 0 Then
    format = LCase(args[0])
End If
If args.Length > 1 Then
    backend = args[1]
End If
Dim path = "tests/fixtures/m0-data/small.csv"
If format = "xlsx" Then
    path = "tests/fixtures/m0-data/tokens-1900.xlsx"
End If
If args.Length > 2 Then
    path = args[2]
End If

Dim source = LoadSource(format, path)
Dim result = source.ConvertColumn("Amount", Data.ColumnKind.Decimal)
Dim preview = result.Accepted.Preview(0, PreviewLimit)
Dim page = New List(Of IPayment)()
For i As Integer = 0 To preview.RowCount - 1
    page.Add(New Payment(preview.Row(i)))
Next

Dim model = New Review()
model.Summary = Summary(result.Accepted, result.Rejected.RowCount)
model.Payments = page
model.Selection = -1
If page.Count > 0 Then
    model.Selection = 0
End If
SetView(model, page, "all")

Dim window = New UIWindow("Payment review", backend)
window.LoadFile("examples/data-review/review.xml")
Dim grid = window.Find("payments")
Dim picker = window.Find("picker")
grid.BindRows(model, "Payments")
picker.BindItems(model, "Payments", "Key")
grid.Bind(model, "Selection", "SelectedIndex", True)
picker.Bind(model, "Selection", "SelectedIndex", True)
window.Find("summary").Bind(model, "Summary")
window.Find("detail").Bind(model, "Detail")
window.Find("visible").Bind(model, "Visible")
ShowSnapshot(window, "Diagnostics", result.DiagnosticsTable)

Try
    window.Show()
    If LCase(window.Backend) = "headless" Then
        Print window.Find("summary").Text
        Print window.Find("visible").Text
        Print window.Find("detail").Text
        Print window.Find("caption").Text
        ShowSnapshot(window, "Accepted rows", result.Accepted)
        window.Refresh()
        Print window.Find("caption").Text

        ' Trace the selection through the same actions as the interactive buttons.
        If page.Count > 1 Then
            model.Selection = 1
            For Each action In Split("largest|below|all", "|")
                SetView(model, page, action)
                window.Refresh()
                Print $"{action} | Grid {grid.SelectedIndex} | Picker {picker.SelectedIndex} | {window.Find("detail").Text}"
            Next
        End If
    Else
        While window.IsOpen
            Dim event = window.NextEvent()
            If event = Nothing Then
                Continue While
            End If
            If event.Kind = "Change" Then
                UpdateDetail(model)
            ElseIf event.Kind = "Click" Then
                Select Case event.Name
                    Case "close"
                        Exit While
                    Case "accepted"
                        ShowSnapshot(window, "Accepted rows", result.Accepted)
                    Case "errors"
                        ShowSnapshot(window, "Diagnostics", result.DiagnosticsTable)
                    Case Else
                        SetView(model, page, event.Name)
                End Select
            End If
            window.Refresh()
        End While
    End If
Finally
    window.Close()
End Try
