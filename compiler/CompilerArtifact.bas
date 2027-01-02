' Read the portable bytecode container and recover its source metadata.
Module CompilerArtifact
    Import CompilerSyntax

    Class LoadedModule
        Public Tree As CompilerSyntax.ProgramTree
        Public Code As BinaryData
    End Class

    Class BodyLocation
        Public Key As String
        Public StartOffset As Integer
        Public EndOffset As Integer
        Public Count As Integer
        Public InstructionsOffset As Integer
    End Class

    Function BodyOffset(artifact As BinaryData) As Integer
        ' Header: BLBC, version (int32), kind (byte), metadata length (int32).
        ' The trailing digest covers the entire header, metadata and code.
        If artifact.Length < 49 Then
            Throw "Unsupported bytecode file size."
        End If
        Dim payloadLength = artifact.Length - 32
        Dim payload = BinarySlice(artifact, 0, payloadLength)
        Dim digest = BinarySlice(artifact, payloadLength, 32)
        If Not BinaryEquals(BinarySha256(payload), digest) Then
            Throw "Bytecode checksum does not match."
        End If
        If BinaryUtf8Text(BinarySlice(artifact, 0, 4)) <> "BLBC" Then
            Throw "Unrecognised GeoBasic bytecode header."
        End If
        If BinaryInt32At(artifact, 4) <> 1 Then
            Throw "Unsupported GeoBasic bytecode format version."
        End If
        If BinaryByteAt(artifact, 8) <> 2 Then
            Throw "Expected a compiled module."
        End If
        Dim metadataLength = BinaryInt32At(artifact, 9)
        If metadataLength < 1 Or metadataLength > payloadLength - 17 Then
            Throw "Invalid bytecode metadata length."
        End If
        Dim offset = 13 + metadataLength
        Dim bodyCount = BinaryInt32At(artifact, offset)
        ' Each body has at least a string length and an instruction count.
        If bodyCount < 0 Or bodyCount > (payloadLength - offset - 4) / 8 Then
            Throw "Invalid bytecode body count."
        End If
        Return offset
    End Function

    Function CodeSection(artifact As BinaryData) As BinaryData
        Dim offset = BodyOffset(artifact)
        Return BinarySlice(artifact, offset, artifact.Length - offset - 32)
    End Function

    ' Advance across a nullable, length-prefixed UTF-8 string.
    Function CodeStringEnd(code As BinaryData, offset As Integer) As Integer
        Dim length = BinaryInt32At(code, offset)
        offset = offset + 4
        If length = -1 Then
            Return offset
        End If
        If length < 0 Or length > code.Length - offset Then
            Throw "Invalid bytecode string length."
        End If
        Return offset + length
    End Function

    Function InstructionEnd(code As BinaryData, offset As Integer) As Integer
        ' Opcode, line and column precede three length-prefixed strings.
        If offset > code.Length - 42 Then
            Throw "Truncated bytecode instruction."
        End If
        offset = offset + 9
        For index As Integer = 1 To 3
            offset = CodeStringEnd(code, offset)
        Next index
        ' Operand, integer, double and boolean have fixed widths.
        If offset > code.Length - 21 Then
            Throw "Truncated bytecode instruction."
        End If
        Return offset + 21
    End Function

    Function IndexBodies(code As BinaryData) As Dictionary(Of String, BodyLocation)
        Dim count = BinaryInt32At(code, 0)
        If count < 0 Or count > (code.Length - 4) / 8 Then
            Throw "Invalid bytecode body count."
        End If
        Dim result = New Dictionary(Of String, BodyLocation)()
        Dim offset = 4
        For index As Integer = 0 To count - 1
            Dim body = New BodyLocation()
            body.StartOffset = offset
            Dim keyLength = BinaryInt32At(code, offset)
            If keyLength < 0 Then
                Throw "Missing bytecode body key."
            End If
            offset = CodeStringEnd(code, offset)
            body.Key = BinaryUtf8Text(BinarySlice(code, body.StartOffset + 4, keyLength))
            Dim key = CompilerSyntax.NameKey(body.Key)
            If result.ContainsKey(key) Then
                Throw "Duplicate bytecode body: " & body.Key
            End If
            body.Count = BinaryInt32At(code, offset)
            offset = offset + 4
            body.InstructionsOffset = offset
            If body.Count < 0 Or body.Count > (code.Length - offset) / 42 Then
                Throw "Invalid bytecode instruction count."
            End If
            For instruction As Integer = 0 To body.Count - 1
                offset = InstructionEnd(code, offset)
            Next instruction
            body.EndOffset = offset
            result.Add(key, body)
        Next index
        If offset <> code.Length Then
            Throw "Unexpected trailing bytecode data."
        End If
        Return result
    End Function

    Function CompareBodies(expected As BinaryData, wanted As BodyLocation, actual As BinaryData, found As BodyLocation) As Boolean
        If wanted.Key <> found.Key Or wanted.Count <> found.Count Then
            Return False
        End If
        Dim expectedLength = wanted.EndOffset - wanted.StartOffset
        Dim actualLength = found.EndOffset - found.StartOffset
        If expectedLength <> actualLength Then
            Return False
        End If
        If BinaryEquals(BinarySlice(expected, wanted.StartOffset, expectedLength), BinarySlice(actual, found.StartOffset, actualLength)) Then
            Return True
        End If
        ' The binary container interprets every nonzero flag byte as True.
        ' All other instruction fields must have identical representations.
        Dim expectedOffset = wanted.InstructionsOffset
        Dim actualOffset = found.InstructionsOffset
        For index As Integer = 0 To wanted.Count - 1
            Dim expectedEnd = InstructionEnd(expected, expectedOffset)
            Dim actualEnd = InstructionEnd(actual, actualOffset)
            expectedLength = expectedEnd - expectedOffset - 1
            actualLength = actualEnd - actualOffset - 1
            If expectedLength <> actualLength Then
                Return False
            End If
            If Not BinaryEquals(BinarySlice(expected, expectedOffset, expectedLength), BinarySlice(actual, actualOffset, actualLength)) Then
                Return False
            End If
            If (BinaryByteAt(expected, expectedEnd - 1) = 0) <> (BinaryByteAt(actual, actualEnd - 1) = 0) Then
                Return False
            End If
            expectedOffset = expectedEnd
            actualOffset = actualEnd
        Next index
        Return True
    End Function

    Function VerifyCodeSection(expectedArtifact As BinaryData, actualCode As BinaryData) As Boolean
        Return VerifyCodeBytes(CodeSection(expectedArtifact), actualCode)
    End Function

    ' A linked module's code can be regenerated directly. Its input artifact's
    ' header and SHA-256 have already been checked by ReadModule.
    Function VerifyCodeBytes(expectedCode As BinaryData, actualCode As BinaryData) As Boolean
        If BinaryEquals(expectedCode, actualCode) Then
            Return True
        End If
        Dim expected = IndexBodies(expectedCode)
        Dim actual = IndexBodies(actualCode)
        If expected.Count <> actual.Count Then
            Return False
        End If
        For Each key In expected.Keys()
            If Not actual.ContainsKey(key) Then
                Return False
            End If
            If Not CompareBodies(expectedCode, expected[key], actualCode, actual[key]) Then
                Return False
            End If
        Next key
        Return True
    End Function

    Function ReadModule(path As String) As LoadedModule
        Try
            Dim artifact = ReadBinary(path)
            Dim offset = BodyOffset(artifact)
            Dim result = New LoadedModule()
            result.Tree = ReadProgram(ParseJson(BinaryUtf8Text(BinarySlice(artifact, 13, offset - 13))))
            If Len(Trim(result.Tree.ModuleName)) = 0 Or result.Tree.Statements.Count <> 0 Then
                Throw "Bytecode kind does not match its source metadata."
            End If
            result.Code = BinarySlice(artifact, offset, artifact.Length - offset - 32)
            Return result
        Catch err As Exception
            CompilerSyntax.Fail(New CompilerSyntax.SourceLocation(path, 1, 1), "Invalid compiled module: " & err.Message)
        End Try
        Return Nothing
    End Function

    Function FindField(node As JsonValue, fieldName As String) As JsonValue
        For Each name In JsonKeys(node)
            If name = fieldName Then
                Return JsonGet(node, fieldName)
            End If
        Next name
        Return JsonNull()
    End Function

    Function ReadText(node As JsonValue, fieldName As String) As String
        Return JsonString(JsonGet(node, fieldName))
    End Function

    Function ReadOptionalText(node As JsonValue, fieldName As String) As String
        Dim value = JsonGet(node, fieldName)
        If JsonKind(value) = "Null" Then
            Return ""
        End If
        Return JsonString(value)
    End Function

    Function ReadSpan(node As JsonValue) As CompilerSyntax.SourceLocation
        Dim span = JsonGet(node, "Span")
        Dim sourceName = ReadOptionalText(span, "SourceName")
        Dim lineNumber = JsonInt(JsonGet(span, "Line"))
        Dim columnNumber = JsonInt(JsonGet(span, "Column"))
        If lineNumber < 1 Or lineNumber > 2147483647 Or columnNumber < 1 Or columnNumber > 2147483647 Then
            Throw "Invalid source location in bytecode metadata."
        End If
        Return New CompilerSyntax.SourceLocation(sourceName, lineNumber, columnNumber)
    End Function

    Sub RequireArray(node As JsonValue)
        If JsonKind(node) <> "Array" Then
            Throw "Expected a bytecode metadata array."
        End If
    End Sub

    Function ReadStrings(node As JsonValue) As List(Of String)
        RequireArray(node)
        Dim result = New List(Of String)()
        For index As Integer = 0 To JsonLength(node) - 1
            result.Add(JsonString(JsonAt(node, index)))
        Next index
        Return result
    End Function

    Function ReadTypeParameters(node As JsonValue) As List(Of String)
        Dim parameters = FindField(node, "TypeParameters")
        If JsonKind(parameters) = "Null" Then
            Return Nothing
        End If
        Return ReadStrings(parameters)
    End Function

    Function ReadTypeConstraints(node As JsonValue) As Dictionary(Of String, List(Of String))
        Dim constraints = FindField(node, "TypeConstraints")
        If JsonKind(constraints) = "Null" Then
            Return Nothing
        End If
        Dim result = New Dictionary(Of String, List(Of String))()
        For Each name In JsonKeys(constraints)
            result.Add(name, ReadStrings(JsonGet(constraints, name)))
        Next name
        Return result
    End Function

    Function ReadExpressionList(node As JsonValue) As List(Of CompilerSyntax.Expression)
        RequireArray(node)
        Dim result = New List(Of CompilerSyntax.Expression)()
        For index As Integer = 0 To JsonLength(node) - 1
            result.Add(ReadExpression(JsonAt(node, index)))
        Next index
        Return result
    End Function

    Sub ReadLiteral(node As JsonValue, result As CompilerSyntax.Expression)
        If JsonKind(node) = "Null" Then
            result.ValueType = "Nothing"
            Return
        End If
        result.ValueType = ReadText(node, "type")
        Dim value = JsonGet(node, "value")
        If result.ValueType = "Integer" Then
            result.IntegerValue = JsonInt(value)
            Return
        End If
        If result.ValueType = "Double" Then
            result.DoubleValue = JsonDbl(value)
            Return
        End If
        If result.ValueType = "Decimal" Then
            result.Text = JsonString(value)
            If Len(result.Text) > 31 Or ToStr(ToDecimal(result.Text)) <> result.Text Then
                Throw "Noncanonical Decimal literal in bytecode metadata."
            End If
            Return
        End If
        If result.ValueType = "Boolean" Then
            result.BooleanValue = JsonBool(value)
            Return
        End If
        If result.ValueType = "String" Then
            result.Text = JsonString(value)
            Return
        End If
        Throw "Unknown BASIC literal type: " & result.ValueType
    End Sub

    Function ReadExpression(node As JsonValue) As CompilerSyntax.Expression
        If JsonKind(node) = "Null" Then
            Return Nothing
        End If
        Dim kind = ReadText(node, "$kind")
        Dim result = New CompilerSyntax.Expression(kind, ReadSpan(node))
        If kind = "LiteralExpr" Then
            ReadLiteral(JsonGet(node, "Value"), result)
            Return result
        End If
        If kind = "NameExpr" Or kind = "BuiltinNameExpr" Then
            result.Text = ReadText(node, "Name")
            Return result
        End If
        If kind = "BaseExpr" Then
            Return result
        End If
        If kind = "UnaryExpr" Then
            result.Text = ReadText(node, "Operator")
            result.Left = ReadExpression(JsonGet(node, "Operand"))
            Return result
        End If
        If kind = "BinaryExpr" Then
            result.Text = ReadText(node, "Operator")
            result.Left = ReadExpression(JsonGet(node, "Left"))
            result.Right = ReadExpression(JsonGet(node, "Right"))
            Return result
        End If
        If kind = "MemberExpr" Then
            result.Text = ReadText(node, "Name")
            result.Left = ReadExpression(JsonGet(node, "Receiver"))
            Return result
        End If
        If kind = "IndexExpr" Then
            result.Left = ReadExpression(JsonGet(node, "Receiver"))
            result.Right = ReadExpression(JsonGet(node, "Index"))
            Return result
        End If
        If kind = "CallExpr" Then
            result.Left = ReadExpression(JsonGet(node, "Callee"))
            result.Text = result.Left.Text
            result.Arguments = ReadExpressionList(JsonGet(node, "Arguments"))
            Dim typeArguments = FindField(node, "TypeArguments")
            If JsonKind(typeArguments) <> "Null" Then
                result.TypeArguments = ReadStrings(typeArguments)
            End If
            Return result
        End If
        If kind = "NewExpr" Then
            result.Text = ReadText(node, "TypeName")
            result.Arguments = ReadExpressionList(JsonGet(node, "Arguments"))
            Return result
        End If
        If kind = "NewArrayExpr" Then
            result.Text = ReadText(node, "ElementType")
            result.Left = ReadExpression(JsonGet(node, "Length"))
            Return result
        End If
        If kind = "FunctionRefExpr" Then
            result.ReferenceTarget = ReadText(node, "Target")
            result.Text = ReadText(node, "TypeName")
            Return result
        End If
        If kind = "ClosureExpr" Then
            result.Text = ReadText(node, "TypeName")
            result.Closure = New CompilerSyntax.ClosureBody()
            result.Closure.Parameters = ReadStrings(JsonGet(node, "Parameters"))
            result.Closure.Captures = New List(Of CompilerSyntax.Parameter)()
            ReadParameters(JsonGet(node, "Captures"), result.Closure.Captures)
            result.Closure.Body = ReadStatements(JsonGet(node, "Body"))
            Return result
        End If
        If kind = "CastExpr" Then
            result.Text = ReadText(node, "TypeName")
            result.Left = ReadExpression(JsonGet(node, "Value"))
            result.IsTryCast = JsonBool(JsonGet(node, "IsTry"))
            Return result
        End If
        Throw "Unknown bytecode expression: " & kind
        Return Nothing
    End Function

    Function ReadStatements(node As JsonValue) As List(Of CompilerSyntax.Statement)
        RequireArray(node)
        Dim result = New List(Of CompilerSyntax.Statement)()
        For index As Integer = 0 To JsonLength(node) - 1
            result.Add(ReadStatement(JsonAt(node, index)))
        Next index
        Return result
    End Function

    Function ReadStatement(node As JsonValue) As CompilerSyntax.Statement
        Dim kind = ReadText(node, "$kind")
        Dim result = New CompilerSyntax.Statement(kind, ReadSpan(node))
        If kind = "DimStmt" Then
            result.Name = ReadText(node, "Name")
            result.DeclaredType = ReadOptionalText(node, "TypeName")
            result.Value = ReadExpression(JsonGet(node, "Initializer"))
            Return result
        End If
        If kind = "AssignStmt" Then
            result.Target = ReadExpression(JsonGet(node, "Target"))
            result.Value = ReadExpression(JsonGet(node, "Value"))
            Return result
        End If
        If kind = "PrintStmt" Or kind = "ReturnStmt" Or kind = "ThrowStmt" Then
            result.Value = ReadExpression(JsonGet(node, "Value"))
            Return result
        End If
        If kind = "ExprStmt" Then
            result.Value = ReadExpression(JsonGet(node, "Expression"))
            Return result
        End If
        If kind = "IfStmt" Then
            result.Value = ReadExpression(JsonGet(node, "Condition"))
            result.Body = ReadStatements(JsonGet(node, "Then"))
            result.ElseBody = ReadStatements(JsonGet(node, "Else"))
            Return result
        End If
        If kind = "WhileStmt" Then
            result.Value = ReadExpression(JsonGet(node, "Condition"))
            result.Body = ReadStatements(JsonGet(node, "Body"))
            Return result
        End If
        If kind = "ForStmt" Then
            result.Name = ReadText(node, "Variable")
            result.DeclaredType = ReadOptionalText(node, "TypeName")
            result.Value = ReadExpression(JsonGet(node, "Start"))
            result.Limit = ReadExpression(JsonGet(node, "End"))
            result.StepValue = ReadExpression(JsonGet(node, "Step"))
            result.Body = ReadStatements(JsonGet(node, "Body"))
            Return result
        End If
        If kind = "ForEachStmt" Then
            result.Name = ReadText(node, "Variable")
            result.DeclaredType = ReadOptionalText(node, "TypeName")
            result.Value = ReadExpression(JsonGet(node, "Collection"))
            result.Body = ReadStatements(JsonGet(node, "Body"))
            Return result
        End If
        If kind = "TryStmt" Then
            result.Body = ReadStatements(JsonGet(node, "Body"))
            Dim catcher = JsonGet(node, "Catch")
            If JsonKind(catcher) <> "Null" Then
                result.CatchName = ReadOptionalText(catcher, "Variable")
                result.CatchSpan = ReadSpan(catcher)
                result.CatchBody = ReadStatements(JsonGet(catcher, "Body"))
            End If
            Dim finalizer = JsonGet(node, "Finally")
            If JsonKind(finalizer) <> "Null" Then
                result.FinallySpan = ReadSpan(finalizer)
                result.FinallyBody = ReadStatements(JsonGet(finalizer, "Body"))
            End If
            Return result
        End If
        If kind = "TransactionStmt" Then
            result.Body = ReadStatements(JsonGet(node, "Body"))
            Return result
        End If
        If kind = "AsyncStmt" Then
            result.Value = ReadExpression(JsonGet(node, "Sender"))
            result.DeclaredType = ReadText(node, "ResultType")
            result.Target = ReadExpression(JsonGet(node, "Handler"))
            Dim waits = FindField(node, "IsWait")
            If JsonKind(waits) <> "Null" Then
                result.IsWait = JsonBool(waits)
            End If
            result.Limit = ReadExpression(FindField(node, "Timeout"))
            Return result
        End If
        If kind = "ExitStmt" Or kind = "ContinueStmt" Then
            result.Name = ReadText(node, "Loop")
            Return result
        End If
        If kind = "ConstStmt" Then
            Return ReadConstant(node)
        End If
        Throw "Unknown bytecode statement: " & kind
        Return Nothing
    End Function

    Function ReadConstant(node As JsonValue) As CompilerSyntax.Statement
        Dim result = New CompilerSyntax.Statement("ConstStmt", ReadSpan(node))
        result.Name = ReadText(node, "Name")
        result.DeclaredType = ReadOptionalText(node, "TypeName")
        result.Value = ReadExpression(JsonGet(node, "Value"))
        Return result
    End Function

    Function ReadAccess(node As JsonValue) As Integer
        Dim access = JsonInt(JsonGet(node, "Access"))
        If access < 0 Or access > 2 Then
            Throw "Invalid member access in bytecode metadata."
        End If
        Return access
    End Function

    Function ReadVirtualKind(node As JsonValue) As Integer
        Dim virtualKind = JsonInt(JsonGet(node, "VirtualKind"))
        If virtualKind < 0 Or virtualKind > 3 Then
            Throw "Invalid virtual member kind in bytecode metadata."
        End If
        Return virtualKind
    End Function

    Sub ReadParameters(parameters As JsonValue, result As List(Of CompilerSyntax.Parameter))
        RequireArray(parameters)
        For index As Integer = 0 To JsonLength(parameters) - 1
            Dim parameterNode = JsonAt(parameters, index)
            result.Add(New CompilerSyntax.Parameter(ReadText(parameterNode, "Name"), ReadText(parameterNode, "TypeName"), ReadSpan(parameterNode)))
        Next index
    End Sub

    Function ReadRoutine(node As JsonValue) As CompilerSyntax.Routine
        Dim result = New CompilerSyntax.Routine(ReadText(node, "Name"), ReadSpan(node))
        result.Access = ReadAccess(node)
        result.VirtualKind = ReadVirtualKind(node)
        result.ReturnType = ReadOptionalText(node, "ReturnType")
        ReadParameters(JsonGet(node, "Parameters"), result.Parameters)
        result.Body = ReadStatements(JsonGet(node, "Body"))
        result.TypeParameters = ReadTypeParameters(node)
        result.TypeConstraints = ReadTypeConstraints(node)
        Return result
    End Function

    Function ReadField(node As JsonValue) As CompilerSyntax.FieldDeclaration
        Dim result = New CompilerSyntax.FieldDeclaration(ReadText(node, "Name"), ReadText(node, "TypeName"), ReadAccess(node), ReadSpan(node))
        result.VirtualKind = ReadVirtualKind(node)
        Return result
    End Function

    Function ReadProperty(node As JsonValue) As CompilerSyntax.PropertyDeclaration
        Dim result = New CompilerSyntax.PropertyDeclaration(ReadText(node, "Name"), ReadText(node, "TypeName"), ReadAccess(node), ReadSpan(node))
        result.VirtualKind = ReadVirtualKind(node)
        result.IsReadOnly = JsonBool(JsonGet(node, "IsReadOnly"))
        Dim getter = JsonGet(node, "Getter")
        If JsonKind(getter) <> "Null" Then
            result.Getter = ReadStatements(getter)
        End If
        Dim setter = JsonGet(node, "Setter")
        If JsonKind(setter) <> "Null" Then
            result.Setter = ReadStatements(setter)
        End If
        Return result
    End Function

    Function ReadMembers(node As JsonValue) As List(Of CompilerSyntax.ClassMember)
        RequireArray(node)
        Dim result = New List(Of CompilerSyntax.ClassMember)()
        For index As Integer = 0 To JsonLength(node) - 1
            Dim memberNode = JsonAt(node, index)
            Dim member = New CompilerSyntax.ClassMember()
            Dim kind = ReadText(memberNode, "$kind")
            If kind = "FieldDecl" Then
                member.Field = ReadField(memberNode)
            End If
            If kind = "PropertyDecl" Then
                member.PropertyMember = ReadProperty(memberNode)
            End If
            If kind = "RoutineDecl" Then
                member.Method = ReadRoutine(memberNode)
            End If
            If member.Field = Nothing And member.Method = Nothing And member.PropertyMember = Nothing Then
                Throw "Unknown bytecode member: " & kind
            End If
            result.Add(member)
        Next index
        Return result
    End Function

    Function ReadClass(node As JsonValue) As CompilerSyntax.ClassDeclaration
        Dim result = New CompilerSyntax.ClassDeclaration(ReadText(node, "Name"), ReadSpan(node))
        result.Members = ReadMembers(JsonGet(node, "Members"))
        result.IsAbstract = JsonBool(JsonGet(node, "IsAbstract"))
        result.BaseTypeName = ReadOptionalText(node, "BaseTypeName")
        result.Interfaces = ReadStrings(JsonGet(node, "Interfaces"))
        result.TypeParameters = ReadTypeParameters(node)
        result.TypeConstraints = ReadTypeConstraints(node)
        Return result
    End Function

    Function ReadInterface(node As JsonValue) As CompilerSyntax.InterfaceDeclaration
        Dim result = New CompilerSyntax.InterfaceDeclaration(ReadText(node, "Name"), ReadSpan(node))
        result.Members = ReadMembers(JsonGet(node, "Members"))
        result.BaseInterfaces = ReadStrings(JsonGet(node, "BaseInterfaces"))
        result.TypeParameters = ReadTypeParameters(node)
        result.TypeConstraints = ReadTypeConstraints(node)
        Return result
    End Function

    Function ReadRecord(node As JsonValue) As CompilerSyntax.RecordDeclaration
        Dim result = New CompilerSyntax.RecordDeclaration(ReadText(node, "Name"), ReadSpan(node))
        Dim fields = JsonGet(node, "Fields")
        RequireArray(fields)
        For index As Integer = 0 To JsonLength(fields) - 1
            result.Fields.Add(ReadField(JsonAt(fields, index)))
        Next index
        Return result
    End Function

    Function ReadEnum(node As JsonValue) As CompilerSyntax.EnumDeclaration
        Dim result = New CompilerSyntax.EnumDeclaration(ReadText(node, "Name"), ReadSpan(node))
        Dim members = JsonGet(node, "Members")
        RequireArray(members)
        For index As Integer = 0 To JsonLength(members) - 1
            Dim memberNode = JsonAt(members, index)
            result.Members.Add(New CompilerSyntax.EnumMember(ReadText(memberNode, "Name"), JsonInt(JsonGet(memberNode, "Value")), ReadSpan(memberNode)))
        Next index
        Return result
    End Function

    Function ReadProgram(node As JsonValue) As CompilerSyntax.ProgramTree
        Dim span = ReadSpan(node)
        Dim result = New CompilerSyntax.ProgramTree(span.SourceName)
        result.Span = span
        result.ModuleName = ReadOptionalText(node, "ModuleName")
        Dim imports = JsonGet(node, "Imports")
        RequireArray(imports)
        For index As Integer = 0 To JsonLength(imports) - 1
            Dim imported = JsonAt(imports, index)
            result.Imports.Add(New CompilerSyntax.ImportDeclaration(ReadText(imported, "Target"), JsonBool(JsonGet(imported, "IsPath")), ReadSpan(imported)))
        Next index
        Dim classes = JsonGet(node, "Classes")
        RequireArray(classes)
        For index As Integer = 0 To JsonLength(classes) - 1
            result.Classes.Add(ReadClass(JsonAt(classes, index)))
        Next index
        Dim interfaces = JsonGet(node, "Interfaces")
        RequireArray(interfaces)
        For index As Integer = 0 To JsonLength(interfaces) - 1
            result.Interfaces.Add(ReadInterface(JsonAt(interfaces, index)))
        Next index
        Dim records = JsonGet(node, "Records")
        RequireArray(records)
        For index As Integer = 0 To JsonLength(records) - 1
            result.Records.Add(ReadRecord(JsonAt(records, index)))
        Next index
        Dim enums = JsonGet(node, "Enums")
        RequireArray(enums)
        For index As Integer = 0 To JsonLength(enums) - 1
            result.Enums.Add(ReadEnum(JsonAt(enums, index)))
        Next index
        Dim routines = JsonGet(node, "Routines")
        RequireArray(routines)
        For index As Integer = 0 To JsonLength(routines) - 1
            result.Routines.Add(ReadRoutine(JsonAt(routines, index)))
        Next index
        result.Statements = ReadStatements(JsonGet(node, "Statements"))
        Dim constants = FindField(node, "Constants")
        If JsonKind(constants) <> "Null" Then
            RequireArray(constants)
            For index As Integer = 0 To JsonLength(constants) - 1
                result.Constants.Add(ReadConstant(JsonAt(constants, index)))
            Next index
        End If
        Return result
    End Function
End Module
