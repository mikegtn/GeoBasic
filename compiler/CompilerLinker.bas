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
        Dim pattern = "*"
        ' For ASCII keys, the native prefix match is a superset of the exact
        ' NameKey comparisons below. Keep the full scan for other keys and for
        ' the POSIX root and /: paths, where FileName can treat a backslash as a separator.
        If Len(directory) > 1 And Left(directory, 2) <> "/:" And InStrNotAny(key, "ABCDEFGHIJKLMNOPQRSTUVWXYZ_0123456789", 1) = 0 Then
            pattern = key & ".*"
        End If
        Dim paths As String[]
        Try
            paths = ListFiles(directory, pattern)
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
        ' Original local names remain usable after the declarations have been qualified.
        Public LocalRoutines As Dictionary(Of String, CompilerSyntax.Routine)
        Public CompiledCode As BinaryData
        Public Bundled As Boolean
        Public FilePath As String

        Public Sub New(tree As CompilerSyntax.ProgramTree)
            Me.Tree = tree
            Me.FilePath = tree.Span.SourceName
            Me.VisibleModules = New Dictionary(Of String, Boolean)()
            Me.LocalRoutines = New Dictionary(Of String, CompilerSyntax.Routine)()
            If tree.ModuleName <> "" Then
                Me.VisibleModules.Add(CompilerSyntax.NameKey(tree.ModuleName), True)
            End If
        End Sub
    End Class

    ' Names declared by the statements around an expression, which hide those of the file.
    Class LocalNames
        Private Visible As List(Of String)
        Private DeclaredHere As List(Of String)
        ' The names that mean a constant. Nothing when there are none.
        Private Values As Dictionary(Of String, CompilerSyntax.Expression)

        Public Sub New()
            Me.Visible = New List(Of String)()
            Me.DeclaredHere = New List(Of String)()
        End Sub

        Public Function Contains(key As String) As Boolean
            Return Me.Visible.Contains(key)
        End Function

        Public Function IsDeclaredHere(key As String) As Boolean
            Return Me.DeclaredHere.Contains(key)
        End Function

        Public Function HasConstants() As Boolean
            Return Me.Values <> Nothing
        End Function

        Public Function HasConstant(key As String) As Boolean
            Return Me.Values <> Nothing And Me.Values.ContainsKey(key)
        End Function

        Public Function Constant(key As String) As CompilerSyntax.Expression
            Return Me.Values[key]
        End Function

        Private Sub AddKey(key As String)
            If Not Me.Visible.Contains(key) Then
                Me.Visible.Add(key)
            End If
            Me.DeclaredHere.Add(key)
        End Sub

        Public Sub Add(name As String)
            Dim key = CompilerSyntax.NameKey(name)
            Me.AddKey(key)
            If Me.HasConstant(key) Then
                Me.Values.Remove(key)
            End If
        End Sub

        Public Sub AddConstant(name As String, value As CompilerSyntax.Expression)
            Dim key = CompilerSyntax.NameKey(name)
            Me.AddKey(key)
            If Me.Values = Nothing Then
                Me.Values = New Dictionary(Of String, CompilerSyntax.Expression)()
            End If
            Me.Values[key] = value
        End Sub

        Public Function Child() As LocalNames
            Dim result = New LocalNames()
            For Each key In Me.Visible
                result.Visible.Add(key)
            Next key
            If Me.Values <> Nothing Then
                result.Values = New Dictionary(Of String, CompilerSyntax.Expression)()
                For Each pair In Me.Values
                    result.Values.Add(pair.Key, pair.Value)
                Next pair
            End If
            Return result
        End Function
    End Class

    Const SourceParseWindow = 8
    Const MinimumParallelSourceBytes = 96 * 1024
    Const MaximumParallelSourceBytes = 2 * 1024 * 1024
    Const MinimumParallelBatchBytes = 384 * 1024

    Function SourceParseWorkers() As Integer
        Try
            Dim requested = ToInt(Environment("GEOBASIC_COMPILER_JOBS", "4"))
            If requested >= 1 And requested <= SourceParseWindow Then
                Return requested
            End If
        Catch
            ' An invalid preference falls back to the default.
        End Try
        Return 4
    End Function

    Class SourceParse
        Public Path As String
        Public SourceBytes As Integer
        Public Text As String
        Public Tree As CompilerSyntax.ProgramTree

        Public Sub New(path As String, sourceBytes As Integer)
            Me.Path = path
            Me.SourceBytes = sourceBytes
        End Sub

        Public Sub Parse()
            Try
                Me.Text = ReadText(Me.Path)
                Me.Tree = CompilerFrontend.ParseUnit(Me.Text, Me.Path)
            Catch
                Me.Tree = Nothing
            End Try
        End Sub
    End Class

    Class SourceParseBatch
        Private Files As List(Of SourceParse)
        Private Workers As Integer

        Public Sub New(files As List(Of SourceParse), workers As Integer)
            Me.Files = files
            Me.Workers = workers
            If Me.Workers > files.Count Then
                Me.Workers = files.Count
            End If
        End Sub

        Public Function Run() As SourceParseBatch
            ' A sender joins its own Async jobs before returning to Wait.
            For index As Integer = 0 To Me.Workers - 1
                Async(Me.ParseShard(index) As SourceParseBatch, Me.Completed)
            Next index
            Return Me
        End Function

        Public Function ParseShard(first As Integer) As SourceParseBatch
            For index As Integer = first To Me.Files.Count - 1 Step Me.Workers
                Me.Files[index].Parse()
            Next index
            Return Me
        End Function

        Public Sub Completed(batch As SourceParseBatch)
        End Sub
    End Class

    Class Linker
        Private Units As List(Of SourceUnit)
        Private ByPath As Dictionary(Of String, SourceUnit)
        Private ByName As Dictionary(Of String, SourceUnit)
        Private ActivePaths As Dictionary(Of String, Boolean)
        Private Prepared As Dictionary(Of String, SourceParse)
        Private Workers As Integer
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

        Private Function SpeculativeSource(declaration As CompilerSyntax.ImportDeclaration, unit As SourceUnit) As SourceParse
            Try
                Dim path = ImportPath(declaration, unit.FilePath, unit.Tree.ModuleName = "")
                If LCase(Right(path, 4)) = ".bas" Then
                    Dim size = FileSize(path)
                    If size >= MinimumParallelSourceBytes And size <= MaximumParallelSourceBytes Then
                        Return New SourceParse(path, size)
                    End If
                End If
            Catch
                ' The ordinary import walk reports any error at this edge.
            End Try
            Return Nothing
        End Function

        Private Sub PrepareSources(unit As SourceUnit, first As Integer, last As Integer)
            If last - first < 1 Then
                Return
            End If
            If Me.Workers = 0 Then
                Me.Workers = SourceParseWorkers()
            End If
            If Me.Workers = 1 Then
                Return
            End If
            Dim available = SourceParseWindow
            If Me.Prepared <> Nothing Then
                available -= Me.Prepared.Count
            End If
            If available < 2 Then
                Return
            End If
            Dim files = New List(Of SourceParse)()
            Dim selected = New Dictionary(Of String, Boolean)()
            Dim batchBytes = 0
            For index As Integer = first To last
                Dim file = Me.SpeculativeSource(unit.Tree.Imports[index], unit)
                If file <> Nothing Then
                    Dim key = PathKey(file.Path)
                    If Not Me.ByPath.ContainsKey(key) And Not selected.ContainsKey(key) And (Me.Prepared = Nothing Or Not Me.Prepared.ContainsKey(key)) Then
                        selected.Add(key, True)
                        files.Add(file)
                        batchBytes += file.SourceBytes
                        If files.Count = available Then
                            Exit For
                        End If
                    End If
                End If
            Next index
            ' Allow enough work to offset the cost of starting the worker executions.
            If files.Count < 2 Or batchBytes < MinimumParallelBatchBytes Then
                Return
            End If
            Dim batch = New SourceParseBatch(files, Me.Workers)
            Try
                Wait(batch.Run() As SourceParseBatch, batch.Completed)
            Catch
                ' A failed or timed-out batch can be parsed by the ordinary walk.
                Return
            End Try
            If Me.Prepared = Nothing Then
                Me.Prepared = New Dictionary(Of String, SourceParse)()
            End If
            For Each file In files
                If file.Tree <> Nothing Then
                    Me.Prepared.Add(PathKey(file.Path), file)
                End If
            Next file
        End Sub

        Private Sub LoadImports(unit As SourceUnit)
            Dim imports = unit.Tree.Imports
            For first As Integer = 0 To imports.Count - 1 Step SourceParseWindow
                Dim last = first + SourceParseWindow - 1
                If last >= imports.Count Then
                    last = imports.Count - 1
                End If
                Me.PrepareSources(unit, first, last)
                For index As Integer = first To last
                    Dim declaration = imports[index]
                    Dim imported = Me.LoadImport(declaration, unit.FilePath, unit.Tree.ModuleName)
                    Dim key = CompilerSyntax.NameKey(imported.Tree.ModuleName)
                    If Not unit.VisibleModules.ContainsKey(key) Then
                        unit.VisibleModules.Add(key, True)
                    End If
                Next index
            Next first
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
                Dim tree As CompilerSyntax.ProgramTree
                If Me.Prepared <> Nothing And Me.Prepared.ContainsKey(key) Then
                    Dim prepared = Me.Prepared[key]
                    Me.Prepared.Remove(key)
                    ' Keep the actual resolution and current file contents authoritative.
                    If prepared.Path = path And prepared.Text = importedSource Then
                        tree = prepared.Tree
                    End If
                End If
                If tree = Nothing Then
                    tree = CompilerFrontend.ParseUnit(importedSource, path)
                End If
                imported = New SourceUnit(tree)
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
            Me.Prepared = Nothing
            Me.Units.Add(entry)
            Dim result = New CompilerSyntax.ProgramTree(sourcePath)
            ' A module follows the modules that it imports, so their constants are known by then.
            Dim constants = New Dictionary(Of String, CompilerSyntax.Expression)()
            For Each unit In Me.Units
                Dim rewriter = New UnitLinker(unit, Me.ByName, Me.Builtins, constants)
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
        Private PendingReferences As Dictionary(Of String, CompilerSyntax.Expression)
        Private PendingClosures As Dictionary(Of String, CompilerSyntax.Expression)
        Private ClosureDepth As Integer
        Private LocalEnums As Dictionary(Of String, Boolean)
        Private ActiveTypes As List(Of String)
        Private RewrittenTypes As Dictionary(Of String, String)
        ' Values by qualified name, shared by every unit of the program.
        Private Constants As Dictionary(Of String, CompilerSyntax.Expression)

        Public Sub New(unit As SourceUnit, knownModules As Dictionary(Of String, SourceUnit), builtins As CompilerLibrary.Catalog, constants As Dictionary(Of String, CompilerSyntax.Expression))
            Me.Unit = unit
            Me.KnownModules = knownModules
            Me.Builtins = builtins
            Me.Constants = constants
            Me.LocalEnums = New Dictionary(Of String, Boolean)()
            Me.ActiveTypes = New List(Of String)()
            Me.RewrittenTypes = New Dictionary(Of String, String)()
            For Each routine In unit.Tree.Routines
                Dim key = CompilerSyntax.NameKey(routine.Name)
                If unit.LocalRoutines.ContainsKey(key) Then
                    CompilerSyntax.Fail(routine.Span, "Routine '" & routine.Name & "' is already declared.")
                End If
                unit.LocalRoutines.Add(key, routine)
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
            Dim types = "|INTEGER|DOUBLE|DECIMAL|BOOLEAN|STRING|DATETIME|DURATION|CSVTABLE|DATASNAPSHOT|DATACURSOR|JSONVALUE|EXCEPTION|HTTPRESPONSE|PROGRAMRESULT|REGEXMATCHRESULT|NOTHING|VOID|LIST|DICTIONARY|KEYVALUEPAIR|BINARYDATA|MCPSERVER|MCPTOOL|MCPPROMPT|MCPRESOURCE|INFERENCECONVERSATION|INFERENCESTREAM|MAPVIEW|MAPLAYER|UIWINDOW|UIELEMENT|UIEVENT|UICANVAS|DATABASE|DBQUERY|DBVALUE|DBEXPR|DBCOLUMN|DBTABLE|DBMIGRATION|DBWINDOW|API|"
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
                ' The generated class has no enclosing generic scope.
                If Me.ClosureDepth > 0 Then
                    CompilerSyntax.Fail(span, "An anonymous Function cannot use enclosing type parameter '" & name & "'.")
                End If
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

        Private Function CopyNames(names As List(Of String)) As List(Of String)
            Dim copy = New List(Of String)()
            For Each name In names
                copy.Add(name)
            Next name
            Return copy
        End Function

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
                    ElseIf marker = "STRUCTURE" Then
                        requirements.Add("Structure")
                    ElseIf marker = "NEW" Then
                        requirements.Add("New")
                    Else
                        requirements.Add(Me.RewriteType(requirement, span))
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
            ElseIf member.Method <> Nothing Then
                Me.RewriteRoutine(member.Method, True)
            Else
                Dim prop = member.PropertyMember
                prop.TypeName = Me.RewriteType(prop.TypeName, prop.Span)
                If prop.Getter <> Nothing Then
                    Dim locals = New LocalNames()
                    locals.Add("Me")
                    Me.RewriteStatements(prop.Getter, locals)
                End If
                If prop.Setter <> Nothing Then
                    Dim locals = New LocalNames()
                    locals.Add("Me")
                    locals.Add("Value")
                    Me.RewriteStatements(prop.Setter, locals)
                End If
            End If
        End Sub

        Public Sub Rewrite()
            Dim topLevel = New LocalNames()
            For Each declaration In Me.Unit.Tree.Constants
                Me.DeclareConstant(declaration, topLevel)
            Next declaration
            Me.RejectVariablesNamedAsConstants(Me.Unit.Tree.Statements)
            For Each declaration In Me.Unit.Tree.Classes
                Dim prior = Me.ActiveTypes
                Me.ActiveTypes = Me.CopyNames(prior)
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
                Me.ActiveTypes = Me.CopyNames(prior)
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
            Me.RewriteStatements(Me.Unit.Tree.Statements, topLevel)
            ' All signatures now have qualified types, including forward declarations.
            If Me.PendingReferences <> Nothing Then
                For Each pair In Me.PendingReferences
                    Me.Unit.Tree.Classes.Add(Me.FunctionAdapter(pair.Value))
                Next pair
            End If
            If Me.PendingClosures <> Nothing Then
                For Each pair In Me.PendingClosures
                    Me.Unit.Tree.Classes.Add(Me.ClosureAdapter(pair.Value))
                Next pair
            End If
        End Sub

        Private Sub RewriteRoutine(routine As CompilerSyntax.Routine, isMember As Boolean)
            Dim prior = Me.ActiveTypes
            Me.ActiveTypes = Me.CopyNames(prior)
            Me.AddTypeParameters(routine.TypeParameters, routine.Span)
            routine.TypeConstraints = Me.RewriteConstraints(routine.TypeConstraints, routine.Span)
            Dim locals = New LocalNames()
            If isMember Then
                locals.Add("Me")
            Else
                routine.Name = Me.Qualify(routine.Name)
            End If
            For Each parameter In routine.Parameters
                locals.Add(parameter.Name)
                parameter.TypeName = Me.RewriteType(parameter.TypeName, parameter.Span)
            Next parameter
            routine.ReturnType = Me.RewriteType(routine.ReturnType, routine.Span)
            If routine.Body <> Nothing Then
                Me.RewriteStatements(routine.Body, locals)
            End If
            Me.ActiveTypes = prior
        End Sub

        Private Sub RewriteStatements(statements As List(Of CompilerSyntax.Statement), locals As LocalNames)
            Dim index = 0
            While index < statements.Count
                Dim statement = statements[index]
                If statement.Kind = "ConstStmt" Then
                    Me.RequireNewConstant(statement, locals.IsDeclaredHere(CompilerSyntax.NameKey(statement.Name)))
                    locals.AddConstant(statement.Name, Me.ConstantValue(statement, locals))
                    statements.RemoveAt(index)
                Else
                    Me.RewriteStatement(statement, locals)
                    ' As in the checker, the initializer cannot access the variable being declared.
                    If statement.Kind = "DimStmt" Then
                        Dim key = CompilerSyntax.NameKey(statement.Name)
                        If locals.HasConstant(key) And locals.IsDeclaredHere(key) Then
                            Me.AlreadyDeclared(statement.Name, statement.Span)
                        End If
                        locals.Add(statement.Name)
                    End If
                    index += 1
                End If
            End While
        End Sub

        Private Sub AlreadyDeclared(name As String, span As CompilerSyntax.SourceLocation)
            CompilerSyntax.Fail(span, "'" & name & "' is already declared in this scope.")
        End Sub

        Private Sub RequireNewConstant(declaration As CompilerSyntax.Statement, isDeclared As Boolean)
            If isDeclared Then
                Me.AlreadyDeclared(declaration.Name, declaration.Span)
            End If
        End Sub

        Private Sub DeclareConstant(declaration As CompilerSyntax.Statement, topLevel As LocalNames)
            Dim key = CompilerSyntax.NameKey(declaration.Name)
            Dim qualified = CompilerSyntax.NameKey(Me.Qualify(declaration.Name))
            Dim isDeclared = Me.Constants.ContainsKey(qualified) Or Me.Unit.LocalRoutines.ContainsKey(key) Or Me.LocalEnums.ContainsKey(key) Or Me.Unit.VisibleModules.ContainsKey(key)
            For Each item In Me.Unit.Tree.Classes
                isDeclared = isDeclared Or CompilerSyntax.NameKey(item.Name) = key
            Next item
            For Each item In Me.Unit.Tree.Records
                isDeclared = isDeclared Or CompilerSyntax.NameKey(item.Name) = key
            Next item
            For Each item In Me.Unit.Tree.Interfaces
                isDeclared = isDeclared Or CompilerSyntax.NameKey(item.Name) = key
            Next item
            Me.RequireNewConstant(declaration, isDeclared)
            Me.Constants.Add(qualified, Me.ConstantValue(declaration, topLevel))
        End Sub

        ' A constant and a variable of the program itself share one scope, whichever is written first.
        Private Sub RejectVariablesNamedAsConstants(statements As List(Of CompilerSyntax.Statement))
            For Each statement In statements
                If statement.Kind = "DimStmt" And Me.Constants.ContainsKey(CompilerSyntax.NameKey(Me.Qualify(statement.Name))) Then
                    Me.AlreadyDeclared(statement.Name, statement.Span)
                End If
            Next statement
        End Sub

        ' Replace a name that means a constant here with its value. Any other name is left alone.
        Private Function UseConstant(expression As CompilerSyntax.Expression, locals As LocalNames) As Boolean
            If Me.Constants.Count = 0 And Not locals.HasConstants() Then
                Return False
            End If
            Dim key = CompilerSyntax.NameKey(expression.Text)
            If locals.HasConstant(key) Then
                CompilerSyntax.CopyLiteral(locals.Constant(key), expression)
                Return True
            End If
            If locals.Contains(key) Then
                Return False
            End If
            Dim qualified = CompilerSyntax.NameKey(Me.Qualify(expression.Text))
            If Not Me.Constants.ContainsKey(qualified) Then
                Return False
            End If
            CompilerSyntax.CopyLiteral(Me.Constants[qualified], expression)
            Return True
        End Function

        Private Function ConstantValue(declaration As CompilerSyntax.Statement, locals As LocalNames) As CompilerSyntax.Expression
            Me.RewriteExpression(declaration.Value, locals)
            Dim result = Me.Calculate(declaration.Value)
            If declaration.DeclaredType <> "" Then
                Dim expected = ""
                For Each candidate In Split("Integer,Double,Decimal,String,Boolean", ",")
                    If CompilerSyntax.NameKey(candidate) = CompilerSyntax.NameKey(declaration.DeclaredType) Then
                        expected = candidate
                    End If
                Next candidate
                If expected = "" Then
                    Me.InvalidConstantType(declaration.Span)
                End If
                If expected = "Double" And result.ValueType = "Integer" Then
                    result.DoubleValue = result.IntegerValue
                    result.ValueType = "Double"
                ElseIf expected = "Decimal" And result.ValueType = "Integer" Then
                    result.Text = ToStr(result.IntegerValue)
                    result.ValueType = "Decimal"
                ElseIf expected <> result.ValueType Then
                    CompilerSyntax.Fail(declaration.Value.Span, "Constant '" & declaration.Name & "' expects " & expected & ", but received " & result.ValueType & ".")
                End If
            End If
            Return result
        End Function

        Private Sub InvalidConstantType(span As CompilerSyntax.SourceLocation)
            CompilerSyntax.Fail(span, "A constant must be an Integer, Double, Decimal, String or Boolean.")
        End Sub

        ' Constants are calculated here, before type checking, so this applies the operator rules itself.
        Private Function Calculate(node As CompilerSyntax.Expression) As CompilerSyntax.Expression
            Dim result = New CompilerSyntax.Expression("LiteralExpr", node.Span)
            If node.Kind = "LiteralExpr" Then
                If node.ValueType = "Nothing" Then
                    Me.InvalidConstantType(node.Span)
                End If
                CompilerSyntax.CopyLiteral(node, result)
            ElseIf node.Kind = "UnaryExpr" Then
                Dim operand = Me.Calculate(node.Left)
                Dim isNumber = operand.ValueType = "Integer" Or operand.ValueType = "Double" Or operand.ValueType = "Decimal"
                If (node.Text = "NOT" And operand.ValueType <> "Boolean") Or (node.Text <> "NOT" And Not isNumber) Then
                    CompilerSyntax.Fail(node.Span, "Operator '" & node.Text & "' does not accept " & operand.ValueType & ".")
                End If
                CompilerSyntax.CopyLiteral(operand, result)
                If node.Text = "NOT" Then
                    result.BooleanValue = Not operand.BooleanValue
                ElseIf node.Text = "-" And operand.ValueType = "Decimal" Then
                    result.Text = ToStr(-ToDecimal(operand.Text))
                ElseIf node.Text = "-" Then
                    result.DoubleValue = -operand.DoubleValue
                    Try
                        result.IntegerValue = -operand.IntegerValue
                    Catch err
                        Me.CannotCalculate(node.Span)
                    End Try
                End If
            ElseIf node.Kind = "BinaryExpr" And InStr("|AND|OR|&|+|-|*|/|\|MOD|", "|" & node.Text & "|") > 0 Then
                Me.CalculateBinary(node.Text, Me.Calculate(node.Left), Me.Calculate(node.Right), result)
            Else
                CompilerSyntax.Fail(node.Span, "A constant's value can use only literals, constants declared before it and the operators + - * / \ Mod & And Or Not.")
            End If
            Return result
        End Function

        Private Sub CannotCalculate(span As CompilerSyntax.SourceLocation)
            CompilerSyntax.Fail(span, "The value of this constant cannot be calculated, because it divides by zero or is out of range.")
        End Sub

        Private Sub CalculateBinary(op As String, first As CompilerSyntax.Expression, second As CompilerSyntax.Expression, result As CompilerSyntax.Expression)
            Dim integers = first.ValueType = "Integer" And second.ValueType = "Integer"
            If op = "AND" Or op = "OR" Then
                Me.RequireOperands(op, first, second, "Boolean", result.Span)
                result.ValueType = "Boolean"
                If op = "AND" Then
                    result.BooleanValue = first.BooleanValue And second.BooleanValue
                Else
                    result.BooleanValue = first.BooleanValue Or second.BooleanValue
                End If
                Return
            End If
            If op = "&" Then
                Me.RequireOperands(op, first, second, "String", result.Span)
                result.ValueType = "String"
                result.Text = first.Text & second.Text
                Return
            End If
            If op = "\" Or op = "MOD" Then
                Me.RequireOperands(op, first, second, "Integer", result.Span)
            ElseIf first.ValueType = "Decimal" Or second.ValueType = "Decimal" Then
                If (first.ValueType <> "Decimal" And first.ValueType <> "Integer") Or (second.ValueType <> "Decimal" And second.ValueType <> "Integer") Then
                    Me.RejectOperands(op, first, second, result.Span)
                End If
                result.ValueType = "Decimal"
                Try
                    result.Text = ToStr(Me.CalculateDecimal(op, Me.AsDecimal(first), Me.AsDecimal(second)))
                Catch err
                    Me.CannotCalculate(result.Span)
                End Try
                Return
            ElseIf Not integers Then
                Me.RequireNumbers(op, first, second, result.Span)
            End If

            result.ValueType = "Double"
            If integers And op <> "/" Then
                result.ValueType = "Integer"
            End If
            Try
                If result.ValueType = "Integer" Then
                    result.IntegerValue = Me.CalculateInteger(op, first.IntegerValue, second.IntegerValue)
                Else
                    result.DoubleValue = Me.CalculateDouble(op, Me.AsDouble(first), Me.AsDouble(second))
                End If
            Catch err
                Me.CannotCalculate(result.Span)
            End Try
            ' Compiled programs store only finite numbers. Only for those is the difference zero.
            If Not (result.DoubleValue - result.DoubleValue = 0.0) Then
                Me.CannotCalculate(result.Span)
            End If
        End Sub

        Private Sub RequireOperands(op As String, first As CompilerSyntax.Expression, second As CompilerSyntax.Expression, expected As String, span As CompilerSyntax.SourceLocation)
            If first.ValueType <> expected Or second.ValueType <> expected Then
                Me.RejectOperands(op, first, second, span)
            End If
        End Sub

        Private Sub RequireNumbers(op As String, first As CompilerSyntax.Expression, second As CompilerSyntax.Expression, span As CompilerSyntax.SourceLocation)
            If InStr("|Integer|Double|", "|" & first.ValueType & "|") = 0 Or InStr("|Integer|Double|", "|" & second.ValueType & "|") = 0 Then
                Me.RejectOperands(op, first, second, span)
            End If
        End Sub

        Private Sub RejectOperands(op As String, first As CompilerSyntax.Expression, second As CompilerSyntax.Expression, span As CompilerSyntax.SourceLocation)
            CompilerSyntax.Fail(span, "Operator '" & op & "' does not accept " & first.ValueType & " and " & second.ValueType & ".")
        End Sub

        Private Function AsDecimal(literal As CompilerSyntax.Expression) As Decimal
            If literal.ValueType = "Integer" Then
                Return ToDecimal(literal.IntegerValue)
            End If
            Return ToDecimal(literal.Text)
        End Function

        Private Function CalculateDecimal(op As String, first As Decimal, second As Decimal) As Decimal
            If op = "+" Then
                Return first + second
            ElseIf op = "-" Then
                Return first - second
            ElseIf op = "*" Then
                Return first * second
            Else
                Return first / second
            End If
        End Function

        Private Function AsDouble(literal As CompilerSyntax.Expression) As Double
            If literal.ValueType = "Integer" Then
                Return literal.IntegerValue
            End If
            Return literal.DoubleValue
        End Function

        Private Function CalculateInteger(op As String, first As Integer, second As Integer) As Integer
            If op = "+" Then
                Return first + second
            ElseIf op = "-" Then
                Return first - second
            ElseIf op = "*" Then
                Return first * second
            ElseIf op = "\" Then
                Return first \ second
            Else
                Return first Mod second
            End If
        End Function

        Private Function CalculateDouble(op As String, first As Double, second As Double) As Double
            If op = "+" Then
                Return first + second
            ElseIf op = "-" Then
                Return first - second
            ElseIf op = "*" Then
                Return first * second
            Else
                Return first / second
            End If
        End Function

        ' A target is a name, member or element, so only a constant becomes a literal.
        Private Sub RewriteTarget(target As CompilerSyntax.Expression, locals As LocalNames)
            Dim name = target.Text
            If target.Kind = "MemberExpr" And target.Left.Kind = "NameExpr" Then
                name = target.Left.Text & "." & name
            End If
            Me.RewriteExpression(target, locals)
            If target.Kind = "LiteralExpr" Then
                Me.AssignedConstant(name, target.Span)
            End If
        End Sub

        Private Sub AssignedConstant(name As String, span As CompilerSyntax.SourceLocation)
            CompilerSyntax.Fail(span, "Cannot assign to constant '" & name & "'.")
        End Sub

        Private Sub RewriteStatement(statement As CompilerSyntax.Statement, locals As LocalNames)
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
                    Me.CheckReceiver(statement.Target)
                    statement.Target.Text = Me.Qualify(statement.Target.Text)
                Else
                    Me.RewriteExpression(statement.Target, locals)
                End If
                If statement.Limit <> Nothing Then
                    Me.RewriteExpression(statement.Limit, locals)
                End If
                Return
            End If
            If statement.Kind = "AssignStmt" Then
                Me.RewriteTarget(statement.Target, locals)
            ElseIf statement.Kind = "ForStmt" And statement.DeclaredType = "" Then
                Dim counter = New CompilerSyntax.Expression("NameExpr", statement.Span)
                counter.Text = statement.Name
                If Me.UseConstant(counter, locals) Then
                    Me.AssignedConstant(statement.Name, statement.Span)
                End If
            End If
            If statement.Value <> Nothing Then
                Me.RewriteExpression(statement.Value, locals)
                If statement.Kind = "ExprStmt" Then
                    Me.RewriteWatchHandler(statement.Value, locals)
                End If
            End If
            If statement.Limit <> Nothing Then
                Me.RewriteExpression(statement.Limit, locals)
            End If
            If statement.StepValue <> Nothing Then
                Me.RewriteExpression(statement.StepValue, locals)
            End If
            If statement.Body <> Nothing Then
                Dim scope = locals.Child()
                If statement.Kind = "ForEachStmt" Or (statement.Kind = "ForStmt" And statement.DeclaredType <> "") Then
                    scope.Add(statement.Name)
                End If
                Me.RewriteStatements(statement.Body, scope)
            End If
            If statement.ElseBody <> Nothing Then
                Me.RewriteStatements(statement.ElseBody, locals.Child())
            End If
            If statement.CatchBody <> Nothing Then
                Dim scope = locals.Child()
                If statement.CatchName <> "" Then
                    scope.Add(statement.CatchName)
                End If
                Me.RewriteStatements(statement.CatchBody, scope)
            End If
            If statement.FinallyBody <> Nothing Then
                Me.RewriteStatements(statement.FinallyBody, locals.Child())
            End If
        End Sub

        ' Check the source receiver before qualifying names, including in a compiled module.
        Private Sub CheckReceiver(node As CompilerSyntax.Expression)
            If Me.ClosureDepth > 0 And (node.Kind = "BaseExpr" Or (node.Kind = "NameExpr" And CompilerSyntax.NameKey(node.Text) = "ME")) Then
                CompilerSyntax.Fail(node.Span, "An anonymous Function cannot use Me or MyBase.")
            End If
        End Sub

        Private Sub RewriteMember(expression As CompilerSyntax.Expression, locals As LocalNames)
            Dim receiver = expression.Left
            If receiver.Kind = "NameExpr" Then
                Me.CheckReceiver(receiver)
                If Me.UseConstant(receiver, locals) Then
                    Return
                End If
                Dim key = CompilerSyntax.NameKey(receiver.Text)
                If locals.Contains(key) Then
                    Return
                End If
                If Me.Unit.VisibleModules.ContainsKey(key) Then
                    Dim qualified = key & "." & CompilerSyntax.NameKey(expression.Text)
                    If Me.Constants.ContainsKey(qualified) Then
                        CompilerSyntax.CopyLiteral(Me.Constants[qualified], expression)
                        expression.Left = Nothing
                        Return
                    End If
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
        Private Sub RewriteWatchHandler(callNode As CompilerSyntax.Expression, locals As LocalNames)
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
            If handler.Kind = "NameExpr" And Not locals.Contains(key) And Me.Unit.LocalRoutines.ContainsKey(key) Then
                handler.Text = Me.Qualify(handler.Text)
            End If
        End Sub

        Private Sub RewriteCallee(callee As CompilerSyntax.Expression, locals As LocalNames)
            Me.CheckReceiver(callee)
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
                If Not Me.Unit.LocalRoutines.ContainsKey(CompilerSyntax.NameKey(callee.Text)) And Me.Builtins.HasRoutine(callee.Text) Then
                    callee.Kind = "BuiltinNameExpr"
                Else
                    callee.Text = Me.Qualify(callee.Text)
                End If
                Return
            End If
            ' A routine can have the name of a local constant, as it can have that of a variable.
            If callee.Kind <> "NameExpr" Then
                Me.RewriteExpression(callee, locals)
                If callee.Kind = "LiteralExpr" Then
                    CompilerSyntax.Fail(callee.Span, "Only a routine or method can be called.")
                End If
            End If
        End Sub

        Private Sub ConstructAdapter(expression As CompilerSyntax.Expression, adapter As String, typeName As String)
            expression.Kind = "CastExpr"
            expression.Text = typeName
            expression.Left = New CompilerSyntax.Expression("NewExpr", expression.Span)
            expression.Left.Text = adapter
            expression.Left.Arguments = New List(Of CompilerSyntax.Expression)()
        End Sub

        Private Sub RewriteFunctionReference(expression As CompilerSyntax.Expression, locals As LocalNames)
            Dim target = expression.ReferenceTarget
            Dim separator = InStr(target, ".")
            If separator = 0 Then
                target = Me.Qualify(target)
            Else
                Dim qualifier = Left(target, separator - 1)
                If locals.Contains(CompilerSyntax.NameKey(qualifier)) Then
                    CompilerSyntax.Fail(expression.Span, "AddressOf requires a named non-generic Function, found '" & target & "'.")
                End If
                Me.RequireModule(qualifier, expression.Span)
            End If
            If Me.ActiveTypes.Contains(CompilerSyntax.NameKey(expression.Text)) Then
                CompilerSyntax.Fail(expression.Span, "AddressOf requires a delegate signature, found '" & expression.Text & "'.")
            End If
            Dim typeName = Me.RewriteType(expression.Text, expression.Span)

            ' Each evaluation constructs a fresh object, sharing only its generated class.
            Dim adapter = Me.Qualify("$ref$" & Replace(target, ".", "#") & "$" & Replace(typeName, ".", "#"))
            expression.ReferenceTarget = target
            Me.ConstructAdapter(expression, adapter, typeName)
            If Me.PendingReferences = Nothing Then
                Me.PendingReferences = New Dictionary(Of String, CompilerSyntax.Expression)()
            End If
            Dim key = CompilerSyntax.NameKey(adapter)
            If Not Me.PendingReferences.ContainsKey(key) Then
                Me.PendingReferences.Add(key, expression)
            End If
        End Sub

        Private Sub RewriteClosure(expression As CompilerSyntax.Expression, locals As LocalNames)
            Dim span = expression.Span
            If Me.ActiveTypes.Contains(CompilerSyntax.NameKey(expression.Text)) Then
                CompilerSyntax.Fail(span, "Anonymous Function requires a delegate signature, found '" & expression.Text & "'.")
            End If
            Dim typeName = Me.RewriteType(expression.Text, span)

            ' Only the listed names cross into the body. Ordinary file-level names still resolve.
            Dim scope = New LocalNames()
            For Each name In expression.Closure.Parameters
                If scope.Contains(CompilerSyntax.NameKey(name)) Then
                    CompilerSyntax.Fail(span, "Duplicate closure parameter '" & name & "'.")
                End If
                scope.Add(name)
            Next name
            Dim scalars = "|INTEGER|INTEGER?|DOUBLE|DECIMAL|DECIMAL?|STRING|STRING?|BOOLEAN|DATETIME|DURATION|"
            For Each capture In expression.Closure.Captures
                Dim key = CompilerSyntax.NameKey(capture.Name)
                If scope.Contains(key) Then
                    CompilerSyntax.Fail(capture.Span, "Duplicate closure parameter or capture '" & capture.Name & "'.")
                End If
                If Not locals.Contains(key) Or locals.HasConstant(key) Or key = "ME" Then
                    CompilerSyntax.Fail(capture.Span, "Closure capture '" & capture.Name & "' requires a visible variable or parameter.")
                End If
                If InStr(scalars, "|" & CompilerSyntax.NameKey(capture.TypeName) & "|") = 0 Then
                    CompilerSyntax.Fail(capture.Span, "Closure capture '" & capture.Name & "' requires a scalar type.")
                End If
                scope.Add(capture.Name)
            Next capture

            ' Reserve the name before visiting any nested closures.
            If Me.PendingClosures = Nothing Then
                Me.PendingClosures = New Dictionary(Of String, CompilerSyntax.Expression)()
            End If
            Dim stem = Me.Qualify(CompilerSyntax.ClosureClassPrefix & ToStr(span.Line) & "$" & ToStr(span.Column))
            Dim adapter = stem
            Dim suffix = 1
            While Me.PendingClosures.ContainsKey(adapter)
                adapter = stem & "$" & ToStr(suffix)
                suffix += 1
            End While
            Me.PendingClosures.Add(adapter, expression)
            Me.ConstructAdapter(expression, adapter, typeName)
            For Each capture In expression.Closure.Captures
                Dim argument = New CompilerSyntax.Expression("NameExpr", capture.Span)
                argument.Text = capture.Name
                expression.Left.Arguments.Add(argument)
            Next capture
            Me.ClosureDepth += 1
            Try
                Me.RewriteStatements(expression.Closure.Body, scope)
            Finally
                Me.ClosureDepth -= 1
            End Try
        End Sub

        Private Function ReferenceOwner(name As String) As SourceUnit
            Dim separator = InStr(name, ".")
            If separator = 0 Then
                Return Me.Unit
            End If
            Return Me.KnownModules[CompilerSyntax.NameKey(Left(name, separator - 1))]
        End Function

        Private Function DelegateSignature(typeName As String) As CompilerSyntax.Routine
            Dim key = CompilerSyntax.NameKey(typeName)
            For Each contract In Me.ReferenceOwner(typeName).Tree.Interfaces
                If CompilerSyntax.NameKey(contract.Name) = key And contract.TypeParameters = Nothing And contract.BaseInterfaces.Count = 0 And contract.Members.Count = 1 Then
                    Dim method = contract.Members[0].Method
                    If method <> Nothing And CompilerSyntax.NameKey(method.Name) = "INVOKE" And method.TypeParameters = Nothing And method.ReturnType <> "" Then
                        Return method
                    End If
                End If
            Next contract
            Return Nothing
        End Function

        Private Function SignatureMatches(routine As CompilerSyntax.Routine, signature As CompilerSyntax.Routine) As Boolean
            If routine.Parameters.Count <> signature.Parameters.Count Or CompilerSyntax.NameKey(routine.ReturnType) <> CompilerSyntax.NameKey(signature.ReturnType) Then
                Return False
            End If
            For index As Integer = 0 To routine.Parameters.Count - 1
                If CompilerSyntax.NameKey(routine.Parameters[index].TypeName) <> CompilerSyntax.NameKey(signature.Parameters[index].TypeName) Then
                    Return False
                End If
            Next index
            Return True
        End Function

        Private Function FunctionAdapter(reference As CompilerSyntax.Expression) As CompilerSyntax.ClassDeclaration
            Dim span = reference.Span
            Dim target = reference.ReferenceTarget
            Dim routines = Me.ReferenceOwner(target).LocalRoutines
            Dim key = CompilerSyntax.NameKey(Right(target, Len(target) - InStr(target, ".")))
            If Not routines.ContainsKey(key) Or routines[key].TypeParameters <> Nothing Or routines[key].ReturnType = "" Then
                CompilerSyntax.Fail(span, "AddressOf requires a named non-generic Function, found '" & target & "'.")
            End If
            Dim routine = routines[key]
            Dim signature = Me.DelegateSignature(reference.Text)
            If signature = Nothing Then
                CompilerSyntax.Fail(span, "AddressOf requires a delegate signature, found '" & reference.Text & "'.")
            End If
            If Not Me.SignatureMatches(routine, signature) Then
                CompilerSyntax.Fail(span, "Function '" & target & "' does not match delegate signature '" & reference.Text & "'.")
            End If

            Dim invoke = New CompilerSyntax.Routine("Invoke", span)
            invoke.ReturnType = routine.ReturnType
            Dim call = New CompilerSyntax.Expression("CallExpr", span)
            call.Left = New CompilerSyntax.Expression("NameExpr", span)
            call.Left.Text = target
            call.Text = target
            call.Arguments = New List(Of CompilerSyntax.Expression)()
            For Each parameter In routine.Parameters
                invoke.Parameters.Add(New CompilerSyntax.Parameter(parameter.Name, parameter.TypeName, span))
                Dim argument = New CompilerSyntax.Expression("NameExpr", span)
                argument.Text = parameter.Name
                call.Arguments.Add(argument)
            Next parameter
            Dim result = New CompilerSyntax.Statement("ReturnStmt", span)
            result.Value = call
            invoke.Body.Add(result)
            Dim member = New CompilerSyntax.ClassMember()
            member.Method = invoke
            Dim adapter = New CompilerSyntax.ClassDeclaration(reference.Left.Text, span)
            adapter.Interfaces.Add(reference.Text)
            adapter.Members.Add(member)
            Return adapter
        End Function

        Private Function CaptureField(capture As CompilerSyntax.Parameter) As CompilerSyntax.Expression
            Dim member = New CompilerSyntax.Expression("MemberExpr", capture.Span)
            member.Left = New CompilerSyntax.Expression("NameExpr", capture.Span)
            member.Left.Text = "Me"
            member.Text = CompilerSyntax.CaptureFieldPrefix & capture.Name
            Return member
        End Function

        Private Function ClosureAdapter(reference As CompilerSyntax.Expression) As CompilerSyntax.ClassDeclaration
            Dim span = reference.Span
            Dim closure = reference.Closure
            Dim signature = Me.DelegateSignature(reference.Text)
            If signature = Nothing Then
                CompilerSyntax.Fail(span, "Anonymous Function requires a delegate signature, found '" & reference.Text & "'.")
            End If
            If closure.Parameters.Count <> signature.Parameters.Count Then
                Dim noun = " parameters"
                If signature.Parameters.Count = 1 Then
                    noun = " parameter"
                End If
                CompilerSyntax.Fail(span, "Anonymous Function expects " & ToStr(signature.Parameters.Count) & noun & " for delegate signature '" & reference.Text & "', but received " & ToStr(closure.Parameters.Count) & ".")
            End If

            Dim adapter = New CompilerSyntax.ClassDeclaration(reference.Left.Text, span)
            adapter.Interfaces.Add(reference.Text)
            Dim constructor = New CompilerSyntax.ClassMember()
            constructor.Method = New CompilerSyntax.Routine("New", span)
            constructor.Method.Parameters = closure.Captures
            Dim invoke = New CompilerSyntax.ClassMember()
            invoke.Method = New CompilerSyntax.Routine("Invoke", span)
            invoke.Method.ReturnType = signature.ReturnType
            For index As Integer = 0 To closure.Parameters.Count - 1
                invoke.Method.Parameters.Add(New CompilerSyntax.Parameter(closure.Parameters[index], signature.Parameters[index].TypeName, span))
            Next index

            ' The constructor copies each value once. Invoke reads it into a read-only local.
            For Each capture In closure.Captures
                Dim member = New CompilerSyntax.ClassMember()
                member.Field = New CompilerSyntax.FieldDeclaration(CompilerSyntax.CaptureFieldPrefix & capture.Name, capture.TypeName, 1, capture.Span)
                adapter.Members.Add(member)
                Dim assignment = New CompilerSyntax.Statement("AssignStmt", capture.Span)
                assignment.Target = Me.CaptureField(capture)
                assignment.Value = New CompilerSyntax.Expression("NameExpr", capture.Span)
                assignment.Value.Text = capture.Name
                constructor.Method.Body.Add(assignment)
                Dim local = New CompilerSyntax.Statement("DimStmt", capture.Span)
                local.Name = capture.Name
                local.DeclaredType = capture.TypeName
                local.Value = Me.CaptureField(capture)
                invoke.Method.Body.Add(local)
            Next capture
            For Each statement In closure.Body
                invoke.Method.Body.Add(statement)
            Next statement
            adapter.Members.Add(constructor)
            adapter.Members.Add(invoke)
            Return adapter
        End Function

        Private Sub RewriteExpression(expression As CompilerSyntax.Expression, locals As LocalNames)
            If expression = Nothing Then
                Return
            End If
            If Me.ClosureDepth > 0 Then
                Me.CheckReceiver(expression)
            End If
            If expression.Kind = "MemberExpr" Then
                Me.RewriteMember(expression, locals)
                Return
            End If
            If expression.Kind = "NameExpr" Then
                Me.UseConstant(expression, locals)
                Return
            End If
            If expression.Kind = "FunctionRefExpr" Then
                Me.RewriteFunctionReference(expression, locals)
                Return
            End If
            If expression.Kind = "ClosureExpr" Then
                Me.RewriteClosure(expression, locals)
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
