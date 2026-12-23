' Static checks for the linked procedural and object-oriented compiler subset.
Module CompilerSemantic
    Import CompilerSyntax

    Function IsNumeric(valueType As String) As Boolean
        Return valueType = "Integer" Or valueType = "Double"
    End Function

    Function IsScalar(valueType As String) As Boolean
        Return IsNumeric(valueType) Or valueType = "Boolean" Or valueType = "String" Or valueType = "String?" Or valueType = "Integer?"
    End Function

    Function IsArrayType(name As String) As Boolean
        Return Right(name, 2) = "[]"
    End Function

    Function TypeDefinition(name As String) As String
        Dim opening = InStr(UCase(name), "(OF ")
        If opening = 0 Then
            Return name
        End If
        Return Left(name, opening - 1)
    End Function

    Function TypeArguments(name As String) As String[]
        Dim arguments = New List(Of String)()
        Dim opening = InStr(UCase(name), "(OF ")
        If opening = 0 Or Right(name, 1) <> ")" Then
            Return arguments.ToArray()
        End If
        Dim start = opening + 4
        Dim depth = 0
        For index As Integer = start To Len(name) - 1
            Dim character = Mid(name, index, 1)
            If character = "(" Then
                depth = depth + 1
            Else
                If character = ")" Then
                    depth = depth - 1
                Else
                    If character = "," And depth = 0 Then
                        arguments.Add(Trim(Mid(name, start, index - start)))
                        start = index + 1
                    End If
                End If
            End If
        Next index
        arguments.Add(Trim(Mid(name, start, Len(name) - start)))
        Return arguments.ToArray()
    End Function

    Function FormatType(definition As String, arguments As String[]) As String
        Return definition & "(Of " & Join(arguments, ",") & ")"
    End Function

    Function ModulePrefix(name As String) As String
        Dim separator = InStr(name, ".")
        If separator = 0 Then
            Return ""
        End If
        Return Left(name, separator)
    End Function

    Class Scope
        Private ParentScope As Scope
        Private Variables As Dictionary(Of String, String)
        Private ReadOnlyNames As Dictionary(Of String, Boolean)
        Public InCatch As Boolean
        Public InFinally As Boolean

        Public Sub New(parent As Scope)
            Me.ParentScope = parent
            Me.Variables = New Dictionary(Of String, String)()
            Me.ReadOnlyNames = New Dictionary(Of String, Boolean)()
            If parent <> Nothing Then
                Me.InCatch = parent.InCatch
                Me.InFinally = parent.InFinally
            End If
        End Sub

        Public Sub Declare(name As String, valueType As String, span As CompilerSyntax.SourceLocation)
            Dim key = CompilerSyntax.NameKey(name)
            If Me.Variables.ContainsKey(key) Then
                CompilerSyntax.Fail(span, "Variable '" & name & "' is already declared in this scope.")
            End If
            Me.Variables.Add(key, valueType)
        End Sub

        Public Sub DeclareReadOnly(name As String, valueType As String, span As CompilerSyntax.SourceLocation)
            Me.Declare(name, valueType, span)
            Me.ReadOnlyNames.Add(CompilerSyntax.NameKey(name), True)
        End Sub

        Public Function Exists(name As String) As Boolean
            Dim key = CompilerSyntax.NameKey(name)
            If Me.Variables.ContainsKey(key) Then
                Return True
            End If
            If Me.ParentScope <> Nothing Then
                Return Me.ParentScope.Exists(name)
            End If
            Return False
        End Function

        Public Function IsReadOnly(name As String) As Boolean
            Dim key = CompilerSyntax.NameKey(name)
            If Me.Variables.ContainsKey(key) Then
                Return Me.ReadOnlyNames.ContainsKey(key)
            End If
            If Me.ParentScope <> Nothing Then
                Return Me.ParentScope.IsReadOnly(name)
            End If
            Return False
        End Function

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
        Private Classes As Dictionary(Of String, CompilerSyntax.ClassDeclaration)
        Private Enums As Dictionary(Of String, CompilerSyntax.EnumDeclaration)
        Private CurrentClass As String
        Private CurrentModulePrefix As String
        ' Each signature contains a result type followed by its argument types.
        ' Number and Scalar describe the polymorphic standard-library signatures.
        Private Builtins As Dictionary(Of String, String)

        Public Sub New()
            Me.Routines = New Dictionary(Of String, CompilerSyntax.Routine)()
            Me.Classes = New Dictionary(Of String, CompilerSyntax.ClassDeclaration)()
            Me.Enums = New Dictionary(Of String, CompilerSyntax.EnumDeclaration)()
            Me.Builtins = New Dictionary(Of String, String)()
            Me.Builtins.Add("LEN", "Integer|StringOrArray")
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
            Me.Builtins.Add("TOINT", "Integer|ScalarOrEnum")
            Me.Builtins.Add("TODBL", "Double|Scalar")
            Me.Builtins.Add("TOBOOL", "Boolean|Scalar")
            Me.Builtins.Add("TOSTR", "String|ScalarOrEnum")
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
            Me.Builtins.Add("LISTFILES", "String[]|String")
            Me.Builtins.Add("READLINES", "String[]|String")
            Me.Builtins.Add("WRITELINES", "Void|String|String[]")
            Me.Builtins.Add("SPLIT", "String[]|String|String")
            Me.Builtins.Add("JOIN", "String|String[]|String")
            Me.Builtins.Add("ARRAYLEN", "Integer?|ArrayOrNothing")
            Me.Builtins.Add("BINARYBYTE", "BinaryData|Integer")
            Me.Builtins.Add("BINARYINT32", "BinaryData|Integer")
            Me.Builtins.Add("BINARYINT64", "BinaryData|Integer")
            Me.Builtins.Add("BINARYDOUBLE", "BinaryData|Number")
            Me.Builtins.Add("BINARYUTF8", "BinaryData|String")
            Me.Builtins.Add("BINARYCONCAT", "BinaryData|BinaryData[]")
            Me.Builtins.Add("BINARYSHA256", "BinaryData|BinaryData")
            Me.Builtins.Add("JSONTEXT", "String|JsonValue")
            Me.Builtins.Add("JSONKIND", "String|JsonValue")
            Me.Builtins.Add("JSONGET", "JsonValue|JsonValue|String")
            Me.Builtins.Add("JSONAT", "JsonValue|JsonValue|Integer")
            Me.Builtins.Add("JSONKEYS", "String[]|JsonValue")
            Me.Builtins.Add("JSONLENGTH", "Integer|JsonValue")
            Me.Builtins.Add("JSONSTRING", "String|JsonValue")
            Me.Builtins.Add("JSONINT", "Integer|JsonValue")
            Me.Builtins.Add("JSONDBL", "Double|JsonValue")
            Me.Builtins.Add("JSONBOOL", "Boolean|JsonValue")
            Me.Builtins.Add("JSONNULL", "JsonValue")
            Me.Builtins.Add("JSONFROMSTRING", "JsonValue|String")
            Me.Builtins.Add("JSONFROMINT", "JsonValue|Integer")
            Me.Builtins.Add("JSONFROMDBL", "JsonValue|Number")
            Me.Builtins.Add("JSONFROMBOOL", "JsonValue|Boolean")
            Me.Builtins.Add("JSONOBJECT", "JsonValue")
            Me.Builtins.Add("JSONARRAY", "JsonValue")
            Me.Builtins.Add("JSONSET", "JsonValue|JsonValue|String|JsonValue")
            Me.Builtins.Add("JSONAPPEND", "JsonValue|JsonValue|JsonValue")
        End Sub

        Public Function HasBuiltin(name As String) As Boolean
            Return Me.Builtins.ContainsKey(CompilerSyntax.NameKey(name))
        End Function

        Private Function CanonicalType(name As String, span As CompilerSyntax.SourceLocation) As String
            If IsArrayType(name) Then
                Dim element = Left(name, Len(name) - 2)
                If IsArrayType(element) Then
                    CompilerSyntax.Fail(span, "Only one-dimensional arrays are supported.")
                End If
                Return Me.CanonicalType(element, span) & "[]"
            End If
            Dim key = CompilerSyntax.NameKey(name)
            Dim primitives = Split("Integer|Integer?|Double|Boolean|String|String?|JsonValue|Exception|BinaryData", "|")
            For Each primitive In primitives
                If CompilerSyntax.NameKey(primitive) = key Then
                    Return primitive
                End If
            Next primitive
            If Me.Classes.ContainsKey(key) Then
                Return Me.Classes[key].Name
            End If
            If Me.Enums.ContainsKey(key) Then
                Return Me.Enums[key].Name
            End If
            Dim definition = CompilerSyntax.NameKey(TypeDefinition(name))
            If definition = "LIST" Or definition = "DICTIONARY" Or definition = "KEYVALUEPAIR" Then
                Dim arguments = TypeArguments(name)
                Dim count = 2
                Dim canonicalName = "Dictionary"
                If definition = "KEYVALUEPAIR" Then
                    canonicalName = "KeyValuePair"
                End If
                If definition = "LIST" Then
                    count = 1
                    canonicalName = "List"
                End If
                If Len(arguments) <> count Then
                    CompilerSyntax.Fail(span, "'" & canonicalName & "' requires " & ToStr(count) & " type argument(s).")
                End If
                For index As Integer = 0 To Len(arguments) - 1
                    arguments[index] = Me.CanonicalType(arguments[index], span)
                Next index
                If definition = "DICTIONARY" Then
                    Dim keyType = arguments[0]
                    If keyType <> "Integer" And keyType <> "Double" And keyType <> "Boolean" And keyType <> "String" And Not Me.Enums.ContainsKey(CompilerSyntax.NameKey(keyType)) Then
                        CompilerSyntax.Fail(span, "Invalid Dictionary key type '" & keyType & "'.")
                    End If
                End If
                Return FormatType(canonicalName, arguments)
            End If
            CompilerSyntax.Fail(span, "Unsupported or unknown type '" & name & "'.")
            Return ""
        End Function

        Private Function IsAssignable(expected As String, actual As String) As Boolean
            If expected = actual Or (expected = "Double" And actual = "Integer") Or (expected = "Integer?" And actual = "Integer") Or (expected = "String?" And actual = "String") Then
                Return True
            End If
            If actual = "Nothing" Then
                Dim definition = TypeDefinition(expected)
                Return Me.Classes.ContainsKey(CompilerSyntax.NameKey(expected)) Or IsArrayType(expected) Or expected = "JsonValue" Or expected = "BinaryData" Or expected = "Exception" Or expected = "Integer?" Or expected = "String?" Or definition = "List" Or definition = "Dictionary" Or definition = "KeyValuePair"
            End If
            Return False
        End Function

        Private Sub RequireAssignable(expected As String, actual As String, span As CompilerSyntax.SourceLocation, subject As String)
            If Not Me.IsAssignable(expected, actual) Then
                CompilerSyntax.Fail(span, subject & " expects " & expected & ", but received " & actual & ".")
            End If
        End Sub

        Private Function RoutineType(routine As CompilerSyntax.Routine) As String
            If routine.ReturnType = "" Then
                Return "Void"
            End If
            Return Me.CanonicalType(routine.ReturnType, routine.Span)
        End Function

        Private Function FindMember(owner As CompilerSyntax.ClassDeclaration, name As String) As CompilerSyntax.ClassMember
            Dim key = CompilerSyntax.NameKey(name)
            For Each member In owner.Members
                If member.Field <> Nothing Then
                    If CompilerSyntax.NameKey(member.Field.Name) = key Then
                        Return member
                    End If
                Else
                    If CompilerSyntax.NameKey(member.Method.Name) = key Then
                        Return member
                    End If
                End If
            Next member
            Return Nothing
        End Function

        Private Sub CheckAccess(owner As CompilerSyntax.ClassDeclaration, access As Integer, name As String, span As CompilerSyntax.SourceLocation)
            If access <> 0 And Me.CurrentClass <> owner.Name Then
                CompilerSyntax.Fail(span, "Member '" & name & "' is not accessible.")
            End If
        End Sub

        Private Sub CheckSignature(routine As CompilerSyntax.Routine)
            Me.RoutineType(routine)
            Dim parameters = New Scope(Nothing)
            For Each parameter In routine.Parameters
                parameters.Declare(parameter.Name, Me.CanonicalType(parameter.TypeName, parameter.Span), parameter.Span)
            Next parameter
        End Sub

        Private Sub CheckRoutineBody(routine As CompilerSyntax.Routine)
            Dim locals = New Scope(Nothing)
            If Me.CurrentClass <> "" Then
                locals.DeclareReadOnly("Me", Me.CurrentClass, routine.Span)
            End If
            For Each parameter In routine.Parameters
                locals.Declare(parameter.Name, Me.CanonicalType(parameter.TypeName, parameter.Span), parameter.Span)
            Next parameter
            Dim resultType = Me.RoutineType(routine)
            Dim alwaysReturns = Me.CheckStatements(routine.Body, locals, resultType)
            If resultType <> "Void" And Not alwaysReturns Then
                CompilerSyntax.Fail(routine.Span, "Function '" & routine.Name & "' must return a value on every path.")
            End If
        End Sub

        Private Sub CheckTypeName(name As String, span As CompilerSyntax.SourceLocation)
            Dim key = CompilerSyntax.NameKey(name)
            Dim reserved = Split("Integer|Integer?|Double|Boolean|String|String?|DateTime|Duration|CsvTable|JsonValue|Exception|HttpResponse|BinaryData|List|Dictionary|KeyValuePair|MCPServer|MCPTool|MCPPrompt|MCPResource|InferenceConversation|InferenceStream|MapView|MapLayer|UIWindow|UIElement|UIEvent|UICanvas|Database|DBQuery|DBValue|DBExpr|DBColumn|DBTable|DBMigration|DBWindow|Api", "|")
            For Each builtinType In reserved
                If CompilerSyntax.NameKey(builtinType) = key Then
                    CompilerSyntax.Fail(span, "Type name '" & name & "' conflicts with a built-in type.")
                End If
            Next builtinType
        End Sub

        Public Sub Check(tree As CompilerSyntax.ProgramTree)
            For Each declaration In tree.Classes
                Me.CheckTypeName(declaration.Name, declaration.Span)
                Dim key = CompilerSyntax.NameKey(declaration.Name)
                If Me.Classes.ContainsKey(key) Then
                    CompilerSyntax.Fail(declaration.Span, "Class '" & declaration.Name & "' is already declared.")
                End If
                Me.Classes.Add(key, declaration)
            Next declaration
            For Each declaration In tree.Enums
                Me.CheckTypeName(declaration.Name, declaration.Span)
                Dim key = CompilerSyntax.NameKey(declaration.Name)
                If Me.Classes.ContainsKey(key) Or Me.Enums.ContainsKey(key) Then
                    CompilerSyntax.Fail(declaration.Span, "Type '" & declaration.Name & "' is already declared.")
                End If
                Me.Enums.Add(key, declaration)
                Dim names = New Dictionary(Of String, Boolean)()
                Dim values = New Dictionary(Of Integer, Boolean)()
                If declaration.Members.Count = 0 Then
                    CompilerSyntax.Fail(declaration.Span, "An enumeration requires at least one member.")
                End If
                For Each item In declaration.Members
                    Dim itemKey = CompilerSyntax.NameKey(item.Name)
                    If names.ContainsKey(itemKey) Then
                        CompilerSyntax.Fail(item.Span, "Duplicate enumeration member '" & item.Name & "'.")
                    End If
                    names.Add(itemKey, True)
                    If values.ContainsKey(item.Value) Then
                        CompilerSyntax.Fail(item.Span, "Value " & ToStr(item.Value) & " is already used in enumeration '" & declaration.Name & "'.")
                    End If
                    values.Add(item.Value, True)
                Next item
            Next declaration
            ' Register all signatures before checking bodies, including recursive
            ' and mutually recursive functions and forward calls.
            For Each routine In tree.Routines
                Dim key = CompilerSyntax.NameKey(routine.Name)
                If Me.Routines.ContainsKey(key) Then
                    CompilerSyntax.Fail(routine.Span, "Routine '" & routine.Name & "' is already declared.")
                End If
                Me.CheckSignature(routine)
                Me.Routines.Add(key, routine)
            Next routine

            For Each declaration In tree.Classes
                Dim names = New Scope(Nothing)
                For Each member In declaration.Members
                    If member.Field <> Nothing Then
                        names.Declare(member.Field.Name, Me.CanonicalType(member.Field.TypeName, member.Field.Span), member.Field.Span)
                    Else
                        names.Declare(member.Method.Name, Me.RoutineType(member.Method), member.Method.Span)
                        Me.CheckSignature(member.Method)
                        If CompilerSyntax.NameKey(member.Method.Name) = "NEW" And member.Method.ReturnType <> "" Then
                            CompilerSyntax.Fail(member.Method.Span, "A constructor must be a Sub.")
                        End If
                    End If
                Next member
            Next declaration

            Me.CheckStatements(tree.Statements, New Scope(Nothing), "")
            For Each routine In tree.Routines
                Me.CurrentModulePrefix = ModulePrefix(routine.Name)
                Me.CheckRoutineBody(routine)
            Next routine
            For Each declaration In tree.Classes
                Me.CurrentClass = declaration.Name
                Me.CurrentModulePrefix = ModulePrefix(declaration.Name)
                For Each member In declaration.Members
                    If member.Method <> Nothing Then
                        Me.CheckRoutineBody(member.Method)
                    End If
                Next member
            Next declaration
            Me.CurrentClass = ""
            Me.CurrentModulePrefix = ""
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
                node.ValueType = Me.CanonicalType(node.DeclaredType, node.Span)
                If node.Value <> Nothing Then
                    Me.RequireAssignable(node.ValueType, initializerType, node.Value.Span, "Variable '" & node.Name & "'")
                End If
            End If
            locals.Declare(node.Name, node.ValueType, node.Span)
        End Sub

        Private Sub CheckReturn(node As CompilerSyntax.Statement, locals As Scope, returnType As String)
            If locals.InFinally Then
                CompilerSyntax.Fail(node.Span, "Return is not permitted inside Finally.")
            End If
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
            Me.RequireAssignable(returnType, Me.CheckValue(node.Value, locals), node.Value.Span, "Return")
        End Sub

        Private Sub CheckFor(node As CompilerSyntax.Statement, locals As Scope, returnType As String)
            Me.RequireAssignable("Integer", Me.CheckValue(node.Value, locals), node.Value.Span, "For start")
            Me.RequireAssignable("Integer", Me.CheckValue(node.Limit, locals), node.Limit.Span, "For end")
            If node.StepValue <> Nothing Then
                Me.RequireAssignable("Integer", Me.CheckValue(node.StepValue, locals), node.StepValue.Span, "For step")
            End If
            Dim bodyScope = New Scope(locals)
            If node.DeclaredType <> "" Then
                Me.RequireAssignable("Integer", Me.CanonicalType(node.DeclaredType, node.Span), node.Span, "For variable")
                bodyScope.Declare(node.Name, "Integer", node.Span)
            Else
                Me.RequireAssignable("Integer", locals.Lookup(node.Name, node.Span), node.Span, "For variable")
                If locals.IsReadOnly(node.Name) Then
                    CompilerSyntax.Fail(node.Span, "For variable is read-only.")
                End If
            End If
            node.ValueType = "Integer"
            Me.CheckStatements(node.Body, bodyScope, returnType)
        End Sub

        Private Sub CheckForEach(node As CompilerSyntax.Statement, locals As Scope, returnType As String)
            Dim sourceType = Me.CheckValue(node.Value, locals)
            Dim itemType = ""
            If IsArrayType(sourceType) Then
                itemType = Left(sourceType, Len(sourceType) - 2)
            Else
                Dim definition = TypeDefinition(sourceType)
                Dim arguments = TypeArguments(sourceType)
                If definition = "List" Then
                    itemType = arguments[0]
                Else
                    If definition = "Dictionary" Then
                        itemType = FormatType("KeyValuePair", arguments)
                    Else
                        CompilerSyntax.Fail(node.Span, "For Each requires an array or collection.")
                    End If
                End If
            End If
            Dim variableType = itemType
            If node.DeclaredType <> "" Then
                variableType = Me.CanonicalType(node.DeclaredType, node.Span)
                Me.RequireAssignable(variableType, itemType, node.Span, "For Each variable")
            End If
            node.ValueType = variableType
            Dim bodyScope = New Scope(locals)
            bodyScope.Declare(node.Name, variableType, node.Span)
            Me.CheckStatements(node.Body, bodyScope, returnType)
        End Sub

        Private Function CheckTry(node As CompilerSyntax.Statement, locals As Scope, returnType As String) As Boolean
            If node.CatchSpan = Nothing And node.FinallySpan = Nothing Then
                CompilerSyntax.Fail(node.Span, "Try requires Catch or Finally.")
            End If
            Dim bodyExits = Me.CheckStatements(node.Body, New Scope(locals), returnType)
            Dim handlerExits = True
            If node.CatchSpan <> Nothing Then
                Dim handler = New Scope(locals)
                handler.InCatch = True
                If node.CatchName <> "" Then
                    handler.DeclareReadOnly(node.CatchName, "Exception", node.CatchSpan)
                End If
                handlerExits = Me.CheckStatements(node.CatchBody, handler, returnType)
            End If
            Dim cleanupExits = False
            If node.FinallySpan <> Nothing Then
                Dim cleanup = New Scope(locals)
                cleanup.InFinally = True
                cleanupExits = Me.CheckStatements(node.FinallyBody, cleanup, returnType)
            End If
            Return cleanupExits Or (bodyExits And handlerExits)
        End Function

        Private Function CheckStatement(node As CompilerSyntax.Statement, locals As Scope, returnType As String) As Boolean
            If node.Kind = "DimStmt" Then
                Me.CheckDeclaration(node, locals)
                Return False
            End If
            If node.Kind = "AssignStmt" Then
                Dim targetType = Me.CheckTarget(node.Target, locals)
                Me.RequireAssignable(targetType, Me.CheckValue(node.Value, locals), node.Value.Span, "Assignment")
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
                Me.RequireAssignable("Boolean", Me.CheckValue(node.Value, locals), node.Value.Span, "Condition")
                Dim thenReturns = Me.CheckStatements(node.Body, New Scope(locals), returnType)
                Dim elseReturns = Me.CheckStatements(node.ElseBody, New Scope(locals), returnType)
                Return thenReturns And elseReturns
            End If
            If node.Kind = "WhileStmt" Then
                Me.RequireAssignable("Boolean", Me.CheckValue(node.Value, locals), node.Value.Span, "Condition")
                Me.CheckStatements(node.Body, New Scope(locals), returnType)
                Return False
            End If
            If node.Kind = "ForStmt" Then
                Me.CheckFor(node, locals, returnType)
                Return False
            End If
            If node.Kind = "ForEachStmt" Then
                Me.CheckForEach(node, locals, returnType)
                Return False
            End If
            If node.Kind = "TryStmt" Then
                Return Me.CheckTry(node, locals, returnType)
            End If
            If node.Kind = "ThrowStmt" Then
                If node.Value = Nothing Then
                    If Not locals.InCatch Then
                        CompilerSyntax.Fail(node.Span, "Throw without a value is only permitted inside Catch.")
                    End If
                Else
                    Dim thrownType = Me.CheckValue(node.Value, locals)
                    If thrownType <> "String" And thrownType <> "Exception" Then
                        CompilerSyntax.Fail(node.Span, "Throw expects String or Exception.")
                    End If
                End If
                Return True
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

        Private Function CheckTarget(node As CompilerSyntax.Expression, locals As Scope) As String
            If node.Kind = "NameExpr" Then
                If locals.IsReadOnly(node.Text) Then
                    CompilerSyntax.Fail(node.Span, "Variable '" & node.Text & "' is read-only.")
                End If
            Else
                If node.Kind = "MemberExpr" Then
                    Dim ownerType = Me.CheckValue(node.Left, locals)
                    If Not Me.Classes.ContainsKey(CompilerSyntax.NameKey(ownerType)) Then
                        CompilerSyntax.Fail(node.Span, "Member is read-only or is not a class field.")
                    End If
                Else
                    If node.Kind <> "IndexExpr" Then
                        CompilerSyntax.Fail(node.Span, "Assignment requires a variable, field or indexed element.")
                    End If
                End If
            End If
            Return Me.CheckValue(node, locals)
        End Function

        Private Function CheckIndex(node As CompilerSyntax.Expression, locals As Scope) As String
            Dim receiverType = Me.CheckValue(node.Left, locals)
            Dim indexType = Me.CheckValue(node.Right, locals)
            If IsArrayType(receiverType) Then
                Me.RequireAssignable("Integer", indexType, node.Right.Span, "Array index")
                Return Left(receiverType, Len(receiverType) - 2)
            End If
            Dim definition = TypeDefinition(receiverType)
            Dim arguments = TypeArguments(receiverType)
            If definition = "List" Then
                Me.RequireAssignable("Integer", indexType, node.Right.Span, "List index")
                Return arguments[0]
            End If
            If definition = "Dictionary" Then
                Me.RequireAssignable(arguments[0], indexType, node.Right.Span, "Dictionary key")
                Return arguments[1]
            End If
            CompilerSyntax.Fail(node.Span, "Type '" & receiverType & "' cannot be indexed.")
            Return ""
        End Function

        Private Function CheckMember(node As CompilerSyntax.Expression, locals As Scope) As String
            Dim key = CompilerSyntax.NameKey(node.Text)
            If node.Left.Kind = "NameExpr" And Not locals.Exists(node.Left.Text) Then
                Dim enumKey = CompilerSyntax.NameKey(node.Left.Text)
                If Me.Enums.ContainsKey(enumKey) Then
                    Dim declaration = Me.Enums[enumKey]
                    For Each item In declaration.Members
                        If CompilerSyntax.NameKey(item.Name) = key Then
                            node.Left.ValueType = declaration.Name
                            Return declaration.Name
                        End If
                    Next item
                    CompilerSyntax.Fail(node.Span, "Unknown enumeration member '" & node.Text & "'.")
                End If
            End If
            Dim receiverType = Me.CheckValue(node.Left, locals)
            If IsArrayType(receiverType) Then
                If key = "LEN" Then
                    node.NullableArrayLength = True
                    Return "Integer?"
                End If
                If key = "LENGTH" Then
                    Return "Integer"
                End If
            End If
            Dim definition = TypeDefinition(receiverType)
            If definition = "List" Or definition = "Dictionary" Then
                If key = "COUNT" Or key = "LENGTH" Then
                    Return "Integer"
                End If
            End If
            If definition = "KeyValuePair" Then
                Dim arguments = TypeArguments(receiverType)
                If key = "KEY" Then
                    Return arguments[0]
                End If
                If key = "VALUE" Then
                    Return arguments[1]
                End If
            End If
            If receiverType = "BinaryData" Then
                If key = "LENGTH" Then
                    Return "Integer"
                End If
                If key = "BASE64" Or key = "MIMETYPE" Then
                    Return "String"
                End If
            End If
            If receiverType = "Exception" Then
                If key = "MESSAGE" Or key = "SOURCE" Then
                    Return "String"
                End If
                If key = "LINE" Or key = "COLUMN" Then
                    Return "Integer"
                End If
            End If
            Dim classKey = CompilerSyntax.NameKey(receiverType)
            If Me.Classes.ContainsKey(classKey) Then
                Dim declaration = Me.Classes[classKey]
                Dim member = Me.FindMember(declaration, node.Text)
                If member <> Nothing And member.Field <> Nothing Then
                    Me.CheckAccess(declaration, member.Field.Access, node.Text, node.Span)
                    Return Me.CanonicalType(member.Field.TypeName, member.Field.Span)
                End If
            End If
            CompilerSyntax.Fail(node.Span, "Type '" & receiverType & "' has no field or property '" & node.Text & "'.")
            Return ""
        End Function

        Private Function CheckCreation(node As CompilerSyntax.Expression, locals As Scope) As String
            Dim resultType = Me.CanonicalType(node.Text, node.Span)
            Dim definition = TypeDefinition(resultType)
            If definition = "List" Or definition = "Dictionary" Then
                Me.RequireCount(node, 0)
                Return resultType
            End If
            If resultType = "BinaryData" Then
                Me.CheckSignatureCall(node, "BinaryData|String|String", locals, Nothing)
                Return resultType
            End If
            If resultType = "Exception" Then
                Me.CheckSignatureCall(node, "Exception|String", locals, Nothing)
                Return resultType
            End If
            Dim key = CompilerSyntax.NameKey(resultType)
            If Me.Classes.ContainsKey(key) Then
                Dim declaration = Me.Classes[key]
                Dim member = Me.FindMember(declaration, "New")
                If member = Nothing Then
                    Me.RequireCount(node, 0)
                Else
                    If member.Method = Nothing Then
                        CompilerSyntax.Fail(node.Span, "Invalid class constructor.")
                    End If
                    Me.CheckAccess(declaration, member.Method.Access, "New", node.Span)
                    Me.CheckRoutineArguments(node, member.Method, locals, Nothing)
                End If
                Return resultType
            End If
            CompilerSyntax.Fail(node.Span, "Type '" & resultType & "' cannot be constructed directly.")
            Return ""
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
            If node.Kind = "MemberExpr" Then
                node.ValueType = Me.CheckMember(node, locals)
                Return node.ValueType
            End If
            If node.Kind = "IndexExpr" Then
                node.ValueType = Me.CheckIndex(node, locals)
                Return node.ValueType
            End If
            If node.Kind = "NewExpr" Then
                node.ValueType = Me.CheckCreation(node, locals)
                Return node.ValueType
            End If
            If node.Kind = "NewArrayExpr" Then
                Dim elementType = Me.CanonicalType(node.Text, node.Span)
                If IsArrayType(elementType) Then
                    CompilerSyntax.Fail(node.Span, "Only one-dimensional arrays are supported.")
                End If
                Me.RequireAssignable("Integer", Me.CheckValue(node.Left, locals), node.Left.Span, "Array length")
                node.ValueType = elementType & "[]"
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
            If (operation = "=" Or operation = "<>") And (Me.IsAssignable(leftType, rightType) Or Me.IsAssignable(rightType, leftType)) Then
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

        Private Sub CheckRoutineArguments(node As CompilerSyntax.Expression, routine As CompilerSyntax.Routine, locals As Scope, receiver As CompilerSyntax.Expression)
            Dim offset = 0
            If receiver <> Nothing Then
                offset = 1
            End If
            Me.RequireCount(node, routine.Parameters.Count - offset)
            If receiver <> Nothing Then
                Dim first = routine.Parameters[0]
                Me.RequireAssignable(Me.CanonicalType(first.TypeName, first.Span), Me.CheckValue(receiver, locals), receiver.Span, "Receiver of '" & routine.Name & "'")
            End If
            For index As Integer = 0 To node.Arguments.Count - 1
                Dim argument = node.Arguments[index]
                Dim parameter = routine.Parameters[index + offset]
                Me.RequireAssignable(Me.CanonicalType(parameter.TypeName, parameter.Span), Me.CheckValue(argument, locals), argument.Span, "Argument '" & parameter.Name & "' of '" & routine.Name & "'")
            Next index
        End Sub

        Private Function CheckSignatureCall(node As CompilerSyntax.Expression, description As String, locals As Scope, receiver As CompilerSyntax.Expression) As String
            Dim signature = Split(description, "|")
            Dim arguments = New List(Of CompilerSyntax.Expression)()
            If receiver <> Nothing Then
                arguments.Add(receiver)
            End If
            For Each argument In node.Arguments
                arguments.Add(argument)
            Next argument
            If arguments.Count <> Len(signature) - 1 Then
                CompilerSyntax.Fail(node.Span, "'" & node.Text & "' expects " & ToStr(Len(signature) - 1) & " arguments, but received " & ToStr(arguments.Count) & ".")
            End If
            Dim doubleArgument = False
            For index As Integer = 0 To arguments.Count - 1
                Dim argument = arguments[index]
                Dim actualType = Me.CheckValue(argument, locals)
                Dim expectedType = signature[index + 1]
                Dim matches = actualType = expectedType
                If actualType = "Nothing" And (expectedType = "JsonValue" Or (expectedType = "String[]" And CompilerSyntax.NameKey(node.Text) = "WRITELINES")) Then
                    matches = True
                End If
                If expectedType = "Number" Then
                    matches = IsNumeric(actualType)
                Else
                    If expectedType = "Scalar" Then
                        matches = IsScalar(actualType)
                    Else
                        If expectedType = "ScalarOrEnum" Then
                            matches = IsScalar(actualType) Or Me.Enums.ContainsKey(CompilerSyntax.NameKey(actualType))
                        Else
                            If expectedType = "StringOrArray" Then
                                matches = actualType = "String" Or IsArrayType(actualType)
                            Else
                                If expectedType = "ArrayOrNothing" Then
                                    matches = IsArrayType(actualType) Or actualType = "Nothing"
                                End If
                            End If
                        End If
                    End If
                End If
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
        Private Function CollectionSignature(receiverType As String, memberName As String) As String
            Dim definition = TypeDefinition(receiverType)
            Dim operation = CompilerSyntax.NameKey(memberName)
            Dim arguments = TypeArguments(receiverType)
            If definition = "List" Then
                Dim elementType = arguments[0]
                If operation = "ADD" Or operation = "APPEND" Then
                    Return "Void|" & elementType
                End If
                If operation = "INSERT" Then
                    Return "Void|Integer|" & elementType
                End If
                If operation = "REMOVEAT" Then
                    Return "Void|Integer"
                End If
                If operation = "REMOVE" Or operation = "CONTAINS" Then
                    Return "Boolean|" & elementType
                End If
                If operation = "INDEXOF" Then
                    Return "Integer|" & elementType
                End If
                If operation = "CLEAR" Then
                    Return "Void"
                End If
                If operation = "TOARRAY" Then
                    Return elementType & "[]"
                End If
            End If
            If definition = "Dictionary" Then
                Dim keyType = arguments[0]
                Dim itemType = arguments[1]
                If operation = "ADD" Then
                    Return "Void|" & keyType & "|" & itemType
                End If
                If operation = "CONTAINSKEY" Or operation = "REMOVE" Then
                    Return "Boolean|" & keyType
                End If
                If operation = "CLEAR" Then
                    Return "Void"
                End If
                If operation = "KEYS" Then
                    Return keyType & "[]"
                End If
                If operation = "VALUES" Then
                    Return itemType & "[]"
                End If
            End If
            Return ""
        End Function

        Private Function CheckCollectionCall(node As CompilerSyntax.Expression, signatureText As String, locals As Scope) As String
            Dim signature = Split(signatureText, "|")
            Me.RequireCount(node, Len(signature) - 1)
            For index As Integer = 0 To node.Arguments.Count - 1
                Dim argument = node.Arguments[index]
                Me.RequireAssignable(signature[index + 1], Me.CheckValue(argument, locals), argument.Span, "Collection argument " & ToStr(index + 1))
            Next index
            Return signature[0]
        End Function
        Private Function CheckMemberCall(node As CompilerSyntax.Expression, member As CompilerSyntax.Expression, locals As Scope) As String
            Dim receiverType = Me.CheckValue(member.Left, locals)
            Dim typeKey = CompilerSyntax.NameKey(receiverType)
            Dim nameKey = CompilerSyntax.NameKey(member.Text)
            If Me.Classes.ContainsKey(typeKey) Then
                Dim owner = Me.Classes[typeKey]
                Dim declaration = Me.FindMember(owner, member.Text)
                If declaration <> Nothing Then
                    If declaration.Method = Nothing Or nameKey = "NEW" Then
                        CompilerSyntax.Fail(member.Span, "Member '" & member.Text & "' is not a callable method.")
                    End If
                    Me.CheckAccess(owner, declaration.Method.Access, member.Text, member.Span)
                    Me.CheckRoutineArguments(node, declaration.Method, locals, Nothing)
                    Return Me.RoutineType(declaration.Method)
                End If
            End If
            Dim signature = Me.CollectionSignature(receiverType, member.Text)
            If signature <> "" Then
                Return Me.CheckCollectionCall(node, signature, locals)
            End If
            If receiverType = "BinaryData" And nameKey = "SAVE" Then
                Return Me.CheckSignatureCall(node, "Void|String", locals, Nothing)
            End If
            Dim definition = TypeDefinition(receiverType)
            Dim propertyMember = (IsArrayType(receiverType) And nameKey = "LENGTH") Or ((definition = "List" Or definition = "Dictionary") And (nameKey = "COUNT" Or nameKey = "LENGTH"))
            propertyMember = propertyMember Or (definition = "KeyValuePair" And (nameKey = "KEY" Or nameKey = "VALUE"))
            propertyMember = propertyMember Or (receiverType = "Exception" And (nameKey = "MESSAGE" Or nameKey = "SOURCE" Or nameKey = "LINE" Or nameKey = "COLUMN"))
            propertyMember = propertyMember Or (receiverType = "BinaryData" And (nameKey = "LENGTH" Or nameKey = "BASE64" Or nameKey = "MIMETYPE"))
            If propertyMember Then
                CompilerSyntax.Fail(member.Span, "Member '" & member.Text & "' is not a method.")
            End If
            Dim localName = Me.CurrentModulePrefix & member.Text
            Dim localKey = CompilerSyntax.NameKey(localName)
            If Me.Routines.ContainsKey(localKey) Then
                Dim routine = Me.Routines[localKey]
                Me.CheckRoutineArguments(node, routine, locals, member.Left)
                node.BoundRoutine = routine.Name
                node.ForceBuiltin = False
                Return Me.RoutineType(routine)
            End If
            Dim builtinName = member.Text
            If Not Me.HasBuiltin(builtinName) And IsArrayType(receiverType) Then
                builtinName = "Array" & builtinName
            End If
            If Me.HasBuiltin(builtinName) Then
                node.BoundRoutine = builtinName
                node.ForceBuiltin = True
                If CompilerSyntax.NameKey(builtinName) = "FULLPATH" And node.Arguments.Count = 1 Then
                    Return Me.CheckSignatureCall(node, "String|String|String", locals, member.Left)
                End If
                Return Me.CheckSignatureCall(node, Me.Builtins[CompilerSyntax.NameKey(builtinName)], locals, member.Left)
            End If
            CompilerSyntax.Fail(member.Span, "Type '" & receiverType & "' has no supported method '" & member.Text & "'.")
            Return ""
        End Function

        Private Function CheckCall(node As CompilerSyntax.Expression, locals As Scope) As String
            node.BoundRoutine = ""
            node.ForceBuiltin = False
            Dim callee = node.Left
            If callee <> Nothing Then
                If callee.Kind = "MemberExpr" Then
                    Return Me.CheckMemberCall(node, callee, locals)
                End If
                node.Text = callee.Text
                node.ForceBuiltin = callee.Kind = "BuiltinNameExpr"
            End If
            Dim key = CompilerSyntax.NameKey(node.Text)
            If Not node.ForceBuiltin And Me.Routines.ContainsKey(key) Then
                Dim routine = Me.Routines[key]
                Me.CheckRoutineArguments(node, routine, locals, Nothing)
                Return Me.RoutineType(routine)
            End If
            If Not Me.Builtins.ContainsKey(key) Then
                CompilerSyntax.Fail(node.Span, "Unknown or unsupported routine '" & node.Text & "'.")
            End If
            If key = "FULLPATH" And node.Arguments.Count = 2 Then
                Return Me.CheckSignatureCall(node, "String|String|String", locals, Nothing)
            End If
            Return Me.CheckSignatureCall(node, Me.Builtins[key], locals, Nothing)
        End Function
    End Class

    Sub CheckProgram(tree As CompilerSyntax.ProgramTree)
        Dim checker = New Checker()
        checker.Check(tree)
    End Sub
End Module
