' Syntax and checked type information shared by the GeoBasic compiler stages.
Module CompilerSyntax
    Class SourceLocation
        Public SourceName As String
        Public Line As Integer
        Public Column As Integer

        Public Sub New(sourceName As String, line As Integer, column As Integer)
            Me.SourceName = sourceName
            Me.Line = line
            Me.Column = column
        End Sub
    End Class

    Class Expression
        ' Kind uses the syntax discriminator names in the bytecode metadata.
        Public Kind As String
        Public Span As SourceLocation
        Public ValueType As String
        Public Text As String
        Public IntegerValue As Integer
        Public DoubleValue As Double
        Public BooleanValue As Boolean
        Public Left As Expression
        Public Right As Expression
        Public Arguments As List(Of Expression)

        Public Sub New(kind As String, span As SourceLocation)
            Me.Kind = kind
            Me.Span = span
        End Sub
    End Class

    Class Statement
        Public Kind As String
        Public Span As SourceLocation
        Public Name As String
        Public DeclaredType As String
        Public ValueType As String
        Public Value As Expression
        Public Target As Expression
        Public Limit As Expression
        Public StepValue As Expression
        Public Body As List(Of Statement)
        Public ElseBody As List(Of Statement)

        Public Sub New(kind As String, span As SourceLocation)
            Me.Kind = kind
            Me.Span = span
        End Sub
    End Class

    Class Parameter
        Public Name As String
        Public TypeName As String
        Public Span As SourceLocation

        Public Sub New(name As String, typeName As String, span As SourceLocation)
            Me.Name = name
            Me.TypeName = typeName
            Me.Span = span
        End Sub
    End Class

    Class Routine
        Public Name As String
        Public ReturnType As String
        Public Parameters As List(Of Parameter)
        Public Body As List(Of Statement)
        Public Span As SourceLocation

        Public Sub New(name As String, span As SourceLocation)
            Me.Name = name
            Me.Span = span
            Me.Parameters = New List(Of Parameter)()
            Me.Body = New List(Of Statement)()
        End Sub
    End Class

    Class ProgramTree
        Public Span As SourceLocation
        Public Statements As List(Of Statement)
        Public Routines As List(Of Routine)

        Public Sub New(sourceName As String)
            Me.Span = New SourceLocation(sourceName, 1, 1)
            Me.Statements = New List(Of Statement)()
            Me.Routines = New List(Of Routine)()
        End Sub
    End Class

    Function NameKey(name As String) As String
        ' The reference compiler uses OrdinalIgnoreCase for identifiers.
        ' U+017F is the BMP letter whose invariant uppercase is a distinct
        ' ordinal-ignore-case character. Preserve it when normalising names.
        Dim longS = CharFromCode(383)
        If InStr(name, longS) = 0 Then
            Return UCase(name)
        End If
        Dim parts = Split(name, longS)
        For index As Integer = 0 To parts.Length - 1
            parts[index] = UCase(parts[index])
        Next index
        Return Join(parts, longS)
    End Function

    Sub Fail(span As SourceLocation, message As String)
        Throw span.SourceName & ":" & ToStr(span.Line) & ":" & ToStr(span.Column) & ": " & message
    End Sub
End Module
