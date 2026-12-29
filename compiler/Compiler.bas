' Entry points for the compiler implemented in GeoBasic.
Module Compiler
    Import CompilerSyntax
    Import CompilerLinker
    Import CompilerFrontend
    Import CompilerSemantic
    Import CompilerBackend

    Sub Compile(sourcePath As String, outputPath As String)
        Dim source = FullPath(sourcePath)
        CompileWithSourceName(source, FullPath(outputPath), source)
    End Sub

    ' Keep import resolution on disk while allowing a distributed library to use a portable diagnostic name.
    Sub CompileWithSourceName(source As String, output As String, sourceName As String)
        If LCase(Right(source, 4)) <> ".bas" Then
            Throw "Compilation requires a .bas source file."
        End If
        If LCase(Right(output, 4)) <> ".blc" Then
            Throw "Compiled output must have a .blc extension."
        End If

        Dim entry = CompilerFrontend.ParseUnit(ReadText(source), sourceName)
        Dim moduleName = entry.ModuleName
        If moduleName = "" Then
            CompilerBackend.WriteProgram(LinkChecked(entry, source), output)
            Return
        End If

        ' Keep the original metadata before linking rewrites the syntax tree.
        Dim span = entry.Span
        Dim metadata As BinaryData
        Try
            metadata = BinaryUtf8(CompilerBackend.ProgramJson(entry))
        Catch
            ' Link and emission errors take precedence over a metadata error.
            CompilerBackend.CompileBodies(LinkChecked(entry, source), moduleName)
            Throw
        End Try
        Dim bodies = CompilerBackend.CompileBodies(LinkChecked(entry, source), moduleName)
        CompilerBackend.BuildModule(metadata, span, bodies).Save(output)
    End Sub

    Sub Check(sourcePath As String)
        Dim source = FullPath(sourcePath)
        Dim tree = LinkChecked(CompilerFrontend.ParseUnit(ReadText(source), source), source)
    End Sub

    Function LinkChecked(entryTree As CompilerSyntax.ProgramTree, sourcePath As String) As CompilerSyntax.ProgramTree
        Dim linker = New CompilerLinker.Linker()
        Dim tree = linker.LinkTree(entryTree, sourcePath)
        CompilerSemantic.CheckProgram(tree)
        linker.VerifyImportedModules(tree)
        Return tree
    End Function
End Module
