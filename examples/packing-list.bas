' A second use of the same browser helper. Open /packing after starting geobasic serve.
Import HttpApi
Import Xml

Function Items() As String[]
    Return Split("Water bottle|Raincoat|Lunch", "|")
End Function

Function Summary(packed As String[]) As String
    Dim choices = Items()
    Dim count = 0
    For Each name In choices
        If ArrayContains(packed, name) Then
            count += 1
        End If
    Next name
    Return ToStr(count) & " of " & ToStr(choices.Length) & " items packed"
End Function

Function CountItems(query As JsonValue, subject As String) As JsonValue
    Dim message = Summary(HttpApi.QueryValues(query, "item"))
    Return HttpApi.Response(200, JsonSet(JsonObject(), "text", JsonFromString(message)))
End Function

Function PackingList(query As JsonValue, subject As String) As JsonValue
    Dim packed = HttpApi.QueryValues(query, "item")
    Dim page = Xml.Load("packing-list.xml")
    Dim options = Xml.FindById(page.Root, "choices")
    For Each name In Items()
        Dim label = Xml.Element("label")
        Dim box = Xml.Element("input")
        box.Attributes["type"] = "checkbox"
        box.Attributes["name"] = "item"
        box.Attributes["value"] = name
        If ArrayContains(packed, name) Then
            box.Attributes["checked"] = "checked"
        End If
        label.Append(box)
        label.Append(Xml.TextNode(" " & name))
        options.Append(label)
    Next name
    Dim output = Xml.FindById(page.Root, "summary")
    output.SetText(Summary(packed))
    Return HttpApi.HtmlWithUpdates(200, Xml.RenderHtml(page))
End Function

Dim app = New HttpApi.Router()
app.MapPage("/packing", AddressOf PackingList As HttpApi.Handler)
app.MapPage("/count", AddressOf CountItems As HttpApi.Handler)
Print JsonText(app.Dispatch(ParseJson(ReadLine())))
