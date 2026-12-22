' Supply your service's base URL, then a Bearer token or an empty line.
' The example assumes a GET route named stations/{code} returning station data.
Class StationService Inherits API
    Public Sub New(endpoint As String)
        MyBase.New(endpoint)
    End Sub

    Public Function GetStation(code As String) As HttpResponse
        Return Me.Get("stations/" & code)
    End Function

    Protected Overrides Function Call(method As String, path As String, body As String?, contentType As String?) As HttpResponse
        Me.SetHeader("Accept", "application/json")
        Return MyBase.Call(method, path, body, contentType)
    End Function
End Class

Dim rail = New StationService(ReadLine())
Dim token = ReadLine()
If token.Len() > 0 Then
    rail.AuthType = "Bearer"
    rail.AuthToken = token
End If
Dim station = rail.GetStation("BRI")
Print station.StatusCode
Print station.Body
