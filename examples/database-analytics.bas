' Read the driver name and connection string on separate input lines.
' Run against a dedicated database where station_observations does not exist.
Type RegionalSummary
    Region As String
    Stations As Integer
    TotalPlatforms As Integer?
    MeanPlatforms As Double
End Type

Sub AddStation(db As Database, code As String, region As String, platforms As Integer?)
    Dim row = New Dictionary(Of String,DBValue)()
    row.Add("code", New DBValue(code))
    row.Add("region", New DBValue(region))
    row.Add("platforms", New DBValue(platforms))
    db.Insert("station_observations", row)
End Sub

Dim db = New Database(ReadLine(), ReadLine())
db.Open()
Try
    Dim schema = New DBTable("station_observations").Column("code", "String", False, 8).Column("region", "String").Column("platforms", "Integer?").PrimaryKey("code")
    db.CreateTable(schema)
    Transaction
        AddStation(db, "BRI", "West", 13)
        AddStation(db, "BTH", "West", 2)
        AddStation(db, "PAD", "London", 14)
        AddStation(db, "LST", "London", 18)
        AddStation(db, "YRK", "North", Nothing)
    End Transaction

    Dim observations = New DBQuery("station_observations")
    Dim platforms = New DBExpr("platforms")
    Dim summary = observations.GroupBy("region").ProjectAs("region", "Region").Aggregate("COUNT", "*", "Stations").Aggregate("SUM", "platforms", "TotalPlatforms").Aggregate("AVG", "platforms", "MeanPlatforms").Having(platforms.Aggregate("COUNT").Compare(">", New DBValue(0))).OrderBy(platforms.Aggregate("SUM"), True)
    Dim results = db.Select(Of RegionalSummary[])(summary)
    For Each result In results
        Print result.Region & " " & ToStr(result.Stations) & " stations, mean platforms " & ToStr(result.MeanPlatforms)
    Next result

    Dim largest = observations.Aggregate("MAX", "platforms", "Largest")
    Dim busiest = observations.Where(platforms.Compare("=", New DBExpr(largest))).ProjectAs("code", "Code")
    Print "Largest station " & db.SelectOne(Of String)(busiest)

    Dim selected = platforms.Between(New DBValue(2), New DBValue(13)).Or(platforms.IsNull())
    Print "Selected observations " & ToStr(db.Count(observations.Where(selected)))
Finally
    db.Close()
End Try
