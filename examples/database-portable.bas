' Supply the driver name and connection string on separate input lines.
' Run against a dedicated database where geobasic_stations does not yet exist.
Class Station
    Public Code As String
    Public Name As String?
    Public Platforms As Integer?
End Class

Dim driver = ReadLine()
Dim db = New Database(driver, ReadLine())
db.Open()
Try
    db.ExecuteSql("CREATE TABLE geobasic_stations (code VARCHAR(8) PRIMARY KEY, name VARCHAR(120), platforms BIGINT)")
    Dim station = New Station()
    station.Code = "BRI"
    station.Name = "Bristol Temple Meads"
    station.Platforms = 13

    Transaction
        db.Insert("geobasic_stations", station)
        Try
            Transaction
                station.Code = "BTH"
                station.Name = "Bath Spa"
                db.Insert("geobasic_stations", station)
                Throw "Discard Bath entry"
            End Transaction
        Catch error
            Print error.Message
        End Try
    End Transaction

    Dim query = New DBQuery("geobasic_stations").OrderBy("code")
    Dim stations = db.Select(Of Station[])(query)
    For Each result In stations
        Print result.Code & " " & ToStr(result.Name)
    Next result
    Print db.Count(query)
Finally
    db.Close()
End Try
