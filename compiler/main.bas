' The compiler reads the source and destination paths from standard input.
' An empty destination selects a .blc file alongside the source.
Import Compiler

Print "GeoBasic compiler (milestone 43 development)"
Print "Source file (.bas):"
Dim sourcePath = Trim(ReadLine())
If LCase(Right(sourcePath, 4)) <> ".bas" Then
    Throw "Choose a .bas source file."
End If

Print "Bytecode output (.blc, or blank for the default):"
Dim outputPath = Trim(ReadLine())
If outputPath = "" Then
    outputPath = Left(sourcePath, Len(sourcePath) - 4) & ".blc"
End If

Compiler.Compile(sourcePath, outputPath)
Print "Compiled " & FullPath(outputPath)
