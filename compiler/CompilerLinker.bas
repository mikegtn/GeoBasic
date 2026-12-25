' Resolve source imports and qualify declarations before static checking.
Module CompilerLinker
    Import CompilerSyntax
    Import CompilerFrontend
    Import CompilerSemantic
    Import CompilerLibrary
    Import CompilerArtifact
    Import CompilerBackend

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

    Function ImportPath(declaration As CompilerSyntax.ImportDeclaration, sourcePath As String, isEntry As Boolean) As String
        Dim directory = SourceDirectory(sourcePath)
        If declaration.IsPath Then
            Try
                Return FullPath(declaration.Target, directory)
            Catch err As Exception
                CompilerSyntax.Fail(declaration.Span, "Invalid import path '" & declaration.Target & "': " & err.Message)
            End Try
            Return ""
        End If

        Dim key = CompilerSyntax.NameKey(declaration.Target)
        Dim bundled = key = "MATH" Or key = "INFERENCE" Or key = "MAP" Or key = "CREDENTIALS"
        If isEntry And bundled And CompilerSyntax.NameKey(FileName(sourcePath)) = key & ".BAS" Then
            Return ""
        End If
        Dim compiledName = CompilerSyntax.NameKey(declaration.Target & ".blc")
        Dim sourceName = CompilerSyntax.NameKey(declaration.Target & ".bas")
        Dim compiledMatch = ""
        Dim sourceMatch = ""
        Dim duplicateSource = False
        Dim paths As String[]
        Try
            paths = ListFiles(directory)
        Catch err As Exception
            CompilerSyntax.Fail(declaration.Span, "Cannot locate source module '" & declaration.Target & "': " & err.Message)
        End Try
        For Each path In paths
            Dim candidate = CompilerSyntax.NameKey(FileName(path))
            If candidate = compiledName Then
                If compiledMatch <> "" Then
                    CompilerSyntax.Fail(declaration.Span, "More than one compiled file matches import '" & declaration.Target & "'.")
                End If
                compiledMatch = path
            End If
            If candidate = sourceName Then
                If sourceMatch <> "" Then
                    duplicateSource = True
                End If
                sourceMatch = path
            End If
        Next path
        If compiledMatch <> "" Then
            Return FullPath(compiledMatch)
        End If
        If duplicateSource Then
            CompilerSyntax.Fail(declaration.Span, "More than one source file matches import '" & declaration.Target & "'.")
        End If
        If sourceMatch <> "" Then
            Return FullPath(sourceMatch)
        End If
        Dim installed = ModuleFile(declaration.Target)
        If installed <> "" Then
            Return installed
        End If
        If bundled Then
            Return ""
        End If
        CompilerSyntax.Fail(declaration.Span, "Cannot import module '" & declaration.Target & "' in '" & directory & "' or the central store.")
        Return ""
    End Function

    ' Secrets belong to the program, which decides what to pass to the modules it imports.
    Sub RequireProgram(declaration As CompilerSyntax.ImportDeclaration, moduleName As String)
        If moduleName <> "" And CompilerSyntax.NameKey(declaration.Target) = "CREDENTIALS" Then
            CompilerSyntax.Fail(declaration.Span, "Only a program can import Credentials, but '" & moduleName & "' is a module. Read the secret in the program and pass it to the module.")
        End If
    End Sub

    Class SourceUnit
        Public Tree As CompilerSyntax.ProgramTree
        Public VisibleModules As Dictionary(Of String, Boolean)
        Public CompiledCode As BinaryData
        Public Bundled As Boolean
        Public FilePath As String

        Public Sub New(tree As CompilerSyntax.ProgramTree)
            Me.Tree = tree
            Me.FilePath = tree.Span.SourceName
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
        Private Builtins As CompilerLibrary.Catalog

        Public Sub New()
            Me.Units = New List(Of SourceUnit)()
            Me.ByPath = New Dictionary(Of String, SourceUnit)()
            Me.ByName = New Dictionary(Of String, SourceUnit)()
            Me.ActivePaths = New Dictionary(Of String, Boolean)()
            Me.Builtins = New CompilerLibrary.Catalog()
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
                Dim imported = Me.LoadImport(declaration, unit.FilePath, unit.Tree.ModuleName)
                Dim key = CompilerSyntax.NameKey(imported.Tree.ModuleName)
                If Not unit.VisibleModules.ContainsKey(key) Then
                    unit.VisibleModules.Add(key, True)
                End If
            Next declaration
        End Sub

        Private Function LoadImport(declaration As CompilerSyntax.ImportDeclaration, sourcePath As String, importingModule As String) As SourceUnit
            If Not declaration.IsPath And Me.ByName.ContainsKey(CompilerSyntax.NameKey(declaration.Target)) Then
                Dim registered = Me.ByName[CompilerSyntax.NameKey(declaration.Target)]
                If registered.Bundled Then
                    RequireProgram(declaration, importingModule)
                    Return registered
                End If
            End If
            Dim path = ImportPath(declaration, sourcePath, importingModule = "")
            If path = "" Then
                RequireProgram(declaration, importingModule)
                Dim moduleKey = CompilerSyntax.NameKey(declaration.Target)
                If Me.ByName.ContainsKey(moduleKey) Then
                    CompilerSyntax.Fail(declaration.Span, "Module name '" & declaration.Target & "' is already declared.")
                End If
                Dim nativeTree = New CompilerSyntax.ProgramTree("")
                nativeTree.ModuleName = declaration.Target
                Dim bundled = New SourceUnit(nativeTree)
                bundled.Bundled = True
                Me.ByName.Add(moduleKey, bundled)
                Return bundled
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
            Dim imported As SourceUnit
            If LCase(Right(path, 4)) = ".blc" Then
                Dim artifact = CompilerArtifact.ReadModule(path)
                imported = New SourceUnit(artifact.Tree)
                imported.FilePath = path
                imported.CompiledCode = artifact.Code
            Else
                Dim importedSource As String
                Try
                    importedSource = ReadText(path)
                Catch err As Exception
                    CompilerSyntax.Fail(declaration.Span, "Cannot read import '" & declaration.Target & "' at '" & path & "': " & err.Message)
                End Try
                imported = New SourceUnit(CompilerFrontend.ParseUnit(importedSource, path))
            End If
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
            Return Me.LinkTree(Me.ParseSource(sourcePath), sourcePath)
        End Function

        Public Function LinkTree(entryTree As CompilerSyntax.ProgramTree, sourcePath As String) As CompilerSyntax.ProgramTree
            Dim entry = New SourceUnit(entryTree)
            If entry.Tree.ModuleName <> "" Then
                Me.ByName.Add(CompilerSyntax.NameKey(entry.Tree.ModuleName), entry)
                Me.ByPath.Add(PathKey(sourcePath), entry)
                Me.ActivePaths.Add(PathKey(sourcePath), True)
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
                For Each declaration In unit.Tree.Records
                    result.Records.Add(declaration)
                Next declaration
                For Each declaration In unit.Tree.Interfaces
                    result.Interfaces.Add(declaration)
                Next declaration
                For Each routine In unit.Tree.Routines
                    result.Routines.Add(routine)
                Next routine
            Next unit
            result.Statements = entry.Tree.Statements
            Return result
        End Function

        Public Sub VerifyImportedModules(linked As CompilerSyntax.ProgramTree)
            For Each unit In Me.Units
                If unit.CompiledCode <> Nothing Then
                    Dim rebuiltCode = CompilerBackend.BuildCodeSection(linked, unit.Tree.ModuleName)
                    If Not CompilerArtifact.VerifyCodeBytes(rebuiltCode, unit.CompiledCode) Then
                        CompilerSyntax.Fail(unit.Tree.Span, "Compiled module bytecode does not match its linked metadata.")
                    End If
                End If
            Next unit
        End Sub
    End Class

    Class UnitLinker
        Private Unit As SourceUnit
        Private KnownModules As Dictionary(Of String, SourceUnit)
        Private Builtins As CompilerLibrary.Catalog
        Private LocalRoutines As Dictionary(Of String, Boolean)
        Private LocalEnums As Dictionary(Of String, Boolean)
        Private ActiveTypes As List(Of String)
        Private RewrittenTypes As Dictionary(Of String, String)

        Public Sub New(unit As SourceUnit, knownModules As Dictionary(Of String, SourceUnit), builtins As CompilerLibrary.Catalog)
            Me.Unit = unit
            Me.KnownModules = knownModules
            Me.Builtins = builtins
            Me.LocalRoutines = New Dictionary(Of String, Boolean)()
            Me.LocalEnums = New Dictionary(Of String, Boolean)()
            Me.ActiveTypes = New List(Of String)()
            Me.RewrittenTypes = New Dictionary(Of String, String)()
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
            ' Import visibility and the module qualifier are fixed for this unit.
            ' Open type parameters can change the interpretation of a name, so
            ' only memoize successful rewrites outside template scopes.
            If Me.ActiveTypes.Count = 0 Then
                If Me.RewrittenTypes.ContainsKey(name) Then
                    Return Me.RewrittenTypes[name]
                End If
                Dim rewritten = Me.ResolveType(name, span)
                Me.RewrittenTypes.Add(name, rewritten)
                Return rewritten
            End If
            Return Me.ResolveType(name, span)
        End Function

        Private Function ResolveType(name As String, span As CompilerSyntax.SourceLocation) As String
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
            If Me.ActiveTypes.Contains(CompilerSyntax.NameKey(name)) Then
                Return name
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

        Private Sub AddTypeParameters(parameters As List(Of String), span As CompilerSyntax.SourceLocation)
            If parameters = Nothing Then
                Return
            End If
            For Each parameter In parameters
                Dim key = CompilerSyntax.NameKey(parameter)
                If Me.ActiveTypes.Contains(key) Or Me.IsBuiltinType(parameter) Or key = "CLASS" Or key = "STRUCTURE" Or key = "NEW" Then
                    CompilerSyntax.Fail(span, "Duplicate or reserved generic type parameter '" & parameter & "'.")
                End If
                Me.ActiveTypes.Add(key)
            Next parameter
        End Sub

        Private Function RewriteConstraints(constraints As Dictionary(Of String, List(Of String)), span As CompilerSyntax.SourceLocation) As Dictionary(Of String, List(Of String))
            If constraints = Nothing Then
                Return Nothing
            End If
            Dim rewritten = New Dictionary(Of String, List(Of String))()
            For Each pair In constraints
                Dim requirements = New List(Of String)()
                For Each requirement In pair.Value
                    Dim marker = CompilerSyntax.NameKey(requirement)
                    If marker = "CLASS" Then
                        requirements.Add("Class")
                    Else
                        If marker = "STRUCTURE" Then
                            requirements.Add("Structure")
                        Else
                            If marker = "NEW" Then
                                requirements.Add("New")
                            Else
                                requirements.Add(Me.RewriteType(requirement, span))
                            End If
                        End If
                    End If
                Next requirement
                rewritten.Add(pair.Key, requirements)
            Next pair
            Return rewritten
        End Function

        Private Sub RewriteTypeList(types As List(Of String), span As CompilerSyntax.SourceLocation)
            For index As Integer = 0 To types.Count - 1
                types[index] = Me.RewriteType(types[index], span)
            Next index
        End Sub

        Private Sub RewriteMemberDeclaration(member As CompilerSyntax.ClassMember)
            If member.Field <> Nothing Then
                member.Field.TypeName = Me.RewriteType(member.Field.TypeName, member.Field.Span)
            Else
                If member.Method <> Nothing Then
                    Me.RewriteRoutine(member.Method, True)
                Else
                    Dim prop = member.PropertyMember
                    prop.TypeName = Me.RewriteType(prop.TypeName, prop.Span)
                    If prop.Getter <> Nothing Then
                        Dim locals = New List(Of String)()
                        Me.AddLocal(locals, "Me")
                        Me.RewriteStatements(prop.Getter, locals)
                    End If
                    If prop.Setter <> Nothing Then
                        Dim locals = New List(Of String)()
                        Me.AddLocal(locals, "Me")
                        Me.AddLocal(locals, "Value")
                        Me.RewriteStatements(prop.Setter, locals)
                    End If
                End If
            End If
        End Sub

        Public Sub Rewrite()
            For Each declaration In Me.Unit.Tree.Classes
                Dim prior = Me.ActiveTypes
                Me.ActiveTypes = Me.ChildScope(prior)
                Me.AddTypeParameters(declaration.TypeParameters, declaration.Span)
                declaration.Name = Me.DeclareType(declaration.Name, declaration.Span)
                declaration.BaseTypeName = Me.RewriteType(declaration.BaseTypeName, declaration.Span)
                declaration.TypeConstraints = Me.RewriteConstraints(declaration.TypeConstraints, declaration.Span)
                Me.RewriteTypeList(declaration.Interfaces, declaration.Span)
                For Each member In declaration.Members
                    Me.RewriteMemberDeclaration(member)
                Next member
                Me.ActiveTypes = prior
            Next declaration
            For Each declaration In Me.Unit.Tree.Enums
                declaration.Name = Me.DeclareType(declaration.Name, declaration.Span)
            Next declaration
            For Each declaration In Me.Unit.Tree.Records
                declaration.Name = Me.DeclareType(declaration.Name, declaration.Span)
                For Each field In declaration.Fields
                    field.TypeName = Me.RewriteType(field.TypeName, field.Span)
                Next field
            Next declaration
            For Each declaration In Me.Unit.Tree.Interfaces
                Dim prior = Me.ActiveTypes
                Me.ActiveTypes = Me.ChildScope(prior)
                Me.AddTypeParameters(declaration.TypeParameters, declaration.Span)
                declaration.Name = Me.DeclareType(declaration.Name, declaration.Span)
                declaration.TypeConstraints = Me.RewriteConstraints(declaration.TypeConstraints, declaration.Span)
                Me.RewriteTypeList(declaration.BaseInterfaces, declaration.Span)
                For Each member In declaration.Members
                    Me.RewriteMemberDeclaration(member)
                Next member
                Me.ActiveTypes = prior
            Next declaration
            For Each routine In Me.Unit.Tree.Routines
                Me.RewriteRoutine(routine, False)
            Next routine
            Me.RewriteStatements(Me.Unit.Tree.Statements, New List(Of String)())
        End Sub

        Private Sub RewriteRoutine(routine As CompilerSyntax.Routine, isMember As Boolean)
            Dim prior = Me.ActiveTypes
            Me.ActiveTypes = Me.ChildScope(prior)
            Me.AddTypeParameters(routine.TypeParameters, routine.Span)
            routine.TypeConstraints = Me.RewriteConstraints(routine.TypeConstraints, routine.Span)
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
            If routine.Body <> Nothing Then
                Me.RewriteStatements(routine.Body, locals)
            End If
            Me.ActiveTypes = prior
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
            If statement.DeclaredType <> "" Then
                statement.DeclaredType = Me.RewriteType(statement.DeclaredType, statement.Span)
            End If
            If statement.Kind = "AsyncStmt" Then
                If statement.Value.Kind = "CallExpr" Then
                    Me.RewriteExpression(statement.Value, locals)
                Else
                    Me.RewriteCallee(statement.Value, locals)
                End If
                If statement.Target.Kind = "NameExpr" Then
                    statement.Target.Text = Me.Qualify(statement.Target.Text)
                Else
                    Me.RewriteExpression(statement.Target, locals)
                End If
                If statement.Limit <> Nothing Then
                    Me.RewriteExpression(statement.Limit, locals)
                End If
                Return
            End If
            If statement.Value <> Nothing Then
                Me.RewriteExpression(statement.Value, locals)
                If statement.Kind = "ExprStmt" Then
                    Me.RewriteWatchHandler(statement.Value, locals)
                End If
            End If
            If statement.Target <> Nothing Then
                Me.RewriteExpression(statement.Target, locals)
            End If
            If statement.Limit <> Nothing Then
                Me.RewriteExpression(statement.Limit, locals)
            End If
            If statement.StepValue <> Nothing Then
                Me.RewriteExpression(statement.StepValue, locals)
            End If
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
            If receiver.Kind = "NameExpr" Then
                Dim key = CompilerSyntax.NameKey(receiver.Text)
                If locals.Contains(key) Then
                    Return
                End If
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

        ' A handler given to Watch is written as an argument, but names a routine in this unit.
        ' An argument that is not a local value has no other meaning within a module.
        Private Sub RewriteWatchHandler(callNode As CompilerSyntax.Expression, locals As List(Of String))
            If callNode.Kind <> "CallExpr" Then
                Return
            End If
            If CompilerSyntax.NameKey(callNode.Left.Text) <> "WATCH" Then
                Return
            End If
            Dim position = 0
            If callNode.Left.Kind = "BuiltinNameExpr" Then
                position = 1
            End If
            If callNode.Left.Kind = "NameExpr" Or position >= callNode.Arguments.Count Then
                Return
            End If
            Dim handler = callNode.Arguments[position]
            Dim key = CompilerSyntax.NameKey(handler.Text)
            If handler.Kind = "NameExpr" And Not locals.Contains(key) And Me.LocalRoutines.ContainsKey(key) Then
                handler.Text = Me.Qualify(handler.Text)
            End If
        End Sub

        Private Sub RewriteCallee(callee As CompilerSyntax.Expression, locals As List(Of String))
            If callee.Kind = "MemberExpr" And callee.Left.Kind = "NameExpr" Then
                Dim qualifier = CompilerSyntax.NameKey(callee.Left.Text)
                If Not locals.Contains(qualifier) And Me.KnownModules.ContainsKey(qualifier) And Me.KnownModules[qualifier].Bundled Then
                    Me.RequireModule(callee.Left.Text, callee.Span)
                    callee.Text = callee.Left.Text & "." & callee.Text
                    callee.Kind = "BuiltinNameExpr"
                    callee.Left = Nothing
                    Return
                End If
            End If
            If Me.Unit.Tree.ModuleName <> "" And callee.Kind = "NameExpr" Then
                If Not Me.LocalRoutines.ContainsKey(CompilerSyntax.NameKey(callee.Text)) And Me.Builtins.HasRoutine(callee.Text) Then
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
            ' A compiled module can name a native routine without an import that the linker would see.
            If expression.Kind = "BuiltinNameExpr" And Me.Unit.Tree.ModuleName <> "" And Left(CompilerSyntax.NameKey(expression.Text), 12) = "CREDENTIALS." Then
                CompilerSyntax.Fail(expression.Span, "Only a program can use Credentials, but '" & Me.Unit.Tree.ModuleName & "' is a module.")
            End If
            If expression.Kind = "CallExpr" Then
                Me.RewriteCallee(expression.Left, locals)
                expression.Text = expression.Left.Text
                If expression.TypeArguments <> Nothing Then
                    Me.RewriteTypeList(expression.TypeArguments, expression.Span)
                End If
                For Each argument In expression.Arguments
                    Me.RewriteExpression(argument, locals)
                Next argument
                Return
            End If
            If expression.Kind = "NewExpr" Or expression.Kind = "NewArrayExpr" Or expression.Kind = "CastExpr" Then
                expression.Text = Me.RewriteType(expression.Text, expression.Span)
            End If
            If expression.Left <> Nothing Then
                Me.RewriteExpression(expression.Left, locals)
            End If
            If expression.Right <> Nothing Then
                Me.RewriteExpression(expression.Right, locals)
            End If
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
