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
        PackArguments = 37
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
        AsyncStart = 48
        AsyncStartRoutine = 49
        AsyncStartMethod = 50
        WaitStartRoutine = 51
        WaitStartMethod = 52
        TransactionEnter = 53
        EndTransaction = 54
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

    Class PreparedCall
        Public RoutineName As String?
        Public ForceBuiltin As Boolean
        Public ArgumentCount As Integer
    End Class

    Class Body
        Public Name As String
        Public Instructions As List(Of Instruction)

        Public Sub New(name As String, instructions As List(Of Instruction))
            Me.Name = name
            Me.Instructions = instructions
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
            If node.Kind = "CastExpr" Then
                Me.EmitExpression(node.Left)
                Dim conversion = Me.Emit(InstructionCode.CastValue, node.Span)
                conversion.Text = node.Text
                conversion.Flag = node.IsTryCast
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

        Private Function PrepareCall(node As CompilerSyntax.Expression) As PreparedCall
            Dim preparedCall = New PreparedCall()
            preparedCall.ArgumentCount = node.Arguments.Count
            Dim callee = node.Left
            If callee = Nothing Then
                preparedCall.RoutineName = node.Text
            Else
                If node.BoundRoutine <> "" Then
                    preparedCall.RoutineName = node.BoundRoutine
                    preparedCall.ForceBuiltin = node.ForceBuiltin
                    If callee.Kind = "MemberExpr" Then
                        Me.EmitExpression(callee.Left)
                        preparedCall.ArgumentCount = preparedCall.ArgumentCount + 1
                    End If
                Else
                    If callee.Kind = "NameExpr" Or callee.Kind = "BuiltinNameExpr" Then
                        preparedCall.RoutineName = callee.Text
                        preparedCall.ForceBuiltin = callee.Kind = "BuiltinNameExpr"
                    Else
                        If callee.Kind = "MemberExpr" Then
                            Me.RawReceiver(callee.Left)
                            Dim prepared = Me.Emit(InstructionCode.PrepareMethod, callee.Span)
                            prepared.Text = callee.Text
                            If node.BoundMethodName <> "" Then
                                prepared.Text = node.BoundMethodName
                            End If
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
            Return preparedCall
        End Function

        Private Sub EmitCall(node As CompilerSyntax.Expression)
            Dim callDetails = Me.PrepareCall(node)
            Dim item As Instruction
            If callDetails.RoutineName = Nothing Then
                item = Me.Emit(InstructionCode.CallMethod, node.Span)
            Else
                item = Me.Emit(InstructionCode.CallRoutine, node.Span)
                item.Text = callDetails.RoutineName
                item.Flag = callDetails.ForceBuiltin
            End If
            item.Operand = callDetails.ArgumentCount
        End Sub

        Private Sub EmitAsyncHandler(handler As CompilerSyntax.Expression)
            If handler.Kind = "NameExpr" Then
                Dim named = Me.Emit(InstructionCode.PushString, handler.Span)
                named.Text = handler.Text
                Return
            End If
            If handler.Kind = "MemberExpr" Then
                Me.RawReceiver(handler.Left)
                Dim prepared = Me.Emit(InstructionCode.PrepareMethod, handler.Span)
                prepared.Text = handler.Text
                prepared.Flag = handler.Left.Kind = "BaseExpr"
                Return
            End If
            CompilerSyntax.Fail(handler.Span, "Unresolved Async handler.")
        End Sub

        Private Sub EmitSchedule(node As CompilerSyntax.Statement)
            Dim sender = node.BoundSender
            If Not node.IsWait And node.Value.Kind = "NameExpr" And sender.Left.Kind = "NameExpr" Then
                Me.EmitAsyncHandler(node.Target)
                Dim legacy = Me.Emit(InstructionCode.AsyncStart, node.Span)
                legacy.Text = sender.Left.Text
                legacy.TypeName = node.DeclaredType
                Return
            End If

            Dim callDetails = Me.PrepareCall(sender)
            Me.EmitAsyncHandler(node.Target)
            Dim code As InstructionCode
            If node.IsWait Then
                If node.Limit <> Nothing Then
                    Me.EmitExpression(node.Limit)
                Else
                    Dim timeout = Me.Emit(InstructionCode.PushInteger, node.Span)
                    timeout.IntegerValue = 60
                End If
                If callDetails.RoutineName = Nothing Then
                    code = InstructionCode.WaitStartMethod
                Else
                    code = InstructionCode.WaitStartRoutine
                End If
            Else
                If callDetails.RoutineName = Nothing Then
                    code = InstructionCode.AsyncStartMethod
                Else
                    code = InstructionCode.AsyncStartRoutine
                End If
            End If
            Dim scheduled = Me.Emit(code, sender.Span)
            scheduled.Text = callDetails.RoutineName
            scheduled.TypeName = node.DeclaredType
            scheduled.Operand = callDetails.ArgumentCount
            scheduled.Flag = callDetails.ForceBuiltin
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
            If node.Kind = "TransactionStmt" Then
                Dim entry = Me.Emit(InstructionCode.TransactionEnter, node.Span)
                Me.EmitStatements(node.Body)
                Me.PatchJump(entry)
                Me.Emit(InstructionCode.EndTransaction, node.Span)
                Return
            End If
            If node.Kind = "AsyncStmt" Then
                Me.EmitSchedule(node)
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

        Public Sub EmitBody(nodes As List(Of CompilerSyntax.Statement), span As CompilerSyntax.SourceLocation, first As Integer)
            For index As Integer = first To nodes.Count - 1
                Me.EmitStatement(nodes[index])
            Next index
            Me.Emit(InstructionCode.PushNothing, span)
            Me.Emit(InstructionCode.ReturnValue, span)
        End Sub

        Public Sub EmitBaseArguments(call As CompilerSyntax.Expression)
            For Each argument In call.Arguments
                Me.EmitExpression(argument)
            Next argument
            Dim packed = Me.Emit(InstructionCode.PackArguments, call.Span)
            packed.Operand = call.Arguments.Count
            Me.Emit(InstructionCode.ReturnValue, call.Span)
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
    Function Quote(value As String, quoted As Dictionary(Of String, String)) As String
        ' Kinds, paths and identifiers recur throughout a syntax tree. Cache their
        ' exact JSON representation for this document, bounding memory retained
        ' for unusually large or distinct source strings.
        If Len(value) <= 2048 Then
            If quoted.ContainsKey(value) Then
                Return quoted[value]
            End If
            Dim encoded = JsonText(JsonFromString(value))
            If quoted.Count < 4096 Then
                quoted.Add(value, encoded)
            End If
            Return encoded
        End If
        Return JsonText(JsonFromString(value))
    End Function

    Function BooleanJson(value As Boolean) As String
        If value Then
            Return "true"
        End If
        Return "false"
    End Function

    Function NullableNameJson(value As String, quoted As Dictionary(Of String, String)) As String
        If value = "" Then
            Return "null"
        End If
        Return Quote(value, quoted)
    End Function

    Function SpanJson(span As CompilerSyntax.SourceLocation, quoted As Dictionary(Of String, String)) As String
        Return "{""Line"":" & ToStr(span.Line) & ",""Column"":" & ToStr(span.Column) & ",""SourceName"":" & Quote(span.SourceName, quoted) & "}"
    End Function

    Function NameJson(name As String, span As CompilerSyntax.SourceLocation, quoted As Dictionary(Of String, String)) As String
        Return "{""$kind"":""NameExpr"",""Name"":" & Quote(name, quoted) & ",""Span"":" & SpanJson(span, quoted) & "}"
    End Function

    Function LiteralJson(node As CompilerSyntax.Expression, quoted As Dictionary(Of String, String)) As String
        If node.ValueType = "Nothing" Then
            Return "null"
        End If
        Dim prefix = "{""type"":" & Quote(node.ValueType, quoted) & ",""value"":"
        If node.ValueType = "Integer" Then
            Return prefix & ToStr(node.IntegerValue) & "}"
        End If
        If node.ValueType = "Double" Then
            Return prefix & JsonText(JsonFromDbl(node.DoubleValue)) & "}"
        End If
        If node.ValueType = "Boolean" Then
            Return prefix & BooleanJson(node.BooleanValue) & "}"
        End If
        If node.ValueType = "String" Then
            Return prefix & Quote(node.Text, quoted) & "}"
        End If
        CompilerSyntax.Fail(node.Span, "Unsupported literal type: " & node.ValueType)
        Return ""
    End Function

    Function ExpressionsJson(nodes As List(Of CompilerSyntax.Expression), quoted As Dictionary(Of String, String)) As String
        Dim items = New List(Of String)()
        For Each node In nodes
            items.Add(ExpressionJson(node, quoted))
        Next node
        Return "[" & Join(items.ToArray(), ",") & "]"
    End Function

    Function NamesJson(names As List(Of String), quoted As Dictionary(Of String, String)) As String
        Dim items = New List(Of String)()
        For Each name In names
            items.Add(Quote(name, quoted))
        Next name
        Return "[" & Join(items.ToArray(), ",") & "]"
    End Function

    Function TemplateFields(parameters As List(Of String), constraints As Dictionary(Of String, List(Of String)), quoted As Dictionary(Of String, String)) As String
        Dim result = ""
        If parameters <> Nothing Then
            result = ",""TypeParameters"":" & NamesJson(parameters, quoted)
        End If
        If constraints <> Nothing Then
            Dim items = New List(Of String)()
            For Each name In constraints.Keys()
                items.Add(Quote(name, quoted) & ":" & NamesJson(constraints[name], quoted))
            Next name
            result = result & ",""TypeConstraints"":{" & Join(items.ToArray(), ",") & "}"
        End If
        Return result
    End Function

    Function ExpressionJson(node As CompilerSyntax.Expression, quoted As Dictionary(Of String, String)) As String
        If node = Nothing Then
            Return "null"
        End If
        If node.Kind = "NameExpr" Then
            Return NameJson(node.Text, node.Span, quoted)
        End If
        Dim prefix = "{""$kind"":" & Quote(node.Kind, quoted)
        Dim suffix = ",""Span"":" & SpanJson(node.Span, quoted) & "}"
        If node.Kind = "BuiltinNameExpr" Then
            Return prefix & ",""Name"":" & Quote(node.Text, quoted) & suffix
        End If
        If node.Kind = "BaseExpr" Then
            Return prefix & suffix
        End If
        If node.Kind = "LiteralExpr" Then
            Return prefix & ",""Value"":" & LiteralJson(node, quoted) & suffix
        End If
        If node.Kind = "UnaryExpr" Then
            Return prefix & ",""Operator"":" & Quote(UCase(node.Text), quoted) & ",""Operand"":" & ExpressionJson(node.Left, quoted) & suffix
        End If
        If node.Kind = "BinaryExpr" Then
            Return prefix & ",""Left"":" & ExpressionJson(node.Left, quoted) & ",""Operator"":" & Quote(UCase(node.Text), quoted) & ",""Right"":" & ExpressionJson(node.Right, quoted) & suffix
        End If
        If node.Kind = "MemberExpr" Then
            Return prefix & ",""Receiver"":" & ExpressionJson(node.Left, quoted) & ",""Name"":" & Quote(node.Text, quoted) & suffix
        End If
        If node.Kind = "IndexExpr" Then
            Return prefix & ",""Receiver"":" & ExpressionJson(node.Left, quoted) & ",""Index"":" & ExpressionJson(node.Right, quoted) & suffix
        End If
        If node.Kind = "NewExpr" Then
            Return prefix & ",""Arguments"":" & ExpressionsJson(node.Arguments, quoted) & ",""TypeName"":" & Quote(node.Text, quoted) & suffix
        End If
        If node.Kind = "NewArrayExpr" Then
            Return prefix & ",""ElementType"":" & Quote(node.Text, quoted) & ",""Length"":" & ExpressionJson(node.Left, quoted) & suffix
        End If
        If node.Kind = "CastExpr" Then
            Return prefix & ",""Value"":" & ExpressionJson(node.Left, quoted) & ",""TypeName"":" & Quote(node.Text, quoted) & ",""IsTry"":" & BooleanJson(node.IsTryCast) & suffix
        End If
        If node.Kind = "CallExpr" Then
            Dim calleeJson As String
            If node.Left = Nothing Then
                calleeJson = NameJson(node.Text, node.Span, quoted)
            Else
                calleeJson = ExpressionJson(node.Left, quoted)
            End If
            Dim result = prefix & ",""Arguments"":" & ExpressionsJson(node.Arguments, quoted) & ",""Callee"":" & calleeJson
            If node.TypeArguments <> Nothing Then
                result = result & ",""TypeArguments"":" & NamesJson(node.TypeArguments, quoted)
            End If
            Return result & suffix
        End If
        CompilerSyntax.Fail(node.Span, "Unsupported expression: " & node.Kind)
        Return ""
    End Function

    Function StatementsJson(nodes As List(Of CompilerSyntax.Statement), quoted As Dictionary(Of String, String)) As String
        If nodes = Nothing Then
            Return "null"
        End If
        Dim items = New List(Of String)()
        For Each node In nodes
            items.Add(StatementJson(node, quoted))
        Next node
        Return "[" & Join(items.ToArray(), ",") & "]"
    End Function

    Function StatementJson(node As CompilerSyntax.Statement, quoted As Dictionary(Of String, String)) As String
        Dim prefix = "{""$kind"":" & Quote(node.Kind, quoted)
        Dim suffix = ",""Span"":" & SpanJson(node.Span, quoted) & "}"
        If node.Kind = "DimStmt" Then
            Return prefix & ",""Name"":" & Quote(node.Name, quoted) & ",""TypeName"":" & NullableNameJson(node.DeclaredType, quoted) & ",""Initializer"":" & ExpressionJson(node.Value, quoted) & suffix
        End If
        If node.Kind = "AssignStmt" Then
            Return prefix & ",""Target"":" & ExpressionJson(node.Target, quoted) & ",""Value"":" & ExpressionJson(node.Value, quoted) & suffix
        End If
        If node.Kind = "PrintStmt" Or node.Kind = "ReturnStmt" Or node.Kind = "ThrowStmt" Then
            Return prefix & ",""Value"":" & ExpressionJson(node.Value, quoted) & suffix
        End If
        If node.Kind = "ExprStmt" Then
            Return prefix & ",""Expression"":" & ExpressionJson(node.Value, quoted) & suffix
        End If
        If node.Kind = "IfStmt" Then
            Return prefix & ",""Condition"":" & ExpressionJson(node.Value, quoted) & ",""Then"":" & StatementsJson(node.Body, quoted) & ",""Else"":" & StatementsJson(node.ElseBody, quoted) & suffix
        End If
        If node.Kind = "WhileStmt" Then
            Return prefix & ",""Condition"":" & ExpressionJson(node.Value, quoted) & ",""Body"":" & StatementsJson(node.Body, quoted) & suffix
        End If
        If node.Kind = "ForStmt" Then
            Dim fields = ",""Variable"":" & Quote(node.Name, quoted) & ",""TypeName"":" & NullableNameJson(node.DeclaredType, quoted)
            fields = fields & ",""Start"":" & ExpressionJson(node.Value, quoted) & ",""End"":" & ExpressionJson(node.Limit, quoted) & ",""Step"":" & ExpressionJson(node.StepValue, quoted)
            Return prefix & fields & ",""Body"":" & StatementsJson(node.Body, quoted) & suffix
        End If
        If node.Kind = "ForEachStmt" Then
            Dim fields = ",""Variable"":" & Quote(node.Name, quoted) & ",""TypeName"":" & NullableNameJson(node.DeclaredType, quoted)
            fields = fields & ",""Collection"":" & ExpressionJson(node.Value, quoted)
            Return prefix & fields & ",""Body"":" & StatementsJson(node.Body, quoted) & suffix
        End If
        If node.Kind = "TryStmt" Then
            Dim catchJson = "null"
            If node.CatchSpan <> Nothing Then
                catchJson = "{""Variable"":" & NullableNameJson(node.CatchName, quoted) & ",""Body"":" & StatementsJson(node.CatchBody, quoted) & ",""Span"":" & SpanJson(node.CatchSpan, quoted) & "}"
            End If
            Dim finallyJson = "null"
            If node.FinallySpan <> Nothing Then
                finallyJson = "{""Body"":" & StatementsJson(node.FinallyBody, quoted) & ",""Span"":" & SpanJson(node.FinallySpan, quoted) & "}"
            End If
            Return prefix & ",""Body"":" & StatementsJson(node.Body, quoted) & ",""Catch"":" & catchJson & ",""Finally"":" & finallyJson & suffix
        End If
        If node.Kind = "TransactionStmt" Then
            Return prefix & ",""Body"":" & StatementsJson(node.Body, quoted) & suffix
        End If
        If node.Kind = "AsyncStmt" Then
            Dim result = prefix & ",""Sender"":" & ExpressionJson(node.Value, quoted) & ",""ResultType"":" & Quote(node.DeclaredType, quoted) & ",""Handler"":" & ExpressionJson(node.Target, quoted)
            If node.IsWait Then
                result = result & ",""IsWait"":true"
            End If
            If node.Limit <> Nothing Then
                result = result & ",""Timeout"":" & ExpressionJson(node.Limit, quoted)
            End If
            Return result & suffix
        End If
        CompilerSyntax.Fail(node.Span, "Unsupported statement: " & node.Kind)
        Return ""
    End Function

    Function RoutineJson(routine As CompilerSyntax.Routine, quoted As Dictionary(Of String, String)) As String
        Dim parameters = New List(Of String)()
        For Each parameter In routine.Parameters
            parameters.Add("{""Name"":" & Quote(parameter.Name, quoted) & ",""TypeName"":" & Quote(parameter.TypeName, quoted) & ",""Span"":" & SpanJson(parameter.Span, quoted) & "}")
        Next parameter
        Dim result = "{""Parameters"":[" & Join(parameters.ToArray(), ",") & "]"
        result = result & ",""ReturnType"":" & NullableNameJson(routine.ReturnType, quoted) & ",""Body"":" & StatementsJson(routine.Body, quoted)
        result = result & TemplateFields(routine.TypeParameters, routine.TypeConstraints, quoted)
        result = result & ",""Name"":" & Quote(routine.Name, quoted) & ",""Access"":" & ToStr(routine.Access) & ",""VirtualKind"":" & ToStr(routine.VirtualKind)
        Return result & ",""Span"":" & SpanJson(routine.Span, quoted) & "}"
    End Function

    Function FieldJson(field As CompilerSyntax.FieldDeclaration, quoted As Dictionary(Of String, String)) As String
        Return "{""TypeName"":" & Quote(field.TypeName, quoted) & ",""Name"":" & Quote(field.Name, quoted) & ",""Access"":" & ToStr(field.Access) & ",""VirtualKind"":" & ToStr(field.VirtualKind) & ",""Span"":" & SpanJson(field.Span, quoted) & "}"
    End Function

    Function PropertyJson(member As CompilerSyntax.PropertyDeclaration, quoted As Dictionary(Of String, String)) As String
        Dim result = "{""TypeName"":" & Quote(member.TypeName, quoted) & ",""IsReadOnly"":" & BooleanJson(member.IsReadOnly)
        result = result & ",""Getter"":" & StatementsJson(member.Getter, quoted) & ",""Setter"":" & StatementsJson(member.Setter, quoted)
        result = result & ",""Name"":" & Quote(member.Name, quoted) & ",""Access"":" & ToStr(member.Access) & ",""VirtualKind"":" & ToStr(member.VirtualKind)
        Return result & ",""Span"":" & SpanJson(member.Span, quoted) & "}"
    End Function

    Function MembersJson(declarations As List(Of CompilerSyntax.ClassMember), quoted As Dictionary(Of String, String)) As String
        Dim members = New List(Of String)()
        For Each member In declarations
            Dim kind As String
            Dim item As String
            If member.Field <> Nothing Then
                kind = "FieldDecl"
                item = FieldJson(member.Field, quoted)
            Else
                If member.PropertyMember <> Nothing Then
                    kind = "PropertyDecl"
                    item = PropertyJson(member.PropertyMember, quoted)
                Else
                    kind = "RoutineDecl"
                    item = RoutineJson(member.Method, quoted)
                End If
            End If
            members.Add("{""$kind"":" & Quote(kind, quoted) & "," & Mid(item, 2, Len(item) - 1))
        Next member
        Return "[" & Join(members.ToArray(), ",") & "]"
    End Function

    Function ClassJson(declaration As CompilerSyntax.ClassDeclaration, quoted As Dictionary(Of String, String)) As String
        Dim result = "{""Name"":" & Quote(declaration.Name, quoted) & ",""Members"":" & MembersJson(declaration.Members, quoted)
        result = result & TemplateFields(declaration.TypeParameters, declaration.TypeConstraints, quoted)
        result = result & ",""IsAbstract"":" & BooleanJson(declaration.IsAbstract) & ",""BaseTypeName"":" & NullableNameJson(declaration.BaseTypeName, quoted)
        Return result & ",""Interfaces"":" & NamesJson(declaration.Interfaces, quoted) & ",""Span"":" & SpanJson(declaration.Span, quoted) & "}"
    End Function

    Function InterfaceJson(declaration As CompilerSyntax.InterfaceDeclaration, quoted As Dictionary(Of String, String)) As String
        Dim result = "{""Name"":" & Quote(declaration.Name, quoted) & ",""Members"":" & MembersJson(declaration.Members, quoted)
        result = result & TemplateFields(declaration.TypeParameters, declaration.TypeConstraints, quoted)
        Return result & ",""BaseInterfaces"":" & NamesJson(declaration.BaseInterfaces, quoted) & ",""Span"":" & SpanJson(declaration.Span, quoted) & "}"
    End Function

    Function RecordJson(declaration As CompilerSyntax.RecordDeclaration, quoted As Dictionary(Of String, String)) As String
        Dim fields = New List(Of String)()
        For Each field In declaration.Fields
            fields.Add(FieldJson(field, quoted))
        Next field
        Return "{""Name"":" & Quote(declaration.Name, quoted) & ",""Fields"":[" & Join(fields.ToArray(), ",") & "],""Span"":" & SpanJson(declaration.Span, quoted) & "}"
    End Function

    Function EnumJson(declaration As CompilerSyntax.EnumDeclaration, quoted As Dictionary(Of String, String)) As String
        Dim members = New List(Of String)()
        For Each member In declaration.Members
            members.Add("{""Name"":" & Quote(member.Name, quoted) & ",""Value"":" & ToStr(member.Value) & ",""Span"":" & SpanJson(member.Span, quoted) & "}")
        Next member
        Return "{""Name"":" & Quote(declaration.Name, quoted) & ",""Members"":[" & Join(members.ToArray(), ",") & "],""Span"":" & SpanJson(declaration.Span, quoted) & "}"
    End Function

    Function ProgramMetadata(tree As CompilerSyntax.ProgramTree, quoted As Dictionary(Of String, String)) As String
        Dim classes = New List(Of String)()
        For Each declaration In tree.Classes
            classes.Add(ClassJson(declaration, quoted))
        Next declaration
        Dim routines = New List(Of String)()
        For Each routine In tree.Routines
            routines.Add(RoutineJson(routine, quoted))
        Next routine
        Dim enums = New List(Of String)()
        For Each declaration In tree.Enums
            enums.Add(EnumJson(declaration, quoted))
        Next declaration
        Dim records = New List(Of String)()
        For Each declaration In tree.Records
            records.Add(RecordJson(declaration, quoted))
        Next declaration
        Dim interfaces = New List(Of String)()
        For Each declaration In tree.Interfaces
            interfaces.Add(InterfaceJson(declaration, quoted))
        Next declaration
        Dim imports = New List(Of String)()
        For Each declaration In tree.Imports
            imports.Add("{""Target"":" & Quote(declaration.Target, quoted) & ",""IsPath"":" & BooleanJson(declaration.IsPath) & ",""Span"":" & SpanJson(declaration.Span, quoted) & "}")
        Next declaration
        Dim result = "{""Classes"":[" & Join(classes.ToArray(), ",") & "],""Routines"":[" & Join(routines.ToArray(), ",") & "]"
        result = result & ",""Statements"":" & StatementsJson(tree.Statements, quoted)
        result = result & ",""Records"":[" & Join(records.ToArray(), ",") & "],""Enums"":[" & Join(enums.ToArray(), ",") & "]"
        result = result & ",""Interfaces"":[" & Join(interfaces.ToArray(), ",") & "],""ModuleName"":" & NullableNameJson(tree.ModuleName, quoted)
        result = result & ",""Imports"":[" & Join(imports.ToArray(), ",") & "]"
        Return result & ",""Span"":" & SpanJson(tree.Span, quoted) & "}"
    End Function

    Function ProgramJson(tree As CompilerSyntax.ProgramTree) As String
        Dim quoted = New Dictionary(Of String, String)()
        Return ProgramMetadata(tree, quoted)
    End Function

    Class EncodingCache
        Public Opcodes As BinaryData[]
        Public SmallIntegers As BinaryData[]
        Public Strings As Dictionary(Of String, BinaryData)
        Public NullString As BinaryData
        Public LastSource As String
        Public SourceData As BinaryData
        Public LastLine As Integer
        Public LineData As BinaryData
        Public Flags As BinaryData[]
        Public ZeroDouble As BinaryData
        Public ZeroTails As BinaryData[]
        Public ZeroNumericTails As BinaryData[]

        Public Sub New()
            Me.Opcodes = New BinaryData[55]
            For code As Integer = 0 To Me.Opcodes.Length - 1
                Me.Opcodes[code] = BinaryByte(code)
            Next code
            Me.SmallIntegers = New BinaryData[256]
            For value As Integer = 0 To Me.SmallIntegers.Length - 1
                Me.SmallIntegers[value] = BinaryInt32(value)
            Next value
            Me.Strings = New Dictionary(Of String, BinaryData)()
            Me.NullString = BinaryInt32(-1)
            Me.Flags = New BinaryData[2]
            Me.Flags[0] = BinaryByte(0)
            Me.Flags[1] = BinaryByte(1)
            Me.ZeroDouble = BinaryDouble(0.0)
            Me.ZeroTails = New BinaryData[2]
            Me.ZeroNumericTails = New BinaryData[2]
            Dim tail = New BinaryData[4]
            tail[0] = Me.SmallIntegers[0]
            tail[1] = BinaryInt64(0)
            tail[2] = Me.ZeroDouble
            For flag As Integer = 0 To 1
                tail[3] = Me.Flags[flag]
                Me.ZeroTails[flag] = BinaryConcat(tail)
                Me.ZeroNumericTails[flag] = BinarySlice(Me.ZeroTails[flag], 4, 17)
            Next flag
            Me.LastLine = -1
        End Sub
    End Class

    Function EncodeString(value As String) As BinaryData
        Dim fields = New BinaryData[2]
        fields[1] = BinaryUtf8(value)
        fields[0] = BinaryInt32(fields[1].Length)
        Return BinaryConcat(fields)
    End Function

    Function EncodedInt32(cache As EncodingCache, value As Integer) As BinaryData
        If value >= 0 And value < cache.SmallIntegers.Length Then
            Return cache.SmallIntegers[value]
        End If
        Return BinaryInt32(value)
    End Function

    Sub AppendString(parts As List(Of BinaryData), value As String?, cache As EncodingCache)
        If value = Nothing Then
            parts.Add(cache.NullString)
        Else
            Dim text = ToStr(value)
            If Len(text) <= 2048 Then
                If cache.Strings.ContainsKey(text) Then
                    parts.Add(cache.Strings[text])
                    Return
                End If
                Dim encoded = EncodeString(text)
                If cache.Strings.Count < 4096 Then
                    cache.Strings.Add(text, encoded)
                End If
                parts.Add(encoded)
            Else
                ' Keep large literals as separate length and data fragments to
                ' avoid copying their entire payload into a cached value.
                Dim data = BinaryUtf8(text)
                parts.Add(BinaryInt32(data.Length))
                parts.Add(data)
            End If
        End If
    End Sub

    Sub AppendInstruction(parts As List(Of BinaryData), item As Instruction, cache As EncodingCache)
        parts.Add(cache.Opcodes[ToInt(item.Code)])
        Dim span = item.Span
        If cache.LastLine <> span.Line Then
            cache.LastLine = span.Line
            cache.LineData = EncodedInt32(cache, span.Line)
        End If
        parts.Add(cache.LineData)
        parts.Add(EncodedInt32(cache, span.Column))
        If cache.SourceData = Nothing Or cache.LastSource <> span.SourceName Then
            cache.LastSource = span.SourceName
            cache.SourceData = EncodeString(span.SourceName)
        End If
        parts.Add(cache.SourceData)
        If item.Text = Nothing Then
            parts.Add(cache.NullString)
        Else
            AppendString(parts, item.Text, cache)
        End If
        If item.TypeName = Nothing Then
            parts.Add(cache.NullString)
        Else
            AppendString(parts, item.TypeName, cache)
        End If

        Dim flag As Integer
        If item.Flag Then
            flag = 1
        End If
        ' The emitter leaves the Double field at positive zero for every opcode
        ' except PushDouble. Encode literal Doubles individually to preserve bits.
        If item.Code <> InstructionCode.PushDouble And item.DoubleValue = 0.0 And item.IntegerValue = 0 Then
            If item.Operand = 0 Then
                parts.Add(cache.ZeroTails[flag])
            Else
                parts.Add(EncodedInt32(cache, item.Operand))
                parts.Add(cache.ZeroNumericTails[flag])
            End If
            Return
        End If
        parts.Add(EncodedInt32(cache, item.Operand))
        parts.Add(BinaryInt64(item.IntegerValue))
        parts.Add(BinaryDouble(item.DoubleValue))
        parts.Add(cache.Flags[flag])
    End Sub

    Function CreateBody(name As String, nodes As List(Of CompilerSyntax.Statement), span As CompilerSyntax.SourceLocation, first As Integer) As Body
        Dim emitter = New BodyEmitter()
        emitter.EmitBody(nodes, span, first)
        Return New Body(name, emitter.Instructions)
    End Function

    Function BaseConstructorCall(owner As CompilerSyntax.ClassDeclaration, routine As CompilerSyntax.Routine) As CompilerSyntax.Expression
        If CompilerSyntax.NameKey(routine.Name) <> "NEW" Or owner.BaseTypeName = "" Or routine.Body.Count = 0 Then
            Return Nothing
        End If
        Dim statement = routine.Body[0]
        If statement.Kind <> "ExprStmt" Or statement.Value.Kind <> "CallExpr" Then
            Return Nothing
        End If
        Dim call = statement.Value
        If call.Left = Nothing Or call.Left.Kind <> "MemberExpr" Then
            Return Nothing
        End If
        If call.Left.Left.Kind = "BaseExpr" And CompilerSyntax.NameKey(call.Left.Text) = "NEW" Then
            Return call
        End If
        Return Nothing
    End Function

    Function BelongsToModule(key As String, moduleName As String) As Boolean
        Dim separator = InStr(key, ":")
        If separator = 0 Then
            Return False
        End If
        Dim prefix = Left(key, separator - 1)
        Dim name = Mid(key, separator + 1, Len(key) - separator)
        Dim ownerPrefix = moduleName & "."
        If CompilerSyntax.NameKey(Left(name, Len(ownerPrefix))) <> CompilerSyntax.NameKey(ownerPrefix) Then
            Return False
        End If
        Return prefix = "routine" Or prefix = "base" Or InStr(Mid(name, Len(ownerPrefix) + 1, Len(name) - Len(ownerPrefix)), ".") > 0
    End Function

    Function IncludeBody(key As String, moduleName As String) As Boolean
        If moduleName = "" Then
            Return True
        End If
        Return BelongsToModule(key, moduleName) And InStr(CompilerSyntax.NameKey(key), "(OF ") = 0
    End Function

    Function CompileBodies(tree As CompilerSyntax.ProgramTree, moduleName As String) As List(Of Body)
        Dim bodies = New List(Of Body)()
        If moduleName = "" Then
            bodies.Add(CreateBody("main", tree.Statements, tree.Span, 0))
        End If
        For Each routine In tree.Routines
            Dim key = "routine:" & routine.Name
            If IncludeBody(key, moduleName) Then
                bodies.Add(CreateBody(key, routine.Body, routine.Span, 0))
            End If
        Next routine
        For Each declaration In tree.Classes
            For Each member In declaration.Members
                If member.Method <> Nothing Then
                    Dim routine = member.Method
                    Dim key = "method:" & declaration.Name & "." & routine.Name
                    If routine.VirtualKind <> 3 And IncludeBody(key, moduleName) Then
                        Dim first = 0
                        Dim call = BaseConstructorCall(declaration, routine)
                        If call <> Nothing Then
                            Dim emitter = New BodyEmitter()
                            emitter.EmitBaseArguments(call)
                            bodies.Add(New Body("base:" & declaration.Name, emitter.Instructions))
                            first = 1
                        End If
                        bodies.Add(CreateBody(key, routine.Body, routine.Span, first))
                    End If
                Else
                    If member.PropertyMember <> Nothing Then
                        Dim prop = member.PropertyMember
                        Dim name = declaration.Name & "." & prop.Name
                        If prop.VirtualKind <> 3 And IncludeBody("getter:" & name, moduleName) Then
                            If prop.Getter <> Nothing Then
                                bodies.Add(CreateBody("getter:" & name, prop.Getter, prop.Span, 0))
                            End If
                            If prop.Setter <> Nothing Then
                                bodies.Add(CreateBody("setter:" & name, prop.Setter, prop.Span, 0))
                            End If
                        End If
                    End If
                End If
            Next member
        Next declaration
        Return bodies
    End Function

    Sub AppendBody(parts As List(Of BinaryData), body As Body, cache As EncodingCache)
        AppendString(parts, body.Name, cache)
        parts.Add(BinaryInt32(body.Instructions.Count))
        ' Consolidate instruction fields in batches so large bodies do not retain
        ' a separate BinaryData object for every encoded field until publication.
        Dim fragments = New List(Of BinaryData)()
        For Each item In body.Instructions
            AppendInstruction(fragments, item, cache)
            If fragments.Count >= 8192 Then
                parts.Add(BinaryConcat(fragments.ToArray()))
                fragments.Clear()
            End If
        Next item
        If fragments.Count > 0 Then
            parts.Add(BinaryConcat(fragments.ToArray()))
        End If
    End Sub

    Sub AppendCode(parts As List(Of BinaryData), bodies As List(Of Body))
        Dim cache = New EncodingCache()
        parts.Add(BinaryInt32(bodies.Count))
        For Each body In bodies
            AppendBody(parts, body, cache)
        Next body
    End Sub

    Function BuildCodeSection(tree As CompilerSyntax.ProgramTree, moduleName As String) As BinaryData
        Dim parts = New List(Of BinaryData)()
        AppendCode(parts, CompileBodies(tree, moduleName))
        Return BinaryConcat(parts.ToArray())
    End Function

    Function BuildArtifact(tree As CompilerSyntax.ProgramTree, kind As Integer, bodies As List(Of Body)) As BinaryData
        Dim parts = New List(Of BinaryData)()
        Dim metadata = BinaryUtf8(ProgramJson(tree))
        parts.Add(BinaryUtf8("BLBC"))
        parts.Add(BinaryInt32(1))
        parts.Add(BinaryByte(kind))
        parts.Add(BinaryInt32(metadata.Length))
        parts.Add(metadata)
        AppendCode(parts, bodies)

        ' The portable container permits 256 MiB including its trailing SHA-256 digest.
        Dim length = 32
        For Each part In parts
            length = length + part.Length
            If length > 268435456 Then
                CompilerSyntax.Fail(tree.Span, "Compiled bytecode exceeds the supported file size.")
            End If
        Next part

        ' Hash the full payload before opening the destination file.
        Dim payload = BinaryConcat(parts.ToArray())
        Dim artifact = New BinaryData[2]
        artifact[0] = payload
        artifact[1] = BinarySha256(payload)
        Return BinaryConcat(artifact)
    End Function

    Function BuildProgram(tree As CompilerSyntax.ProgramTree) As BinaryData
        Return BuildArtifact(tree, 1, CompileBodies(tree, ""))
    End Function

    Function BuildModule(rawTree As CompilerSyntax.ProgramTree, linkedTree As CompilerSyntax.ProgramTree) As BinaryData
        Return BuildArtifact(rawTree, 2, CompileBodies(linkedTree, rawTree.ModuleName))
    End Function

    Sub WriteProgram(tree As CompilerSyntax.ProgramTree, outputPath As String)
        BuildProgram(tree).Save(outputPath)
    End Sub
End Module
