' Entry points for the compiler implemented in GeoBasic.
Module Compiler
    Import CompilerFrontend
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

        Dim tree = CompilerFrontend.ParseAndCheck(ReadText(source), source)
        CompilerBackend.WriteProgram(tree, output)
    End Sub
End Module
