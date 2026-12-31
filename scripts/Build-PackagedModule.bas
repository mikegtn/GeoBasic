' Keep the build machine's directory out of the library and applications that import it.
Import "../compiler/Compiler.bas"

Dim paths = Arguments()
Compiler.CompileWithSourceName(FullPath(paths[0]), FullPath(paths[1]), FileName(paths[0]))
