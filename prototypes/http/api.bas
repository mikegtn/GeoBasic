Function Response(status As Integer, body As JsonValue) As JsonValue
    Dim reply = JsonSet(JsonObject(), "status", JsonFromInt(status))
    Return JsonSet(reply, "body", body)
End Function

Function ErrorResponse(status As Integer, message As String) As JsonValue
    Return Response(status, JsonSet(JsonObject(), "error", JsonFromString(message)))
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
    Case Else
        Print JsonText(ErrorResponse(404, "Route not found"))
End Select
