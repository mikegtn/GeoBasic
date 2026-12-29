Import HttpApi

Function Health(input As JsonValue, subject As String) As JsonValue
    Return HttpApi.Response(200, JsonSet(JsonObject(), "status", JsonFromString("ok")))
End Function

Function Echo(input As JsonValue, subject As String) As JsonValue
    Return HttpApi.Response(200, input)
End Function

Function MakeGreeting(salutation As String) As HttpApi.Handler
    Return Function(arguments, subject) Captures(salutation As String) As HttpApi.Handler
        Dim name As String
        Try
            name = JsonString(JsonGet(arguments, "name"))
            If Trim(name) = "" Then
                Throw "A name is required."
            End If
        Catch problem
            Return HttpApi.ErrorResponse(400, "The request body must be a JSON object with a non-blank string name.")
        End Try
        Dim body = JsonSet(JsonObject(), "message", JsonFromString(salutation & ", " & name & "!"))
        Return HttpApi.Response(200, JsonSet(body, "subject", JsonFromString(subject)))
    End Function
End Function

Function ClockMinutes(text As String) As Integer
    If RegexMatch(text, "\A([01][0-9]|2[0-3]):[0-5][0-9]\z") = Nothing Then
        Throw "Invalid time."
    End If
    Return ToInt(Left(text, 2)) * 60 + ToInt(Right(text, 2))
End Function

Function JourneyMinutes(arguments As JsonValue, subject As String) As JsonValue
    Dim departure As Integer
    Dim arrival As Integer
    Try
        departure = ClockMinutes(JsonString(JsonGet(arguments, "departure")))
        arrival = ClockMinutes(JsonString(JsonGet(arguments, "arrival")))
    Catch problem
        Return HttpApi.ErrorResponse(400, "Supply departure and arrival as 24-hour times in HH:mm format.")
    End Try
    Dim elapsed = (arrival - departure + 1440) Mod 1440
    Dim body = JsonSet(JsonObject(), "minutes", JsonFromInt(elapsed))
    Return HttpApi.Response(200, JsonSet(body, "nextDay", JsonFromBool(arrival < departure)))
End Function

Dim app = New HttpApi.Router()
Dim greetingHandler = MakeGreeting(Environment("GEOBASIC_HTTP_GREETING", "Hello"))
app.Map("GET", "/health", AddressOf Health As HttpApi.Handler)
app.Map("POST", "/echo", AddressOf Echo As HttpApi.Handler)
app.MapProtected("POST", "/v1/greeting", "greeting:write", greetingHandler)

Dim person = ParseJson("{""name"":{""type"":""string"",""pattern"":""\\S""}}")
Dim greeting = ParseJson("{""type"":""object"",""required"":[""name""],""additionalProperties"":false}")
greeting = JsonSet(greeting, "properties", person)
Dim greetingHelp = "Greet a named person and return the verified caller's subject."
app.Tool("greet", greetingHelp, greeting, greetingHandler)

Dim clock = ParseJson("{""type"":""string"",""pattern"":""^([01][0-9]|2[0-3]):[0-5][0-9]$""}")
Dim times = JsonSet(JsonSet(JsonObject(), "departure", clock), "arrival", clock)
Dim journey = ParseJson("{""type"":""object"",""required"":[""departure"",""arrival""],""additionalProperties"":false}")
journey = JsonSet(journey, "properties", times)
Dim journeyHelp = "Count minutes between HH:mm times. An earlier arrival falls on the next day. Equal times give zero."
app.Tool("journey_minutes", journeyHelp, journey, AddressOf JourneyMinutes As HttpApi.Handler)

Print JsonText(app.Dispatch(ParseJson(ReadLine())))
