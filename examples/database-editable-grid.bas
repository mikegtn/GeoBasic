' Supply the driver, connection string and UI backend on separate input lines.
' Use a dedicated sample database. The editable_stations table is retained.
Sub AddStation(db As Database, id As Integer, station As String, platforms As Integer)
    Dim values = New Dictionary(Of String,DBValue)()
    values.Add("id", New DBValue(id))
    values.Add("station", New DBValue(station))
    values.Add("platforms", New DBValue(platforms))
    db.Insert("editable_stations", values)
End Sub

Sub SaveEdit(grid As UIElement, edit As UIEvent)
    ' Application rules supplement the binding's DBColumn type and length checks.
    If edit.ColumnName = "Station" And Trim(edit.Text) = "" Then
        Throw "A station name is required."
    End If
    If edit.ColumnName = "Platforms" Then
        If ToInt(edit.Text) < 1 Then
            Throw "At least one platform is required."
        End If
    End If
    grid.CommitEdit(edit)
End Sub

Dim db = New Database(ReadLine(), ReadLine())
Dim backend = ReadLine()
db.Open()
Try
    Dim schema = New DBTable("editable_stations").Column("id", "Integer").Column("station", "String", False, 80).Column("platforms", "Integer").PrimaryKey("id")
    If Not db.TableExists("editable_stations") Then
        db.CreateTable(schema)
        Transaction
            AddStation(db, 1, "Bath", 2)
            AddStation(db, 2, "Bristol Temple Meads", 13)
        End Transaction
    End If

    Dim stations = New DBQuery("editable_stations").ProjectAs("id", "Id").ProjectAs("station", "Station").ProjectAs("platforms", "Platforms").OrderBy("id")
    Dim window = New UIWindow("Station editor", backend)
    window.LoadXml("<Window Width=""640"" Height=""360""><StackPanel><Label Text=""Double-click a station or platform cell, or press F2 to edit.""/><DataGrid Name=""stations"" Height=""240""/><Button Name=""quit"" Text=""Close""/></StackPanel></Window>")
    Dim grid = window.Find("stations")
    grid.BindEditableQuery(db, stations, schema, Split("Station,Platforms", ","), Seconds(1))

    Try
        window.Show()
        If UCase(backend) = "HEADLESS" Then
            Dim nameEdit = grid.ProposeEdit(0, 1, "Bath Spa")
            Dim invalidEdit = grid.ProposeEdit(0, 2, "-1")
            Try
                Transaction
                    SaveEdit(grid, nameEdit)
                    SaveEdit(grid, invalidEdit)
                End Transaction
            Catch err
                Print "Rejected: " & err.Message
            End Try
            window.Refresh()
            Print "Retained: " & CsvCell(grid.Data, 0, 1) & " | " & CsvCell(grid.Data, 0, 2)

            Dim validEdit = grid.ProposeEdit(0, 2, "3")
            Transaction
                SaveEdit(grid, nameEdit)
                SaveEdit(grid, validEdit)
            End Transaction
            window.Refresh()
            For row As Integer = 0 To CsvRows(grid.Data) - 1
                Print CsvCell(grid.Data, row, 1) & " | " & CsvCell(grid.Data, row, 2)
            Next row
        Else
            While window.IsOpen
                Try
                    Dim item = window.NextEvent()
                    If item <> Nothing Then
                        If item.Kind = "CellEdit" Then
                            Transaction
                                SaveEdit(grid, item)
                            End Transaction
                            window.Refresh()
                        End If
                        If item.Name = "quit" And item.Kind = "Click" Then
                            window.Close()
                        End If
                    End If
                Catch err
                    window.ShowDialog("Message", "Edit rejected", err.Message)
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
