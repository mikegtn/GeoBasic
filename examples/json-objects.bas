' Map a JSON API response into a typed object graph.
Type Location
    Latitude As Double
    Longitude As Double
End Type

Class Station
    Public Property Name As String
    Public Property Position As Location
    Public Property Platforms As Integer?
End Class

Class SearchResult
    Public Property Stations As List(Of Station)
    Public Property Counts As Dictionary(Of String,Integer)
End Class

Dim json = "{""stations"":[{""name"":""Bath Spa"",""position"":{""latitude"":51.377,""longitude"":-2.357},""platforms"":2}],""counts"":{""found"":1}}"
Dim result = JsonDeserialize(Of SearchResult)(json)

For Each station In result.Stations
    Print station.Name
    Print station.Position.Latitude
    Print station.Platforms
Next station

Print result.Counts["found"]
Print JsonSerialize(result)

' For an HTTP response, pass response.Body to JsonDeserialize(Of SearchResult).
' JsonSerialize(result) produces the body for HttpPost or HttpPut.
