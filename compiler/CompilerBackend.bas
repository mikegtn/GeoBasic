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
        LeaveLoop = 55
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

    ' The Exit and Continue statements of one loop, whose targets are known when the loop is complete.
    Class LoopExits
        Public Kind As String
        Public Exits As List(Of Instruction)
        Public Continues As List(Of Instruction)

        Public Sub New(kind As String)
            Me.Kind = kind
            Me.Exits = New List(Of Instruction)()
            Me.Continues = New List(Of Instruction)()
        End Sub
    End Class

    Class BodyEmitter
        Public Instructions As List(Of Instruction)
        Private Loops As List(Of LoopExits)

        Public Sub New()
            Me.Instructions = New List(Of Instruction)()
            Me.Loops = New List(Of LoopExits)()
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

        Private Sub PatchJumps(items As List(Of Instruction))
            For Each item In items
                Me.PatchJump(item)
            Next item
        End Sub

        ' Continue goes to the instruction after the body, which begins the next pass as
        ' if the body had finished. The caller patches the exits when it knows their address.
        Private Function EmitLoopBody(kind As String, node As CompilerSyntax.Statement) As LoopExits
            Dim current = New LoopExits(kind)
            Me.Loops.Add(current)
            Me.ScopedBlock(node.Body, node.Span)
            Me.Loops.RemoveAt(Me.Loops.Count - 1)
            Me.PatchJumps(current.Continues)
            Return current
        End Function

        ' The checker has confirmed that there is an enclosing loop of this kind.
        Private Function EnclosingLoop(kind As String) As LoopExits
            Dim index = Me.Loops.Count - 1
            While Me.Loops[index].Kind <> kind
                index -= 1
            End While
            Return Me.Loops[index]
        End Function

        Private Sub EmitWhile(node As CompilerSyntax.Statement)
            Dim test = Me.Instructions.Count
            Me.EmitExpression(node.Value)
            Dim endJump = Me.Emit(InstructionCode.JumpIfFalse, node.Value.Span)
            Dim current = Me.EmitLoopBody("While", node)
            Dim repeatJump = Me.Emit(InstructionCode.Jump, node.Span)
            repeatJump.Operand = test
            Me.PatchJump(endJump)
            Me.PatchJumps(current.Exits)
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
            Dim current = Me.EmitLoopBody("For", node)
            Dim nextItem = Me.Emit(InstructionCode.ForNext, node.Span)
            nextItem.Operand = testAddress
            Me.PatchJump(test)
            Me.PatchJumps(current.Exits)
            Me.Emit(InstructionCode.ForEnd, node.Span)
        End Sub

        Private Sub EmitForEach(node As CompilerSyntax.Statement)
            Me.EmitExpression(node.Value)
            Dim start = Me.Emit(InstructionCode.ForEachStart, node.Span)
            start.Text = node.Name
            start.TypeName = NullableName(node.ValueType)
            Dim testAddress = Me.Instructions.Count
            Dim test = Me.Emit(InstructionCode.ForEachTest, node.Span)
            Dim current = Me.EmitLoopBody("For", node)
            Dim nextItem = Me.Emit(InstructionCode.ForEachNext, node.Span)
            nextItem.Operand = testAddress
            Me.PatchJump(test)
            Me.PatchJumps(current.Exits)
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
                If node.BoundWatch <> Nothing Then
                    Me.EmitSchedule(node.BoundWatch)
                    Return
                End If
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
            If node.Kind = "ExitStmt" Then
                Me.EnclosingLoop(node.Name).Exits.Add(Me.Emit(InstructionCode.LeaveLoop, node.Span))
                Return
            End If
            If node.Kind = "ContinueStmt" Then
                Me.EnclosingLoop(node.Name).Continues.Add(Me.Emit(InstructionCode.LeaveLoop, node.Span))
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
    Class MetadataStrings
        Public Quotes As Dictionary(Of String, String)
        Public LastSourceName As String?
        Public LastSourceSuffix As String

        Public Sub New()
            Me.Quotes = New Dictionary(Of String, String)()
        End Sub
    End Class

    Function Quote(value As String, quoted As MetadataStrings) As String
        ' Kinds, paths and identifiers recur throughout a syntax tree. Cache their
        ' exact JSON representation for this document, bounding memory retained
        ' for unusually large or distinct source strings.
        Dim quotes = quoted.Quotes
        If Len(value) <= 2048 Then
            If quotes.ContainsKey(value) Then
                Return quotes[value]
            End If
            Dim encoded = JsonText(JsonFromString(value))
            If quotes.Count < 4096 Then
                quotes.Add(value, encoded)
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

    Function NullableNameJson(value As String, quoted As MetadataStrings) As String
        If value = "" Then
            Return "null"
        End If
        Return Quote(value, quoted)
    End Function

    Function SpanJson(span As CompilerSyntax.SourceLocation, quoted As MetadataStrings) As String
        ' Consecutive syntax nodes commonly come from the same source file.
        ' Reuse the complete source-name field, with its original JSON escaping.
        Dim sourceName = span.SourceName
        If quoted.LastSourceName <> sourceName Then
            quoted.LastSourceName = sourceName
            quoted.LastSourceSuffix = ",""SourceName"":" & Quote(sourceName, quoted) & "}"
        End If
        Return "{""Line"":" & ToStr(span.Line) & ",""Column"":" & ToStr(span.Column) & quoted.LastSourceSuffix
    End Function

    Function NameJson(name As String, span As CompilerSyntax.SourceLocation, quoted As MetadataStrings) As String
        Return "{""$kind"":""NameExpr"",""Name"":" & Quote(name, quoted) & ",""Span"":" & SpanJson(span, quoted) & "}"
    End Function

    Function LiteralJson(node As CompilerSyntax.Expression, quoted As MetadataStrings) As String
        Dim valueType = node.ValueType
        If valueType = "Nothing" Then
            Return "null"
        End If
        If valueType = "Integer" Then
            Return "{""type"":""Integer"",""value"":" & ToStr(node.IntegerValue) & "}"
        End If
        If valueType = "Double" Then
            Return "{""type"":""Double"",""value"":" & JsonText(JsonFromDbl(node.DoubleValue)) & "}"
        End If
        If valueType = "Boolean" Then
            Return "{""type"":""Boolean"",""value"":" & BooleanJson(node.BooleanValue) & "}"
        End If
        If valueType = "String" Then
            Return "{""type"":""String"",""value"":" & Quote(node.Text, quoted) & "}"
        End If
        CompilerSyntax.Fail(node.Span, "Unsupported literal type: " & node.ValueType)
        Return ""
    End Function

    Function ExpressionsJson(nodes As List(Of CompilerSyntax.Expression), quoted As MetadataStrings) As String
        Dim items = New String[nodes.Count]
        For index As Integer = 0 To nodes.Count - 1
            items[index] = ExpressionJson(nodes[index], quoted)
        Next index
        Return "[" & Join(items, ",") & "]"
    End Function

    Function NamesJson(names As List(Of String), quoted As MetadataStrings) As String
        Dim items = New String[names.Count]
        For index As Integer = 0 To names.Count - 1
            items[index] = Quote(names[index], quoted)
        Next index
        Return "[" & Join(items, ",") & "]"
    End Function

    Function TemplateFields(parameters As List(Of String), constraints As Dictionary(Of String, List(Of String)), quoted As MetadataStrings) As String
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

    Function ExpressionJson(node As CompilerSyntax.Expression, quoted As MetadataStrings) As String
        If node = Nothing Then
            Return "null"
        End If
        Dim kind = node.Kind
        If kind = "NameExpr" Then
            Return NameJson(node.Text, node.Span, quoted)
        End If
        ' The supported syntax discriminator values below are fixed ASCII names.
        Dim prefix = "{""$kind"":""" & kind & """"
        Dim suffix = ",""Span"":" & SpanJson(node.Span, quoted) & "}"
        If kind = "BuiltinNameExpr" Then
            Return prefix & ",""Name"":" & Quote(node.Text, quoted) & suffix
        End If
        If kind = "BaseExpr" Then
            Return prefix & suffix
        End If
        If kind = "LiteralExpr" Then
            Return prefix & ",""Value"":" & LiteralJson(node, quoted) & suffix
        End If
        If kind = "UnaryExpr" Then
            Return prefix & ",""Operator"":" & Quote(UCase(node.Text), quoted) & ",""Operand"":" & ExpressionJson(node.Left, quoted) & suffix
        End If
        If kind = "BinaryExpr" Then
            Return prefix & ",""Left"":" & ExpressionJson(node.Left, quoted) & ",""Operator"":" & Quote(UCase(node.Text), quoted) & ",""Right"":" & ExpressionJson(node.Right, quoted) & suffix
        End If
        If kind = "MemberExpr" Then
            Return prefix & ",""Receiver"":" & ExpressionJson(node.Left, quoted) & ",""Name"":" & Quote(node.Text, quoted) & suffix
        End If
        If kind = "IndexExpr" Then
            Return prefix & ",""Receiver"":" & ExpressionJson(node.Left, quoted) & ",""Index"":" & ExpressionJson(node.Right, quoted) & suffix
        End If
        If kind = "NewExpr" Then
            Return prefix & ",""Arguments"":" & ExpressionsJson(node.Arguments, quoted) & ",""TypeName"":" & Quote(node.Text, quoted) & suffix
        End If
        If kind = "NewArrayExpr" Then
            Return prefix & ",""ElementType"":" & Quote(node.Text, quoted) & ",""Length"":" & ExpressionJson(node.Left, quoted) & suffix
        End If
        If kind = "CastExpr" Then
            Return prefix & ",""Value"":" & ExpressionJson(node.Left, quoted) & ",""TypeName"":" & Quote(node.Text, quoted) & ",""IsTry"":" & BooleanJson(node.IsTryCast) & suffix
        End If
        If kind = "CallExpr" Then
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

    Function StatementsJson(nodes As List(Of CompilerSyntax.Statement), quoted As MetadataStrings) As String
        If nodes = Nothing Then
            Return "null"
        End If
        Dim items = New String[nodes.Count]
        For index As Integer = 0 To nodes.Count - 1
            items[index] = StatementJson(nodes[index], quoted)
        Next index
        Return "[" & Join(items, ",") & "]"
    End Function

    Function StatementJson(node As CompilerSyntax.Statement, quoted As MetadataStrings) As String
        Dim kind = node.Kind
        Dim prefix = "{""$kind"":""" & kind & """"
        Dim suffix = ",""Span"":" & SpanJson(node.Span, quoted) & "}"
        If kind = "DimStmt" Then
            Return prefix & ",""Name"":" & Quote(node.Name, quoted) & ",""TypeName"":" & NullableNameJson(node.DeclaredType, quoted) & ",""Initializer"":" & ExpressionJson(node.Value, quoted) & suffix
        End If
        If kind = "AssignStmt" Then
            Return prefix & ",""Target"":" & ExpressionJson(node.Target, quoted) & ",""Value"":" & ExpressionJson(node.Value, quoted) & suffix
        End If
        If kind = "PrintStmt" Or kind = "ReturnStmt" Or kind = "ThrowStmt" Then
            Return prefix & ",""Value"":" & ExpressionJson(node.Value, quoted) & suffix
        End If
        If kind = "ExprStmt" Then
            Return prefix & ",""Expression"":" & ExpressionJson(node.Value, quoted) & suffix
        End If
        If kind = "IfStmt" Then
            Return prefix & ",""Condition"":" & ExpressionJson(node.Value, quoted) & ",""Then"":" & StatementsJson(node.Body, quoted) & ",""Else"":" & StatementsJson(node.ElseBody, quoted) & suffix
        End If
        If kind = "WhileStmt" Then
            Return prefix & ",""Condition"":" & ExpressionJson(node.Value, quoted) & ",""Body"":" & StatementsJson(node.Body, quoted) & suffix
        End If
        If kind = "ForStmt" Then
            Dim fields = ",""Variable"":" & Quote(node.Name, quoted) & ",""TypeName"":" & NullableNameJson(node.DeclaredType, quoted)
            fields = fields & ",""Start"":" & ExpressionJson(node.Value, quoted) & ",""End"":" & ExpressionJson(node.Limit, quoted) & ",""Step"":" & ExpressionJson(node.StepValue, quoted)
            Return prefix & fields & ",""Body"":" & StatementsJson(node.Body, quoted) & suffix
        End If
        If kind = "ForEachStmt" Then
            Dim fields = ",""Variable"":" & Quote(node.Name, quoted) & ",""TypeName"":" & NullableNameJson(node.DeclaredType, quoted)
            fields = fields & ",""Collection"":" & ExpressionJson(node.Value, quoted)
            Return prefix & fields & ",""Body"":" & StatementsJson(node.Body, quoted) & suffix
        End If
        If kind = "TryStmt" Then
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
        If kind = "TransactionStmt" Then
            Return prefix & ",""Body"":" & StatementsJson(node.Body, quoted) & suffix
        End If
        If kind = "AsyncStmt" Then
            Dim result = prefix & ",""Sender"":" & ExpressionJson(node.Value, quoted) & ",""ResultType"":" & Quote(node.DeclaredType, quoted) & ",""Handler"":" & ExpressionJson(node.Target, quoted)
            If node.IsWait Then
                result = result & ",""IsWait"":true"
            End If
            If node.Limit <> Nothing Then
                result = result & ",""Timeout"":" & ExpressionJson(node.Limit, quoted)
            End If
            Return result & suffix
        End If
        If kind = "ExitStmt" Or kind = "ContinueStmt" Then
            Return prefix & ",""Loop"":" & Quote(node.Name, quoted) & suffix
        End If
        If kind = "ConstStmt" Then
            Return prefix & "," & ConstantFields(node, quoted) & "}"
        End If
        CompilerSyntax.Fail(node.Span, "Unsupported statement: " & node.Kind)
        Return ""
    End Function

    Function ConstantFields(node As CompilerSyntax.Statement, quoted As MetadataStrings) As String
        Return """Name"":" & Quote(node.Name, quoted) & ",""TypeName"":" & NullableNameJson(node.DeclaredType, quoted) & ",""Value"":" & ExpressionJson(node.Value, quoted) & ",""Span"":" & SpanJson(node.Span, quoted)
    End Function

    Function RoutineJson(routine As CompilerSyntax.Routine, quoted As MetadataStrings) As String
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

    Function FieldJson(field As CompilerSyntax.FieldDeclaration, quoted As MetadataStrings) As String
        Return "{""TypeName"":" & Quote(field.TypeName, quoted) & ",""Name"":" & Quote(field.Name, quoted) & ",""Access"":" & ToStr(field.Access) & ",""VirtualKind"":" & ToStr(field.VirtualKind) & ",""Span"":" & SpanJson(field.Span, quoted) & "}"
    End Function

    Function PropertyJson(member As CompilerSyntax.PropertyDeclaration, quoted As MetadataStrings) As String
        Dim result = "{""TypeName"":" & Quote(member.TypeName, quoted) & ",""IsReadOnly"":" & BooleanJson(member.IsReadOnly)
        result = result & ",""Getter"":" & StatementsJson(member.Getter, quoted) & ",""Setter"":" & StatementsJson(member.Setter, quoted)
        result = result & ",""Name"":" & Quote(member.Name, quoted) & ",""Access"":" & ToStr(member.Access) & ",""VirtualKind"":" & ToStr(member.VirtualKind)
        Return result & ",""Span"":" & SpanJson(member.Span, quoted) & "}"
    End Function

    Function MembersJson(declarations As List(Of CompilerSyntax.ClassMember), quoted As MetadataStrings) As String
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

    Function ClassJson(declaration As CompilerSyntax.ClassDeclaration, quoted As MetadataStrings) As String
        Dim result = "{""Name"":" & Quote(declaration.Name, quoted) & ",""Members"":" & MembersJson(declaration.Members, quoted)
        result = result & TemplateFields(declaration.TypeParameters, declaration.TypeConstraints, quoted)
        result = result & ",""IsAbstract"":" & BooleanJson(declaration.IsAbstract) & ",""BaseTypeName"":" & NullableNameJson(declaration.BaseTypeName, quoted)
        Return result & ",""Interfaces"":" & NamesJson(declaration.Interfaces, quoted) & ",""Span"":" & SpanJson(declaration.Span, quoted) & "}"
    End Function

    Function InterfaceJson(declaration As CompilerSyntax.InterfaceDeclaration, quoted As MetadataStrings) As String
        Dim result = "{""Name"":" & Quote(declaration.Name, quoted) & ",""Members"":" & MembersJson(declaration.Members, quoted)
        result = result & TemplateFields(declaration.TypeParameters, declaration.TypeConstraints, quoted)
        Return result & ",""BaseInterfaces"":" & NamesJson(declaration.BaseInterfaces, quoted) & ",""Span"":" & SpanJson(declaration.Span, quoted) & "}"
    End Function

    Function RecordJson(declaration As CompilerSyntax.RecordDeclaration, quoted As MetadataStrings) As String
        Dim fields = New List(Of String)()
        For Each field In declaration.Fields
            fields.Add(FieldJson(field, quoted))
        Next field
        Return "{""Name"":" & Quote(declaration.Name, quoted) & ",""Fields"":[" & Join(fields.ToArray(), ",") & "],""Span"":" & SpanJson(declaration.Span, quoted) & "}"
    End Function

    Function EnumJson(declaration As CompilerSyntax.EnumDeclaration, quoted As MetadataStrings) As String
        Dim members = New List(Of String)()
        For Each member In declaration.Members
            members.Add("{""Name"":" & Quote(member.Name, quoted) & ",""Value"":" & ToStr(member.Value) & ",""Span"":" & SpanJson(member.Span, quoted) & "}")
        Next member
        Return "{""Name"":" & Quote(declaration.Name, quoted) & ",""Members"":[" & Join(members.ToArray(), ",") & "],""Span"":" & SpanJson(declaration.Span, quoted) & "}"
    End Function

    Function ProgramMetadata(tree As CompilerSyntax.ProgramTree, quoted As MetadataStrings) As String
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
        Dim constants = ""
        If tree.Constants.Count > 0 Then
            Dim items = New List(Of String)()
            For Each declaration In tree.Constants
                items.Add("{" & ConstantFields(declaration, quoted) & "}")
            Next declaration
            constants = ",""Constants"":[" & Join(items.ToArray(), ",") & "]"
        End If
        ' Assemble complete sections once instead of repeatedly copying the tree JSON.
        Dim parts = New String[17]
        parts[0] = "{""Classes"":["
        parts[1] = Join(classes.ToArray(), ",")
        parts[2] = "],""Routines"":["
        parts[3] = Join(routines.ToArray(), ",")
        parts[4] = "],""Statements"":"
        parts[5] = StatementsJson(tree.Statements, quoted)
        parts[6] = ",""Records"":["
        parts[7] = Join(records.ToArray(), ",")
        parts[8] = "],""Enums"":["
        parts[9] = Join(enums.ToArray(), ",")
        parts[10] = "],""Interfaces"":["
        parts[11] = Join(interfaces.ToArray(), ",")
        parts[12] = "],""ModuleName"":" & NullableNameJson(tree.ModuleName, quoted)
        parts[13] = ",""Imports"":["
        parts[14] = Join(imports.ToArray(), ",")
        parts[15] = "]" & constants & ",""Span"":" & SpanJson(tree.Span, quoted)
        parts[16] = "}"
        Return Join(parts, "")
    End Function

    Function ProgramJson(tree As CompilerSyntax.ProgramTree) As String
        Dim quoted = New MetadataStrings()
        Return ProgramMetadata(tree, quoted)
    End Function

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

    Sub AppendBody(parts As List(Of BinaryData), body As Body)
        Dim name = BinaryUtf8(body.Name)
        parts.Add(BinaryInt32(name.Length))
        parts.Add(name)
        parts.Add(BinaryInt32(body.Instructions.Count))
        ' Pack each bounded batch in BLBC v1 field order. Separate typed streams
        ' preserve nullable strings and the exact bits of every Double value.
        Dim integers As Integer[]
        Dim numbers As Double[]
        Dim strings As String?[]
        Dim batchSize = 512
        Dim previousCount = 0
        For start As Integer = 0 To body.Instructions.Count - 1 Step batchSize
            Dim count = body.Instructions.Count - start
            If count > batchSize Then
                count = batchSize
            End If
            If count <> previousCount Then
                integers = New Integer[count * 6]
                numbers = New Double[count]
                strings = New String?[count * 3]
                previousCount = count
            End If
            For record As Integer = 0 To count - 1
                Dim item = body.Instructions[start + record]
                Dim span = item.Span
                Dim integerIndex = record * 6
                Dim stringIndex = record * 3
                integers[integerIndex] = ToInt(item.Code)
                integers[integerIndex + 1] = span.Line
                integers[integerIndex + 2] = span.Column
                strings[stringIndex] = span.SourceName
                strings[stringIndex + 1] = item.Text
                strings[stringIndex + 2] = item.TypeName
                integers[integerIndex + 3] = item.Operand
                integers[integerIndex + 4] = item.IntegerValue
                numbers[record] = item.DoubleValue
                integers[integerIndex + 5] = ToInt(item.Flag)
            Next record
            parts.Add(BinaryPack("biisssiqdb", count, integers, numbers, strings))
        Next start
    End Sub

    Sub AppendCode(parts As List(Of BinaryData), bodies As List(Of Body))
        parts.Add(BinaryInt32(bodies.Count))
        For Each body In bodies
            AppendBody(parts, body)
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
