' Entry points for the compiler implemented in GeoBasic.
Module Compiler
    Import CompilerSyntax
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

        Dim tokens = New CompilerFrontend.Lexer(ReadText(source), source).Scan()
        Dim rawTree = New CompilerFrontend.Parser(tokens).ParseProgram(source)
        Dim linkedEntry = rawTree
        If rawTree.ModuleName <> "" Then
            ' A fresh parser reuses the tokens and builds an independent tree for linking.
            linkedEntry = New CompilerFrontend.Parser(tokens).ParseProgram(source)
        End If
        tokens = Nothing
        Dim tree = LinkChecked(linkedEntry, source)
        If rawTree.ModuleName = "" Then
            CompilerBackend.WriteProgram(tree, output)
        Else
            CompilerBackend.BuildModule(rawTree, tree).Save(output)
        End If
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
