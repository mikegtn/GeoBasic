Import HttpApi
Import Xml

Function Page(query As JsonValue, subject As String) As JsonValue
    Dim names = HttpApi.QueryValues(query, "service")
    If names.Length = 0 Then
        Return HttpApi.ErrorResponse(400, "Missing service.")
    End If
    If names[0] = "bad" Then
        Dim reply = HttpApi.HtmlResponse(200, "invalid")
        Return JsonSet(reply, "body", JsonObject())
    End If
    Dim page = Xml.Parse("<html><body><p id=""test""/></body></html>")
    Dim result = Xml.FindById(page.Root, "test")
    result.SetText(subject & "|" & Join(names, "|"))
    Return HttpApi.HtmlResponse(200, Xml.RenderHtml(page))
End Function

Function Normal(input As JsonValue, subject As String) As JsonValue
    Return HttpApi.Response(200, JsonFromString("<p>JSON</p>"))
End Function

Function Wrong(input As JsonValue, subject As String) As JsonValue
    Return HttpApi.HtmlResponse(200, "<p>wrong route</p>")
End Function

Dim app = New HttpApi.Router()
app.MapPage("/page", AddressOf Page As HttpApi.Handler)
app.MapProtectedPage("/private", "greeting:read", AddressOf Page As HttpApi.Handler)
app.Map("GET", "/json", AddressOf Normal As HttpApi.Handler)
app.Map("GET", "/wrong", AddressOf Wrong As HttpApi.Handler)
Print JsonText(app.Dispatch(ParseJson(ReadLine())))
