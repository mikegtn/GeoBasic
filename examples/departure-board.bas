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

Function Board(query As JsonValue, subject As String) As JsonValue
    Dim data = Xml.Load("board.xml")
    Dim trains = Xml.IndexBy(data.Root, "service", "id")
    ' Apply the same amendment as xml-board.bas, in memory for this request.
    Dim change = Xml.LoadDictionary("change.xml", "change")
    Dim changed = trains[change["id"]]
    changed.Attributes["platform"] = change["platform"]

    Dim page = Xml.Load("departure-board.xml")
    Dim services = Xml.FindById(page.Root, "services")
    Dim result = Xml.FindById(page.Root, "departure")
    Dim values = HttpApi.QueryValues(query, "service")
    Dim selected = ""
    Dim status = 200
    If values.Length > 0 Then
        result.Attributes.Remove("hidden")
        ' A service code must fit on one line and be safe to echo as XML text.
        If values.Length <> 1 Or Trim(values[0]) = "" Or RegexMatch(values[0], "[\x00-\x1F\uFFFE\uFFFF]") <> Nothing Then
            status = 400
            result.SetText("Choose one service to see its departure.")
        ElseIf Not trains.ContainsKey(values[0]) Then
            status = 404
            result.SetText("No departure found for “" & values[0] & "”. Choose a service below.")
        Else
            selected = values[0]
            Dim train = trains[selected]
            Dim journey = Xml.Element("span")
            journey.SetText(train.Text())
            result.Append(journey)
            Dim platform = Xml.Element("strong")
            platform.SetText("Platform " & train.Attributes["platform"])
            result.Append(platform)
        End If
        If status <> 200 Then
            result.Attributes["class"] = "error"
        End If
    End If

    For Each service In Xml.Elements(data.Root, "service")
        services.Append(ServiceChoice(service, selected))
    Next service
    Return HttpApi.HtmlResponse(status, Xml.RenderHtml(page))
End Function

Dim app = New HttpApi.Router()
app.MapPage("/board", AddressOf Board As HttpApi.Handler)
Print JsonText(app.Dispatch(ParseJson(ReadLine())))
