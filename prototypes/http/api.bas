Function Response(status As Integer, body As JsonValue) As JsonValue
    Dim reply = JsonSet(JsonObject(), "status", JsonFromInt(status))
    Return JsonSet(reply, "body", body)
End Function

Function ErrorResponse(status As Integer, message As String) As JsonValue
    Return Response(status, JsonSet(JsonObject(), "error", JsonFromString(message)))
End Function

Interface ToolHandler
    Function Invoke(arguments As JsonValue, subject As String) As JsonValue
End Interface

Class GreetingTool Implements ToolHandler
    Public Function Invoke(arguments As JsonValue, subject As String) As JsonValue
        Dim name As String
        Try
            name = JsonString(JsonGet(arguments, "name"))
            If Trim(name) = "" Then
                Throw "A name is required."
            End If
        Catch problem
            Return ErrorResponse(400, "The request body must be a JSON object with a non-blank string name.")
        End Try
        Dim body = JsonSet(JsonObject(), "message", JsonFromString("Hello, " & name & "!"))
        Return Response(200, JsonSet(body, "subject", JsonFromString(subject)))
    End Function
End Class

Function ClockMinutes(text As String) As Integer
    If RegexMatch(text, "\A([01][0-9]|2[0-3]):[0-5][0-9]\z") = Nothing Then
        Throw "Invalid time."
    End If
    Return ToInt(Left(text, 2)) * 60 + ToInt(Right(text, 2))
End Function

Class JourneyMinutesTool Implements ToolHandler
    Public Function Invoke(arguments As JsonValue, subject As String) As JsonValue
        Dim departure As Integer
        Dim arrival As Integer
        Try
            departure = ClockMinutes(JsonString(JsonGet(arguments, "departure")))
            arrival = ClockMinutes(JsonString(JsonGet(arguments, "arrival")))
        Catch problem
            Return ErrorResponse(400, "Supply departure and arrival as 24-hour times in HH:mm format.")
        End Try
        Dim elapsed = (arrival - departure + 1440) Mod 1440
        Dim body = JsonSet(JsonObject(), "minutes", JsonFromInt(elapsed))
        Return Response(200, JsonSet(body, "nextDay", JsonFromBool(arrival < departure)))
    End Function
End Class

' A registered tool keeps its advertised schema and its deferred implementation together.
Class RegisteredTool
    Public Name As String
    Private description As String
    Private schema As JsonValue
    Private handler As ToolHandler

    Public Sub New(name As String, description As String, schema As JsonValue, handler As ToolHandler)
        Me.Name = name
        Me.description = description
        Me.schema = schema
        Me.handler = handler
    End Sub

    Public Function Describe() As JsonValue
        Dim definition = JsonSet(JsonObject(), "name", JsonFromString(Me.Name))
        definition = JsonSet(definition, "description", JsonFromString(Me.description))
        Return JsonSet(definition, "inputSchema", Me.schema)
    End Function

    Public Function CallTool(arguments As JsonValue, subject As String) As JsonValue
        Dim allowed = JsonKeys(JsonGet(Me.schema, "properties"))
        For Each key In JsonKeys(arguments)
            If Not ArrayContains(allowed, key) Then
                Return ErrorResponse(400, "Unexpected tool argument.")
            End If
        Next key
        Return Me.handler.Invoke(arguments, subject)
    End Function
End Class

Function ToolRegistry() As List(Of RegisteredTool)
    Dim tools = New List(Of RegisteredTool)()
    Dim person = ParseJson("{""name"":{""type"":""string"",""pattern"":""\\S""}}")
    Dim greeting = ParseJson("{""type"":""object"",""required"":[""name""],""additionalProperties"":false}")
    greeting = JsonSet(greeting, "properties", person)
    Dim greetingHelp = "Greet a named person and return the verified caller's subject."
    tools.Add(New RegisteredTool("greet", greetingHelp, greeting, New GreetingTool()))

    Dim clock = ParseJson("{""type"":""string"",""pattern"":""^([01][0-9]|2[0-3]):[0-5][0-9]$""}")
    Dim times = JsonSet(JsonSet(JsonObject(), "departure", clock), "arrival", clock)
    Dim journey = ParseJson("{""type"":""object"",""required"":[""departure"",""arrival""],""additionalProperties"":false}")
    journey = JsonSet(journey, "properties", times)
    Dim journeyHelp = "Count minutes between HH:mm times. An earlier arrival falls on the next day. Equal times give zero."
    tools.Add(New RegisteredTool("journey_minutes", journeyHelp, journey, New JourneyMinutesTool()))
    Return tools
End Function

Function HandleMcp(method As String, body As JsonValue, subject As String) As JsonValue
    Dim tools = ToolRegistry()
    If method = "tools/list" Then
        Dim definitions = JsonArray()
        For Each tool In tools
            definitions = JsonAppend(definitions, tool.Describe())
        Next tool
        Return Response(200, JsonSet(JsonObject(), "tools", definitions))
    End If

    Dim name = JsonString(JsonGet(body, "name"))
    Dim arguments = JsonGet(body, "arguments")
    For Each tool In tools
        If tool.Name = name Then
            Return tool.CallTool(arguments, subject)
        End If
    Next tool
    Return ErrorResponse(404, "Unknown tool.")
End Function

Function HandleAuthenticated(request As JsonValue, method As String) As JsonValue
    ' The host verifies the caller and supplies identity separately from all user arguments.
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

    Dim body As JsonValue
    Try
        body = ParseJson(JsonString(JsonGet(request, "body")))
    Catch problem
        Return ErrorResponse(400, "The request body must be a JSON object with a non-blank string name.")
    End Try
    If method = "POST" Then
        Dim greeting = New GreetingTool()
        Return greeting.Invoke(body, subject)
    End If
    Return HandleMcp(method, body, subject)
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
    Case "POST /v1/greeting", "tools/list /mcp", "tools/call /mcp"
        Print JsonText(HandleAuthenticated(request, method))
    Case Else
        Print JsonText(ErrorResponse(404, "Route not found"))
End Select
