' Native API definitions participate in class resolution without becoming bytecode declarations.
Module CompilerApi
    Import CompilerSyntax

    Sub AddMethod(owner As CompilerSyntax.ClassDeclaration, name As String, resultType As String, parameters As String, access As Integer, virtualKind As Integer)
        Dim routine = New CompilerSyntax.Routine(name, owner.Span)
        routine.ReturnType = resultType
        routine.Access = access
        routine.VirtualKind = virtualKind
        If parameters <> "" Then
            Dim index = 0
            For Each parameterType In Split(parameters, "|")
                index = index + 1
                routine.Parameters.Add(New CompilerSyntax.Parameter("arg" & ToStr(index), parameterType, owner.Span))
            Next parameterType
        End If
        Dim member = New CompilerSyntax.ClassMember()
        member.Method = routine
        owner.Members.Add(member)
    End Sub

    Function Declaration() As CompilerSyntax.ClassDeclaration
        Dim owner = New CompilerSyntax.ClassDeclaration("API", New CompilerSyntax.SourceLocation("<native API>", 1, 1))
        AddMethod(owner, "New", "", "String", 0, 0)
        For Each name In Split("Endpoint|AuthType|AuthToken|AuthUser|AuthHeader", "|")
            Dim member = New CompilerSyntax.ClassMember()
            member.PropertyMember = New CompilerSyntax.PropertyDeclaration(name, "String", 0, owner.Span)
            owner.Members.Add(member)
        Next name
        AddMethod(owner, "SetHeader", "", "String|String", 0, 0)
        AddMethod(owner, "RemoveHeader", "", "String", 0, 0)
        AddMethod(owner, "ClearHeaders", "", "", 0, 0)
        AddMethod(owner, "Request", "HttpResponse", "String|String|String?|String?", 0, 0)
        AddMethod(owner, "Get", "HttpResponse", "String", 0, 0)
        AddMethod(owner, "Delete", "HttpResponse", "String", 0, 0)
        AddMethod(owner, "Post", "HttpResponse", "String|String|String?", 0, 0)
        AddMethod(owner, "Put", "HttpResponse", "String|String|String?", 0, 0)
        AddMethod(owner, "Patch", "HttpResponse", "String|String|String?", 0, 0)
        AddMethod(owner, "Discover", "JsonValue", "String", 0, 0)
        AddMethod(owner, "ConnectMCP", "MCPServer", "String", 0, 0)
        AddMethod(owner, "Call", "HttpResponse", "String|String|String?|String?", 2, 1)
        Return owner
    End Function

    Function MinimumArguments(routine As CompilerSyntax.Routine) As Integer
        If routine.Span.SourceName <> "<native API>" Then
            Return routine.Parameters.Count
        End If
        Dim name = CompilerSyntax.NameKey(routine.Name)
        If name = "NEW" Or name = "DISCOVER" Or name = "CONNECTMCP" Then
            Return 0
        End If
        If name = "REQUEST" Or name = "POST" Or name = "PUT" Or name = "PATCH" Then
            Return 2
        End If
        Return routine.Parameters.Count
    End Function
End Module
