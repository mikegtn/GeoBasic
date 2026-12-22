' Supply a driver name and connection string on separate input lines.
' Use a dedicated database without other GeoBasic migration history.
Type StationSummary
    Code As String
    StationName As String
    OperatorName As String?
End Type

Dim db = New Database(ReadLine(), ReadLine())
db.Open()
Try
    Dim operators = New DBTable("operators").Column("id", "Integer").Column("name", "String").PrimaryKey("id")
    Dim stations = New DBTable("stations").Column("code", "String", False, 8).Column("name", "String").Column("operator_id", "Integer?").PrimaryKey("code").ForeignKey("operator_id", "operators", "id", "SetNull")
    Dim initial = New DBMigration(1, "regional railway schema").CreateTable(operators).CreateTable(stations).CreateIndex("stations", "stations_operator_ix", "operator_id")
    Print db.Migrate(initial)
    Print db.Migrate(New DBMigration(2, "station platforms").AddColumn("stations", New DBColumn("platforms", "Integer?")))
    Print db.SchemaVersion()

    Dim code = New DBQuery("stations").Where("code", "=", New DBValue("BRI"))
    If Not db.Exists(code) Then
        Transaction
            Dim company = New Dictionary(Of String,DBValue)()
            company.Add("id", New DBValue(1))
            company.Add("name", New DBValue("Great Western Railway"))
            db.Insert("operators", company)

            Dim station = New Dictionary(Of String,DBValue)()
            station.Add("code", New DBValue("BRI"))
            station.Add("name", New DBValue("Bristol Temple Meads"))
            station.Add("operator_id", New DBValue(1))
            station.Add("platforms", New DBValue(13))
            db.Insert("stations", station)
            station["code"] = New DBValue("BTH")
            station["name"] = New DBValue("Bath Spa")
            station["operator_id"] = New DBValue(Nothing)
            station["platforms"] = New DBValue(2)
            db.Insert("stations", station)
        End Transaction
    End If

    Dim query = New DBQuery("stations").Alias("s").LeftJoin("operators", "o", "s.operator_id", "o.id").ProjectAs("s.code", "Code").ProjectAs("s.name", "StationName").ProjectAs("o.name", "OperatorName").OrderBy("s.code")
    Dim rows = db.Select(Of StationSummary[])(query)
    For Each station In rows
        Print station.Code & " " & station.StationName & " " & ToStr(station.OperatorName)
    Next station
Finally
    db.Close()
End Try
