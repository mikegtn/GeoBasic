' Front end for the self-hosted compiler.
Module CompilerFrontend
    Import CompilerSyntax
    Import CompilerSemantic

    Class Token
        Public Kind As String
        Public Text As String
        Public Key As String
        Public Span As CompilerSyntax.SourceLocation

        Public Sub New(kind As String, value As String, span As CompilerSyntax.SourceLocation)
            Me.Kind = kind
            Me.Text = value
            Me.Span = span
            If kind = "Word" Then
                Me.Key = CompilerSyntax.NameKey(value)
            End If
            If kind = "Symbol" Then
                Me.Key = value
            End If
        End Sub
    End Class

    Class TypeParameterHeader
        Public Names As List(Of String)
        Public Constraints As Dictionary(Of String, List(Of String))

        Public Sub New()
            Me.Names = New List(Of String)()
        End Sub
    End Class

    Function IsReservedKey(key As String) As Boolean
        Dim words = "|DIM|AS|PRINT|IF|THEN|ELSE|END|WHILE|FOR|TO|STEP|NEXT|EACH|IN|CLASS|SUB|FUNCTION|PUBLIC|PRIVATE|PROPERTY|READONLY|GET|SET|NEW|ME|RETURN|LET|TRUE|FALSE|NOTHING|AND|OR|NOT|MOD|TYPE|ENUM|INTERFACE|INHERITS|IMPLEMENTS|PROTECTED|OVERRIDABLE|OVERRIDES|MYBASE|ABSTRACT|CAST|TRYCAST|MODULE|IMPORT|TRY|CATCH|FINALLY|THROW|STRUCTURE|ASYNC|WAIT|TRANSACTION|"
        Return InStr(words, "|" & key & "|") > 0
    End Function

    Function IsShorthandOperator(key As String) As Boolean
        Return InStr("|+=|-=|*=|/=|&=|", "|" & key & "|") > 0
    End Function

    Class ScanCursor
        Public Position As Integer
        Public Line As Integer
        Public Column As Integer
        Public ErrorMessage As String
        ' The column of the $ of each text whose expression is being read. An expression can hold another such text.
        Public OpenTexts As List(Of Integer)

        Public Sub New(position As Integer, line As Integer, column As Integer)
            Me.Position = position
            Me.Line = line
            Me.Column = column
            Me.OpenTexts = New List(Of Integer)()
        End Sub

        Public Function InText() As Boolean
            Return Me.OpenTexts.Count > 0
        End Function

        Public Function TextColumn() As Integer
            Return Me.OpenTexts[Me.OpenTexts.Count - 1]
        End Function
    End Class

    ' A piece of $"Platform {number} to {place}.": "Platform ", " to " or ".".
    Class TextPiece
        Public Value As String
        Public HasExpression As Boolean
        ' The position after the piece, or that of a } on its own. It is 0 if the text does not end.
        Public Position As Integer
        Public IsValid As Boolean
    End Class

    ' Read text up to the { of an expression or the closing quotation mark, and pass it.
    ' Each of ", { and } is written twice to show it once.
    Function ScanText(source As String, start As Integer) As TextPiece
        Dim piece = New TextPiece()
        Dim delimiters = """{}" & CharFromCode(13) & CharFromCode(10)
        Dim closing = InStrAny(source, delimiters, start)
        Dim escaped = False
        While closing > 0 And InStr("""{}", Mid(source, closing, 1)) > 0 And Mid(source, closing, 1) = Mid(source, closing + 1, 1)
            escaped = True
            closing = InStrAny(source, delimiters, closing + 2)
        End While
        If closing = 0 Or InStr("""{}", Mid(source, closing, 1)) = 0 Then
            Return piece
        End If
        piece.Position = closing
        If Mid(source, closing, 1) = "}" Then
            Return piece
        End If
        piece.Position = closing + 1
        piece.IsValid = True
        piece.HasExpression = Mid(source, closing, 1) = "{"
        piece.Value = Mid(source, start, closing - start)
        If escaped Then
            piece.Value = Replace(Replace(Replace(piece.Value, """" & """", """"), "{{", "{"), "}}", "}")
        End If
        Return piece
    End Function

    Const UnterminatedString = "Unterminated string literal."

    ' Scan a bounded batch into typed buffers before creating syntax objects.
    ' Keep the cursor local in the hot loop and retain UTF-16 source locations.
    Function ScanBatch(source As String, cursor As ScanCursor, kinds As String[], values As String[], lines As Integer[], columns As Integer[]) As Integer
        Dim sourceLength = Len(source)
        Dim capacity = Len(kinds)
        Dim position = cursor.Position
        Dim line = cursor.Line
        Dim column = cursor.Column
        Dim cr = CharFromCode(13)
        Dim lf = CharFromCode(10)
        Dim tab = CharFromCode(9)
        Dim spaces = " " & tab
        Dim lineDelimiters = cr & lf
        Dim stringDelimiters = """" & lineDelimiters
        Dim wordCharacters = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ_0123456789"
        Dim digits = "0123456789"
        Dim inText = cursor.OpenTexts.Count > 0
        Dim errorMessage = ""
        Dim count = 0
        While position <= sourceLength And count < capacity And errorMessage = ""
            Dim character = Mid(source, position, 1)
            If character = " " Or character = tab Then
                Dim whitespaceStart = position
                position = InStrNotAny(source, spaces, position)
                If position = 0 Then
                    position = sourceLength + 1
                End If
                column = column + position - whitespaceStart
                character = Mid(source, position, 1)
            End If
            If position <= sourceLength Then
                Dim start = position
                If (character = cr Or character = lf) And inText Then
                    errorMessage = UnterminatedString
                    column = cursor.OpenTexts[cursor.OpenTexts.Count - 1]
                ElseIf character = cr Or character = lf Then
                    kinds[count] = "NewLine"
                    values[count] = lf
                    lines[count] = line
                    columns[count] = column
                    count = count + 1
                    position = position + 1
                    If character = cr And Mid(source, position, 1) = lf Then
                        position = position + 1
                    End If
                    line = line + 1
                    column = 1
                ElseIf character = "'" Then
                    position = InStrAny(source, lineDelimiters, position)
                    If position = 0 Then
                        position = sourceLength + 1
                    End If
                    column = column + position - start
                ElseIf CharIsWhitespace(character) Then
                    position = position + 1
                    column = column + 1
                Else
                    Dim kind = "Symbol"
                    Dim value = character
                    If character = "_" Or CharIsLetter(character) Then
                        kind = "Word"
                        position = InStrNotAny(source, wordCharacters, start + 1)
                        If position = 0 Then
                            position = sourceLength + 1
                        ElseIf CharCode(Mid(source, position, 1)) >= 128 Then
                            Dim continuing = True
                            While position <= sourceLength And continuing
                                Dim part = Mid(source, position, 1)
                                If part = "_" Or CharIsLetter(part) Or CharIsDigit(part) Then
                                    position = position + 1
                                Else
                                    continuing = False
                                End If
                            End While
                        End If
                        value = Mid(source, start, position - start)
                    Else
                        Dim numberStart = character >= "0" And character <= "9"
                        If character = "." Then
                            Dim nextCharacter = Mid(source, start + 1, 1)
                            numberStart = nextCharacter >= "0" And nextCharacter <= "9"
                        End If
                        If numberStart Then
                            kind = "Number"
                            position = InStrNotAny(source, digits, start)
                            If position = 0 Then
                                position = sourceLength + 1
                            End If
                            If Mid(source, position, 1) = "." Then
                                Dim fractional = Mid(source, position + 1, 1)
                                If fractional >= "0" And fractional <= "9" Then
                                    position = InStrNotAny(source, digits, position + 1)
                                    If position = 0 Then
                                        position = sourceLength + 1
                                    End If
                                End If
                            End If
                            Dim suffix = Mid(source, position, 1)
                            If suffix = "e" Or suffix = "E" Then
                                position = position + 1
                                Dim sign = Mid(source, position, 1)
                                If sign = "+" Or sign = "-" Then
                                    position = position + 1
                                End If
                                Dim exponent = Mid(source, position, 1)
                                If exponent >= "0" And exponent <= "9" Then
                                    position = InStrNotAny(source, digits, position)
                                    If position = 0 Then
                                        position = sourceLength + 1
                                    End If
                                Else
                                    errorMessage = "Expected decimal digits in the exponent."
                                End If
                                suffix = Mid(source, position, 1)
                            End If
                            If suffix = "d" Or suffix = "D" Then
                                Dim following = Mid(source, position + 1, 1)
                                If following = "" Or (following <> "_" And Not CharIsLetter(following) And Not CharIsDigit(following)) Then
                                    position = position + 1
                                End If
                            End If
                            If errorMessage = "" Then
                                value = Mid(source, start, position - start)
                            End If
                        ElseIf character = """" Then
                            kind = "String"
                            Dim contentStart = start + 1
                            Dim closing = InStrAny(source, stringDelimiters, contentStart)
                            Dim escaped = False
                            While closing > 0 And Mid(source, closing, 1) = """" And Mid(source, closing + 1, 1) = """"
                                escaped = True
                                closing = InStrAny(source, stringDelimiters, closing + 2)
                            End While
                            If closing = 0 Or Mid(source, closing, 1) <> """" Then
                                errorMessage = UnterminatedString
                            Else
                                value = Mid(source, contentStart, closing - contentStart)
                                If escaped Then
                                    value = Replace(value, """" & """", """")
                                End If
                                position = closing + 1
                            End If
                        ElseIf (character = "$" And Mid(source, start + 1, 1) = """") Or (character = "}" And inText) Then
                            ' The caller handles the interpolation token at the current cursor.
                            Exit While
                        ElseIf InStr("()[]{}+-*/\&,=<>.?", character) = 0 Then
                            errorMessage = "Unexpected character '" & character & "'."
                            If character = ":" And inText Then
                                errorMessage = errorMessage & " Use a routine such as FormatNumber to format a value."
                            End If
                        Else
                            position = start + 1
                            Dim following = Mid(source, position, 1)
                            If (following = "=" And InStr("<>+-*/&", character) > 0) Or (character = "<" And following = ">") Then
                                value = character & following
                                position = position + 1
                            End If
                        End If
                    End If
                    If errorMessage = "" Then
                        kinds[count] = kind
                        values[count] = value
                        lines[count] = line
                        columns[count] = column
                        count = count + 1
                        column = column + position - start
                    End If
                End If
            End If
        End While
        cursor.Position = position
        cursor.Line = line
        cursor.Column = column
        cursor.ErrorMessage = errorMessage
        Return count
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

        Private Function ScanInterpolation(cursor As ScanCursor) As Token
            Dim start = cursor.Position
            Dim textStart = start + 1
            Dim column = cursor.Column
            Dim opening = Mid(Me.Source, start, 1) = "$"
            If opening Then
                cursor.OpenTexts.Add(column)
                textStart += 1
            End If
            Dim piece = ScanText(Me.Source, textStart)
            If Not piece.IsValid Then
                If piece.Position = 0 Then
                    CompilerSyntax.Fail(New CompilerSyntax.SourceLocation(Me.SourceName, cursor.Line, cursor.TextColumn()), UnterminatedString)
                End If
                CompilerSyntax.Fail(New CompilerSyntax.SourceLocation(Me.SourceName, cursor.Line, column + piece.Position - start), "Write }} to show a } in text that begins with $.")
            End If
            Dim kind = "TextMiddle"
            If piece.HasExpression Then
                If opening Then
                    kind = "TextStart"
                End If
            Else
                kind = "TextEnd"
                If opening Then
                    kind = "String"
                End If
                cursor.OpenTexts.RemoveAt(cursor.OpenTexts.Count - 1)
            End If
            cursor.Position = piece.Position
            cursor.Column = column + piece.Position - start
            Return New Token(kind, piece.Value, New CompilerSyntax.SourceLocation(Me.SourceName, cursor.Line, column))
        End Function

        Public Function Scan() As List(Of Token)
            Dim tokens = New List(Of Token)()
            Dim cursor = New ScanCursor(Me.Position, Me.Line, Me.Column)
            Dim batchSize = 512
            Dim kinds = New String[batchSize]
            Dim values = New String[batchSize]
            Dim lines = New Integer[batchSize]
            Dim columns = New Integer[batchSize]
            While cursor.Position <= Len(Me.Source)
                Dim count = ScanBatch(Me.Source, cursor, kinds, values, lines, columns)
                If cursor.ErrorMessage <> "" Then
                    CompilerSyntax.Fail(New CompilerSyntax.SourceLocation(Me.SourceName, cursor.Line, cursor.Column), cursor.ErrorMessage)
                End If
                For index As Integer = 0 To count - 1
                    tokens.Add(New Token(kinds[index], values[index], New CompilerSyntax.SourceLocation(Me.SourceName, lines[index], columns[index])))
                Next index
                If count < batchSize And cursor.Position <= Len(Me.Source) Then
                    tokens.Add(Me.ScanInterpolation(cursor))
                End If
            End While
            If cursor.InText() Then
                CompilerSyntax.Fail(New CompilerSyntax.SourceLocation(Me.SourceName, cursor.Line, cursor.TextColumn()), UnterminatedString)
            End If
            Me.Position = cursor.Position
            Me.Line = cursor.Line
            Me.Column = cursor.Column
            tokens.Add(New Token("End", "", New CompilerSyntax.SourceLocation(Me.SourceName, Me.Line, Me.Column)))
            Return tokens
        End Function
    End Class
    Function Precedence(token As Token) As Integer
        Dim op = token.Key
        If op = "OR" Then
            Return 1
        End If
        If op = "AND" Then
            Return 2
        End If
        If op = "=" Or op = "<>" Or op = "<" Or op = ">" Or op = "<=" Or op = ">=" Then
            Return 3
        End If
        If op = "&" Then
            Return 4
        End If
        If op = "+" Or op = "-" Then
            Return 5
        End If
        If op = "*" Or op = "/" Or op = "\" Or op = "MOD" Then
            Return 6
        End If
        Return 0
    End Function
    Function TextLiteral(token As Token) As CompilerSyntax.Expression
        Dim literal = New CompilerSyntax.Expression("LiteralExpr", token.Span)
        literal.ValueType = "String"
        literal.Text = token.Text
        Return literal
    End Function

    Function JoinText(text As CompilerSyntax.Expression, part As CompilerSyntax.Expression, span As CompilerSyntax.SourceLocation) As CompilerSyntax.Expression
        If text = Nothing Then
            Return part
        End If
        Dim joined = New CompilerSyntax.Expression("BinaryExpr", span)
        joined.Text = "&"
        joined.Left = text
        joined.Right = part
        Return joined
    End Function

    ' More clauses than this are tested one after another, not nested in the syntax tree.
    Function InlineClauseLimit() As Integer
        Return 32
    End Function

    Class Parser
        Private Tokens As List(Of Token)
        Private Position As Integer
        Private CurrentToken As Token

        Public Sub New(tokens As List(Of Token))
            Me.Tokens = tokens
            Me.CurrentToken = tokens[0]
        End Sub

        Private Sub Advance()
            Me.Position = Me.Position + 1
            Me.CurrentToken = Me.Tokens[Me.Position]
        End Sub

        Private Function At(key As String) As Boolean
            Return Me.CurrentToken.Key = key
        End Function

        Private Function AtPair(firstKey As String, secondKey As String) As Boolean
            Return Me.At(firstKey) And Me.Position + 1 < Me.Tokens.Count And Me.Tokens[Me.Position + 1].Key = secondKey
        End Function

        Private Function AtEnd() As Boolean
            Return Me.CurrentToken.Kind = "End"
        End Function

        Private Function AtLineEnd() As Boolean
            Return Me.CurrentToken.Kind = "End" Or Me.CurrentToken.Kind = "NewLine"
        End Function

        Private Sub Diagnose(message As String)
            CompilerSyntax.Fail(Me.CurrentToken.Span, message)
        End Sub

        Private Function Take() As Token
            If Me.AtEnd() Then
                Me.Diagnose("Unexpected end of file.")
            End If
            Dim result = Me.CurrentToken
            Me.Advance()
            Return result
        End Function

        Private Function Match(key As String) As Boolean
            If Not Me.At(key) Then
                Return False
            End If
            Me.Advance()
            Return True
        End Function

        Private Sub Expect(symbol As String)
            If Not Me.Match(symbol) Then
                Me.Diagnose("Expected '" & symbol & "'.")
            End If
        End Sub

        Private Sub ExpectKeyword(key As String, spelling As String)
            If Not Me.Match(key) Then
                Me.Diagnose("Expected '" & spelling & "'.")
            End If
        End Sub

        Private Function Identifier() As Token
            If Me.CurrentToken.Kind <> "Word" Or IsReservedKey(Me.CurrentToken.Key) Then
                Me.Diagnose("Expected an identifier.")
            End If
            Return Me.Take()
        End Function

        Private Sub SkipLines()
            While Me.CurrentToken.Kind = "NewLine"
                Me.Advance()
            End While
        End Sub

        Private Sub EndLine()
            If Not Me.AtLineEnd() Then
                Me.Diagnose("Expected the end of the line.")
            End If
            Me.SkipLines()
        End Sub

        Private Sub CloseBlock(keywordKey As String, keywordSpelling As String)
            Me.ExpectKeyword("END", "End")
            Me.ExpectKeyword(keywordKey, keywordSpelling)
            Me.EndLine()
        End Sub

        Private Function ParseQualifiedName(allowPostfixCall As Boolean) As String
            Dim name = Me.Identifier().Text
            If allowPostfixCall And Me.At(".") And Me.Position + 2 < Me.Tokens.Count Then
                Dim member = Me.Tokens[Me.Position + 1]
                If member.Kind = "Word" And Not IsReservedKey(member.Key) And Me.Tokens[Me.Position + 2].Key = "(" Then
                    Return name
                End If
            End If
            If Me.Match(".") Then
                name = name & "." & Me.Identifier().Text
            End If
            Return name
        End Function

        Private Function ParseConstructedTypeName() As String
            Dim name = Me.ParseQualifiedName(False)
            If Me.AtPair("(", "OF") Then
                Dim arguments = Me.ParseTypeArguments()
                name = name & "(Of " & Join(arguments.ToArray(), ",") & ")"
            End If
            If Me.Match("?") Then
                name = name & "?"
            End If
            Return name
        End Function

        Private Function ParseTypeName() As String
            Dim name = Me.ParseConstructedTypeName()
            If Me.Match("[") Then
                Me.Expect("]")
                name = name & "[]"
            End If
            Return name
        End Function

        Private Function ParseTypeArguments() As List(Of String)
            Me.Expect("(")
            Me.ExpectKeyword("OF", "Of")
            Dim arguments = New List(Of String)()
            arguments.Add(Me.ParseTypeName())
            While Me.Match(",")
                arguments.Add(Me.ParseTypeName())
            End While
            Me.Expect(")")
            Return arguments
        End Function

        Private Function ParseTypeParameters() As TypeParameterHeader
            If Not Me.AtPair("(", "OF") Then
                Return Nothing
            End If
            Me.Expect("(")
            Me.ExpectKeyword("OF", "Of")
            Dim header = New TypeParameterHeader()
            Dim names = New Dictionary(Of String, Boolean)()
            Dim more = True
            While more
                Dim parameter = Me.Identifier()
                Dim key = CompilerSyntax.NameKey(parameter.Text)
                If names.ContainsKey(key) Then
                    CompilerSyntax.Fail(parameter.Span, "Duplicate generic type parameter '" & parameter.Text & "'.")
                End If
                names.Add(key, True)
                header.Names.Add(parameter.Text)
                If Me.Match("AS") Then
                    If header.Constraints = Nothing Then
                        header.Constraints = New Dictionary(Of String, List(Of String))()
                    End If
                    header.Constraints.Add(parameter.Text, Me.ParseTypeConstraints(parameter))
                End If
                more = Me.Match(",")
            End While
            Me.Expect(")")
            Return header
        End Function

        Private Function ParseTypeConstraints(parameter As Token) As List(Of String)
            Dim requirements = New List(Of String)()
            If Me.Match("{") Then
                If Me.At("}") Then
                    Me.Diagnose("Expected a type constraint.")
                End If
                requirements.Add(Me.ParseTypeConstraint())
                While Me.Match(",")
                    requirements.Add(Me.ParseTypeConstraint())
                End While
                Me.Expect("}")
            Else
                requirements.Add(Me.ParseTypeConstraint())
            End If
            Dim unique = New Dictionary(Of String, Boolean)()
            For Each requirement In requirements
                Dim key = CompilerSyntax.NameKey(requirement)
                If unique.ContainsKey(key) Then
                    CompilerSyntax.Fail(parameter.Span, "Duplicate type constraint '" & requirement & "' for '" & parameter.Text & "'.")
                End If
                unique.Add(key, True)
            Next requirement
            If unique.ContainsKey("CLASS") And unique.ContainsKey("STRUCTURE") Then
                CompilerSyntax.Fail(parameter.Span, "Class and Structure constraints cannot be combined for '" & parameter.Text & "'.")
            End If
            Return requirements
        End Function

        Private Function ParseTypeConstraint() As String
            If Me.Match("CLASS") Then
                Return "Class"
            End If
            If Me.Match("STRUCTURE") Then
                Return "Structure"
            End If
            If Me.Match("NEW") Then
                Return "New"
            End If
            If Me.CurrentToken.Kind <> "Word" Or IsReservedKey(Me.CurrentToken.Key) Then
                Me.Diagnose("Expected a type constraint.")
            End If
            Return Me.ParseTypeName()
        End Function

        Public Function ParseProgram(sourceName As String) As CompilerSyntax.ProgramTree
            Dim tree = New CompilerSyntax.ProgramTree(sourceName)
            Me.SkipLines()
            If Me.CurrentToken.Key = "MODULE" Then
                tree.Span = Me.Take().Span
                tree.ModuleName = Me.Identifier().Text
                Me.EndLine()
            End If
            While Me.CurrentToken.Key = "IMPORT"
                Dim head = Me.Take()
                Dim isPath = Me.CurrentToken.Kind = "String"
                Dim importTarget As String
                If isPath Then
                    importTarget = Me.Take().Text
                Else
                    importTarget = Me.Identifier().Text
                End If
                Me.EndLine()
                tree.Imports.Add(New CompilerSyntax.ImportDeclaration(importTarget, isPath, head.Span))
            End While
            While Not Me.AtEnd() And Not (tree.ModuleName <> "" And Me.AtPair("END", "MODULE"))
                Dim key = Me.CurrentToken.Key
                If key = "SUB" Or (key = "FUNCTION" And Not Me.AtPair("FUNCTION", "(")) Then
                    tree.Routines.Add(Me.ParseRoutine(0, False, False))
                ElseIf key = "CLASS" Or key = "ABSTRACT" Then
                    tree.Classes.Add(Me.ParseClass())
                ElseIf key = "ENUM" Then
                    tree.Enums.Add(Me.ParseEnum())
                ElseIf key = "TYPE" Then
                    tree.Records.Add(Me.ParseRecord())
                ElseIf key = "INTERFACE" Then
                    tree.Interfaces.Add(Me.ParseInterface())
                ElseIf key = "DELEGATE" And Me.AtPair("DELEGATE", "FUNCTION") Then
                    tree.Interfaces.Add(Me.ParseDelegate())
                ElseIf Me.AtConstant() Then
                    tree.Constants.Add(Me.ParseConstant())
                Else
                    If key = "IMPORT" Or key = "MODULE" Then
                        Me.Diagnose("Module and Import declarations must precede other declarations and statements.")
                    End If
                    If tree.ModuleName <> "" Then
                        Me.Diagnose("A module may contain declarations but no executable top-level statements.")
                    End If
                    tree.Statements.Add(Me.ParseStatement())
                End If
            End While
            If tree.ModuleName <> "" Then
                Me.CloseBlock("MODULE", "Module")
                If Not Me.AtEnd() Then
                    Me.Diagnose("A module must be the only module or program in its source file.")
                End If
            End If
            Return tree
        End Function

        Private Function ParseClass() As CompilerSyntax.ClassDeclaration
            Dim head = Me.CurrentToken
            Dim isAbstract = Me.Match("ABSTRACT")
            Me.ExpectKeyword("CLASS", "Class")
            Dim result = New CompilerSyntax.ClassDeclaration(Me.Identifier().Text, head.Span)
            result.IsAbstract = isAbstract
            Dim header = Me.ParseTypeParameters()
            If header <> Nothing Then
                result.TypeParameters = header.Names
                result.TypeConstraints = header.Constraints
            End If
            If Me.Match("INHERITS") Then
                result.BaseTypeName = Me.ParseConstructedTypeName()
            End If
            If Me.Match("IMPLEMENTS") Then
                result.Interfaces.Add(Me.ParseConstructedTypeName())
                While Me.Match(",")
                    result.Interfaces.Add(Me.ParseConstructedTypeName())
                End While
            End If
            Me.EndLine()
            While Not Me.AtPair("END", "CLASS")
                If Me.AtEnd() Then
                    Me.Diagnose("Expected End Class.")
                End If
                result.Members.Add(Me.ParseMember())
            End While
            Me.CloseBlock("CLASS", "Class")
            Return result
        End Function

        Private Function ParseRecord() As CompilerSyntax.RecordDeclaration
            Dim head = Me.Take()
            Dim result = New CompilerSyntax.RecordDeclaration(Me.Identifier().Text, head.Span)
            Me.EndLine()
            While Not Me.AtPair("END", "TYPE")
                If Me.AtEnd() Then
                    Me.Diagnose("Expected End Type.")
                End If
                Dim field = Me.Identifier()
                Me.ExpectKeyword("AS", "As")
                result.Fields.Add(New CompilerSyntax.FieldDeclaration(field.Text, Me.ParseTypeName(), 0, field.Span))
                Me.EndLine()
            End While
            Me.CloseBlock("TYPE", "Type")
            Return result
        End Function

        Private Function ParseDelegate() As CompilerSyntax.InterfaceDeclaration
            Dim head = Me.Take()
            Dim member = New CompilerSyntax.ClassMember()
            member.Method = Me.ParseRoutine(0, False, True)
            If member.Method.TypeParameters <> Nothing Then
                CompilerSyntax.Fail(head.Span, "A delegate signature cannot be generic.")
            End If
            Dim result = New CompilerSyntax.InterfaceDeclaration(member.Method.Name, head.Span)
            member.Method.Name = "Invoke"
            result.Members.Add(member)
            Return result
        End Function

        Private Function ParseInterface() As CompilerSyntax.InterfaceDeclaration
            Dim head = Me.Take()
            Dim result = New CompilerSyntax.InterfaceDeclaration(Me.Identifier().Text, head.Span)
            Dim header = Me.ParseTypeParameters()
            If header <> Nothing Then
                result.TypeParameters = header.Names
                result.TypeConstraints = header.Constraints
            End If
            If Me.Match("INHERITS") Then
                result.BaseInterfaces.Add(Me.ParseConstructedTypeName())
                While Me.Match(",")
                    result.BaseInterfaces.Add(Me.ParseConstructedTypeName())
                End While
            End If
            Me.EndLine()
            While Not Me.AtPair("END", "INTERFACE")
                If Me.AtEnd() Then
                    Me.Diagnose("Expected End Interface.")
                End If
                Me.Match("PUBLIC")
                Dim member = New CompilerSyntax.ClassMember()
                If Me.At("SUB") Or Me.At("FUNCTION") Then
                    member.Method = Me.ParseRoutine(0, False, True)
                Else
                    Dim readOnlyMember = Me.Match("READONLY")
                    If Not Me.At("PROPERTY") Then
                        Me.Diagnose("Expected a Sub, Function or Property declaration in the interface.")
                    End If
                    member.PropertyMember = Me.ParseProperty(0, readOnlyMember, True)
                End If
                result.Members.Add(member)
            End While
            Me.CloseBlock("INTERFACE", "Interface")
            Return result
        End Function

        Private Function ParseMember() As CompilerSyntax.ClassMember
            Dim access As Integer
            If Me.Match("PUBLIC") Then
                access = 0
            ElseIf Me.Match("PRIVATE") Then
                access = 1
            ElseIf Me.Match("PROTECTED") Then
                access = 2
            Else
                Me.Diagnose("Expected Public, Protected or Private class member.")
            End If
            Dim virtualKind As Integer
            If Me.Match("OVERRIDABLE") Then
                virtualKind = 1
            ElseIf Me.Match("OVERRIDES") Then
                virtualKind = 2
            ElseIf Me.Match("ABSTRACT") Then
                virtualKind = 3
            End If
            Dim signatureOnly = virtualKind = 3
            Dim member = New CompilerSyntax.ClassMember()
            If Me.At("SUB") Or Me.At("FUNCTION") Then
                member.Method = Me.ParseRoutine(access, True, signatureOnly)
                member.Method.VirtualKind = virtualKind
                Return member
            End If
            Dim readOnlyMember = Me.Match("READONLY")
            If Me.At("PROPERTY") Then
                member.PropertyMember = Me.ParseProperty(access, readOnlyMember, signatureOnly)
                member.PropertyMember.VirtualKind = virtualKind
                Return member
            End If
            If readOnlyMember Then
                Me.Diagnose("Expected Property after ReadOnly.")
            End If
            If virtualKind <> 0 Then
                Me.Diagnose("Fields cannot be Overridable, Overrides or Abstract.")
            End If
            Dim name = Me.Identifier()
            Me.ExpectKeyword("AS", "As")
            member.Field = New CompilerSyntax.FieldDeclaration(name.Text, Me.ParseTypeName(), access, name.Span)
            Me.EndLine()
            Return member
        End Function

        Private Function ParseProperty(access As Integer, readOnlyMember As Boolean, signatureOnly As Boolean) As CompilerSyntax.PropertyDeclaration
            Dim head = Me.Take()
            Dim name = Me.Identifier()
            Me.ExpectKeyword("AS", "As")
            Dim result = New CompilerSyntax.PropertyDeclaration(name.Text, Me.ParseTypeName(), access, head.Span)
            result.IsReadOnly = readOnlyMember
            Me.EndLine()
            If signatureOnly Then
                Return result
            End If
            If Me.At("GET") Or Me.At("SET") Or Me.AtPair("END", "PROPERTY") Then
                While Not Me.AtPair("END", "PROPERTY")
                    If Me.AtEnd() Then
                        Me.Diagnose("Expected End Property.")
                    End If
                    If Me.At("GET") Then
                        If result.Getter <> Nothing Then
                            Me.Diagnose("A property can have only one Get accessor.")
                        End If
                        Me.ExpectKeyword("GET", "Get")
                        Me.EndLine()
                        result.Getter = Me.ParseBlock("GET", "Get", False)
                        Me.CloseBlock("GET", "Get")
                    ElseIf Me.At("SET") Then
                        If readOnlyMember Then
                            Me.Diagnose("A read-only property cannot have a Set accessor.")
                        End If
                        If result.Setter <> Nothing Then
                            Me.Diagnose("A property can have only one Set accessor.")
                        End If
                        Me.ExpectKeyword("SET", "Set")
                        Me.EndLine()
                        result.Setter = Me.ParseBlock("SET", "Set", False)
                        Me.CloseBlock("SET", "Set")
                    Else
                        Me.Diagnose("Expected Get, Set or End Property.")
                    End If
                End While
                If result.Getter = Nothing Then
                    Me.Diagnose("A custom property requires a Get accessor.")
                End If
                If Not readOnlyMember And result.Setter = Nothing Then
                    Me.Diagnose("A writable custom property requires a Set accessor.")
                End If
                Me.CloseBlock("PROPERTY", "Property")
            End If
            If readOnlyMember And result.Getter = Nothing Then
                CompilerSyntax.Fail(head.Span, "A read-only property requires an explicit Get accessor.")
            End If
            Return result
        End Function

        Private Function ParseEnum() As CompilerSyntax.EnumDeclaration
            Dim head = Me.Take()
            Dim result = New CompilerSyntax.EnumDeclaration(Me.Identifier().Text, head.Span)
            Me.EndLine()
            While Not Me.AtPair("END", "ENUM")
                If Me.AtEnd() Then
                    Me.Diagnose("Expected End Enum.")
                End If
                Dim name = Me.Identifier()
                Dim number As Integer
                If Me.Match("=") Then
                    Dim sign = ""
                    If Me.At("+") Or Me.At("-") Then
                        sign = Me.Take().Text
                    End If
                    If Me.CurrentToken.Kind <> "Number" Then
                        Me.Diagnose("Expected an integer literal for the enum value.")
                    End If
                    Dim literal = Me.Take()
                    If InStrAny(literal.Text, ".eEdD", 1) > 0 Then
                        CompilerSyntax.Fail(literal.Span, "Enum values must be signed 64-bit integer literals.")
                    End If
                    Try
                        number = ToInt(sign & literal.Text)
                    Catch err
                        CompilerSyntax.Fail(literal.Span, "Enum values must be signed 64-bit integer literals.")
                    End Try
                ElseIf result.Members.Count > 0 Then
                    Try
                        number = result.Members[result.Members.Count - 1].Value + 1
                    Catch err
                        CompilerSyntax.Fail(name.Span, "Implicit enum value overflows the Integer range.")
                    End Try
                End If
                Me.EndLine()
                result.Members.Add(New CompilerSyntax.EnumMember(name.Text, number, name.Span))
            End While
            Me.CloseBlock("ENUM", "Enum")
            Return result
        End Function

        Private Function ParseRoutine(access As Integer, inClass As Boolean, signatureOnly As Boolean) As CompilerSyntax.Routine
            Dim head = Me.Take()
            Dim name As Token
            If inClass And head.Key = "SUB" And Me.At("NEW") Then
                name = Me.Take()
            Else
                name = Me.Identifier()
            End If
            Dim result = New CompilerSyntax.Routine(name.Text, head.Span)
            result.Access = access
            Dim header = Me.ParseTypeParameters()
            If header <> Nothing Then
                If name.Key = "NEW" Then
                    CompilerSyntax.Fail(name.Span, "A constructor cannot declare generic type parameters.")
                End If
                result.TypeParameters = header.Names
                result.TypeConstraints = header.Constraints
            End If
            Me.ParseTypedParameters(result.Parameters)
            If head.Key = "FUNCTION" Then
                Me.ExpectKeyword("AS", "As")
                result.ReturnType = Me.ParseTypeName()
            End If
            Me.EndLine()
            If signatureOnly Then
                Return result
            End If
            result.Body = Me.ParseBlock(head.Key, head.Text, False)
            Me.CloseBlock(head.Key, head.Text)
            Return result
        End Function

        Private Sub ParseTypedParameters(parameters As List(Of CompilerSyntax.Parameter))
            Me.Expect("(")
            If Not Me.At(")") Then
                Dim more = True
                While more
                    Dim param = Me.Identifier()
                    Me.ExpectKeyword("AS", "As")
                    parameters.Add(New CompilerSyntax.Parameter(param.Text, Me.ParseTypeName(), param.Span))
                    more = Me.Match(",")
                End While
            End If
            Me.Expect(")")
        End Sub

        Private Function BlockFinished(keywordKey As String, allowElse As Boolean) As Boolean
            Dim key = Me.CurrentToken.Key
            If allowElse And key = "ELSE" Then
                Return True
            End If
            If keywordKey = "IF" And Me.AtElseIf() Then
                Return True
            End If
            If keywordKey = "NEXT" Then
                Return key = "NEXT"
            End If
            If keywordKey = "TRY" And (key = "CATCH" Or key = "FINALLY") Then
                Return True
            End If
            Return key = "END" And Me.Position + 1 < Me.Tokens.Count And Me.Tokens[Me.Position + 1].Key = keywordKey
        End Function

        Private Function ParseBlock(keywordKey As String, keywordSpelling As String, allowElse As Boolean) As List(Of CompilerSyntax.Statement)
            Dim statements = New List(Of CompilerSyntax.Statement)()
            Me.SkipLines()
            While Not Me.BlockFinished(keywordKey, allowElse)
                If Me.AtEnd() Then
                    If keywordKey = "FUNCTION" Then
                        Me.Diagnose("Expected End Function.")
                    End If
                    Me.Diagnose("Expected end of " & keywordSpelling & " block.")
                End If
                statements.Add(Me.ParseStatement())
            End While
            Return statements
        End Function

        Private Function ParseStatement() As CompilerSyntax.Statement
            Dim head = Me.CurrentToken
            Dim key = head.Key
            If key = "DIM" Then
                Me.Advance()
                Dim declaration = New CompilerSyntax.Statement("DimStmt", head.Span)
                declaration.Name = Me.Identifier().Text
                If Me.Match("AS") Then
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
            If key = "PRINT" Then
                Me.Advance()
                Dim output = New CompilerSyntax.Statement("PrintStmt", head.Span)
                output.Value = Me.ParseExpression(1)
                Me.EndLine()
                Return output
            End If
            If key = "RETURN" Then
                Me.Advance()
                Dim returned = New CompilerSyntax.Statement("ReturnStmt", head.Span)
                If Not Me.AtLineEnd() Then
                    returned.Value = Me.ParseExpression(1)
                End If
                Me.EndLine()
                Return returned
            End If
            If key = "THROW" Then
                Me.Advance()
                Dim raised = New CompilerSyntax.Statement("ThrowStmt", head.Span)
                If Not Me.AtLineEnd() Then
                    raised.Value = Me.ParseExpression(1)
                End If
                Me.EndLine()
                Return raised
            End If
            If key = "ASYNC" Then
                Me.Advance()
                Return Me.ParseAsync(head, False)
            End If
            If key = "WAIT" Then
                Me.Advance()
                Return Me.ParseAsync(head, True)
            End If
            If key = "TRANSACTION" Then
                Me.Advance()
                Dim transactionBlock = New CompilerSyntax.Statement("TransactionStmt", head.Span)
                Me.EndLine()
                transactionBlock.Body = Me.ParseBlock("TRANSACTION", "Transaction", False)
                Me.CloseBlock("TRANSACTION", "Transaction")
                Return transactionBlock
            End If
            If key = "TRY" Then
                Me.Advance()
                Dim attempt = New CompilerSyntax.Statement("TryStmt", head.Span)
                Me.EndLine()
                attempt.Body = Me.ParseBlock("TRY", "Try", False)
                If Me.At("CATCH") Then
                    attempt.CatchSpan = Me.Take().Span
                    If Not Me.AtLineEnd() Then
                        attempt.CatchName = Me.Identifier().Text
                        If Me.Match("AS") Then
                            Dim typeSpan = Me.CurrentToken.Span
                            If CompilerSyntax.NameKey(Me.ParseTypeName()) <> "EXCEPTION" Then
                                CompilerSyntax.Fail(typeSpan, "Catch requires the built-in Exception type.")
                            End If
                        End If
                    End If
                    Me.EndLine()
                    attempt.CatchBody = Me.ParseBlock("TRY", "Try", False)
                    If Me.At("CATCH") Then
                        Me.Diagnose("Try permits only one Catch clause.")
                    End If
                End If
                If Me.At("FINALLY") Then
                    attempt.FinallySpan = Me.Take().Span
                    Me.EndLine()
                    attempt.FinallyBody = Me.ParseBlock("TRY", "Try", False)
                    If Me.At("CATCH") Then
                        Me.Diagnose("Catch must occur before Finally.")
                    End If
                    If Me.At("FINALLY") Then
                        Me.Diagnose("Try permits only one Finally clause.")
                    End If
                End If
                If attempt.CatchSpan = Nothing And attempt.FinallySpan = Nothing Then
                    Me.Diagnose("Try requires Catch or Finally.")
                End If
                Me.CloseBlock("TRY", "Try")
                Return attempt
            End If
            If key = "IF" Then
                Me.Advance()
                Return Me.ParseIf(head)
            End If
            If Me.AtPair("SELECT", "CASE") Then
                Me.Advance()
                Return Me.ParseSelectCase(head)
            End If
            If key = "WHILE" Then
                Me.Advance()
                Dim loop = New CompilerSyntax.Statement("WhileStmt", head.Span)
                loop.Value = Me.ParseExpression(1)
                Me.EndLine()
                loop.Body = Me.ParseBlock("WHILE", "While", False)
                Me.CloseBlock("WHILE", "While")
                Return loop
            End If
            If key = "FOR" Then
                Me.Advance()
                Dim kind = "ForStmt"
                If Me.Match("EACH") Then
                    kind = "ForEachStmt"
                End If
                Dim loop = New CompilerSyntax.Statement(kind, head.Span)
                loop.Name = Me.Identifier().Text
                If Me.Match("AS") Then
                    loop.DeclaredType = Me.ParseTypeName()
                End If
                If kind = "ForEachStmt" Then
                    Me.ExpectKeyword("IN", "In")
                    loop.Value = Me.ParseExpression(1)
                Else
                    Me.Expect("=")
                    loop.Value = Me.ParseExpression(1)
                    Me.ExpectKeyword("TO", "To")
                    loop.Limit = Me.ParseExpression(1)
                    If Me.Match("STEP") Then
                        loop.StepValue = Me.ParseExpression(1)
                    End If
                End If
                Me.EndLine()
                loop.Body = Me.ParseBlock("NEXT", "Next", False)
                Me.ExpectKeyword("NEXT", "Next")
                If Not Me.AtLineEnd() Then
                    Dim closingName = Me.Identifier()
                    If CompilerSyntax.NameKey(closingName.Text) <> CompilerSyntax.NameKey(loop.Name) Then
                        CompilerSyntax.Fail(closingName.Span, "Expected Next " & loop.Name & ".")
                    End If
                End If
                Me.EndLine()
                Return loop
            End If

            If Me.AtConstant() Then
                Return Me.ParseConstant()
            End If
            If Me.AtLoopControl("EXIT") Then
                Return Me.ParseLoopControl("Exit")
            End If
            If Me.AtLoopControl("CONTINUE") Then
                Return Me.ParseLoopControl("Continue")
            End If
            If Me.AtElseIf() Then
                Me.Diagnose("ElseIf must follow the Then part of an If block.")
            End If

            Dim explicitLet = key = "LET"
            If explicitLet Then
                Me.Advance()
            End If
            Dim target = Me.ParsePostfix()
            If Me.Match("=") Then
                Me.RequireTarget(target)
                Dim assignment = New CompilerSyntax.Statement("AssignStmt", head.Span)
                assignment.Target = target
                assignment.Value = Me.ParseExpression(1)
                Me.EndLine()
                Return assignment
            End If
            If IsShorthandOperator(Me.CurrentToken.Key) Then
                Return Me.ParseShorthandAssignment(head, target)
            End If
            If explicitLet Or target.Kind <> "CallExpr" Then
                CompilerSyntax.Fail(head.Span, "Expected an assignment or a routine call.")
            End If
            Dim callStatement = New CompilerSyntax.Statement("ExprStmt", head.Span)
            callStatement.Value = target
            Me.EndLine()
            Return callStatement
        End Function

        Private Sub RequireTarget(target As CompilerSyntax.Expression)
            If target.Kind <> "NameExpr" And target.Kind <> "MemberExpr" And target.Kind <> "IndexExpr" Then
                CompilerSyntax.Fail(target.Span, "Expected a variable, member or array element as the assignment target.")
            End If
        End Sub

        ' Lower to an ordinary assignment. A call or calculation within the target
        ' is stored first, so that it happens once although the target is read and written.
        Private Function ParseShorthandAssignment(head As Token, target As CompilerSyntax.Expression) As CompilerSyntax.Statement
            Me.RequireTarget(target)
            Dim operation = Me.Take()
            Dim updated = New CompilerSyntax.Expression("BinaryExpr", operation.Span)
            updated.Text = Left(operation.Key, 1)
            updated.Right = Me.ParseExpression(1)
            Me.EndLine()

            Dim body = New List(Of CompilerSyntax.Statement)()
            Dim assignment = New CompilerSyntax.Statement("AssignStmt", head.Span)
            assignment.Target = Me.HoldTarget(target, body, head.Span)
            ' Linking rewrites a tree in place, so the two uses must not share nodes.
            updated.Left = Me.CopyTarget(assignment.Target)
            assignment.Value = updated
            If body.Count = 0 Then
                Return assignment
            End If
            body.Add(assignment)
            Return Me.AlwaysRun(body, head.Span)
        End Function

        Private Function HoldTarget(part As CompilerSyntax.Expression, body As List(Of CompilerSyntax.Statement), span As CompilerSyntax.SourceLocation) As CompilerSyntax.Expression
            If part.Kind = "NameExpr" Or part.Kind = "BaseExpr" Then
                Return part
            End If
            If part.Kind = "MemberExpr" Or part.Kind = "IndexExpr" Then
                part.Left = Me.HoldTarget(part.Left, body, span)
                If part.Kind = "IndexExpr" And part.Right.Kind <> "NameExpr" And part.Right.Kind <> "LiteralExpr" Then
                    part.Right = Me.HoldValue(part.Right, body, span)
                End If
                Return part
            End If
            Return Me.HoldValue(part, body, span)
        End Function

        Private Function HoldValue(value As CompilerSyntax.Expression, body As List(Of CompilerSyntax.Statement), span As CompilerSyntax.SourceLocation) As CompilerSyntax.Expression
            Dim temporary = New CompilerSyntax.Statement("DimStmt", value.Span)
            temporary.Name = "$update_" & ToStr(span.Line) & "_" & ToStr(span.Column) & "_" & ToStr(body.Count)
            temporary.Value = value
            body.Add(temporary)
            Return Me.LocalReference(temporary.Name, value.Span)
        End Function

        Private Function CopyTarget(node As CompilerSyntax.Expression) As CompilerSyntax.Expression
            If node = Nothing Then
                Return Nothing
            End If
            Dim result = New CompilerSyntax.Expression(node.Kind, node.Span)
            CompilerSyntax.CopyLiteral(node, result)
            result.Left = Me.CopyTarget(node.Left)
            result.Right = Me.CopyTarget(node.Right)
            Return result
        End Function

        ' The words Const, Exit, Continue and ElseIf are not reserved. They were ordinary names
        ' before 0.48, so each is recognised only where a name could not begin a statement.
        Private Function AtConstant() As Boolean
            Return Me.CurrentToken.Key = "CONST" And Me.Tokens[Me.Position + 1].Kind = "Word"
        End Function

        Private Function ParseConstant() As CompilerSyntax.Statement
            Dim result = New CompilerSyntax.Statement("ConstStmt", Me.Take().Span)
            result.Name = Me.Identifier().Text
            If Me.Match("AS") Then
                result.DeclaredType = Me.ParseTypeName()
            End If
            If Not Me.Match("=") Then
                CompilerSyntax.Fail(result.Span, "A Const declaration requires a value.")
            End If
            result.Value = Me.ParseExpression(1)
            Me.EndLine()
            Return result
        End Function

        Private Function AtLoopControl(key As String) As Boolean
            If Me.CurrentToken.Key <> key Then
                Return False
            End If
            Dim following = Me.Tokens[Me.Position + 1].Kind
            Return following = "Word" Or following = "NewLine" Or following = "End"
        End Function

        Private Function ParseLoopControl(word As String) As CompilerSyntax.Statement
            Dim result = New CompilerSyntax.Statement(word & "Stmt", Me.Take().Span)
            If Me.Match("FOR") Then
                result.Name = "For"
            ElseIf Me.Match("WHILE") Then
                result.Name = "While"
            Else
                CompilerSyntax.Fail(result.Span, "Expected " & word & " For or " & word & " While. Use Return to leave a routine.")
            End If
            Me.EndLine()
            Return result
        End Function

        Private Function AtElseIf() As Boolean
            If Me.CurrentToken.Key <> "ELSEIF" Then
                Return False
            End If
            Dim index = Me.Position + 1
            Dim following = Me.Tokens[index]
            If InStr("|(|=|.|[|", "|" & following.Key & "|") = 0 And Not IsShorthandOperator(following.Key) Then
                Return following.Kind <> "NewLine" And following.Kind <> "End"
            End If
            ' Only a condition can be followed by Then, which is a reserved word.
            While following.Kind <> "NewLine" And following.Kind <> "End"
                If following.Key = "THEN" Then
                    Return True
                End If
                index += 1
                following = Me.Tokens[index]
            End While
            Return False
        End Function

        Private Function ParseIf(head As Token) As CompilerSyntax.Statement
            Dim clauses = New List(Of CompilerSyntax.Statement)()
            Dim fallback = New List(Of CompilerSyntax.Statement)()
            Dim clauseSpan = head.Span
            Dim more = True
            While more
                Dim clause = New CompilerSyntax.Statement("IfStmt", clauseSpan)
                clause.Value = Me.ParseExpression(1)
                Me.ExpectKeyword("THEN", "Then")
                Me.EndLine()
                clause.Body = Me.ParseBlock("IF", "If", True)
                clauses.Add(clause)

                clauseSpan = Me.CurrentToken.Span
                If Me.AtElseIf() Then
                    Me.Advance()
                ElseIf Me.AtPair("ELSE", "IF") Then
                    Me.Advance()
                    Me.Advance()
                Else
                    more = False
                End If
            End While
            If Me.Match("ELSE") Then
                Me.EndLine()
                fallback = Me.ParseBlock("IF", "If", False)
                If Me.AtElseIf() Then
                    Me.Diagnose("Else must be the final clause in an If block, so ElseIf cannot follow it.")
                End If
            End If
            Me.CloseBlock("IF", "If")

            If clauses.Count <= InlineClauseLimit() Then
                Return Me.NestClauses(clauses, fallback)[0]
            End If
            Dim body = New List(Of CompilerSyntax.Statement)()
            Dim indexName = "$if_" & ToStr(head.Span.Line) & "_" & ToStr(head.Span.Column) & "_case"
            Me.AddFlatClauses(body, clauses, fallback, indexName, head.Span)
            Return Me.ClauseScope(body, "Invalid If dispatch.", head.Span)
        End Function

        Private Function NestClauses(clauses As List(Of CompilerSyntax.Statement), fallback As List(Of CompilerSyntax.Statement)) As List(Of CompilerSyntax.Statement)
            For index As Integer = clauses.Count - 1 To 0 Step -1
                Dim clause = clauses[index]
                clause.ElseBody = fallback
                fallback = New List(Of CompilerSyntax.Statement)()
                fallback.Add(clause)
            Next index
            Return fallback
        End Function

        ' A scope of its own for the statements that replace one statement of the program.
        Private Function AlwaysRun(body As List(Of CompilerSyntax.Statement), span As CompilerSyntax.SourceLocation) As CompilerSyntax.Statement
            Dim always = New CompilerSyntax.Expression("LiteralExpr", span)
            always.ValueType = "Boolean"
            always.BooleanValue = True
            Dim result = New CompilerSyntax.Statement("IfStmt", span)
            result.Value = always
            result.Body = body
            result.ElseBody = New List(Of CompilerSyntax.Statement)()
            Return result
        End Function

        ' The scope always executes. The unreachable throw lets the existing return analysis
        ' determine whether every real path through the clauses returns.
        Private Function ClauseScope(body As List(Of CompilerSyntax.Statement), message As String, span As CompilerSyntax.SourceLocation) As CompilerSyntax.Statement
            Dim result = Me.AlwaysRun(body, span)
            Dim unreachable = New CompilerSyntax.Statement("ThrowStmt", span)
            Dim reason = New CompilerSyntax.Expression("LiteralExpr", span)
            reason.ValueType = "String"
            reason.Text = message
            unreachable.Value = reason
            result.ElseBody.Add(unreachable)
            Return result
        End Function

        Private Function ParseSelectCase(head As Token) As CompilerSyntax.Statement
            Me.ExpectKeyword("CASE", "Case")
            Dim selector = Me.ParseExpression(1)
            Me.EndLine()
            If Me.AtEnd() Then
                Me.Diagnose("Expected Case or End Select.")
            End If
            If Not Me.At("CASE") Then
                Me.Diagnose("Select Case requires at least one Case clause.")
            End If

            ' Give each selection a private scope while retaining the existing bytecode forms.
            Dim body = New List(Of CompilerSyntax.Statement)()
            Dim local = New CompilerSyntax.Statement("DimStmt", head.Span)
            local.Name = "$select_" & ToStr(head.Span.Line) & "_" & ToStr(head.Span.Column)
            local.Value = selector
            body.Add(local)

            Dim cases = New List(Of CompilerSyntax.Statement)()
            Dim fallback = New List(Of CompilerSyntax.Statement)()
            While Me.At("CASE")
                Dim clause = Me.Take()
                If Me.Match("ELSE") Then
                    Me.EndLine()
                    fallback = Me.ParseSelectCaseBody()
                    If Me.At("CASE") Then
                        Me.Diagnose("Case Else must be the final clause in Select Case.")
                    End If
                Else
                    Dim matches = New List(Of CompilerSyntax.Expression)()
                    matches.Add(Me.ParseSelectMatch(local.Name))
                    While Me.Match(",")
                        matches.Add(Me.ParseSelectMatch(local.Name))
                    End While
                    Me.EndLine()

                    Dim conditional = New CompilerSyntax.Statement("IfStmt", clause.Span)
                    conditional.Value = Me.CombineSelectMatches(matches, 0, matches.Count, clause.Span)
                    conditional.Body = Me.ParseSelectCaseBody()
                    cases.Add(conditional)
                End If
            End While
            Me.CloseBlock("SELECT", "Select")

            If cases.Count > InlineClauseLimit() Then
                Me.AddFlatClauses(body, cases, fallback, local.Name & "_case", head.Span)
            Else
                For Each statement In Me.NestClauses(cases, fallback)
                    body.Add(statement)
                Next statement
            End If
            Return Me.ClauseScope(body, "Invalid Select Case dispatch.", head.Span)
        End Function

        Private Function CombineSelectMatches(matches As List(Of CompilerSyntax.Expression), first As Integer, limit As Integer, span As CompilerSyntax.SourceLocation) As CompilerSyntax.Expression
            If limit - first = 1 Then
                Return matches[first]
            End If
            Dim middle = (first + limit) \ 2
            Dim either = New CompilerSyntax.Expression("BinaryExpr", span)
            either.Text = "OR"
            either.Left = Me.CombineSelectMatches(matches, first, middle, span)
            either.Right = Me.CombineSelectMatches(matches, middle, limit, span)
            Return either
        End Function

        ' A long list of clauses must not create an arbitrarily deep metadata tree.
        ' Find the first matching clause lazily, then dispatch using a balanced tree.
        Private Sub AddFlatClauses(body As List(Of CompilerSyntax.Statement), clauses As List(Of CompilerSyntax.Statement), fallback As List(Of CompilerSyntax.Statement), indexName As String, span As CompilerSyntax.SourceLocation)
            Dim selected = New CompilerSyntax.Statement("DimStmt", span)
            selected.Name = indexName
            selected.Value = Me.ClauseIndexValue(-1, span)
            body.Add(selected)

            For index As Integer = 0 To clauses.Count - 1
                Dim clause = clauses[index]
                Dim guard = New CompilerSyntax.Expression("BinaryExpr", clause.Span)
                guard.Text = "AND"
                guard.Left = Me.CompareClauseIndex(indexName, "=", -1, clause.Span)
                guard.Right = clause.Value
                Dim assignment = New CompilerSyntax.Statement("AssignStmt", clause.Span)
                assignment.Target = Me.LocalReference(indexName, clause.Span)
                assignment.Value = Me.ClauseIndexValue(index, clause.Span)
                Dim test = New CompilerSyntax.Statement("IfStmt", clause.Span)
                test.Value = guard
                test.Body = New List(Of CompilerSyntax.Statement)()
                test.Body.Add(assignment)
                test.ElseBody = New List(Of CompilerSyntax.Statement)()
                body.Add(test)
            Next index

            Dim dispatch = New CompilerSyntax.Statement("IfStmt", span)
            dispatch.Value = Me.CompareClauseIndex(indexName, ">=", 0, span)
            dispatch.Body = Me.DispatchClauses(clauses, 0, clauses.Count, indexName, span)
            dispatch.ElseBody = fallback
            body.Add(dispatch)
        End Sub

        Private Function DispatchClauses(clauses As List(Of CompilerSyntax.Statement), first As Integer, limit As Integer, indexName As String, span As CompilerSyntax.SourceLocation) As List(Of CompilerSyntax.Statement)
            If limit - first = 1 Then
                Return clauses[first].Body
            End If
            Dim middle = (first + limit) \ 2
            Dim conditional = New CompilerSyntax.Statement("IfStmt", span)
            conditional.Value = Me.CompareClauseIndex(indexName, "<", middle, span)
            conditional.Body = Me.DispatchClauses(clauses, first, middle, indexName, span)
            conditional.ElseBody = Me.DispatchClauses(clauses, middle, limit, indexName, span)
            Dim body = New List(Of CompilerSyntax.Statement)()
            body.Add(conditional)
            Return body
        End Function

        Private Function CompareClauseIndex(name As String, operator As String, value As Integer, span As CompilerSyntax.SourceLocation) As CompilerSyntax.Expression
            Dim comparison = New CompilerSyntax.Expression("BinaryExpr", span)
            comparison.Text = operator
            comparison.Left = Me.LocalReference(name, span)
            comparison.Right = Me.ClauseIndexValue(value, span)
            Return comparison
        End Function

        Private Function LocalReference(name As String, span As CompilerSyntax.SourceLocation) As CompilerSyntax.Expression
            Dim reference = New CompilerSyntax.Expression("NameExpr", span)
            reference.Text = name
            Return reference
        End Function

        Private Function ClauseIndexValue(value As Integer, span As CompilerSyntax.SourceLocation) As CompilerSyntax.Expression
            Dim literal = New CompilerSyntax.Expression("LiteralExpr", span)
            literal.ValueType = "Integer"
            literal.IntegerValue = value
            Return literal
        End Function

        Private Function ParseSelectMatch(selectorName As String) As CompilerSyntax.Expression
            Dim value = Me.ParseExpression(1)
            Dim comparison = New CompilerSyntax.Expression("BinaryExpr", value.Span)
            comparison.Text = "="
            comparison.Left = Me.LocalReference(selectorName, value.Span)
            comparison.Right = value
            Return comparison
        End Function

        Private Function ParseSelectCaseBody() As List(Of CompilerSyntax.Statement)
            Dim body = New List(Of CompilerSyntax.Statement)()
            While Not Me.At("CASE") And Not Me.At("END")
                If Me.AtEnd() Then
                    Me.Diagnose("Expected Case or End Select.")
                End If
                body.Add(Me.ParseStatement())
            End While
            Return body
        End Function

        Private Function ParseAsync(head As Token, isWait As Boolean) As CompilerSyntax.Statement
            Dim operation = "Async"
            If isWait Then
                operation = "Wait"
            End If
            Dim result = New CompilerSyntax.Statement("AsyncStmt", head.Span)
            result.IsWait = isWait
            Me.Expect("(")
            result.Value = Me.ParsePostfix()
            If result.Value.Kind <> "NameExpr" And result.Value.Kind <> "MemberExpr" And result.Value.Kind <> "CallExpr" Then
                CompilerSyntax.Fail(result.Value.Span, operation & " sender must be a routine or method call or name.")
            End If
            Me.ExpectKeyword("AS", "As")
            result.DeclaredType = Me.ParseTypeName()
            Me.Expect(",")
            result.Target = Me.ParsePostfix()
            If result.Target.Kind <> "NameExpr" And result.Target.Kind <> "MemberExpr" Then
                CompilerSyntax.Fail(result.Target.Span, operation & " handler must be a routine or method name without arguments.")
            End If
            If isWait And Me.Match(",") Then
                result.Limit = Me.ParseExpression(1)
            End If
            Me.Expect(")")
            Me.EndLine()
            Return result
        End Function

        Private Function ParseExpression(minimum As Integer) As CompilerSyntax.Expression
            Dim result = Me.ParseUnary()
            Dim bindingPower = Precedence(Me.CurrentToken)
            While bindingPower >= minimum
                Dim operation = Me.Take()
                Dim binary = New CompilerSyntax.Expression("BinaryExpr", operation.Span)
                binary.Text = operation.Key
                binary.Left = result
                binary.Right = Me.ParseExpression(bindingPower + 1)
                result = binary
                bindingPower = Precedence(Me.CurrentToken)
            End While
            Return result
        End Function

        Private Function ParseUnary() As CompilerSyntax.Expression
            Dim key = Me.CurrentToken.Key
            If key = "+" Or key = "-" Or key = "NOT" Then
                Dim operation = Me.Take()
                ' Preserve the original parser's minimum Integer literal.
                If operation.Text = "-" And Me.CurrentToken.Kind = "Number" Then
                    Dim magnitude = Me.CurrentToken.Text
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
                unary.Text = operation.Key
                unary.Left = Me.ParseUnary()
                Return unary
            End If
            Return Me.ParsePostfix()
        End Function

        Private Function ParseArguments() As List(Of CompilerSyntax.Expression)
            Me.Expect("(")
            Dim arguments = New List(Of CompilerSyntax.Expression)()
            If Not Me.At(")") Then
                arguments.Add(Me.ParseExpression(1))
                While Me.Match(",")
                    arguments.Add(Me.ParseExpression(1))
                End While
            End If
            Me.Expect(")")
            Return arguments
        End Function

        Private Function ParsePostfix() As CompilerSyntax.Expression
            Dim result = Me.ParsePrimary()
            While True
                Dim key = Me.CurrentToken.Key
                If key = "." Then
                    Me.Advance()
                    Dim name As Token
                    If (result.Kind = "BaseExpr" And Me.At("NEW")) Or Me.At("TYPE") Or Me.At("AND") Or Me.At("OR") Or Me.At("NOT") Or Me.At("IN") Or Me.At("GET") Then
                        name = Me.Take()
                    Else
                        name = Me.Identifier()
                    End If
                    Dim member = New CompilerSyntax.Expression("MemberExpr", name.Span)
                    member.Text = name.Text
                    member.Left = result
                    result = member
                ElseIf key = "(" Then
                    Dim invocation = New CompilerSyntax.Expression("CallExpr", result.Span)
                    invocation.Text = result.Text
                    invocation.Left = result
                    If Me.AtPair("(", "OF") Then
                        invocation.TypeArguments = Me.ParseTypeArguments()
                    End If
                    invocation.Arguments = Me.ParseArguments()
                    result = invocation
                ElseIf key = "[" Then
                    Dim bracket = Me.Take()
                    Dim indexed = New CompilerSyntax.Expression("IndexExpr", bracket.Span)
                    indexed.Left = result
                    indexed.Right = Me.ParseExpression(1)
                    Me.Expect("]")
                    result = indexed
                Else
                    Return result
                End If
            End While
            Return result
        End Function

        ' $"Platform {number}" means "Platform " & ToStr(number), with the ToStr of the library.
        Private Function ParseText() As CompilerSyntax.Expression
            Dim piece = Me.Take()
            Dim opening = piece.Span
            Dim text As CompilerSyntax.Expression
            If piece.Text <> "" Then
                text = TextLiteral(piece)
            End If
            While piece.Kind <> "TextEnd"
                Dim invocation = New CompilerSyntax.Expression("CallExpr", Me.CurrentToken.Span)
                If Me.AtTextPiece() Then
                    Me.Diagnose("Expected an expression between { and }.")
                End If
                invocation.Left = New CompilerSyntax.Expression("BuiltinNameExpr", invocation.Span)
                invocation.Left.Text = "ToStr"
                invocation.Text = "ToStr"
                invocation.Arguments = New List(Of CompilerSyntax.Expression)()
                invocation.Arguments.Add(Me.ParseExpression(1))
                text = JoinText(text, invocation, opening)
                If Not Me.AtTextPiece() Then
                    Me.Diagnose("Expected } after the expression, but received '" & Me.CurrentToken.Text & "'.")
                End If
                piece = Me.Take()
                If piece.Text <> "" Then
                    text = JoinText(text, TextLiteral(piece), opening)
                End If
            End While
            Return text
        End Function

        Private Function AtTextPiece() As Boolean
            Return Me.CurrentToken.Kind = "TextMiddle" Or Me.CurrentToken.Kind = "TextEnd"
        End Function

        Private Function ParseClosure() As CompilerSyntax.Expression
            Dim head = Me.Take()
            Dim result = New CompilerSyntax.Expression("ClosureExpr", head.Span)
            Dim closure = New CompilerSyntax.ClosureBody()
            closure.Parameters = New List(Of String)()
            Me.Expect("(")
            If Not Me.At(")") Then
                Dim more = True
                While more
                    closure.Parameters.Add(Me.Identifier().Text)
                    more = Me.Match(",")
                End While
            End If
            Me.Expect(")")
            Me.ExpectKeyword("CAPTURES", "Captures")
            closure.Captures = New List(Of CompilerSyntax.Parameter)()
            Me.ParseTypedParameters(closure.Captures)
            Me.ExpectKeyword("AS", "As")
            result.Text = Me.ParseQualifiedName(False)
            Me.EndLine()
            closure.Body = Me.ParseBlock("FUNCTION", "Function", False)
            ' The surrounding expression can continue on the same line as End Function.
            Me.ExpectKeyword("END", "End")
            Me.ExpectKeyword("FUNCTION", "Function")
            result.Closure = closure
            Return result
        End Function

        Private Function ParsePrimary() As CompilerSyntax.Expression
            Dim currentToken = Me.CurrentToken
            Dim key = currentToken.Key
            If currentToken.Kind = "Number" Then
                Dim ignored = Me.Take()
                Return Me.ParseNumber(currentToken)
            End If
            If currentToken.Kind = "String" Then
                Return TextLiteral(Me.Take())
            End If
            If currentToken.Kind = "TextStart" Then
                Return Me.ParseText()
            End If
            If key = "TRUE" Or key = "FALSE" Then
                Dim ignored = Me.Take()
                Dim literal = New CompilerSyntax.Expression("LiteralExpr", currentToken.Span)
                literal.ValueType = "Boolean"
                literal.BooleanValue = currentToken.Key = "TRUE"
                Return literal
            End If
            If key = "NOTHING" Then
                Me.Advance()
                Dim literal = New CompilerSyntax.Expression("LiteralExpr", currentToken.Span)
                literal.ValueType = "Nothing"
                Return literal
            End If
            If key = "FUNCTION" Then
                Return Me.ParseClosure()
            End If
            If key = "ME" Then
                Me.Advance()
                Dim reference = New CompilerSyntax.Expression("NameExpr", currentToken.Span)
                reference.Text = currentToken.Text
                Return reference
            End If
            If key = "MYBASE" Then
                Me.Advance()
                Return New CompilerSyntax.Expression("BaseExpr", currentToken.Span)
            End If
            If key = "ADDRESSOF" Then
                Dim following = Me.Tokens[Me.Position + 1]
                If following.Kind = "Word" And Not IsReservedKey(following.Key) Then
                    Me.Advance()
                    Dim reference = New CompilerSyntax.Expression("FunctionRefExpr", currentToken.Span)
                    reference.ReferenceTarget = Me.ParseQualifiedName(False)
                    Me.ExpectKeyword("AS", "As")
                    reference.Text = Me.ParseQualifiedName(True)
                    Return reference
                End If
            End If
            If key = "CAST" Or key = "TRYCAST" Then
                Me.Advance()
                Me.Expect("(")
                Dim conversion = New CompilerSyntax.Expression("CastExpr", currentToken.Span)
                conversion.Left = Me.ParseExpression(1)
                Me.Expect(",")
                conversion.Text = Me.ParseTypeName()
                conversion.IsTryCast = key = "TRYCAST"
                Me.Expect(")")
                Return conversion
            End If
            If key = "NEW" Then
                Me.Advance()
                Dim typeName = Me.ParseConstructedTypeName()
                If Me.Match("[") Then
                    Dim array = New CompilerSyntax.Expression("NewArrayExpr", currentToken.Span)
                    array.Text = typeName
                    array.Left = Me.ParseExpression(1)
                    Me.Expect("]")
                    Return array
                End If
                Dim creation = New CompilerSyntax.Expression("NewExpr", currentToken.Span)
                creation.Text = typeName
                creation.Arguments = Me.ParseArguments()
                Return creation
            End If
            If key = "(" Then
                Me.Advance()
                Dim enclosed = Me.ParseExpression(1)
                Me.Expect(")")
                Return enclosed
            End If
            If currentToken.Kind = "Word" And Not IsReservedKey(currentToken.Key) Then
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
            Dim suffix = Right(token.Text, 1)
            If suffix = "D" Or suffix = "d" Then
                literal.ValueType = "Decimal"
                ' Keep the exact coefficient and scale, even above the Integer range.
                Try
                    literal.Text = ToStr(ToDecimal(Left(token.Text, Len(token.Text) - 1)))
                Catch err
                    CompilerSyntax.Fail(token.Span, "Decimal literal is invalid or outside the supported range.")
                End Try
            ElseIf InStrAny(token.Text, ".eE", 1) > 0 Then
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

    Function ParseUnit(source As String, sourceName As String) As CompilerSyntax.ProgramTree
        Dim lexer = New Lexer(source, sourceName)
        Dim parser = New Parser(lexer.Scan())
        Return parser.ParseProgram(sourceName)
    End Function

    Function ParseAndCheck(source As String, sourceName As String) As CompilerSyntax.ProgramTree
        Dim tree = ParseUnit(source, sourceName)
        CompilerSemantic.CheckProgram(tree)
        Return tree
    End Function
End Module
