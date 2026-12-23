' Scalar procedural front end for the self-hosted compiler.
Module CompilerFrontend
    Import CompilerSyntax
    Import CompilerSemantic

    Class Token
        Public Kind As String
        Public Text As String
        Public Span As CompilerSyntax.SourceLocation

        Public Sub New(kind As String, value As String, span As CompilerSyntax.SourceLocation)
            Me.Kind = kind
            Me.Text = value
            Me.Span = span
        End Sub
    End Class

    Function IsAsciiDigit(character As String) As Boolean
        Return Len(character) = 1 And character >= "0" And character <= "9"
    End Function

    Function IsWordStart(character As String) As Boolean
        Return Len(character) = 1 And (character = "_" Or CharIsLetter(character))
    End Function

    Function IsWordPart(character As String) As Boolean
        Return IsWordStart(character) Or (Len(character) = 1 And CharIsDigit(character))
    End Function

    Function IsReserved(name As String) As Boolean
        Dim words = "|DIM|AS|PRINT|IF|THEN|ELSE|END|WHILE|FOR|TO|STEP|NEXT|EACH|IN|CLASS|SUB|FUNCTION|PUBLIC|PRIVATE|PROPERTY|READONLY|GET|SET|NEW|ME|RETURN|LET|TRUE|FALSE|NOTHING|AND|OR|NOT|MOD|TYPE|ENUM|INTERFACE|INHERITS|IMPLEMENTS|PROTECTED|OVERRIDABLE|OVERRIDES|MYBASE|ABSTRACT|CAST|TRYCAST|MODULE|IMPORT|TRY|CATCH|FINALLY|THROW|STRUCTURE|ASYNC|WAIT|TRANSACTION|"
        Return InStr(words, "|" & CompilerSyntax.NameKey(name) & "|") > 0
    End Function

    Class Lexer
        Private Source As String
        Private SourceName As String
        Private Position As Integer
        Private Line As Integer
        Private Column As Integer

        Public Sub New(source As String, sourceName As String)
            Me.Source = source
            Me.SourceName = sourceName
            Me.Position = 1
            Me.Line = 1
            Me.Column = 1
        End Sub

        Private Function Peek(offset As Integer) As String
            If Me.Position + offset > Len(Me.Source) Then
                Return ""
            End If
            Return Mid(Me.Source, Me.Position + offset, 1)
        End Function

        Private Sub Advance()
            Me.Position = Me.Position + 1
            Me.Column = Me.Column + 1
        End Sub

        Private Function AtNewline(character As String) As Boolean
            Return character = CharFromCode(13) Or character = CharFromCode(10)
        End Function

        Public Function Scan() As List(Of Token)
            Dim tokens = New List(Of Token)()
            While Me.Position <= Len(Me.Source)
                Dim nextToken = Me.ScanToken()
                If nextToken <> Nothing Then
                    tokens.Add(nextToken)
                End If
            End While
            tokens.Add(New Token("End", "", New CompilerSyntax.SourceLocation(Me.SourceName, Me.Line, Me.Column)))
            Return tokens
        End Function

        Private Function ScanToken() As Token
            Dim character = Me.Peek(0)
            Dim span = New CompilerSyntax.SourceLocation(Me.SourceName, Me.Line, Me.Column)
            If Me.AtNewline(character) Then
                If character = CharFromCode(13) And Me.Peek(1) = CharFromCode(10) Then
                    Me.Advance()
                End If
                Me.Advance()
                Me.Line = Me.Line + 1
                Me.Column = 1
                Return New Token("NewLine", CharFromCode(10), span)
            End If
            If CharIsWhitespace(character) Then
                Me.Advance()
                Return Nothing
            End If
            If character = "'" Then
                While Me.Peek(0) <> "" And Not Me.AtNewline(Me.Peek(0))
                    Me.Advance()
                End While
                Return Nothing
            End If

            Dim start = Me.Position
            If IsWordStart(character) Then
                Me.Advance()
                While IsWordPart(Me.Peek(0))
                    Me.Advance()
                End While
                Return New Token("Word", Mid(Me.Source, start, Me.Position - start), span)
            End If
            If IsAsciiDigit(character) Or (character = "." And IsAsciiDigit(Me.Peek(1))) Then
                While IsAsciiDigit(Me.Peek(0))
                    Me.Advance()
                End While
                If Me.Peek(0) = "." And IsAsciiDigit(Me.Peek(1)) Then
                    Me.Advance()
                    While IsAsciiDigit(Me.Peek(0))
                        Me.Advance()
                    End While
                End If
                If Me.Peek(0) = "e" Or Me.Peek(0) = "E" Then
                    Me.Advance()
                    If Me.Peek(0) = "+" Or Me.Peek(0) = "-" Then
                        Me.Advance()
                    End If
                    If Not IsAsciiDigit(Me.Peek(0)) Then
                        CompilerSyntax.Fail(span, "Expected decimal digits in the exponent.")
                    End If
                    While IsAsciiDigit(Me.Peek(0))
                        Me.Advance()
                    End While
                End If
                Return New Token("Number", Mid(Me.Source, start, Me.Position - start), span)
            End If
            If character = """" Then
                Me.Advance()
                Dim value = ""
                While Me.Peek(0) <> "" And Not Me.AtNewline(Me.Peek(0))
                    Dim piece = Me.Peek(0)
                    Me.Advance()
                    If piece = """" Then
                        If Me.Peek(0) <> """" Then
                            Return New Token("String", value, span)
                        End If
                        Me.Advance()
                    End If
                    value = value & piece
                End While
                CompilerSyntax.Fail(span, "Unterminated string literal.")
            End If
            If InStr("()[]{}+-*/\&,=<>.?", character) > 0 Then
                Me.Advance()
                Dim following = Me.Peek(0)
                If (character = "<" And (following = "=" Or following = ">")) Or (character = ">" And following = "=") Then
                    Me.Advance()
                End If
                Return New Token("Symbol", Mid(Me.Source, start, Me.Position - start), span)
            End If
            CompilerSyntax.Fail(span, "Unexpected character '" & character & "'.")
            Return Nothing
        End Function
    End Class

    Function Precedence(token As Token) As Integer
        If token.Kind = "Word" Then
            Dim word = CompilerSyntax.NameKey(token.Text)
            If word = "OR" Then
                Return 1
            End If
            If word = "AND" Then
                Return 2
            End If
            If word = "MOD" Then
                Return 6
            End If
            Return 0
        End If
        If token.Kind <> "Symbol" Then
            Return 0
        End If
        Dim op = token.Text
        If op = "=" Or op = "<>" Or op = "<" Or op = ">" Or op = "<=" Or op = ">=" Then
            Return 3
        End If
        If op = "&" Then
            Return 4
        End If
        If op = "+" Or op = "-" Then
            Return 5
        End If
        If op = "*" Or op = "/" Or op = "\" Then
            Return 6
        End If
        Return 0
    End Function
    Class Parser
        Private Tokens As List(Of Token)
        Private Position As Integer

        Public Sub New(tokens As List(Of Token))
            Me.Tokens = tokens
        End Sub

        Private Function Current() As Token
            Return Me.Tokens[Me.Position]
        End Function

        Private Function IsToken(token As Token, name As String) As Boolean
            Return (token.Kind = "Word" Or token.Kind = "Symbol") And CompilerSyntax.NameKey(token.Text) = CompilerSyntax.NameKey(name)
        End Function

        Private Function At(name As String) As Boolean
            Return Me.IsToken(Me.Current(), name)
        End Function

        Private Function AtPair(first As String, second As String) As Boolean
            Return Me.At(first) And Me.Position + 1 < Me.Tokens.Count And Me.IsToken(Me.Tokens[Me.Position + 1], second)
        End Function

        Private Function AtEnd() As Boolean
            Return Me.Current().Kind = "End"
        End Function

        Private Function AtLineEnd() As Boolean
            Return Me.AtEnd() Or Me.Current().Kind = "NewLine"
        End Function

        Private Sub Diagnose(message As String)
            CompilerSyntax.Fail(Me.Current().Span, message)
        End Sub

        Private Function Take() As Token
            If Me.AtEnd() Then
                Me.Diagnose("Unexpected end of file.")
            End If
            Dim result = Me.Current()
            Me.Position = Me.Position + 1
            Return result
        End Function

        Private Function Match(name As String) As Boolean
            If Not Me.At(name) Then
                Return False
            End If
            Me.Position = Me.Position + 1
            Return True
        End Function

        Private Sub Expect(name As String)
            If Not Me.Match(name) Then
                Me.Diagnose("Expected '" & name & "'.")
            End If
        End Sub

        Private Function Identifier() As Token
            If Me.Current().Kind <> "Word" Or IsReserved(Me.Current().Text) Then
                Me.Diagnose("Expected an identifier.")
            End If
            Return Me.Take()
        End Function

        Private Sub SkipLines()
            While Me.Current().Kind = "NewLine"
                Me.Position = Me.Position + 1
            End While
        End Sub

        Private Sub EndLine()
            If Not Me.AtLineEnd() Then
                Me.Diagnose("Expected the end of the line.")
            End If
            Me.SkipLines()
        End Sub

        Private Sub CloseBlock(keyword As String)
            Me.Expect("End")
            Me.Expect(keyword)
            Me.EndLine()
        End Sub

        Private Function ParseTypeName() As String
            Dim typeToken = Me.Identifier()
            Dim name = CompilerSyntax.NameKey(typeToken.Text)
            If name <> "INTEGER" And name <> "DOUBLE" And name <> "BOOLEAN" And name <> "STRING" Then
                CompilerSyntax.Fail(typeToken.Span, "Type '" & typeToken.Text & "' is not supported by the scalar compiler.")
            End If
            Return typeToken.Text
        End Function

        Public Function ParseProgram(sourceName As String) As CompilerSyntax.ProgramTree
            Dim tree = New CompilerSyntax.ProgramTree(sourceName)
            Me.SkipLines()
            While Not Me.AtEnd()
                If Me.At("Sub") Or Me.At("Function") Then
                    tree.Routines.Add(Me.ParseRoutine())
                Else
                    tree.Statements.Add(Me.ParseStatement())
                End If
            End While
            Return tree
        End Function

        Private Function ParseRoutine() As CompilerSyntax.Routine
            Dim head = Me.Take()
            Dim routineKind = head.Text
            Dim name = Me.Identifier()
            Dim result = New CompilerSyntax.Routine(name.Text, head.Span)
            Me.Expect("(")
            If Not Me.At(")") Then
                Dim more = True
                While more
                    Dim param = Me.Identifier()
                    Me.Expect("As")
                    result.Parameters.Add(New CompilerSyntax.Parameter(param.Text, Me.ParseTypeName(), param.Span))
                    more = Me.Match(",")
                End While
            End If
            Me.Expect(")")
            If CompilerSyntax.NameKey(routineKind) = "FUNCTION" Then
                Me.Expect("As")
                result.ReturnType = Me.ParseTypeName()
            End If
            Me.EndLine()
            result.Body = Me.ParseBlock(routineKind, False)
            Me.CloseBlock(routineKind)
            Return result
        End Function

        Private Function BlockFinished(keyword As String, allowElse As Boolean) As Boolean
            If allowElse And Me.At("Else") Then
                Return True
            End If
            If CompilerSyntax.NameKey(keyword) = "NEXT" Then
                Return Me.At("Next")
            End If
            Return Me.AtPair("End", keyword)
        End Function

        Private Function ParseBlock(keyword As String, allowElse As Boolean) As List(Of CompilerSyntax.Statement)
            Dim statements = New List(Of CompilerSyntax.Statement)()
            Me.SkipLines()
            While Not Me.BlockFinished(keyword, allowElse)
                If Me.AtEnd() Then
                    Me.Diagnose("Expected end of " & keyword & " block.")
                End If
                statements.Add(Me.ParseStatement())
            End While
            Return statements
        End Function

        Private Function ParseStatement() As CompilerSyntax.Statement
            Dim head = Me.Current()
            If Me.Match("Dim") Then
                Dim declaration = New CompilerSyntax.Statement("DimStmt", head.Span)
                declaration.Name = Me.Identifier().Text
                If Me.Match("As") Then
                    declaration.DeclaredType = Me.ParseTypeName()
                End If
                If Me.Match("=") Then
                    declaration.Value = Me.ParseExpression(1)
                End If
                If declaration.DeclaredType = "" And declaration.Value = Nothing Then
                    CompilerSyntax.Fail(head.Span, "A Dim declaration requires a type or an initializer.")
                End If
                Me.EndLine()
                Return declaration
            End If
            If Me.Match("Print") Then
                Dim output = New CompilerSyntax.Statement("PrintStmt", head.Span)
                output.Value = Me.ParseExpression(1)
                Me.EndLine()
                Return output
            End If
            If Me.Match("Return") Then
                Dim returned = New CompilerSyntax.Statement("ReturnStmt", head.Span)
                If Not Me.AtLineEnd() Then
                    returned.Value = Me.ParseExpression(1)
                End If
                Me.EndLine()
                Return returned
            End If
            If Me.Match("If") Then
                Dim conditional = New CompilerSyntax.Statement("IfStmt", head.Span)
                conditional.Value = Me.ParseExpression(1)
                Me.Expect("Then")
                Me.EndLine()
                conditional.Body = Me.ParseBlock("If", True)
                conditional.ElseBody = New List(Of CompilerSyntax.Statement)()
                If Me.Match("Else") Then
                    Me.EndLine()
                    conditional.ElseBody = Me.ParseBlock("If", False)
                End If
                Me.CloseBlock("If")
                Return conditional
            End If
            If Me.Match("While") Then
                Dim loop = New CompilerSyntax.Statement("WhileStmt", head.Span)
                loop.Value = Me.ParseExpression(1)
                Me.EndLine()
                loop.Body = Me.ParseBlock("While", False)
                Me.CloseBlock("While")
                Return loop
            End If
            If Me.Match("For") Then
                Dim loop = New CompilerSyntax.Statement("ForStmt", head.Span)
                loop.Name = Me.Identifier().Text
                If Me.Match("As") Then
                    loop.DeclaredType = Me.ParseTypeName()
                End If
                Me.Expect("=")
                loop.Value = Me.ParseExpression(1)
                Me.Expect("To")
                loop.Limit = Me.ParseExpression(1)
                If Me.Match("Step") Then
                    loop.StepValue = Me.ParseExpression(1)
                End If
                Me.EndLine()
                loop.Body = Me.ParseBlock("Next", False)
                Me.Expect("Next")
                If Not Me.AtLineEnd() Then
                    Dim closingName = Me.Identifier()
                    If CompilerSyntax.NameKey(closingName.Text) <> CompilerSyntax.NameKey(loop.Name) Then
                        CompilerSyntax.Fail(closingName.Span, "Expected Next " & loop.Name & ".")
                    End If
                End If
                Me.EndLine()
                Return loop
            End If

            Dim explicitLet = Me.Match("Let")
            Dim target = Me.ParsePostfix()
            If Me.Match("=") Then
                If target.Kind <> "NameExpr" Then
                    CompilerSyntax.Fail(target.Span, "Expected a variable as the assignment target.")
                End If
                Dim assignment = New CompilerSyntax.Statement("AssignStmt", head.Span)
                assignment.Target = target
                assignment.Value = Me.ParseExpression(1)
                Me.EndLine()
                Return assignment
            End If
            If explicitLet Or target.Kind <> "CallExpr" Then
                CompilerSyntax.Fail(head.Span, "Expected an assignment or a routine call.")
            End If
            Dim callStatement = New CompilerSyntax.Statement("ExprStmt", head.Span)
            callStatement.Value = target
            Me.EndLine()
            Return callStatement
        End Function

        Private Function ParseExpression(minimum As Integer) As CompilerSyntax.Expression
            Dim result = Me.ParseUnary()
            While Precedence(Me.Current()) >= minimum
                Dim operation = Me.Take()
                Dim binary = New CompilerSyntax.Expression("BinaryExpr", operation.Span)
                binary.Text = UCase(operation.Text)
                binary.Left = result
                binary.Right = Me.ParseExpression(Precedence(operation) + 1)
                result = binary
            End While
            Return result
        End Function

        Private Function ParseUnary() As CompilerSyntax.Expression
            If Me.At("+") Or Me.At("-") Or Me.At("Not") Then
                Dim operation = Me.Take()
                ' Preserve the original parser's minimum Integer literal.
                If operation.Text = "-" And Me.Current().Kind = "Number" Then
                    Dim magnitude = Me.Current().Text
                    While Len(magnitude) > 1 And Left(magnitude, 1) = "0"
                        magnitude = Mid(magnitude, 2, Len(magnitude) - 1)
                    End While
                    If magnitude = "9223372036854775808" Then
                        Dim ignored = Me.Take()
                        Dim literal = New CompilerSyntax.Expression("LiteralExpr", operation.Span)
                        literal.ValueType = "Integer"
                        literal.IntegerValue = -9223372036854775808
                        Return literal
                    End If
                End If
                Dim unary = New CompilerSyntax.Expression("UnaryExpr", operation.Span)
                unary.Text = UCase(operation.Text)
                unary.Left = Me.ParseUnary()
                Return unary
            End If
            Return Me.ParsePostfix()
        End Function

        Private Function ParsePostfix() As CompilerSyntax.Expression
            Dim result = Me.ParsePrimary()
            If Me.Match("(") Then
                If result.Kind <> "NameExpr" Then
                    CompilerSyntax.Fail(result.Span, "Expected a routine name.")
                End If
                Dim invocation = New CompilerSyntax.Expression("CallExpr", result.Span)
                invocation.Text = result.Text
                invocation.Arguments = New List(Of CompilerSyntax.Expression)()
                If Not Me.At(")") Then
                    Dim more = True
                    While more
                        invocation.Arguments.Add(Me.ParseExpression(1))
                        more = Me.Match(",")
                    End While
                End If
                Me.Expect(")")
                Return invocation
            End If
            Return result
        End Function

        Private Function ParsePrimary() As CompilerSyntax.Expression
            Dim currentToken = Me.Current()
            If currentToken.Kind = "Number" Then
                Dim ignored = Me.Take()
                Return Me.ParseNumber(currentToken)
            End If
            If currentToken.Kind = "String" Then
                Dim ignored = Me.Take()
                Dim literal = New CompilerSyntax.Expression("LiteralExpr", currentToken.Span)
                literal.ValueType = "String"
                literal.Text = currentToken.Text
                Return literal
            End If
            If Me.At("True") Or Me.At("False") Then
                Dim ignored = Me.Take()
                Dim literal = New CompilerSyntax.Expression("LiteralExpr", currentToken.Span)
                literal.ValueType = "Boolean"
                literal.BooleanValue = UCase(currentToken.Text) = "TRUE"
                Return literal
            End If
            If Me.Match("Nothing") Then
                Dim literal = New CompilerSyntax.Expression("LiteralExpr", currentToken.Span)
                literal.ValueType = "Nothing"
                Return literal
            End If
            If Me.Match("(") Then
                Dim enclosed = Me.ParseExpression(1)
                Me.Expect(")")
                Return enclosed
            End If
            If currentToken.Kind = "Word" And Not IsReserved(currentToken.Text) Then
                Dim ignored = Me.Take()
                Dim identifier = New CompilerSyntax.Expression("NameExpr", currentToken.Span)
                identifier.Text = currentToken.Text
                Return identifier
            End If
            Me.Diagnose("Expected a scalar expression or supported statement, but received '" & currentToken.Text & "'.")
            Return Nothing
        End Function

        Private Function ParseNumber(token As Token) As CompilerSyntax.Expression
            Dim literal = New CompilerSyntax.Expression("LiteralExpr", token.Span)
            If InStr(token.Text, ".") > 0 Or InStr(UCase(token.Text), "E") > 0 Then
                literal.ValueType = "Double"
                Try
                    literal.DoubleValue = ToDbl(token.Text)
                Catch err
                    CompilerSyntax.Fail(token.Span, "Double literal is outside the supported range.")
                End Try
            Else
                literal.ValueType = "Integer"
                Try
                    literal.IntegerValue = ToInt(token.Text)
                Catch err
                    CompilerSyntax.Fail(token.Span, "Integer literal is outside the signed 64-bit range.")
                End Try
            End If
            Return literal
        End Function
    End Class

    Function ParseAndCheck(source As String, sourceName As String) As CompilerSyntax.ProgramTree
        Dim lexer = New Lexer(source, sourceName)
        Dim parser = New Parser(lexer.Scan())
        Dim tree = parser.ParseProgram(sourceName)
        CompilerSemantic.CheckProgram(tree)
        Return tree
    End Function
End Module
