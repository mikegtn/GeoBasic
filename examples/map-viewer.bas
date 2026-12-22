' Run from the repository root. Supply Windows, Tk, GTK or Qt on standard input.
' The route is schematic; the OSM basemap is opt-in.
Import Map

Dim view = Map.Create(800, 420)
Dim route = view.AddGeoJson("Route", ParseJson("{""type"":""Feature"",""properties"":{""name"":""Schematic route""},""geometry"":{""type"":""LineString"",""coordinates"":[[-2.5807,51.4491],[-2.48,51.41],[-2.3564,51.3777],[-2.2523,51.3447],[-2.1991,51.2662]]}}"))
route.SetStyle("transparent", "#24687A", 4, 6)
Dim stations = view.LoadGeoJson("Stations", "examples/map-stations.geojson")
stations.SetStyle("#FFFFFF", "#163F55", 3, 7)
stations.SetFeatureStyle(0, "#E6B563", "#163F55", 3, 8)
view.FitLayers()
view.Render()

Dim window = New UIWindow("GeoBasic map", ReadLine())
window.LoadFile("examples/ui-map.xml")
window.Find("drawing").Canvas = view.Canvas
Dim status = window.Find("status")
Try
    window.Show()
    While window.IsOpen
        Dim event = window.NextEvent()
        If event <> Nothing Then
            If event.Kind = "Click" Then
                Try
                    If event.Name = "drawing" And event.X <> Nothing And event.Y <> Nothing Then
                        Dim selected = view.Select(ToInt(event.X), ToInt(event.Y))
                        If selected = Nothing Then
                            status.Text = "No feature selected."
                        Else
                            status.Text = selected.JsonGet("feature").JsonGet("properties").JsonGet("name").JsonString()
                        End If
                    End If
                    If event.Name = "zoomIn" Then
                        view.ZoomBy(1)
                    End If
                    If event.Name = "zoomOut" Then
                        view.ZoomBy(-1)
                    End If
                    If event.Name = "west" Then
                        view.Pan(90, 0)
                    End If
                    If event.Name = "east" Then
                        view.Pan(-90, 0)
                    End If
                    If event.Name = "north" Then
                        view.Pan(0, 90)
                    End If
                    If event.Name = "south" Then
                        view.Pan(0, -90)
                    End If
                    If event.Name = "fit" Then
                        view.FitLayers()
                    End If
                    If event.Name = "stations" Then
                        stations.Visible = Not stations.Visible
                    End If
                    If event.Name = "osm" Then
                        If view.Basemap = "None" Then
                            view.SetBasemap("OSM")
                        Else
                            view.SetBasemap("None")
                        End If
                    End If
                    If event.Name = "export" Then
                        Dim path = window.ShowDialog("SaveFile", "Save Leaflet map", "map.html")
                        If path <> "" Then
                            view.SaveLeaflet(path)
                            status.Text = "Browser map saved."
                        End If
                    End If
                    If event.Name = "close" Then
                        window.Close()
                    End If
                    If window.IsOpen Then
                        view.Render()
                    End If
                Catch problem
                    status.Text = problem.Message
                End Try
                If window.IsOpen Then
                    window.Refresh()
                End If
            End If
        End If
    End While
Finally
    window.Close()
End Try
