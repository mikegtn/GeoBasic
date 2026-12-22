' Supply the driver, connection string and UI backend on separate input lines.
' Use a dedicated sample database. The dashboard_observations table is retained.
Sub AddObservation(db As Database, region As String, platforms As Integer)
    Dim values = New Dictionary(Of String,DBValue)()
    values.Add("region", New DBValue(region))
    values.Add("platforms", New DBValue(platforms))
    db.Insert("dashboard_observations", values)
End Sub

Dim db = New Database(ReadLine(), ReadLine())
Dim backend = ReadLine()
db.Open()
Try
    If Not db.TableExists("dashboard_observations") Then
        Dim schema = New DBTable("dashboard_observations").Column(New DBColumn("id", "Integer").Identity()).Column("region", "String", False, 40).Column("platforms", "Integer").PrimaryKey("id")
        db.CreateTable(schema)
        Transaction
            AddObservation(db, "West", 15)
            AddObservation(db, "London", 32)
            AddObservation(db, "North", 8)
        End Transaction
    End If

    Dim observations = New DBQuery("dashboard_observations")
    Dim totals = observations.GroupBy("region").ProjectAs("region", "Region").Aggregate("COUNT", "*", "Observations").Aggregate("SUM", "platforms", "Platforms")
    Dim ranking = New DBWindow().OrderBy("Platforms", True)
    Dim ranked = New DBQuery("regional_totals").ProjectAs("Region", "Region").ProjectAs("Observations", "Observations").ProjectAs("Platforms", "Platforms").Window("RANK", "*", "Place", ranking)
    Dim dashboard = New DBQuery("ranked_regions").With("regional_totals", totals).With("ranked_regions", ranked).ProjectAs("Region", "Region").ProjectAs("Observations", "Observations").ProjectAs("Platforms", "Platforms").ProjectAs("Place", "Place").OrderBy("Place").OrderBy("Region")

    Dim window = New UIWindow("Station observations by region", backend)
    window.LoadXml("<Window Width=""640"" Height=""420""><StackPanel><Label Text=""Regional platform totals""/><DataGrid Name=""totals"" Height=""300""/><Button Name=""record"" Text=""Record 20 more platforms in the West""/><Button Name=""quit"" Text=""Close""/></StackPanel></Window>")
    Dim grid = window.Find("totals")
    grid.BindQuery(db, dashboard, Seconds(1))

    Try
        window.Show()
        If UCase(backend) = "HEADLESS" Then
            ' Exercise a committed change and its next event-pump refresh.
            Transaction
                AddObservation(db, "West", 20)
            End Transaction
            window.NextEvent(0)
            For row As Integer = 0 To CsvRows(grid.Data) - 1
                Print CsvCell(grid.Data, row, 0) & " | " & CsvCell(grid.Data, row, 1) & " | " & CsvCell(grid.Data, row, 2) & " | " & CsvCell(grid.Data, row, 3)
            Next row
        Else
            While window.IsOpen
                ' The next event pump refreshes committed data and polls for external changes.
                Dim item = window.NextEvent()
                If item <> Nothing Then
                    If item.Name = "record" And item.Kind = "Click" Then
                        Transaction
                            AddObservation(db, "West", 20)
                        End Transaction
                    End If
                    If item.Name = "quit" And item.Kind = "Click" Then
                        window.Close()
                    End If
                End If
            End While
        End If
    Finally
        window.Close()
    End Try
Finally
    db.Close()
End Try
