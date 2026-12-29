Function Response(status As Integer, body As JsonValue) As JsonValue
    Dim reply = JsonSet(JsonObject(), "status", JsonFromInt(status))
    Return JsonSet(reply, "body", body)
End Function

Function ErrorResponse(status As Integer, message As String) As JsonValue
    Return Response(status, JsonSet(JsonObject(), "error", JsonFromString(message)))
End Function

Interface GreetingHandler
    Function Greet(name As String, subject As String) As JsonValue
End Interface

Class DefaultGreetingHandler Implements GreetingHandler
    Public Function Greet(name As String, subject As String) As JsonValue
        Dim body = JsonSet(JsonObject(), "message", JsonFromString("Hello, " & name & "!"))
        Return JsonSet(body, "subject", JsonFromString(subject))
    End Function
End Class

Function HandleGreeting(request As JsonValue, handler As GreetingHandler) As JsonValue
    ' The host authorises this route and supplies the verified identity separately from the body.
    Dim subject As String
    Try
        Dim identity = JsonGet(request, "identity")
        subject = JsonString(JsonGet(identity, "subject"))
        If subject = "" Or JsonKind(JsonGet(identity, "scopes")) <> "Array" Then
            Throw "Invalid host identity."
        End If
    Catch problem
        Return ErrorResponse(500, "The verified identity is unavailable.")
    End Try

    Dim name As String
    Try
        Dim body = ParseJson(JsonString(JsonGet(request, "body")))
        name = JsonString(JsonGet(body, "name"))
        If Trim(name) = "" Then
            Throw "A name is required."
        End If
    Catch problem
        Return ErrorResponse(400, "The request body must be a JSON object with a non-blank string name.")
    End Try

    Return Response(200, handler.Greet(name, subject))
End Function

Dim request = ParseJson(ReadLine())
Dim method = JsonString(JsonGet(request, "method"))
Dim path = JsonString(JsonGet(request, "path"))

Select Case method & " " & path
    Case "GET /health"
        Print JsonText(Response(200, JsonSet(JsonObject(), "status", JsonFromString("ok"))))
    Case "POST /echo"
        Try
            Dim body = ParseJson(JsonString(JsonGet(request, "body")))
            Print JsonText(Response(200, body))
        Catch problem
            Print JsonText(ErrorResponse(400, "The request body is not valid JSON."))
        End Try
    Case "POST /v1/greeting"
        Dim handler As GreetingHandler = New DefaultGreetingHandler()
        Print JsonText(HandleGreeting(request, handler))
    Case Else
        Print JsonText(ErrorResponse(404, "Route not found"))
End Select
