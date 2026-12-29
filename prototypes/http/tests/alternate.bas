Import "../HttpApi.bas"

Function WhoAmI(input As JsonValue, subject As String) As JsonValue
    Return HttpApi.Response(200, JsonSet(JsonObject(), "caller", JsonFromString(subject)))
End Function

Function Overflow(input As JsonValue, subject As String) As JsonValue
    For item As Integer = 1 To 10000
        Print "Simulated handler diagnostics that exceed the output limit."
    Next item
    Return HttpApi.Response(200, JsonNull())
End Function

Dim app = New HttpApi.Router()
Dim who = AddressOf WhoAmI As HttpApi.Handler
app.Map("POST", "/identity", who)
app.MapProtected("GET", "/identity", "identity:read", who)
app.Map("GET", "/overflow", AddressOf Overflow As HttpApi.Handler)
Dim schema = ParseJson("{""type"":""object"",""additionalProperties"":false}")
app.Tool("who_am_i", "Return the authenticated caller.", schema, who)
Print JsonText(app.Dispatch(ParseJson(ReadLine())))
