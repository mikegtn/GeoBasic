' Run from the GeoBasic repository root. Select Windows, Tk, GTK or Qt.
Class Station
    Public Name As String
    Public Code As String
    Public Miles As Integer
End Class

Class FormModel
    Public Stations As List(Of Station)
    Public Selection As Integer
    Public Status As String
End Class

Function CreateStation(name As String, code As String, miles As Integer) As Station
    Dim station = New Station()
    station.Name = name
    station.Code = code
    station.Miles = miles
    Return station
End Function

Dim model = New FormModel()
model.Stations = New List(Of Station)()
model.Stations.Add(CreateStation("Bath Spa", "BTH", 106))
model.Stations.Add(CreateStation("Bristol Temple Meads", "BRI", 118))
model.Stations.Add(CreateStation("Weston-super-Mare", "WSM", 137))
model.Selection = -1
model.Status = "Select a station"

Dim window = New UIWindow("Stations", "Native")
window.LoadFile("examples/ui-controls.xml")
window.Find("stations").BindItems(model, "Stations", "Name")
window.Find("choice").BindItems(model, "Stations", "Name")
window.Find("details").BindRows(model, "Stations")
window.Find("stations").Bind(model, "Selection", "SelectedIndex", True)
window.Find("choice").Bind(model, "Selection", "SelectedIndex", True)
window.Find("details").Bind(model, "Selection", "SelectedIndex", True)
window.Find("status").Bind(model, "Status")

Try
    window.Show()
    While window.IsOpen
        Dim event = window.NextEvent()
        If event <> Nothing Then
            If event.Kind = "Change" Then
                If model.Selection >= 0 Then
                    model.Status = model.Stations[model.Selection].Name
                Else
                    model.Status = "Select a station"
                End If
                window.Refresh()
            End If
            If event.Kind = "Click" Then
                If event.Name = "about" Then
                    Print window.ShowDialog("Message", "GeoBasic", "A station form using the shared UI model.")
                End If
                If event.Name = "open" Then
                    Dim path = window.ShowDialog("OpenFile", "Choose a file")
                    If path <> "" Then
                        model.Status = path
                        window.Refresh()
                    End If
                End If
                If event.Name = "quit" Then
                    If window.ShowDialog("Confirm", "Exit", "Close the station form?") = "Yes" Then
                        window.Close()
                    End If
                End If
            End If
        End If
    End While
Finally
    window.Close()
End Try
