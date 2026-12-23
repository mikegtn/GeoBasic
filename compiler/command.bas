' Non-interactive entry for the embedded compiler. One JSON line carries exact paths.
Import Compiler

Dim request = ParseJson(ReadLine())
Dim operation = JsonString(JsonGet(request, "command"))
Dim sourcePath = JsonString(JsonGet(request, "source"))
If operation = "compile" Then
    Compiler.Compile(sourcePath, JsonString(JsonGet(request, "output")))
Else
    If operation = "check" Then
        Compiler.Check(sourcePath)
    Else
        Throw "Unknown compiler command."
    End If
End If
