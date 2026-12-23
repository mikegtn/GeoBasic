' Resolve source imports and qualify declarations before static checking.
Module CompilerLinker
    Import CompilerSyntax
    Import CompilerFrontend
    Import CompilerSemantic

    Function IsWindowsPath(path As String) As Boolean
        Return Mid(path, 2, 1) = ":" Or Left(path, 2) = "\\"
    End Function

    Function LastSeparator(path As String, windows As Boolean) As Integer
        Dim position = Len(path)
        While position > 0
            Dim character = Mid(path, position, 1)
            If character = "/" Or (windows And character = "\") Then
                Return position
            End If
            position = position - 1
        End While
        Return 0
    End Function

    Function SourceDirectory(path As String) As String
        Return Left(path, LastSeparator(path, IsWindowsPath(path)))
    End Function

    Function FileName(path As String) As String
        Dim start = LastSeparator(path, IsWindowsPath(path)) + 1
        Return Mid(path, start, Len(path) - start + 1)
    End Function

    Function PathKey(path As String) As String
        If IsWindowsPath(path) Then
            Return CompilerSyntax.NameKey(path)
        End If
        Return path
    End Function

    Function ImportPath(declaration As CompilerSyntax.ImportDeclaration, sourcePath As String) As String
        Dim directory = SourceDirectory(sourcePath)
        If declaration.IsPath Then
            Try
                Return FullPath(declaration.Target, directory)
            Catch err As Exception
                CompilerSyntax.Fail(declaration.Span, "Invalid import path '" & declaration.Target & "': " & err.Message)
            End Try
            Return ""
        End If

        ' The reference compiler prefers a compiled file of the same name. This
        ' stage links source modules; reject a compiled input rather than choosing
        ' different source behind the user's back.
        Dim compiledName = CompilerSyntax.NameKey(declaration.Target & ".blc")
        Dim sourceName = CompilerSyntax.NameKey(declaration.Target & ".bas")
        Dim sourceMatch = ""
        Dim paths As String[]
        Try
            paths = ListFiles(directory)
        Catch err As Exception
            CompilerSyntax.Fail(declaration.Span, "Cannot locate source module '" & declaration.Target & "': " & err.Message)
        End Try
        For Each path In paths
            Dim candidate = CompilerSyntax.NameKey(FileName(path))
            If candidate = compiledName Then
                CompilerSyntax.Fail(declaration.Span, "Compiled module imports are not supported by the GeoBasic compiler: " & path)
            End If
            If candidate = sourceName Then
                If sourceMatch <> "" Then
                    CompilerSyntax.Fail(declaration.Span, "More than one source file matches import '" & declaration.Target & "'.")
                End If
                sourceMatch = path
            End If
        Next path
        If sourceMatch = "" Then
            CompilerSyntax.Fail(declaration.Span, "Cannot import source module '" & declaration.Target & "' in '" & directory & "'.")
        End If
        Return FullPath(sourceMatch)
    End Function

    Class SourceUnit
        Public Tree As CompilerSyntax.ProgramTree
        Public VisibleModules As Dictionary(Of String, Boolean)

        Public Sub New(tree As CompilerSyntax.ProgramTree)
            Me.Tree = tree
            Me.VisibleModules = New Dictionary(Of String, Boolean)()
            If tree.ModuleName <> "" Then
                Me.VisibleModules.Add(CompilerSyntax.NameKey(tree.ModuleName), True)
            End If
        End Sub
    End Class

    Class Linker
        Private Units As List(Of SourceUnit)
        Private ByPath As Dictionary(Of String, SourceUnit)
        Private ByName As Dictionary(Of String, SourceUnit)
        Private ActivePaths As Dictionary(Of String, Boolean)
        Private Builtins As CompilerSemantic.Checker

        Public Sub New()
            Me.Units = New List(Of SourceUnit)()
            Me.ByPath = New Dictionary(Of String, SourceUnit)()
            Me.ByName = New Dictionary(Of String, SourceUnit)()
            Me.ActivePaths = New Dictionary(Of String, Boolean)()
            Me.Builtins = New CompilerSemantic.Checker()
        End Sub

        Private Function ParseSource(path As String) As CompilerSyntax.ProgramTree
            Return CompilerFrontend.ParseUnit(ReadText(path), path)
        End Function

        Private Sub CheckImport(declaration As CompilerSyntax.ImportDeclaration, unit As SourceUnit)
            If unit.Tree.ModuleName = "" Then
                CompilerSyntax.Fail(declaration.Span, "Imported file must declare a named module.")
            End If
            If Not declaration.IsPath And CompilerSyntax.NameKey(unit.Tree.ModuleName) <> CompilerSyntax.NameKey(declaration.Target) Then
                CompilerSyntax.Fail(declaration.Span, "Import '" & declaration.Target & "' requires a module of that name.")
            End If
        End Sub

        Private Sub LoadImports(unit As SourceUnit)
            For Each declaration In unit.Tree.Imports
                Dim imported = Me.LoadImport(declaration, unit.Tree.Span.SourceName)
                Dim key = CompilerSyntax.NameKey(imported.Tree.ModuleName)
                If Not unit.VisibleModules.ContainsKey(key) Then
                    unit.VisibleModules.Add(key, True)
                End If
            Next declaration
        End Sub

        Private Function LoadImport(declaration As CompilerSyntax.ImportDeclaration, sourcePath As String) As SourceUnit
            Dim path = ImportPath(declaration, sourcePath)
            If LCase(Right(path, 4)) <> ".bas" Then
                CompilerSyntax.Fail(declaration.Span, "Source module import requires a .bas file.")
            End If
            Dim key = PathKey(path)
            If Me.ActivePaths.ContainsKey(key) Then
                CompilerSyntax.Fail(declaration.Span, "Import cycle: " & path)
            End If
            If Me.ByPath.ContainsKey(key) Then
                Dim existing = Me.ByPath[key]
                Me.CheckImport(declaration, existing)
                Return existing
            End If
            Dim importedSource As String
            Try
                importedSource = ReadText(path)
            Catch err As Exception
                CompilerSyntax.Fail(declaration.Span, "Cannot read import '" & declaration.Target & "' at '" & path & "': " & err.Message)
            End Try
            Dim imported = New SourceUnit(CompilerFrontend.ParseUnit(importedSource, path))
            Me.CheckImport(declaration, imported)
            Dim moduleKey = CompilerSyntax.NameKey(imported.Tree.ModuleName)
            If Me.ByName.ContainsKey(moduleKey) Then
                CompilerSyntax.Fail(declaration.Span, "Module name '" & imported.Tree.ModuleName & "' is already declared.")
            End If
            Me.ByPath.Add(key, imported)
            Me.ByName.Add(moduleKey, imported)
            Me.ActivePaths.Add(key, True)
            Me.LoadImports(imported)
            Me.ActivePaths.Remove(key)
            Me.Units.Add(imported)
            Return imported
        End Function

        Public Function Link(sourcePath As String) As CompilerSyntax.ProgramTree
            Dim entry = New SourceUnit(Me.ParseSource(sourcePath))
            If entry.Tree.ModuleName <> "" Then
                CompilerSyntax.Fail(entry.Tree.Span, "Compile a standalone entry program that imports the source module.")
            End If
            Me.LoadImports(entry)
            Me.Units.Add(entry)
            Dim result = New CompilerSyntax.ProgramTree(sourcePath)
            For Each unit In Me.Units
                Dim rewriter = New UnitLinker(unit, Me.ByName, Me.Builtins)
                rewriter.Rewrite()
                For Each declaration In unit.Tree.Classes
                    result.Classes.Add(declaration)
                Next declaration
                For Each declaration In unit.Tree.Enums
                    result.Enums.Add(declaration)
                Next declaration
                For Each routine In unit.Tree.Routines
                    result.Routines.Add(routine)
                Next routine
            Next unit
            result.Statements = entry.Tree.Statements
            Return result
        End Function
    End Class

    Class UnitLinker
        Private Unit As SourceUnit
        Private KnownModules As Dictionary(Of String, SourceUnit)
        Private Builtins As CompilerSemantic.Checker
        Private LocalRoutines As Dictionary(Of String, Boolean)
        Private LocalEnums As Dictionary(Of String, Boolean)

        Public Sub New(unit As SourceUnit, knownModules As Dictionary(Of String, SourceUnit), builtins As CompilerSemantic.Checker)
            Me.Unit = unit
            Me.KnownModules = knownModules
            Me.Builtins = builtins
            Me.LocalRoutines = New Dictionary(Of String, Boolean)()
            Me.LocalEnums = New Dictionary(Of String, Boolean)()
            For Each routine In unit.Tree.Routines
                Dim key = CompilerSyntax.NameKey(routine.Name)
                If Me.LocalRoutines.ContainsKey(key) Then
                    CompilerSyntax.Fail(routine.Span, "Routine '" & routine.Name & "' is already declared.")
                End If
                Me.LocalRoutines.Add(key, True)
            Next routine
            For Each declaration In unit.Tree.Enums
                Dim key = CompilerSyntax.NameKey(declaration.Name)
                If Me.LocalEnums.ContainsKey(key) Then
                    CompilerSyntax.Fail(declaration.Span, "Duplicate enumeration '" & declaration.Name & "'.")
                End If
                Me.LocalEnums.Add(key, True)
            Next declaration
        End Sub

        Private Function Qualify(name As String) As String
            If Me.Unit.Tree.ModuleName = "" Then
                Return name
            End If
            Return Me.Unit.Tree.ModuleName & "." & name
        End Function

        Private Function IsBuiltinType(name As String) As Boolean
            Dim types = "|INTEGER|DOUBLE|BOOLEAN|STRING|DATETIME|DURATION|CSVTABLE|JSONVALUE|EXCEPTION|HTTPRESPONSE|NOTHING|VOID|LIST|DICTIONARY|KEYVALUEPAIR|BINARYDATA|MCPSERVER|MCPTOOL|MCPPROMPT|MCPRESOURCE|INFERENCECONVERSATION|INFERENCESTREAM|MAPVIEW|MAPLAYER|UIWINDOW|UIELEMENT|UIEVENT|UICANVAS|DATABASE|DBQUERY|DBVALUE|DBEXPR|DBCOLUMN|DBTABLE|DBMIGRATION|DBWINDOW|API|"
            Return InStr(types, "|" & CompilerSyntax.NameKey(name) & "|") > 0
        End Function

        Private Sub RequireModule(name As String, span As CompilerSyntax.SourceLocation)
            If Not Me.Unit.VisibleModules.ContainsKey(CompilerSyntax.NameKey(name)) Then
                CompilerSyntax.Fail(span, "Module '" & name & "' is not imported in this source unit.")
            End If
        End Sub

        Private Function DeclareType(name As String, span As CompilerSyntax.SourceLocation) As String
            If Me.Unit.Tree.ModuleName <> "" And Me.IsBuiltinType(name) Then
                CompilerSyntax.Fail(span, "Type name '" & name & "' conflicts with a built-in type.")
            End If
            Return Me.Qualify(name)
        End Function

        Private Function RewriteType(name As String, span As CompilerSyntax.SourceLocation) As String
            If name = "" Then
                Return ""
            End If
            If Right(name, 2) = "[]" Then
                Return Me.RewriteType(Left(name, Len(name) - 2), span) & "[]"
            End If
            If Right(name, 1) = "?" Then
                Return Me.RewriteType(Left(name, Len(name) - 1), span) & "?"
            End If
            If InStr(UCase(name), "(OF ") > 0 Then
                Dim definition = Me.RewriteType(CompilerSemantic.TypeDefinition(name), span)
                Dim arguments = New List(Of String)()
                For Each argument In CompilerSemantic.TypeArguments(name)
                    arguments.Add(Me.RewriteType(argument, span))
                Next argument
                Return CompilerSemantic.FormatType(definition, arguments.ToArray())
            End If
            Dim separator = InStr(name, ".")
            If separator > 0 Then
                Me.RequireModule(Left(name, separator - 1), span)
                Return name
            End If
            If Me.IsBuiltinType(name) Then
                Return name
            End If
            Return Me.Qualify(name)
        End Function

        Private Function ChildScope(locals As List(Of String)) As List(Of String)
            Dim copy = New List(Of String)()
            For Each name In locals
                copy.Add(name)
            Next name
            Return copy
        End Function

        Private Sub AddLocal(locals As List(Of String), name As String)
            Dim key = CompilerSyntax.NameKey(name)
            If Not locals.Contains(key) Then
                locals.Add(key)
            End If
        End Sub

        Public Sub Rewrite()
            For Each declaration In Me.Unit.Tree.Classes
                declaration.Name = Me.DeclareType(declaration.Name, declaration.Span)
                For Each member In declaration.Members
                    If member.Field <> Nothing Then
                        member.Field.TypeName = Me.RewriteType(member.Field.TypeName, member.Field.Span)
                    Else
                        Me.RewriteRoutine(member.Method, True)
                    End If
                Next member
            Next declaration
            For Each declaration In Me.Unit.Tree.Enums
                declaration.Name = Me.DeclareType(declaration.Name, declaration.Span)
            Next declaration
            For Each routine In Me.Unit.Tree.Routines
                Me.RewriteRoutine(routine, False)
            Next routine
            Me.RewriteStatements(Me.Unit.Tree.Statements, New List(Of String)())
        End Sub

        Private Sub RewriteRoutine(routine As CompilerSyntax.Routine, isMember As Boolean)
            Dim locals = New List(Of String)()
            If isMember Then
                Me.AddLocal(locals, "Me")
            Else
                routine.Name = Me.Qualify(routine.Name)
            End If
            For Each parameter In routine.Parameters
                Me.AddLocal(locals, parameter.Name)
                parameter.TypeName = Me.RewriteType(parameter.TypeName, parameter.Span)
            Next parameter
            routine.ReturnType = Me.RewriteType(routine.ReturnType, routine.Span)
            Me.RewriteStatements(routine.Body, locals)
        End Sub

        Private Sub RewriteStatements(statements As List(Of CompilerSyntax.Statement), locals As List(Of String))
            For Each statement In statements
                Me.RewriteStatement(statement, locals)
                If statement.Kind = "DimStmt" Then
                    Me.AddLocal(locals, statement.Name)
                End If
            Next statement
        End Sub

        Private Sub RewriteStatement(statement As CompilerSyntax.Statement, locals As List(Of String))
            statement.DeclaredType = Me.RewriteType(statement.DeclaredType, statement.Span)
            Me.RewriteExpression(statement.Value, locals)
            Me.RewriteExpression(statement.Target, locals)
            Me.RewriteExpression(statement.Limit, locals)
            Me.RewriteExpression(statement.StepValue, locals)
            If statement.Body <> Nothing Then
                Dim scope = Me.ChildScope(locals)
                If statement.Kind = "ForEachStmt" Or (statement.Kind = "ForStmt" And statement.DeclaredType <> "") Then
                    Me.AddLocal(scope, statement.Name)
                End If
                Me.RewriteStatements(statement.Body, scope)
            End If
            If statement.ElseBody <> Nothing Then
                Me.RewriteStatements(statement.ElseBody, Me.ChildScope(locals))
            End If
            If statement.CatchBody <> Nothing Then
                Dim scope = Me.ChildScope(locals)
                If statement.CatchName <> "" Then
                    Me.AddLocal(scope, statement.CatchName)
                End If
                Me.RewriteStatements(statement.CatchBody, scope)
            End If
            If statement.FinallyBody <> Nothing Then
                Me.RewriteStatements(statement.FinallyBody, Me.ChildScope(locals))
            End If
        End Sub

        Private Sub RewriteMember(expression As CompilerSyntax.Expression, locals As List(Of String))
            Dim receiver = expression.Left
            If receiver.Kind = "NameExpr" And Not locals.Contains(CompilerSyntax.NameKey(receiver.Text)) Then
                Dim key = CompilerSyntax.NameKey(receiver.Text)
                If Me.Unit.VisibleModules.ContainsKey(key) Then
                    expression.Kind = "NameExpr"
                    expression.Text = receiver.Text & "." & expression.Text
                    expression.Left = Nothing
                    Return
                End If
                If Me.KnownModules.ContainsKey(key) And Not Me.LocalEnums.ContainsKey(key) Then
                    Me.RequireModule(receiver.Text, receiver.Span)
                End If
                If Me.Unit.Tree.ModuleName <> "" Then
                    receiver.Text = Me.Qualify(receiver.Text)
                End If
                Return
            End If
            Me.RewriteExpression(receiver, locals)
        End Sub

        Private Sub RewriteCallee(callee As CompilerSyntax.Expression, locals As List(Of String))
            If Me.Unit.Tree.ModuleName <> "" And callee.Kind = "NameExpr" Then
                If Not Me.LocalRoutines.ContainsKey(CompilerSyntax.NameKey(callee.Text)) And Me.Builtins.HasBuiltin(callee.Text) Then
                    callee.Kind = "BuiltinNameExpr"
                Else
                    callee.Text = Me.Qualify(callee.Text)
                End If
                Return
            End If
            Me.RewriteExpression(callee, locals)
        End Sub

        Private Sub RewriteExpression(expression As CompilerSyntax.Expression, locals As List(Of String))
            If expression = Nothing Then
                Return
            End If
            If expression.Kind = "MemberExpr" Then
                Me.RewriteMember(expression, locals)
                Return
            End If
            If expression.Kind = "CallExpr" Then
                Me.RewriteCallee(expression.Left, locals)
                expression.Text = expression.Left.Text
                For Each argument In expression.Arguments
                    Me.RewriteExpression(argument, locals)
                Next argument
                Return
            End If
            If expression.Kind = "NewExpr" Or expression.Kind = "NewArrayExpr" Then
                expression.Text = Me.RewriteType(expression.Text, expression.Span)
            End If
            Me.RewriteExpression(expression.Left, locals)
            Me.RewriteExpression(expression.Right, locals)
            If expression.Arguments <> Nothing Then
                For Each argument In expression.Arguments
                    Me.RewriteExpression(argument, locals)
                Next argument
            End If
        End Sub
    End Class

    Function LinkProgram(sourcePath As String) As CompilerSyntax.ProgramTree
        Dim linker = New Linker()
        Return linker.Link(FullPath(sourcePath))
    End Function
End Module
