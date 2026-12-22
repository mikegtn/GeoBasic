' Requires an HTTP service at localhost:8080/status; demonstrates explicit dictionary typing.
Sub Complete(response As HttpResponse)
    Print response.StatusCode
    Print response.Body
End Sub

Dim headers As Dictionary(Of String, String) = New Dictionary(Of String, String)()
headers.Add("Accept", "application/json")
Async(HttpRequest("GET", "http://localhost:8080/status", headers) As HttpResponse, Complete)
