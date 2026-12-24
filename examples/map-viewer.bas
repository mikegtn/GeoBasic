' Run from the repository root. Supply Windows, Tk, GTK or Qt on standard input.
' Scroll over the map to zoom around the pointer. The OSM basemap is opt-in.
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
Dim drawing = window.Find("drawing")
drawing.Canvas = view.Canvas
drawing.TrackInput = True
Dim status = window.Find("status")
Try
    window.Show()
    While window.IsOpen
        Dim event = window.NextEvent()
        If event <> Nothing Then
            Dim scrollZoom = event.Kind = "Scroll" And event.Name = "drawing" And event.X <> Nothing And event.Y <> Nothing And event.DeltaY <> 0
            If event.Kind = "Click" Or scrollZoom Then
                Try
                    If scrollZoom Then
                        view.ZoomBy(event.DeltaY, ToInt(event.X), ToInt(event.Y))
                        status.Text = "Zoom " & ToStr(view.Zoom)
                    Else
                        Select Case event.Name
                            Case "drawing"
                                If event.X <> Nothing And event.Y <> Nothing Then
                                    Dim selected = view.Select(ToInt(event.X), ToInt(event.Y))
                                    If selected = Nothing Then
                                        status.Text = "No feature selected."
                                    Else
                                        status.Text = selected.JsonGet("feature").JsonGet("properties").JsonGet("name").JsonString()
                                    End If
                                End If
                            Case "zoomIn"
                                view.ZoomBy(1)
                            Case "zoomOut"
                                view.ZoomBy(-1)
                            Case "west"
                                view.Pan(90, 0)
                            Case "east"
                                view.Pan(-90, 0)
                            Case "north"
                                view.Pan(0, 90)
                            Case "south"
                                view.Pan(0, -90)
                            Case "fit"
                                view.FitLayers()
                            Case "stations"
                                stations.Visible = Not stations.Visible
                            Case "osm"
                                If view.Basemap = "None" Then
                                    view.SetBasemap("OSM")
                                Else
                                    view.SetBasemap("None")
                                End If
                            Case "export"
                                Dim path = window.ShowDialog("SaveFile", "Save Leaflet map", "map.html")
                                If path <> "" Then
                                    view.SaveLeaflet(path)
                                    status.Text = "Browser map saved."
                                End If
                            Case "close"
                                window.Close()
                        End Select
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
