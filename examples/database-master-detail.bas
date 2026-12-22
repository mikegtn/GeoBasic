' Supply driver, connection string and UI backend on three input lines.
' Use a dedicated sample database. The master_routes and detail_stations tables are retained.
Sub AddRoute(db As Database, id As Integer, routeName As String)
    Dim values = New Dictionary(Of String,DBValue)()
    values.Add("id", New DBValue(id))
    values.Add("name", New DBValue(routeName))
    db.Insert("master_routes", values)
End Sub

Sub AddStation(db As Database, id As Integer, routeId As Integer, stationName As String, platforms As Integer)
    Dim values = New Dictionary(Of String,DBValue)()
    values.Add("id", New DBValue(id))
    values.Add("route_id", New DBValue(routeId))
    values.Add("name", New DBValue(stationName))
    values.Add("platforms", New DBValue(platforms))
    db.Insert("detail_stations", values)
End Sub

Sub SaveStation(editor As UIElement, station As UIElement, platforms As UIElement)
    If Trim(station.Text) = "" Then
        Throw "A station name is required."
    End If
    If ToInt(platforms.Text) < 1 Then
        Throw "At least one platform is required."
    End If
    Transaction
        editor.CommitForm()
    End Transaction
End Sub

Dim db = New Database(ReadLine(), ReadLine())
Dim backend = ReadLine()
db.Open()
Try
    Dim routesSchema = New DBTable("master_routes").Column("id", "Integer").Column("name", "String", False, 80).PrimaryKey("id")
    Dim stationsSchema = New DBTable("detail_stations").Column("id", "Integer").Column("route_id", "Integer").Column("name", "String", False, 80).Column("platforms", "Integer").PrimaryKey("id").ForeignKey("route_id", "master_routes", "id")
    If Not db.TableExists("master_routes") Then
        db.CreateTable(routesSchema)
        Transaction
            AddRoute(db, 1, "Great Western")
            AddRoute(db, 2, "Wessex")
        End Transaction
    End If
    If Not db.TableExists("detail_stations") Then
        db.CreateTable(stationsSchema)
        Transaction
            AddStation(db, 1, 1, "Bath", 2)
            AddStation(db, 2, 1, "Bristol Temple Meads", 13)
            AddStation(db, 10, 2, "Westbury", 3)
        End Transaction
    End If

    Dim window = New UIWindow("Routes and stations", backend)
    window.LoadXml("<Window Width=""680"" Height=""700""><StackPanel><Label Text=""Routes""/><DataGrid Name=""routes"" Height=""110""/><Label Text=""Stations on the selected route""/><DataGrid Name=""stations"" Height=""180""/><StackPanel Name=""editor""><Label Text=""Station ID""/><TextBox Name=""station_id""/><Label Text=""Station name""/><TextBox Name=""station_name""/><Label Text=""Platforms""/><TextBox Name=""platforms""/></StackPanel><StackPanel Orientation=""Horizontal""><Button Name=""add"" Text=""Add station""/><Button Name=""save"" Text=""Save""/><Button Name=""cancel"" Text=""Reload form""/><Button Name=""delete"" Text=""Delete station""/><Button Name=""close"" Text=""Close""/></StackPanel></StackPanel></Window>")
    Dim master = window.Find("routes")
    Dim detail = window.Find("stations")
    Dim editor = window.Find("editor")
    Dim stationId = window.Find("station_id")
    Dim stationName = window.Find("station_name")
    Dim platforms = window.Find("platforms")

    Dim routes = New DBQuery("master_routes").ProjectAs("id", "Id").ProjectAs("name", "Route").OrderBy("id")
    Dim stations = New DBQuery("detail_stations").ProjectAs("id", "Id").ProjectAs("route_id", "RouteId").ProjectAs("name", "Station").ProjectAs("platforms", "Platforms").OrderBy("id")
    master.BindQuery(db, routes)
    detail.BindEditableQuery(db, stations, stationsSchema, Split("Station,Platforms", ","))
    detail.BindDetail(master, Split("Id", ","), Split("route_id", ","))
    Dim fields = New Dictionary(Of String,String)()
    fields.Add("station_id", "Id")
    fields.Add("station_name", "Station")
    fields.Add("platforms", "Platforms")
    editor.BindForm(detail, fields)

    Try
        window.Show()
        master.SelectedIndex = 0
        window.Refresh()
        detail.SelectedIndex = 0
        window.Refresh()

        If UCase(backend) = "HEADLESS" Then
            stationName.Text = "Bath Spa"
            platforms.Text = "3"
            Try
                Transaction
                    editor.CommitForm()
                    Throw "Example rollback"
                End Transaction
            Catch err
                Print err.Message
            End Try
            window.Refresh()
            Print "Retained: " & CsvCell(detail.Data, 0, 2) & " | " & CsvCell(detail.Data, 0, 3)
            SaveStation(editor, stationName, platforms)
            window.Refresh()
            editor.ReloadForm()
            Print "Saved: " & CsvCell(detail.Data, 0, 2) & " | " & CsvCell(detail.Data, 0, 3)

            editor.BeginInsert(detail.ProposeInsert())
            stationId.Text = "3"
            stationName.Text = "Chippenham"
            platforms.Text = "2"
            SaveStation(editor, stationName, platforms)
            window.Refresh()
            editor.ReloadForm()
            Print "Added: " & CsvCell(detail.Data, 2, 2) & " | Route " & CsvCell(detail.Data, 2, 1)

            Transaction
                detail.DeleteRecord(detail.ProposeDelete(2))
            End Transaction
            window.Refresh()
            editor.ReloadForm()
            Print "Rows after delete: " & ToStr(CsvRows(detail.Data))
            master.SelectedIndex = 1
            window.Refresh()
            Print "Wessex: " & CsvCell(detail.Data, 0, 2)
        Else
            While window.IsOpen
                Try
                    Dim item = window.NextEvent()
                    If item <> Nothing Then
                        If item.Kind = "RowInsert" And item.Target = detail Then
                            editor.BeginInsert(item)
                        End If
                        If item.Kind = "RowDelete" And item.Target = detail Then
                            If window.ShowDialog("Confirm", "Delete station", "Delete the selected station?") = "Yes" Then
                                Transaction
                                    detail.DeleteRecord(item)
                                End Transaction
                                window.Refresh()
                                editor.ReloadForm()
                            End If
                        End If
                        If item.Kind = "CellEdit" And item.Target = detail Then
                            Transaction
                                detail.CommitEdit(item)
                            End Transaction
                            window.Refresh()
                        End If
                        If item.Kind = "Click" Then
                            If item.Name = "add" Then
                                editor.BeginInsert(detail.ProposeInsert())
                            End If
                            If item.Name = "save" Then
                                SaveStation(editor, stationName, platforms)
                                window.Refresh()
                                editor.ReloadForm()
                            End If
                            If item.Name = "cancel" Then
                                window.Refresh()
                                editor.ReloadForm()
                            End If
                            If item.Name = "delete" And detail.SelectedIndex >= 0 Then
                                Dim proposal = detail.ProposeDelete(detail.SelectedIndex)
                                If window.ShowDialog("Confirm", "Delete station", "Delete the selected station?") = "Yes" Then
                                    Transaction
                                        detail.DeleteRecord(proposal)
                                    End Transaction
                                    window.Refresh()
                                    editor.ReloadForm()
                                End If
                            End If
                            If item.Name = "close" Then
                                window.Close()
                            End If
                        End If
                    End If
                Catch err
                    window.ShowDialog("Message", "Record operation rejected", err.Message)
                    window.Refresh()
                End Try
            End While
        End If
    Finally
        window.Close()
    End Try
Finally
    db.Close()
End Try
