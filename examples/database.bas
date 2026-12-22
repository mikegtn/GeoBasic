' Portable database CRUD and typed row mapping using SQLite.
Class Station
    Public Code As String
    Public Name As String?
    Public Platforms As Integer?
End Class

Dim db = New Database("SQLite", "Data Source=:memory:")
db.Open()
Try
    db.ExecuteSql("CREATE TABLE stations (code TEXT PRIMARY KEY NOT NULL, name TEXT, platforms INTEGER)")

    Dim station = New Station()
    station.Code = "BRI"
    station.Name = "Bristol Temple Meads"
    station.Platforms = 13
    Dim saved = New List(Of String)()

    Transaction
        db.Insert("stations", station)
        saved.Add(station.Code)
        Try
            Transaction
                station.Code = "BTH"
                station.Name = "Bath Spa"
                station.Platforms = Nothing
                db.Insert("stations", station)
                saved.Add(station.Code)
                Print "Provisional Bath entry"
                Throw "Discard Bath entry"
            End Transaction
        Catch err
            Print err.Message
        End Try
        Print "Committed " & station.Code
    End Transaction

    Dim query = New DBQuery("stations").OrderBy("code")
    Dim rows = db.Select(Of Station[])(query)
    For Each result In rows
        Print result.Code & " " & ToStr(result.Name)
        Print result.Platforms
    Next result

    Dim missing = New Station()
    missing.Code = "NEW"
    db.Insert("stations", missing)
    Dim raw = db.Select(New DBQuery("stations").WhereNull("name"))
    Print raw[0]["code"].ToStr()
    Print raw[0]["name"].IsNull
    Print saved.Count
Finally
    db.Close()
End Try
