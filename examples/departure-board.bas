' Run geobasic serve examples/departure-board.bas and open /board.
' Keep board.xml, change.xml and departure-board.xml beside the application.
Import HttpApi
Import Xml

Function ServiceChoice(train As Xml.Node, selected As String) As Xml.Node
    Dim code = train.Attributes["id"]
    Dim row = Xml.Element("label")
    Dim choice = Xml.Element("input")
    choice.Attributes["type"] = "radio"
    choice.Attributes["name"] = "service"
    choice.Attributes["value"] = code
    choice.Attributes["required"] = "required"
    If selected = code Then
        choice.Attributes["checked"] = "checked"
    End If
    row.Append(choice)
    Dim journey = Xml.Element("span")
    journey.SetText(train.Text())
    row.Append(journey)
    Dim number = Xml.Element("span")
    number.Attributes["class"] = "code"
    number.SetText(code)
    row.Append(number)
    Return row
End Function

Function Lookup(board As Xml.Node, values As String[]) As JsonValue
    ' A service code must fit on one line and be safe to echo as XML text.
    If values.Length <> 1 Or Trim(values[0]) = "" Or RegexMatch(values[0], "[\x00-\x1F\uFFFE\uFFFF]") <> Nothing Then
        Return HttpApi.ErrorResponse(400, "Choose one service to see its departure.")
    End If
    Dim trains = Xml.IndexBy(board, "service", "id")
    If Not trains.ContainsKey(values[0]) Then
        Return HttpApi.ErrorResponse(404, "No departure found for “" & values[0] & "”. Choose a service below.")
    End If

    ' Apply the same amendment as xml-board.bas, in memory for this request.
    Dim change = Xml.LoadDictionary("change.xml", "change")
    Dim train = trains[values[0]]
    If values[0] = change["id"] Then
        train.Attributes["platform"] = change["platform"]
    End If
    Dim result = JsonSet(JsonObject(), "text", JsonFromString(train.Text()))
    result = JsonSet(result, "platform", JsonFromString("Platform " & train.Attributes["platform"]))
    Return HttpApi.Response(200, result)
End Function

Function Departure(query As JsonValue, subject As String) As JsonValue
    Dim data = Xml.Load("board.xml")
    Return Lookup(data.Root, HttpApi.QueryValues(query, "service"))
End Function

Function Board(query As JsonValue, subject As String) As JsonValue
    Dim data = Xml.Load("board.xml")
    Dim page = Xml.Load("departure-board.xml")
    Dim services = Xml.FindById(page.Root, "services")
    Dim result = Xml.FindById(page.Root, "departure")
    Dim values = HttpApi.QueryValues(query, "service")
    Dim selected = ""
    Dim status = 200
    If values.Length > 0 Then
        Dim reply = Lookup(data.Root, values)
        status = JsonInt(JsonGet(reply, "status"))
        Dim body = JsonGet(reply, "body")
        result.Attributes.Remove("hidden")
        Dim journey = Xml.FindById(result, "journey")
        If status = 200 Then
            selected = values[0]
            journey.SetText(JsonString(JsonGet(body, "text")))
            Dim platform = Xml.FindById(result, "platform")
            platform.SetText(JsonString(JsonGet(body, "platform")))
        Else
            result.Attributes["data-gb-error"] = ""
            journey.SetText(JsonString(JsonGet(body, "error")))
        End If
    End If

    For Each service In Xml.Elements(data.Root, "service")
        services.Append(ServiceChoice(service, selected))
    Next service
    Return HttpApi.HtmlWithUpdates(status, Xml.RenderHtml(page))
End Function

Dim app = New HttpApi.Router()
app.MapPage("/board", AddressOf Board As HttpApi.Handler)
app.MapPage("/departure", AddressOf Departure As HttpApi.Handler)
Print JsonText(app.Dispatch(ParseJson(ReadLine())))
