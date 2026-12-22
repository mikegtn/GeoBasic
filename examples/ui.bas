' Run this example from the GeoBasic repository root.
Class FormModel
    Public Property Station As String
    Public Property Express As Boolean
    Public Property Status As String
End Class

Dim model = New FormModel()
model.Station = "Bath Spa"
model.Status = "Ready"

' Choose "Windows", "Tk", "GTK" or "Qt" to render the same form with that toolkit.
Dim window = New UIWindow("GeoBasic station form", "Native")
window.LoadFile("examples/ui-form.xml")

' Create an additional element programmatically.
Dim save = New UIElement("Button", "save")
save.Text = "Save"
window.Find("form").Add(save)

window.Find("station").Bind(model, "Station", "Text", True)
window.Find("express").Bind(model, "Express", "Checked", True)
window.Find("status").Bind(model, "Status")

Try
    window.Show()
    While window.IsOpen
        Dim event = window.NextEvent()
        If event <> Nothing Then
            If event.Kind = "Click" And event.Name = "save" Then
                model.Status = "Saved " & model.Station
                Print model.Station
                Print model.Express
                window.Refresh()
            End If
        End If
    End While
Finally
    window.Close()
End Try
