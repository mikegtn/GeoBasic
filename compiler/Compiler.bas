' Entry points for the compiler implemented in GeoBasic.
Module Compiler
    Import CompilerLinker
    Import CompilerFrontend
    Import CompilerSemantic
    Import CompilerBackend

    Sub Compile(sourcePath As String, outputPath As String)
        Dim source = FullPath(sourcePath)
        Dim output = FullPath(outputPath)

        If LCase(Right(source, 4)) <> ".bas" Then
            Throw "Compilation requires a .bas source file."
        End If
        If LCase(Right(output, 4)) <> ".blc" Then
            Throw "Compiled output must have a .blc extension."
        End If

        Dim sourceText = ReadText(source)
        Dim rawTree = CompilerFrontend.ParseUnit(sourceText, source)
        Dim linkedEntry = rawTree
        If rawTree.ModuleName <> "" Then
            ' Preserve the module's original metadata while linking a separate tree.
            linkedEntry = CompilerFrontend.ParseUnit(sourceText, source)
        End If
        Dim linker = New CompilerLinker.Linker()
        Dim tree = linker.LinkTree(linkedEntry, source)
        CompilerSemantic.CheckProgram(tree)
        linker.VerifyImportedModules(tree)
        If rawTree.ModuleName = "" Then
            CompilerBackend.WriteProgram(tree, output)
        Else
            CompilerBackend.BuildModule(rawTree, tree).Save(output)
        End If
    End Sub
End Module
