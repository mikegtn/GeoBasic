Module CompilerBackend
    Import CompilerSyntax

    ' Stable instruction numbers in the BLBC v1 format.
    Enum InstructionCode
        PushNothing = 0
        PushInteger = 1
        PushDouble = 2
        PushBoolean = 3
        PushString = 4
        LoadName = 5
        LoadReceiver = 6
        LoadBase = 7
        LoadDefault = 8
        ReadMember = 9
        RequireArray = 10
        ReadIndex = 11
        AddressName = 12
        AddressMember = 13
        AddressIndex = 14
        Store = 15
        CallRoutine = 16
        PrepareMethod = 17
        CallMethod = 18
        NewObject = 19
        NewArray = 20
        CastValue = 21
        Unary = 22
        Binary = 23
        Jump = 24
        JumpIfTrue = 25
        JumpIfFalse = 26
        EnterScope = 27
        ExitScope = 28
        Declare = 29
        PrintValue = 30
        Pop = 31
        ReturnValue = 32
        ForStart = 33
        ForTest = 34
        ForNext = 35
        ForEnd = 36
        TryEnter = 38
        CatchStart = 39
        FinallyStart = 40
        EndTry = 41
        ThrowValue = 42
        Rethrow = 43
        ForEachStart = 44
        ForEachTest = 45
        ForEachNext = 46
        ForEachEnd = 47
    End Enum

    Class Instruction
        Public Code As InstructionCode
        Public Span As CompilerSyntax.SourceLocation
        Public Text As String?
        Public TypeName As String?
        Public Operand As Integer
        Public IntegerValue As Integer
        Public DoubleValue As Double
        Public Flag As Boolean

        Public Sub New(code As InstructionCode, span As CompilerSyntax.SourceLocation)
            Me.Code = code
            Me.Span = span
        End Sub
    End Class

    Class BodyEmitter
        Public Instructions As List(Of Instruction)

        Public Sub New()
            Me.Instructions = New List(Of Instruction)()
        End Sub

        Private Function Emit(code As InstructionCode, span As CompilerSyntax.SourceLocation) As Instruction
            Dim item = New Instruction(code, span)
            Me.Instructions.Add(item)
            Return item
        End Function

        Private Sub PatchJump(item As Instruction)
            item.Operand = Me.Instructions.Count
        End Sub

        Private Sub ScopedBlock(body As List(Of CompilerSyntax.Statement), span As CompilerSyntax.SourceLocation)
            Me.Emit(InstructionCode.EnterScope, span)
            Me.EmitStatements(body)
            Me.Emit(InstructionCode.ExitScope, span)
        End Sub

        Private Sub EmitLiteral(node As CompilerSyntax.Expression)
            If node.ValueType = "Integer" Then
                Dim item = Me.Emit(InstructionCode.PushInteger, node.Span)
                item.IntegerValue = node.IntegerValue
                Return
            End If
            If node.ValueType = "Double" Then
                Dim item = Me.Emit(InstructionCode.PushDouble, node.Span)
                item.DoubleValue = node.DoubleValue
                Return
            End If
            If node.ValueType = "Boolean" Then
                Dim item = Me.Emit(InstructionCode.PushBoolean, node.Span)
                item.Flag = node.BooleanValue
                Return
            End If
            If node.ValueType = "String" Then
                Dim item = Me.Emit(InstructionCode.PushString, node.Span)
                item.Text = node.Text
                Return
            End If
            If node.ValueType = "Nothing" Then
                Me.Emit(InstructionCode.PushNothing, node.Span)
                Return
            End If
            CompilerSyntax.Fail(node.Span, "Unsupported literal type: " & node.ValueType)
        End Sub

        Private Sub EmitBinary(node As CompilerSyntax.Expression)
            Dim operation = UCase(node.Text)
            Me.EmitExpression(node.Left)
            If operation <> "AND" And operation <> "OR" Then
                Me.EmitExpression(node.Right)
                Dim item = Me.Emit(InstructionCode.Binary, node.Span)
                item.Text = operation
                Return
            End If

            Dim isOr = operation = "OR"
            Dim branch As Instruction
            If isOr Then
                branch = Me.Emit(InstructionCode.JumpIfTrue, node.Left.Span)
            Else
                branch = Me.Emit(InstructionCode.JumpIfFalse, node.Left.Span)
            End If
            Me.EmitExpression(node.Right)
            Dim finished = Me.Emit(InstructionCode.Jump, node.Span)
            Me.PatchJump(branch)
            Dim constant = Me.Emit(InstructionCode.PushBoolean, node.Span)
            constant.Flag = isOr
            Me.PatchJump(finished)
        End Sub

        Private Sub EmitExpression(node As CompilerSyntax.Expression)
            If node.Kind = "LiteralExpr" Then
                Me.EmitLiteral(node)
                Return
            End If
            If node.Kind = "NameExpr" Then
                Dim item = Me.Emit(InstructionCode.LoadName, node.Span)
                item.Text = node.Text
                Return
            End If
            If node.Kind = "MemberExpr" Then
                Me.EmitMember(node, False)
                Return
            End If
            If node.Kind = "IndexExpr" Then
                Me.EmitIndex(node, False)
                Return
            End If
            If node.Kind = "NewExpr" Then
                For Each argument In node.Arguments
                    Me.EmitExpression(argument)
                Next argument
                Dim created = Me.Emit(InstructionCode.NewObject, node.Span)
                created.Text = node.Text
                created.Operand = node.Arguments.Count
                Return
            End If
            If node.Kind = "NewArrayExpr" Then
                Me.EmitExpression(node.Left)
                Dim array = Me.Emit(InstructionCode.NewArray, node.Span)
                array.Text = node.Text
                Return
            End If
            If node.Kind = "UnaryExpr" Then
                Me.EmitExpression(node.Left)
                Dim item = Me.Emit(InstructionCode.Unary, node.Span)
                item.Text = UCase(node.Text)
                Return
            End If
            If node.Kind = "BinaryExpr" Then
                Me.EmitBinary(node)
                Return
            End If
            If node.Kind = "CallExpr" Then
                Me.EmitCall(node)
                Return
            End If
            CompilerSyntax.Fail(node.Span, "Unsupported expression: " & node.Kind)
        End Sub

        Private Sub RawReceiver(node As CompilerSyntax.Expression)
            If node.Kind = "NameExpr" Then
                Dim receiver = Me.Emit(InstructionCode.LoadReceiver, node.Span)
                receiver.Text = node.Text
                Return
            End If
            If node.Kind = "BaseExpr" Then
                Me.Emit(InstructionCode.LoadBase, node.Span)
                Return
            End If
            If node.Kind = "MemberExpr" Then
                Me.EmitMember(node, True)
                Return
            End If
            If node.Kind = "IndexExpr" Then
                Me.EmitIndex(node, True)
                Return
            End If
            Me.EmitExpression(node)
        End Sub

        Private Sub EmitMember(node As CompilerSyntax.Expression, raw As Boolean)
            If node.NullableArrayLength Then
                Me.EmitExpression(node.Left)
                Dim length = Me.Emit(InstructionCode.CallRoutine, node.Span)
                length.Text = "ArrayLen"
                length.Operand = 1
                length.Flag = True
                Return
            End If
            Me.RawReceiver(node.Left)
            Dim member = Me.Emit(InstructionCode.ReadMember, node.Span)
            member.Text = node.Text
            If raw Then
                member.Operand = 1
            End If
            member.Flag = node.Left.Kind = "BaseExpr"
        End Sub

        Private Sub ArrayAndIndex(node As CompilerSyntax.Expression)
            Me.EmitExpression(node.Left)
            Me.Emit(InstructionCode.RequireArray, node.Left.Span)
            Me.EmitExpression(node.Right)
        End Sub

        Private Sub EmitIndex(node As CompilerSyntax.Expression, raw As Boolean)
            Me.ArrayAndIndex(node)
            Dim access = Me.Emit(InstructionCode.ReadIndex, node.Span)
            access.Flag = raw
        End Sub

        Private Sub EmitAddress(target As CompilerSyntax.Expression)
            If target.Kind = "NameExpr" Then
                Dim address = Me.Emit(InstructionCode.AddressName, target.Span)
                address.Text = target.Text
                Return
            End If
            If target.Kind = "MemberExpr" Then
                Me.RawReceiver(target.Left)
                Dim address = Me.Emit(InstructionCode.AddressMember, target.Span)
                address.Text = target.Text
                address.Flag = target.Left.Kind = "BaseExpr"
                Return
            End If
            If target.Kind = "IndexExpr" Then
                Me.ArrayAndIndex(target)
                Me.Emit(InstructionCode.AddressIndex, target.Span)
                Return
            End If
            CompilerSyntax.Fail(target.Span, "Unsupported assignment target")
        End Sub

        Private Sub EmitCall(node As CompilerSyntax.Expression)
            Dim routineName As String? = Nothing
            Dim argumentCount = node.Arguments.Count
            Dim forceBuiltin = False
            Dim callee = node.Left
            If callee = Nothing Then
                routineName = node.Text
            Else
                If node.BoundRoutine <> "" Then
                    routineName = node.BoundRoutine
                    forceBuiltin = node.ForceBuiltin
                    If callee.Kind = "MemberExpr" Then
                        Me.EmitExpression(callee.Left)
                        argumentCount = argumentCount + 1
                    End If
                Else
                    If callee.Kind = "NameExpr" Or callee.Kind = "BuiltinNameExpr" Then
                        routineName = callee.Text
                        forceBuiltin = callee.Kind = "BuiltinNameExpr"
                    Else
                        If callee.Kind = "MemberExpr" Then
                            Me.RawReceiver(callee.Left)
                            Dim prepared = Me.Emit(InstructionCode.PrepareMethod, callee.Span)
                            prepared.Text = callee.Text
                            prepared.Flag = callee.Left.Kind = "BaseExpr"
                        Else
                            CompilerSyntax.Fail(callee.Span, "Unsupported call target: " & callee.Kind)
                        End If
                    End If
                End If
            End If
            For Each argument In node.Arguments
                Me.EmitExpression(argument)
            Next argument
            Dim item As Instruction
            If routineName = Nothing Then
                item = Me.Emit(InstructionCode.CallMethod, node.Span)
            Else
                item = Me.Emit(InstructionCode.CallRoutine, node.Span)
                item.Text = routineName
                item.Flag = forceBuiltin
            End If
            item.Operand = argumentCount
        End Sub

        Private Sub EmitConditional(node As CompilerSyntax.Statement)
            Me.EmitExpression(node.Value)
            Dim elseJump = Me.Emit(InstructionCode.JumpIfFalse, node.Value.Span)
            Me.ScopedBlock(node.Body, node.Span)
            Dim endJump = Me.Emit(InstructionCode.Jump, node.Span)
            Me.PatchJump(elseJump)
            Me.ScopedBlock(node.ElseBody, node.Span)
            Me.PatchJump(endJump)
        End Sub

        Private Sub EmitWhile(node As CompilerSyntax.Statement)
            Dim test = Me.Instructions.Count
            Me.EmitExpression(node.Value)
            Dim endJump = Me.Emit(InstructionCode.JumpIfFalse, node.Value.Span)
            Me.ScopedBlock(node.Body, node.Span)
            Dim repeatJump = Me.Emit(InstructionCode.Jump, node.Span)
            repeatJump.Operand = test
            Me.PatchJump(endJump)
        End Sub

        Private Sub EmitFor(node As CompilerSyntax.Statement)
            Me.EmitExpression(node.Value)
            Me.EmitExpression(node.Limit)
            If node.StepValue = Nothing Then
                Dim defaultStep = Me.Emit(InstructionCode.PushInteger, node.Span)
                defaultStep.IntegerValue = 1
            Else
                Me.EmitExpression(node.StepValue)
            End If
            Dim start = Me.Emit(InstructionCode.ForStart, node.Span)
            start.Text = node.Name
            start.TypeName = NullableName(node.DeclaredType)
            Dim testAddress = Me.Instructions.Count
            Dim test = Me.Emit(InstructionCode.ForTest, node.Span)
            Me.ScopedBlock(node.Body, node.Span)
            Dim nextItem = Me.Emit(InstructionCode.ForNext, node.Span)
            nextItem.Operand = testAddress
            Me.PatchJump(test)
            Me.Emit(InstructionCode.ForEnd, node.Span)
        End Sub

        Private Sub EmitForEach(node As CompilerSyntax.Statement)
            Me.EmitExpression(node.Value)
            Dim start = Me.Emit(InstructionCode.ForEachStart, node.Span)
            start.Text = node.Name
            start.TypeName = NullableName(node.ValueType)
            Dim testAddress = Me.Instructions.Count
            Dim test = Me.Emit(InstructionCode.ForEachTest, node.Span)
            Me.ScopedBlock(node.Body, node.Span)
            Dim nextItem = Me.Emit(InstructionCode.ForEachNext, node.Span)
            nextItem.Operand = testAddress
            Me.PatchJump(test)
            Me.Emit(InstructionCode.ForEachEnd, node.Span)
        End Sub

        Private Sub EmitTry(node As CompilerSyntax.Statement)
            Dim protectedRegion = Me.Emit(InstructionCode.TryEnter, node.Span)
            Me.EmitStatements(node.Body)
            Me.PatchJump(protectedRegion)
            If node.CatchSpan <> Nothing Then
                Dim catchRegion = Me.Emit(InstructionCode.CatchStart, node.CatchSpan)
                catchRegion.Text = NullableName(node.CatchName)
                Me.EmitStatements(node.CatchBody)
                Me.PatchJump(catchRegion)
            End If
            If node.FinallySpan <> Nothing Then
                Dim finallyRegion = Me.Emit(InstructionCode.FinallyStart, node.FinallySpan)
                Me.EmitStatements(node.FinallyBody)
                Me.PatchJump(finallyRegion)
            End If
            Me.Emit(InstructionCode.EndTry, node.Span)
        End Sub

        Private Sub EmitStatement(node As CompilerSyntax.Statement)
            If node.Kind = "DimStmt" Then
                If node.Value = Nothing Then
                    Dim defaultItem = Me.Emit(InstructionCode.LoadDefault, node.Span)
                    defaultItem.Text = node.DeclaredType
                Else
                    Me.EmitExpression(node.Value)
                End If
                Dim declaration = Me.Emit(InstructionCode.Declare, node.Span)
                declaration.Text = node.Name
                ' Scalar inference leaves the instruction type name absent.
                declaration.TypeName = NullableName(node.DeclaredType)
                If node.DeclaredType = "" Then
                    If node.ValueType = "Integer?" Or node.ValueType = "String?" Or InStr(CompilerSyntax.NameKey(node.ValueType), "(OF ") > 0 Then
                        declaration.TypeName = node.ValueType
                    End If
                End If
                Return
            End If
            If node.Kind = "AssignStmt" Then
                Me.EmitAddress(node.Target)
                Me.EmitExpression(node.Value)
                Me.Emit(InstructionCode.Store, node.Span)
                Return
            End If
            If node.Kind = "PrintStmt" Then
                Me.EmitExpression(node.Value)
                Me.Emit(InstructionCode.PrintValue, node.Span)
                Return
            End If
            If node.Kind = "IfStmt" Then
                Me.EmitConditional(node)
                Return
            End If
            If node.Kind = "WhileStmt" Then
                Me.EmitWhile(node)
                Return
            End If
            If node.Kind = "ForStmt" Then
                Me.EmitFor(node)
                Return
            End If
            If node.Kind = "ForEachStmt" Then
                Me.EmitForEach(node)
                Return
            End If
            If node.Kind = "TryStmt" Then
                Me.EmitTry(node)
                Return
            End If
            If node.Kind = "ThrowStmt" Then
                If node.Value = Nothing Then
                    Me.Emit(InstructionCode.Rethrow, node.Span)
                Else
                    Me.EmitExpression(node.Value)
                    Me.Emit(InstructionCode.ThrowValue, node.Span)
                End If
                Return
            End If
            If node.Kind = "ExprStmt" Then
                Me.EmitExpression(node.Value)
                Me.Emit(InstructionCode.Pop, node.Span)
                Return
            End If
            If node.Kind = "ReturnStmt" Then
                If node.Value = Nothing Then
                    Me.Emit(InstructionCode.PushNothing, node.Span)
                Else
                    Me.EmitExpression(node.Value)
                End If
                Me.Emit(InstructionCode.ReturnValue, node.Span)
                Return
            End If
            CompilerSyntax.Fail(node.Span, "Unsupported statement: " & node.Kind)
        End Sub

        Private Sub EmitStatements(nodes As List(Of CompilerSyntax.Statement))
            For Each node In nodes
                Me.EmitStatement(node)
            Next node
        End Sub

        Public Sub EmitBody(nodes As List(Of CompilerSyntax.Statement), span As CompilerSyntax.SourceLocation)
            Me.EmitStatements(nodes)
            Me.Emit(InstructionCode.PushNothing, span)
            Me.Emit(InstructionCode.ReturnValue, span)
        End Sub
    End Class

    Function NullableName(value As String) As String?
        If value = "" Then
            Return Nothing
        End If
        Return value
    End Function

    ' Metadata is JSON. The discriminator is the first property of each expression
    ' and statement, and numeric literals retain their lexical type. The general
    ' JSON library escapes strings and formats numeric values.
    Function Quote(value As String) As String
        Return JsonText(JsonFromString(value))
    End Function

    Function NullableNameJson(value As String) As String
        If value = "" Then
            Return "null"
        End If
        Return Quote(value)
    End Function

    Function SpanJson(span As CompilerSyntax.SourceLocation) As String
        Return "{""Line"":" & ToStr(span.Line) & ",""Column"":" & ToStr(span.Column) & ",""SourceName"":" & Quote(span.SourceName) & "}"
    End Function

    Function NameJson(name As String, span As CompilerSyntax.SourceLocation) As String
        Return "{""$kind"":""NameExpr"",""Name"":" & Quote(name) & ",""Span"":" & SpanJson(span) & "}"
    End Function

    Function LiteralJson(node As CompilerSyntax.Expression) As String
        If node.ValueType = "Nothing" Then
            Return "null"
        End If
        Dim prefix = "{""type"":" & Quote(node.ValueType) & ",""value"":"
        If node.ValueType = "Integer" Then
            Return prefix & JsonText(JsonFromInt(node.IntegerValue)) & "}"
        End If
        If node.ValueType = "Double" Then
            Return prefix & JsonText(JsonFromDbl(node.DoubleValue)) & "}"
        End If
        If node.ValueType = "Boolean" Then
            Return prefix & JsonText(JsonFromBool(node.BooleanValue)) & "}"
        End If
        If node.ValueType = "String" Then
            Return prefix & Quote(node.Text) & "}"
        End If
        CompilerSyntax.Fail(node.Span, "Unsupported literal type: " & node.ValueType)
        Return ""
    End Function

    Function ExpressionsJson(nodes As List(Of CompilerSyntax.Expression)) As String
        Dim items = New List(Of String)()
        For Each node In nodes
            items.Add(ExpressionJson(node))
        Next node
        Return "[" & Join(items.ToArray(), ",") & "]"
    End Function

    Function ExpressionJson(node As CompilerSyntax.Expression) As String
        If node = Nothing Then
            Return "null"
        End If
        If node.Kind = "NameExpr" Then
            Return NameJson(node.Text, node.Span)
        End If
        Dim prefix = "{""$kind"":" & Quote(node.Kind)
        Dim suffix = ",""Span"":" & SpanJson(node.Span) & "}"
        If node.Kind = "BuiltinNameExpr" Then
            Return prefix & ",""Name"":" & Quote(node.Text) & suffix
        End If
        If node.Kind = "BaseExpr" Then
            Return prefix & suffix
        End If
        If node.Kind = "LiteralExpr" Then
            Return prefix & ",""Value"":" & LiteralJson(node) & suffix
        End If
        If node.Kind = "UnaryExpr" Then
            Return prefix & ",""Operator"":" & Quote(UCase(node.Text)) & ",""Operand"":" & ExpressionJson(node.Left) & suffix
        End If
        If node.Kind = "BinaryExpr" Then
            Return prefix & ",""Left"":" & ExpressionJson(node.Left) & ",""Operator"":" & Quote(UCase(node.Text)) & ",""Right"":" & ExpressionJson(node.Right) & suffix
        End If
        If node.Kind = "MemberExpr" Then
            Return prefix & ",""Receiver"":" & ExpressionJson(node.Left) & ",""Name"":" & Quote(node.Text) & suffix
        End If
        If node.Kind = "IndexExpr" Then
            Return prefix & ",""Receiver"":" & ExpressionJson(node.Left) & ",""Index"":" & ExpressionJson(node.Right) & suffix
        End If
        If node.Kind = "NewExpr" Then
            Return prefix & ",""Arguments"":" & ExpressionsJson(node.Arguments) & ",""TypeName"":" & Quote(node.Text) & suffix
        End If
        If node.Kind = "NewArrayExpr" Then
            Return prefix & ",""ElementType"":" & Quote(node.Text) & ",""Length"":" & ExpressionJson(node.Left) & suffix
        End If
        If node.Kind = "CallExpr" Then
            Dim calleeJson As String
            If node.Left = Nothing Then
                calleeJson = NameJson(node.Text, node.Span)
            Else
                calleeJson = ExpressionJson(node.Left)
            End If
            Return prefix & ",""Arguments"":" & ExpressionsJson(node.Arguments) & ",""Callee"":" & calleeJson & suffix
        End If
        CompilerSyntax.Fail(node.Span, "Unsupported expression: " & node.Kind)
        Return ""
    End Function

    Function StatementsJson(nodes As List(Of CompilerSyntax.Statement)) As String
        Dim items = New List(Of String)()
        For Each node In nodes
            items.Add(StatementJson(node))
        Next node
        Return "[" & Join(items.ToArray(), ",") & "]"
    End Function

    Function StatementJson(node As CompilerSyntax.Statement) As String
        Dim prefix = "{""$kind"":" & Quote(node.Kind)
        Dim suffix = ",""Span"":" & SpanJson(node.Span) & "}"
        If node.Kind = "DimStmt" Then
            Return prefix & ",""Name"":" & Quote(node.Name) & ",""TypeName"":" & NullableNameJson(node.DeclaredType) & ",""Initializer"":" & ExpressionJson(node.Value) & suffix
        End If
        If node.Kind = "AssignStmt" Then
            Return prefix & ",""Target"":" & ExpressionJson(node.Target) & ",""Value"":" & ExpressionJson(node.Value) & suffix
        End If
        If node.Kind = "PrintStmt" Or node.Kind = "ReturnStmt" Or node.Kind = "ThrowStmt" Then
            Return prefix & ",""Value"":" & ExpressionJson(node.Value) & suffix
        End If
        If node.Kind = "ExprStmt" Then
            Return prefix & ",""Expression"":" & ExpressionJson(node.Value) & suffix
        End If
        If node.Kind = "IfStmt" Then
            Return prefix & ",""Condition"":" & ExpressionJson(node.Value) & ",""Then"":" & StatementsJson(node.Body) & ",""Else"":" & StatementsJson(node.ElseBody) & suffix
        End If
        If node.Kind = "WhileStmt" Then
            Return prefix & ",""Condition"":" & ExpressionJson(node.Value) & ",""Body"":" & StatementsJson(node.Body) & suffix
        End If
        If node.Kind = "ForStmt" Then
            Dim fields = ",""Variable"":" & Quote(node.Name) & ",""TypeName"":" & NullableNameJson(node.DeclaredType)
            fields = fields & ",""Start"":" & ExpressionJson(node.Value) & ",""End"":" & ExpressionJson(node.Limit) & ",""Step"":" & ExpressionJson(node.StepValue)
            Return prefix & fields & ",""Body"":" & StatementsJson(node.Body) & suffix
        End If
        If node.Kind = "ForEachStmt" Then
            Dim fields = ",""Variable"":" & Quote(node.Name) & ",""TypeName"":" & NullableNameJson(node.DeclaredType)
            fields = fields & ",""Collection"":" & ExpressionJson(node.Value)
            Return prefix & fields & ",""Body"":" & StatementsJson(node.Body) & suffix
        End If
        If node.Kind = "TryStmt" Then
            Dim catchJson = "null"
            If node.CatchSpan <> Nothing Then
                catchJson = "{""Variable"":" & NullableNameJson(node.CatchName) & ",""Body"":" & StatementsJson(node.CatchBody) & ",""Span"":" & SpanJson(node.CatchSpan) & "}"
            End If
            Dim finallyJson = "null"
            If node.FinallySpan <> Nothing Then
                finallyJson = "{""Body"":" & StatementsJson(node.FinallyBody) & ",""Span"":" & SpanJson(node.FinallySpan) & "}"
            End If
            Return prefix & ",""Body"":" & StatementsJson(node.Body) & ",""Catch"":" & catchJson & ",""Finally"":" & finallyJson & suffix
        End If
        CompilerSyntax.Fail(node.Span, "Unsupported statement: " & node.Kind)
        Return ""
    End Function

    Function RoutineJson(routine As CompilerSyntax.Routine) As String
        Dim parameters = New List(Of String)()
        For Each parameter In routine.Parameters
            parameters.Add("{""Name"":" & Quote(parameter.Name) & ",""TypeName"":" & Quote(parameter.TypeName) & ",""Span"":" & SpanJson(parameter.Span) & "}")
        Next parameter
        Dim result = "{""Parameters"":[" & Join(parameters.ToArray(), ",") & "]"
        result = result & ",""ReturnType"":" & NullableNameJson(routine.ReturnType) & ",""Body"":" & StatementsJson(routine.Body)
        result = result & ",""Name"":" & Quote(routine.Name) & ",""Access"":" & ToStr(routine.Access) & ",""VirtualKind"":0"
        Return result & ",""Span"":" & SpanJson(routine.Span) & "}"
    End Function

    Function FieldJson(field As CompilerSyntax.FieldDeclaration) As String
        Return "{""$kind"":""FieldDecl"",""TypeName"":" & Quote(field.TypeName) & ",""Name"":" & Quote(field.Name) & ",""Access"":" & ToStr(field.Access) & ",""VirtualKind"":0,""Span"":" & SpanJson(field.Span) & "}"
    End Function

    Function ClassJson(declaration As CompilerSyntax.ClassDeclaration) As String
        Dim members = New List(Of String)()
        For Each member In declaration.Members
            If member.Field <> Nothing Then
                members.Add(FieldJson(member.Field))
            Else
                ' RoutineJson does not include the member discriminator because the same
                ' routine representation is used for top-level routine declarations.
                Dim routine = RoutineJson(member.Method)
                members.Add("{""$kind"":""RoutineDecl""," & Mid(routine, 2, Len(routine) - 1))
            End If
        Next member
        Return "{""Name"":" & Quote(declaration.Name) & ",""Members"":[" & Join(members.ToArray(), ",") & "],""IsAbstract"":false,""BaseTypeName"":null,""Interfaces"":[],""Span"":" & SpanJson(declaration.Span) & "}"
    End Function

    Function EnumJson(declaration As CompilerSyntax.EnumDeclaration) As String
        Dim members = New List(Of String)()
        For Each member In declaration.Members
            members.Add("{""Name"":" & Quote(member.Name) & ",""Value"":" & ToStr(member.Value) & ",""Span"":" & SpanJson(member.Span) & "}")
        Next member
        Return "{""Name"":" & Quote(declaration.Name) & ",""Members"":[" & Join(members.ToArray(), ",") & "],""Span"":" & SpanJson(declaration.Span) & "}"
    End Function

    Function ProgramJson(tree As CompilerSyntax.ProgramTree) As String
        Dim classes = New List(Of String)()
        For Each declaration In tree.Classes
            classes.Add(ClassJson(declaration))
        Next declaration
        Dim routines = New List(Of String)()
        For Each routine In tree.Routines
            routines.Add(RoutineJson(routine))
        Next routine
        Dim enums = New List(Of String)()
        For Each declaration In tree.Enums
            enums.Add(EnumJson(declaration))
        Next declaration
        Dim result = "{""Classes"":[" & Join(classes.ToArray(), ",") & "],""Routines"":[" & Join(routines.ToArray(), ",") & "]"
        result = result & ",""Statements"":" & StatementsJson(tree.Statements)
        result = result & ",""Records"":[],""Enums"":[" & Join(enums.ToArray(), ",") & "],""Interfaces"":[],""ModuleName"":null,""Imports"":[]"
        Return result & ",""Span"":" & SpanJson(tree.Span) & "}"
    End Function

    Sub AppendString(parts As List(Of BinaryData), value As String?)
        If value = Nothing Then
            parts.Add(BinaryInt32(-1))
        Else
            Dim data = BinaryUtf8(ToStr(value))
            parts.Add(BinaryInt32(data.Length))
            parts.Add(data)
        End If
    End Sub

    Sub AppendInstruction(parts As List(Of BinaryData), item As Instruction)
        parts.Add(BinaryByte(ToInt(item.Code)))
        parts.Add(BinaryInt32(item.Span.Line))
        parts.Add(BinaryInt32(item.Span.Column))
        AppendString(parts, item.Span.SourceName)
        AppendString(parts, item.Text)
        AppendString(parts, item.TypeName)
        parts.Add(BinaryInt32(item.Operand))
        parts.Add(BinaryInt64(item.IntegerValue))
        parts.Add(BinaryDouble(item.DoubleValue))
        If item.Flag Then
            parts.Add(BinaryByte(1))
        Else
            parts.Add(BinaryByte(0))
        End If
    End Sub

    Sub AppendBody(parts As List(Of BinaryData), name As String, nodes As List(Of CompilerSyntax.Statement), span As CompilerSyntax.SourceLocation)
        Dim emitter = New BodyEmitter()
        emitter.EmitBody(nodes, span)
        AppendString(parts, name)
        parts.Add(BinaryInt32(emitter.Instructions.Count))
        ' Consolidate instruction fields in batches so large bodies do not retain
        ' a separate BinaryData object for every encoded field until publication.
        Dim fragments = New List(Of BinaryData)()
        For Each item In emitter.Instructions
            AppendInstruction(fragments, item)
            If fragments.Count >= 8192 Then
                parts.Add(BinaryConcat(fragments.ToArray()))
                fragments.Clear()
            End If
        Next item
        If fragments.Count > 0 Then
            parts.Add(BinaryConcat(fragments.ToArray()))
        End If
    End Sub

    Sub WriteProgram(tree As CompilerSyntax.ProgramTree, outputPath As String)
        Dim parts = New List(Of BinaryData)()
        Dim metadata = BinaryUtf8(ProgramJson(tree))
        parts.Add(BinaryUtf8("BLBC"))
        parts.Add(BinaryInt32(1))
        parts.Add(BinaryByte(1))
        parts.Add(BinaryInt32(metadata.Length))
        parts.Add(metadata)
        Dim bodyCount = tree.Routines.Count + 1
        For Each declaration In tree.Classes
            For Each member In declaration.Members
                If member.Method <> Nothing Then
                    bodyCount = bodyCount + 1
                End If
            Next member
        Next declaration
        parts.Add(BinaryInt32(bodyCount))
        AppendBody(parts, "main", tree.Statements, tree.Span)
        For Each routine In tree.Routines
            AppendBody(parts, "routine:" & routine.Name, routine.Body, routine.Span)
        Next routine
        For Each declaration In tree.Classes
            For Each member In declaration.Members
                If member.Method <> Nothing Then
                    Dim routine = member.Method
                    AppendBody(parts, "method:" & declaration.Name & "." & routine.Name, routine.Body, routine.Span)
                End If
            Next member
        Next declaration

        ' Hash the full payload before opening the destination file.
        Dim payload = BinaryConcat(parts.ToArray())
        Dim artifact = New BinaryData[2]
        artifact[0] = payload
        artifact[1] = BinarySha256(payload)
        Dim complete = BinaryConcat(artifact)
        complete.Save(outputPath)
    End Sub
End Module
