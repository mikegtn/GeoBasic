using GeoBasic.Core;

internal static class StringNativeTests
{
    public static void ExecutionParity()
    {
        var span = new SourceSpan(1, 1) { SourceName = "compact-string.bas" };
        var compact = CollectionLibrary.Split("a||b|", "|", span);
        var first = compact.ElementAt(0, span);
        compact.AssignVmValueAt(0, VmValue.FromObject("one"));
        if (first.Value is not "one" || !ReferenceEquals(first, compact.ElementAt(0, span)))
            throw new InvalidOperationException("String array lost element address identity.");
        first.Assign("two");
        if (compact.ReadVmValueAt(0).ToObject() is not "two" ||
            CollectionLibrary.Join("Join", compact, ";", span) != "two;;b;")
            throw new InvalidOperationException("String array lost compact writes or empty substrings.");

        const string source = """
            Function Measure(value As String) As Integer
                Dim empty As String
                Dim parts = Split(Trim(value), ",")
                parts[0] = UCase(parts[0])
                Dim joined = Join(parts, "|") & empty & ToStr(42)
                If parts[1] = "" And joined > "A" Then
                    Return Len(joined) + InStr(joined, "|") + Len(Mid(joined, 2, 1))
                End If
                Return 0
            End Function
            Print Measure(" a,,B ")
            """;
        var syntax = Parser.Parse(source);
        TypeChecker.Check(syntax);
        if (System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported &&
            System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeCompiled)
        {
            var block = NativeBlock.TryCompileRoutine(syntax.Routines.Single(), _ => null, StandardLibrary.IsBuiltIn) ??
                throw new InvalidOperationException("Expected native string and String[] routine.");
            var context = new NativeBlockContext([new Cell("String", " a,,B ")], [], block.Locations);
            if (!block.TryInvoke(context, out var result) || !context.Entered || result.IntegerValue != 9)
                throw new InvalidOperationException("Native string routine returned an incorrect checksum.");
        }
        Verify(source, "9");
        Verify("""
            Function Trim(value As String) As String
                Return value & "custom"
            End Function
            Function Shadow(value As String) As String
                Return Trim(value)
            End Function
            Print Shadow("prefix")
            """, "prefixcustom");
        Verify("""
            Dim index As Integer = 0
            Dim text As String = "x"
            Try
                While index < 2
                    text = text & ToStr(index)
                    index = index + 1
                    Dim invalid = Mid(text, 0, 1)
                End While
            Catch problem
                Print problem.Message
                Print problem.Line
                Print text
                Print index
            End Try
            """, "Mid start position must be at least 1.\n7\nx0\n1");
        Verify("""
            Function Bad(parts As String[]) As String
                Return Join(parts, "|")
            End Function
            Dim parts As String[]
            Try
                Print Bad(parts)
            Catch problem
                Print problem.Message
                Print problem.Line
            End Try
            """, "'Join' cannot operate on an array that is Nothing.\n2");
        Verify("""
            Function BadSplit() As String[]
                Return Split("ab", "")
            End Function
            Try
                Dim parts = BadSplit()
            Catch problem
                Print problem.Message
                Print problem.Line
            End Try
            """, "Split requires a nonempty separator.\n2");
        Verify("""
            Function Make() As String[]
                Dim words = New String[3]
                words[1] = "b"
                Return words
            End Function
            Dim words = Make()
            Dim alias = words
            alias[2] = "c"
            Print Join(words, ":")
            Dim copied = ArrayCopy(words)
            copied[1] = "z"
            Print Join(copied, ":")
            Print Join(words, ":")
            """, ":b:c\n:z:c\n:b:c");
    }

    private static void Verify(string source, string expected)
    {
        var directory = Directory.CreateTempSubdirectory("geobasic-native-string-");
        try
        {
            string path = Path.Combine(directory.FullName, "main.bas");
            string compiled = Path.ChangeExtension(path, ".blc");
            File.WriteAllText(path, source);
            BasicEngine.CompileFile(path, compiled);
            foreach (string input in new[] { path, compiled })
            {
                using var output = new StringWriter();
                BasicEngine.RunFile(input, output);
                string actual = output.ToString().ReplaceLineEndings("\n").TrimEnd('\n');
                if (actual != expected)
                    throw new InvalidOperationException($"{Path.GetExtension(input)} expected:\n{expected}\nactual:\n{actual}");
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
