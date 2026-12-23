' Static checks for the standalone procedural compiler subset.
Module CompilerSemantic
    Import CompilerSyntax

    Function IsNumeric(valueType As String) As Boolean
        Return valueType = "Integer" Or valueType = "Double"
    End Function

    Function IsScalar(valueType As String) As Boolean
        Return IsNumeric(valueType) Or valueType = "Boolean" Or valueType = "String"
    End Function

    Function CanonicalType(name As String, span As CompilerSyntax.SourceLocation) As String
        Dim key = CompilerSyntax.NameKey(name)
        If key = "INTEGER" Then
            Return "Integer"
        End If
        If key = "DOUBLE" Then
            Return "Double"
        End If
        If key = "BOOLEAN" Then
            Return "Boolean"
        End If
        If key = "STRING" Then
            Return "String"
        End If
        CompilerSyntax.Fail(span, "Unsupported type '" & name & "'.")
        Return ""
    End Function

    Function IsAssignable(expected As String, actual As String) As Boolean
        Return expected = actual Or (expected = "Double" And actual = "Integer")
    End Function

    Sub RequireAssignable(expected As String, actual As String, span As CompilerSyntax.SourceLocation, subject As String)
        If Not IsAssignable(expected, actual) Then
            CompilerSyntax.Fail(span, subject & " expects " & expected & ", but received " & actual & ".")
        End If
    End Sub

    Function RoutineType(routine As CompilerSyntax.Routine) As String
        If routine.ReturnType = "" Then
            Return "Void"
        End If
        Return CanonicalType(routine.ReturnType, routine.Span)
    End Function

    Class Scope
        Private ParentScope As Scope
        Private Variables As Dictionary(Of String, String)

        Public Sub New(parent As Scope)
            Me.ParentScope = parent
            Me.Variables = New Dictionary(Of String, String)()
        End Sub

        Public Sub Declare(name As String, valueType As String, span As CompilerSyntax.SourceLocation)
            Dim key = CompilerSyntax.NameKey(name)
            If Me.Variables.ContainsKey(key) Then
                CompilerSyntax.Fail(span, "Variable '" & name & "' is already declared in this scope.")
            End If
            Me.Variables.Add(key, valueType)
        End Sub

        Public Function Lookup(name As String, span As CompilerSyntax.SourceLocation) As String
            Dim key = CompilerSyntax.NameKey(name)
            If Me.Variables.ContainsKey(key) Then
                Return Me.Variables[key]
            End If
            If Me.ParentScope <> Nothing Then
                Return Me.ParentScope.Lookup(name, span)
            End If
            CompilerSyntax.Fail(span, "Unknown variable '" & name & "'.")
            Return ""
        End Function
    End Class

    Class Checker
        Private Routines As Dictionary(Of String, CompilerSyntax.Routine)
        ' Each signature contains a result type followed by its argument types.
        ' Number and Scalar describe the polymorphic standard-library signatures.
        Private Builtins As Dictionary(Of String, String)

        Public Sub New()
            Me.Routines = New Dictionary(Of String, CompilerSyntax.Routine)()
            Me.Builtins = New Dictionary(Of String, String)()
            Me.Builtins.Add("LEN", "Integer|String")
            Me.Builtins.Add("LEFT", "String|String|Integer")
            Me.Builtins.Add("RIGHT", "String|String|Integer")
            Me.Builtins.Add("MID", "String|String|Integer|Integer")
            Me.Builtins.Add("TRIM", "String|String")
            Me.Builtins.Add("UCASE", "String|String")
            Me.Builtins.Add("LCASE", "String|String")
            Me.Builtins.Add("INSTR", "Integer|String|String")
            Me.Builtins.Add("REPLACE", "String|String|String|String")
            Me.Builtins.Add("CHARCODE", "Integer|String")
            Me.Builtins.Add("CHARFROMCODE", "String|Integer")
            Me.Builtins.Add("CHARISLETTER", "Boolean|String")
            Me.Builtins.Add("CHARISDIGIT", "Boolean|String")
            Me.Builtins.Add("CHARISWHITESPACE", "Boolean|String")
            Me.Builtins.Add("TOINT", "Integer|Scalar")
            Me.Builtins.Add("TODBL", "Double|Scalar")
            Me.Builtins.Add("TOBOOL", "Boolean|Scalar")
            Me.Builtins.Add("TOSTR", "String|Scalar")
            Me.Builtins.Add("ABS", "Number|Number")
            Me.Builtins.Add("MIN", "Number|Number|Number")
            Me.Builtins.Add("MAX", "Number|Number|Number")
            Me.Builtins.Add("SQRT", "Double|Number")
            Me.Builtins.Add("ROUND", "Double|Number")
            Me.Builtins.Add("FLOOR", "Double|Number")
            Me.Builtins.Add("CEILING", "Double|Number")
            Me.Builtins.Add("READLINE", "String")
            Me.Builtins.Add("READTEXT", "String|String")
            Me.Builtins.Add("WRITETEXT", "Void|String|String")
            Me.Builtins.Add("FILEEXISTS", "Boolean|String")
            Me.Builtins.Add("FULLPATH", "String|String")
            Me.Builtins.Add("CHECKFILE", "Void|String")
            Me.Builtins.Add("COMPILEFILE", "Void|String|String")
            Me.Builtins.Add("TODAY", "String")
            Me.Builtins.Add("NOW", "String")
            Me.Builtins.Add("APPENDTEXT", "Void|String|String")
            Me.Builtins.Add("FILESIZE", "Integer|String")
            Me.Builtins.Add("DIRECTORYEXISTS", "Boolean|String")
            Me.Builtins.Add("CREATEDIRECTORY", "Void|String")
        End Sub

        Public Sub Check(tree As CompilerSyntax.ProgramTree)
            ' Register all signatures before checking bodies, including recursive
            ' and mutually recursive functions and forward calls.
            For Each routine In tree.Routines
                Dim key = CompilerSyntax.NameKey(routine.Name)
                If Me.Routines.ContainsKey(key) Then
                    CompilerSyntax.Fail(routine.Span, "Routine '" & routine.Name & "' is already declared.")
                End If
                RoutineType(routine)
                For Each parameter In routine.Parameters
                    CanonicalType(parameter.TypeName, parameter.Span)
                Next parameter
                Me.Routines.Add(key, routine)
            Next routine

            Me.CheckStatements(tree.Statements, New Scope(Nothing), "")
            For Each routine In tree.Routines
                Dim locals = New Scope(Nothing)
                For Each parameter In routine.Parameters
                    locals.Declare(parameter.Name, CanonicalType(parameter.TypeName, parameter.Span), parameter.Span)
                Next parameter
                Dim resultType = RoutineType(routine)
                Dim alwaysReturns = Me.CheckStatements(routine.Body, locals, resultType)
                If resultType <> "Void" And Not alwaysReturns Then
                    CompilerSyntax.Fail(routine.Span, "Function '" & routine.Name & "' must return a value on every path.")
                End If
            Next routine
        End Sub

        Private Function CheckStatements(nodes As List(Of CompilerSyntax.Statement), locals As Scope, returnType As String) As Boolean
            Dim alwaysReturns = False
            For Each node In nodes
                ' Type-check unreachable statements as well as reachable ones.
                Dim returns = Me.CheckStatement(node, locals, returnType)
                alwaysReturns = alwaysReturns Or returns
            Next node
            Return alwaysReturns
        End Function

        Private Sub CheckDeclaration(node As CompilerSyntax.Statement, locals As Scope)
            Dim initializerType = ""
            If node.Value <> Nothing Then
                initializerType = Me.CheckValue(node.Value, locals)
            End If
            If node.DeclaredType = "" Then
                If initializerType = "" Or initializerType = "Nothing" Then
                    CompilerSyntax.Fail(node.Span, "Specify a type for '" & node.Name & "'.")
                End If
                node.ValueType = initializerType
            Else
                node.ValueType = CanonicalType(node.DeclaredType, node.Span)
                If node.Value <> Nothing Then
                    RequireAssignable(node.ValueType, initializerType, node.Value.Span, "Variable '" & node.Name & "'")
                End If
            End If
            locals.Declare(node.Name, node.ValueType, node.Span)
        End Sub

        Private Sub CheckReturn(node As CompilerSyntax.Statement, locals As Scope, returnType As String)
            If returnType = "" Then
                CompilerSyntax.Fail(node.Span, "Return is only permitted inside a routine.")
            End If
            If returnType = "Void" Then
                If node.Value <> Nothing Then
                    CompilerSyntax.Fail(node.Span, "This routine cannot return a value.")
                End If
                Return
            End If
            If node.Value = Nothing Then
                CompilerSyntax.Fail(node.Span, "Return requires a value of type " & returnType & ".")
            End If
            RequireAssignable(returnType, Me.CheckValue(node.Value, locals), node.Value.Span, "Return")
        End Sub

        Private Sub CheckFor(node As CompilerSyntax.Statement, locals As Scope, returnType As String)
            RequireAssignable("Integer", Me.CheckValue(node.Value, locals), node.Value.Span, "For start")
            RequireAssignable("Integer", Me.CheckValue(node.Limit, locals), node.Limit.Span, "For end")
            If node.StepValue <> Nothing Then
                RequireAssignable("Integer", Me.CheckValue(node.StepValue, locals), node.StepValue.Span, "For step")
            End If
            Dim bodyScope = New Scope(locals)
            If node.DeclaredType <> "" Then
                RequireAssignable("Integer", CanonicalType(node.DeclaredType, node.Span), node.Span, "For variable")
                bodyScope.Declare(node.Name, "Integer", node.Span)
            Else
                RequireAssignable("Integer", locals.Lookup(node.Name, node.Span), node.Span, "For variable")
            End If
            node.ValueType = "Integer"
            Me.CheckStatements(node.Body, bodyScope, returnType)
        End Sub

        Private Function CheckStatement(node As CompilerSyntax.Statement, locals As Scope, returnType As String) As Boolean
            If node.Kind = "DimStmt" Then
                Me.CheckDeclaration(node, locals)
                Return False
            End If
            If node.Kind = "AssignStmt" Then
                If node.Target.Kind <> "NameExpr" Then
                    CompilerSyntax.Fail(node.Target.Span, "Unsupported assignment target.")
                End If
                Dim targetType = Me.CheckValue(node.Target, locals)
                RequireAssignable(targetType, Me.CheckValue(node.Value, locals), node.Value.Span, "Assignment")
                Return False
            End If
            If node.Kind = "PrintStmt" Then
                Me.CheckValue(node.Value, locals)
                Return False
            End If
            If node.Kind = "ExprStmt" Then
                If node.Value.Kind <> "CallExpr" Then
                    CompilerSyntax.Fail(node.Span, "Only a routine call can be used as a statement.")
                End If
                Me.CheckExpression(node.Value, locals)
                Return False
            End If
            If node.Kind = "ReturnStmt" Then
                Me.CheckReturn(node, locals, returnType)
                Return True
            End If
            If node.Kind = "IfStmt" Then
                RequireAssignable("Boolean", Me.CheckValue(node.Value, locals), node.Value.Span, "Condition")
                Dim thenReturns = Me.CheckStatements(node.Body, New Scope(locals), returnType)
                Dim elseReturns = Me.CheckStatements(node.ElseBody, New Scope(locals), returnType)
                Return thenReturns And elseReturns
            End If
            If node.Kind = "WhileStmt" Then
                RequireAssignable("Boolean", Me.CheckValue(node.Value, locals), node.Value.Span, "Condition")
                Me.CheckStatements(node.Body, New Scope(locals), returnType)
                Return False
            End If
            If node.Kind = "ForStmt" Then
                Me.CheckFor(node, locals, returnType)
                Return False
            End If
            CompilerSyntax.Fail(node.Span, "Unsupported statement: " & node.Kind)
            Return False
        End Function

        Private Function CheckValue(node As CompilerSyntax.Expression, locals As Scope) As String
            Dim valueType = Me.CheckExpression(node, locals)
            If valueType = "Void" Then
                CompilerSyntax.Fail(node.Span, "A Sub call does not produce a value.")
            End If
            Return valueType
        End Function

        Private Function CheckExpression(node As CompilerSyntax.Expression, locals As Scope) As String
            If node.Kind = "LiteralExpr" Then
                If Not IsScalar(node.ValueType) And node.ValueType <> "Nothing" Then
                    CompilerSyntax.Fail(node.Span, "Unsupported literal type: " & node.ValueType)
                End If
                Return node.ValueType
            End If
            If node.Kind = "NameExpr" Then
                node.ValueType = locals.Lookup(node.Text, node.Span)
                Return node.ValueType
            End If
            If node.Kind = "UnaryExpr" Then
                node.ValueType = Me.CheckUnary(node, locals)
                Return node.ValueType
            End If
            If node.Kind = "BinaryExpr" Then
                node.ValueType = Me.CheckBinary(node, locals)
                Return node.ValueType
            End If
            If node.Kind = "CallExpr" Then
                node.ValueType = Me.CheckCall(node, locals)
                Return node.ValueType
            End If
            CompilerSyntax.Fail(node.Span, "Unsupported expression: " & node.Kind)
            Return ""
        End Function

        Private Function CheckUnary(node As CompilerSyntax.Expression, locals As Scope) As String
            Dim operandType = Me.CheckValue(node.Left, locals)
            Dim operation = UCase(node.Text)
            If operation = "NOT" And operandType = "Boolean" Then
                Return "Boolean"
            End If
            If (operation = "+" Or operation = "-") And IsNumeric(operandType) Then
                Return operandType
            End If
            CompilerSyntax.Fail(node.Span, "Operator '" & node.Text & "' does not accept " & operandType & ".")
            Return ""
        End Function

        Private Function CheckBinary(node As CompilerSyntax.Expression, locals As Scope) As String
            Dim leftType = Me.CheckValue(node.Left, locals)
            Dim rightType = Me.CheckValue(node.Right, locals)
            Dim operation = UCase(node.Text)
            If (operation = "AND" Or operation = "OR") And leftType = "Boolean" And rightType = "Boolean" Then
                Return "Boolean"
            End If
            If operation = "&" And leftType = "String" And rightType = "String" Then
                Return "String"
            End If
            If (operation = "+" Or operation = "-" Or operation = "*") And IsNumeric(leftType) And IsNumeric(rightType) Then
                If leftType = "Double" Or rightType = "Double" Then
                    Return "Double"
                End If
                Return "Integer"
            End If
            If operation = "/" And IsNumeric(leftType) And IsNumeric(rightType) Then
                Return "Double"
            End If
            If (operation = "\" Or operation = "MOD") And leftType = "Integer" And rightType = "Integer" Then
                Return "Integer"
            End If
            If (operation = "=" Or operation = "<>") And (IsAssignable(leftType, rightType) Or IsAssignable(rightType, leftType)) Then
                Return "Boolean"
            End If
            If operation = "<" Or operation = "<=" Or operation = ">" Or operation = ">=" Then
                If (IsNumeric(leftType) And IsNumeric(rightType)) Or (leftType = "String" And rightType = "String") Then
                    Return "Boolean"
                End If
            End If
            CompilerSyntax.Fail(node.Span, "Operator '" & node.Text & "' does not accept " & leftType & " and " & rightType & ".")
            Return ""
        End Function

        Private Sub RequireCount(node As CompilerSyntax.Expression, count As Integer)
            If node.Arguments.Count <> count Then
                CompilerSyntax.Fail(node.Span, "'" & node.Text & "' expects " & ToStr(count) & " arguments, but received " & ToStr(node.Arguments.Count) & ".")
            End If
        End Sub

        Private Function CheckCall(node As CompilerSyntax.Expression, locals As Scope) As String
            Dim key = CompilerSyntax.NameKey(node.Text)
            If Me.Routines.ContainsKey(key) Then
                Dim routine = Me.Routines[key]
                Me.RequireCount(node, routine.Parameters.Count)
                For index As Integer = 0 To node.Arguments.Count - 1
                    Dim argument = node.Arguments[index]
                    Dim parameter = routine.Parameters[index]
                    RequireAssignable(CanonicalType(parameter.TypeName, parameter.Span), Me.CheckValue(argument, locals), argument.Span, "Argument '" & parameter.Name & "' of '" & node.Text & "'")
                Next index
                Return RoutineType(routine)
            End If
            If Not Me.Builtins.ContainsKey(key) Then
                CompilerSyntax.Fail(node.Span, "Unknown or unsupported routine '" & node.Text & "'.")
            End If
            Dim signature = Split(Me.Builtins[key], "|")
            Me.RequireCount(node, Len(signature) - 1)
            Dim doubleArgument = False
            For index As Integer = 0 To node.Arguments.Count - 1
                Dim argument = node.Arguments[index]
                Dim actualType = Me.CheckValue(argument, locals)
                Dim expectedType = signature[index + 1]
                Dim matches = actualType = expectedType Or (expectedType = "Number" And IsNumeric(actualType)) Or (expectedType = "Scalar" And IsScalar(actualType))
                If Not matches Then
                    CompilerSyntax.Fail(argument.Span, "'" & node.Text & "' expects " & expectedType & " for argument " & ToStr(index + 1) & ", but received " & actualType & ".")
                End If
                doubleArgument = doubleArgument Or actualType = "Double"
            Next index
            If signature[0] = "Number" Then
                If doubleArgument Then
                    Return "Double"
                End If
                Return "Integer"
            End If
            Return signature[0]
        End Function
    End Class

    Sub CheckProgram(tree As CompilerSyntax.ProgramTree)
        Dim checker = New Checker()
        checker.Check(tree)
    End Sub
End Module
