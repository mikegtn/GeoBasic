' Routing for the GeoBasic HTTP host. Only the host can supply an identity.
Module HttpApi
    Delegate Function Handler(input As JsonValue, subject As String) As JsonValue

    Function Response(status As Integer, body As JsonValue) As JsonValue
        Dim reply = JsonSet(JsonObject(), "status", JsonFromInt(status))
        Return JsonSet(reply, "body", body)
    End Function

    Function ErrorResponse(status As Integer, message As String) As JsonValue
        Return Response(status, JsonSet(JsonObject(), "error", JsonFromString(message)))
    End Function

    Function HtmlResponse(status As Integer, markup As String) As JsonValue
        Return JsonSet(Response(status, JsonFromString(markup)), "format", JsonFromString("html"))
    End Function

    Function HtmlWithUpdates(status As Integer, markup As String) As JsonValue
        Return JsonSet(Response(status, JsonFromString(markup)), "format", JsonFromString("html-updates"))
    End Function

    Function QueryValues(query As JsonValue, name As String) As String[]
        If Not ArrayContains(JsonKeys(query), name) Then
            Return New String[0]
        End If
        Return JsonDeserialize(Of String[])(JsonGet(query, name))
    End Function

    Class Registration
        Public Definition As JsonValue
        Public Action As Handler

        Public Sub New(definition As JsonValue, action As Handler)
            If action = Nothing Then
                Throw "A handler is required."
            End If
            Me.Definition = definition
            Me.Action = action
        End Sub
    End Class

    Class Router
        Private routes As Dictionary(Of String, Registration)
        Private tools As Dictionary(Of String, Registration)

        Public Sub New()
            Me.routes = New Dictionary(Of String, Registration)()
            Me.tools = New Dictionary(Of String, Registration)()
        End Sub

        Public Sub Map(method As String, path As String, action As Handler)
            Me.AddRoute(method, path, "", action, False)
        End Sub

        Public Sub MapProtected(method As String, path As String, scope As String, action As Handler)
            Me.AddProtectedRoute(method, path, scope, action, False)
        End Sub

        Public Sub MapPage(path As String, action As Handler)
            Me.AddRoute("GET", path, "", action, True)
        End Sub

        Public Sub MapProtectedPage(path As String, scope As String, action As Handler)
            Me.AddProtectedRoute("GET", path, scope, action, True)
        End Sub

        Private Sub AddProtectedRoute(method As String, path As String, scope As String, action As Handler, page As Boolean)
            If Trim(scope) = "" Then
                Throw "A protected route requires a scope."
            End If
            Me.AddRoute(method, path, scope, action, page)
        End Sub

        Private Sub AddRoute(method As String, path As String, scope As String, action As Handler, page As Boolean)
            Dim verb = UCase(method)
            Dim key = verb & " " & LCase(path)
            If Me.routes.ContainsKey(key) Then
                Throw "Duplicate HTTP route " & key
            End If
            Dim route = JsonSet(JsonObject(), "method", JsonFromString(verb))
            route = JsonSet(route, "path", JsonFromString(path))
            route = JsonSet(route, "scope", JsonFromString(scope))
            If page Then
                route = JsonSet(route, "page", JsonFromBool(True))
            End If
            Me.routes.Add(key, New Registration(route, action))
        End Sub

        Public Sub Tool(name As String, description As String, inputSchema As JsonValue, action As Handler)
            If Trim(name) = "" Or Me.tools.ContainsKey(name) Then
                Throw "A tool needs a unique, non-empty name."
            End If
            If JsonString(JsonGet(inputSchema, "type")) <> "object" Then
                Throw "A tool needs an object input schema."
            End If
            Dim tool = JsonSet(JsonObject(), "name", JsonFromString(name))
            tool = JsonSet(tool, "description", JsonFromString(description))
            tool = JsonSet(tool, "inputSchema", inputSchema)
            Me.tools.Add(name, New Registration(tool, action))
        End Sub

        Private Function Definitions(registry As Dictionary(Of String, Registration)) As JsonValue
            Dim definitions = JsonArray()
            For Each entry In registry
                definitions = JsonAppend(definitions, entry.Value.Definition)
            Next entry
            Return definitions
        End Function

        Private Function VerifiedSubject(request As JsonValue, scope As String) As String
            Try
                Dim identity = JsonGet(request, "identity")
                Dim subject = JsonString(JsonGet(identity, "subject"))
                Dim scopes = JsonDeserialize(Of String[])(JsonGet(identity, "scopes"))
                If Trim(subject) <> "" And ArrayContains(scopes, scope) Then
                    Return subject
                End If
            Catch problem
                Return ""
            End Try
            Return ""
        End Function

        Private Function CallTool(body As JsonValue, subject As String) As JsonValue
            Dim name As String
            Dim arguments As JsonValue
            Try
                name = JsonString(JsonGet(body, "name"))
                arguments = JsonGet(body, "arguments")
            Catch problem
                Return ErrorResponse(400, "A tool call needs a name and arguments.")
            End Try
            If Not Me.tools.ContainsKey(name) Then
                Return ErrorResponse(404, "Unknown tool.")
            End If
            If JsonKind(arguments) <> "Object" Then
                Return ErrorResponse(400, "Tool arguments must be an object.")
            End If

            Dim tool = Me.tools[name]
            Dim schema = JsonGet(tool.Definition, "inputSchema")
            Dim fields = JsonKeys(schema)
            Dim supplied = JsonKeys(arguments)
            If ArrayContains(fields, "additionalProperties") And JsonKind(JsonGet(schema, "additionalProperties")) = "False" Then
                Dim allowed = New String[0]
                If ArrayContains(fields, "properties") Then
                    allowed = JsonKeys(JsonGet(schema, "properties"))
                End If
                For Each key In supplied
                    If Not ArrayContains(allowed, key) Then
                        Return ErrorResponse(400, "Unexpected tool argument.")
                    End If
                Next key
            End If
            If ArrayContains(fields, "required") Then
                For Each key In JsonDeserialize(Of String[])(JsonGet(schema, "required"))
                    If Not ArrayContains(supplied, key) Then
                        Return ErrorResponse(400, "Missing tool argument " & key & ".")
                    End If
                Next key
            End If
            Return tool.Action.Invoke(arguments, subject)
        End Function

        Public Function Dispatch(request As JsonValue) As JsonValue
            Dim method = JsonString(JsonGet(request, "method"))
            Dim path = JsonString(JsonGet(request, "path"))
            ' The host pins the routes and tool schemas together before it starts listening.
            If method = "routes/list" And path = "" Then
                Dim policies = JsonSet(JsonObject(), "routes", Me.Definitions(Me.routes))
                If ArrayContains(JsonKeys(request), "includeTools") And JsonBool(JsonGet(request, "includeTools")) Then
                    policies = JsonSet(policies, "tools", Me.Definitions(Me.tools))
                End If
                Return Response(200, policies)
            End If

            Dim mcp = path = "/mcp" And (method = "tools/list" Or method = "tools/call")
            Dim scope = "mcp:tools"
            Dim route As Registration
            If Not mcp Then
                Dim key = UCase(method) & " " & LCase(path)
                If Not Me.routes.ContainsKey(key) Then
                    Return ErrorResponse(404, "Route not found")
                End If
                route = Me.routes[key]
                scope = JsonString(JsonGet(route.Definition, "scope"))
            End If
            Dim subject = ""
            If scope <> "" Then
                subject = Me.VerifiedSubject(request, scope)
                If subject = "" Then
                    Return ErrorResponse(500, "The verified identity is unavailable.")
                End If
            End If
            If mcp And method = "tools/list" Then
                Return Response(200, JsonSet(JsonObject(), "tools", Me.Definitions(Me.tools)))
            End If

            Dim body = JsonNull()
            Try
                Dim raw = JsonString(JsonGet(request, "body"))
                If raw <> "" Or method = "POST" Or method = "PUT" Or method = "PATCH" Then
                    body = ParseJson(raw)
                End If
            Catch problem
                Return ErrorResponse(400, "The request body is not valid JSON.")
            End Try
            If mcp Then
                Return Me.CallTool(body, subject)
            End If
            If ArrayContains(JsonKeys(route.Definition), "page") Then
                Return route.Action.Invoke(JsonGet(request, "queryValues"), subject)
            End If
            Return route.Action.Invoke(body, subject)
        End Function
    End Class
End Module
