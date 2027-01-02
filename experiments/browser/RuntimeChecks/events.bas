' The restricted runtime receives one event per run of this reviewed form.
Import Data

Class SelectionModel
    Public Position As Integer
End Class

Dim test = ReadLine()
Dim backend = "Browser"
If test = "headless" Then
    backend = "Headless"
End If
Dim window = New UIWindow("Adapter test", backend)
Dim markup = "<StackPanel Name=""wrap""><Canvas Name=""surface"" Width=""40"" Height=""30""/><Button Name=""go"" Text=""Go""/><DataGrid Name=""rows""/></StackPanel>"
window.LoadXml(markup)
Dim grid = window.Find("rows")
Dim source = Data.FromCsv(ParseCsv("Code,Pence" & CharFromCode(10) & "001,800" & CharFromCode(10) & "002,15"))
Dim rows = source.ConvertColumn("Pence", Data.ColumnKind.Integer).Accepted
Data.BindTable(grid, rows)
Dim model = New SelectionModel()
model.Position = -1
grid.Bind(model, "Position", "SelectedIndex", True)
If test = "hidden" Then
    window.Find("wrap").Visible = False
ElseIf test = "disabled" Then
    grid.Enabled = False
End If
window.Show()
If test = "replace" Then
    window.LoadXml(markup)
ElseIf test = "rebind" Then
    Data.BindTable(grid, rows.SortBy("Pence", False))
ElseIf test = "same cells" Then
    Data.BindTable(grid, rows)
ElseIf test = "disable" Then
    window.Find("wrap").Enabled = False
ElseIf test = "resize" Then
    window.Find("surface").Width = 45
ElseIf test = "wait" Then
    Dim blocked = window.NextEvent(1)
End If
Dim evt = window.NextEvent(0)
If evt = Nothing Then
    Print "empty"
ElseIf evt.Kind = "Change" Then
    If evt.Name <> "rows" Or evt.Target.Name <> "rows" Or model.Position <> evt.SelectedIndex Then
        Throw "Selection binding lost the event"
    End If
    Dim item = rows.Row(model.Position)
    Print item.Text("Code") & " " & ToStr(item.IntegerValue("Pence") + 1)
ElseIf evt.Name = "surface" Then
    Print ToStr(ToInt(evt.X)) & "," & ToStr(ToInt(evt.Y))
Else
    Print evt.Kind & " " & evt.Target.Name
End If
If test = "duplicate" Then
    Dim second = window.NextEvent(0)
End If
window.Refresh()
window.Close()
