' Enter the absolute HTTP or HTTPS URL of a service when prompted.
Sub ShowResponse(response As HttpResponse)
    Print "HTTP " & ToStr(response.StatusCode) & " " & response.ReasonPhrase
    For Each value In response.HeaderValues("Content-Type")
        Print value
    Next value
    Print response.Body
End Sub

Print "URL:"
Dim url = ReadLine()
Dim headers = New Dictionary(Of String,String)()
headers.Add("Accept", "application/json")

' For a service using Bearer authentication, add its token to the headers.
' headers.Add("Authorization", HttpBearerAuth(ReadLine()))

Async(HttpRequest("GET", url, headers) As HttpResponse, ShowResponse)
Print "Request scheduled"
