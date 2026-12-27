using GeoBasic.Core;
using System.Collections;
using System.Reflection;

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
            Function FindParts(text As String, search As String) As Integer
                Return InStr(text, "é") * 1000 + InStr(text, "E") * 100 + InStr(text, search) * 10 + InStr(text, "")
            End Function
            Function FindSplit(text As String, search As String) As Integer
                Dim parts = Split(text, "|")
                Return InStr(parts[0], "é") * 1000 + InStr(parts[0], "E") * 100 + InStr(parts[0], search) * 10 + InStr(parts[0], "")
            End Function
            Print FindParts("aéé", "éé")
            Print FindSplit("aéé|other", "éé")
            Print FindParts("", "x")
            Print FindSplit("|other", "x")
            """, "2021\n2021\n1\n1");
        Verify("""
            Function InStr(text As String, search As String) As Integer
                Return 77
            End Function
            Function FindLiteral(text As String) As Integer
                Return InStr(text, "x")
            End Function
            Print FindLiteral("x")
            """, "77");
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
        DirectExecutionParity();
        DirectShadowingAndFaults();
        CharacterPrimitiveParity();
    }

    internal static void CharacterPrimitiveParity()
    {
        var span = new SourceSpan(2, 4) { SourceName = "characters.bas" };
        MidSlices(span);
        (string Name, object?[] Arguments)[] cases =
        [
            ("CharCode", ["λ"]), ("CharCode", ["\ud83d"]),
            ("CharFromCode", [0L]), ("CharFromCode", [65535L]),
            ("CharIsLetter", ["λ"]), ("CharIsLetter", ["٣"]),
            ("CharIsDigit", ["٣"]), ("CharIsDigit", ["λ"]),
            ("CharIsWhitespace", ["\u00a0"]), ("CharIsWhitespace", ["x"]),
            ("InStrAny", ["a😀b", "\ude00", 1L]),
            ("InStrAny", ["abc", "", 1L]), ("InStrAny", ["abc", "a", 4L]),
            ("InStrNotAny", ["a😀b", "a\ud83d", 1L]), ("InStrNotAny", ["abc", "", 2L]),
            ("InStrNotAny", ["abc", "cba", 1L]), ("InStrNotAny", ["abc", "b", 4L])
        ];
        foreach (var (name, arguments) in cases)
        {
            var expected = StandardLibrary.Invoke(name, arguments, span, TextReader.Null);
            if (!StandardLibrary.TryInvokeStringBuiltin(name, arguments.Select(VmValue.FromObject).ToArray(), span, out var actual) ||
                !Equals(actual.ToObject(), expected))
                throw new InvalidOperationException($"Expected an equivalent VM fast path for {name}.");
        }

        (string Name, object?[] Arguments)[] invalid =
        [
            ("CharCode", ["😀"]), ("CharFromCode", [-1L]), ("CharFromCode", [65536L]),
            ("CharIsLetter", [""]), ("CharIsDigit", ["xx"]), ("CharIsWhitespace", ["  "]),
            ("InStrAny", ["abc", "a", 0L]), ("InStrNotAny", ["abc", "a", 0L])
        ];
        foreach (var (name, arguments) in invalid)
        {
            var expected = Fault(() => StandardLibrary.Invoke(name, arguments, span, TextReader.Null));
            var actual = Fault(() => StandardLibrary.TryInvokeStringBuiltin(name, arguments.Select(VmValue.FromObject).ToArray(), span, out _));
            if (expected.Message != actual.Message || expected.Span != actual.Span)
                throw new InvalidOperationException($"VM fast path changed the diagnostic for {name}.");
        }

        const string source = """
            Function Measure(value As String, code As Integer) As Integer
                Dim words = New String[1]
                words[0] = CharFromCode(code)
                Dim checksum = words[0].CharCode()
                If value.CharIsLetter() Then
                    checksum = checksum + 1
                End If
                If CharIsDigit(value) Then
                    checksum = checksum + 2
                End If
                If CharIsWhitespace(value) Then
                    checksum = checksum + 4
                End If
                Dim text = "λ٣ 😀"
                Return checksum + text.InStrAny(value, 1) * 10 + text.InStrNotAny(value, 1) * 100
            End Function
            Print Measure("λ", 955)
            Print Measure("٣", 51)
            Print Measure(" ", 160)
            Print Measure(CharFromCode(56832), 65535)
            Try
                Print Measure("", 65)
            Catch problem
                Print problem.Message
                Print problem.Line
            End Try
            Try
                Print Measure("x", -1)
            Catch problem
                Print problem.Message
                Print problem.Line
            End Try
            """;
        const string expectedOutput = "1166\n173\n294\n65685\nExpected a String containing exactly one UTF-16 code unit.\n5\nCharFromCode expects an Integer between 0 and 65535.\n3";
        Verify(source, expectedOutput);
        Verify("""
            Function CharCode(text As String) As Integer
                Return 77
            End Function
            Function Work(text As String) As Integer
                Dim values = New String[1]
                values[0] = text
                Return CharCode(values[0])
            End Function
            Print Work("λ")
            """, "77");

        const string objectSource = """
            Class Classifier
                Public Function Code(value As String) As Integer
                    Return CharCode(value)
                End Function
            End Class
            Function Work(worker As Classifier) As Integer
                Dim total As Integer = 0
                For index As Integer = 1 To 2
                    total = total + worker.Code(CharFromCode(64 + index))
                Next index
                Return total
            End Function
            Dim classifier = New Classifier()
            Print Work(classifier)
            """;
        Verify(objectSource, "131");

        if (!System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported ||
            !System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeCompiled)
            return;

        var syntax = Parser.Parse(source);
        TypeChecker.Check(syntax);
        var block = NativeBlock.TryCompileRoutine(syntax.Routines.Single(), _ => null, StandardLibrary.IsBuiltIn) ??
            throw new InvalidOperationException("Expected native character and delimiter operations.");
        var context = new NativeBlockContext([new Cell("String", "λ"), new Cell("Integer", 955L)], [], block.Locations);
        if (!block.TryInvoke(context, out var result) || !context.Entered || result.IntegerValue != 1166)
            throw new InvalidOperationException("Native character routine returned an incorrect result.");
        CheckTarget(syntax, "Measure", "directClass");

        var objectSyntax = Parser.Parse(objectSource);
        TypeChecker.Check(objectSyntax);
        CheckTarget(objectSyntax, "Work", "complex");

        static BasicException Fault(Action action)
        {
            try { action(); }
            catch (BasicException error) { return error; }
            throw new InvalidOperationException("Expected a character routine diagnostic.");
        }

        static void CheckTarget(ProgramSyntax syntax, string name, string field)
        {
            using var output = new StringWriter();
            var execution = new Interpreter.Execution(syntax, output, TextReader.Null);
            execution.AddBytecode(BytecodeCompiler.Compile(syntax));
            execution.Run();
            var targets = (IDictionary)typeof(Interpreter.Execution).GetField("routineCallTargets",
                BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(execution)!;
            var target = targets[syntax.Routines.Single(routine => routine.Name == name)]!;
            if (target.GetType().GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target) is null)
                throw new InvalidOperationException($"Expected {field} compilation for {name} using character primitives.");
        }
    }

    private static void MidSlices(SourceSpan span)
    {
        const string text = "A\0\u007f\u0080😀z";
        (long Start, long Count, string Expected)[] cases =
        [
            (1, 1, "A"), (2, 1, "\0"), (3, 1, "\u007f"), (4, 1, "\u0080"),
            (5, 1, "\ud83d"), (6, 1, "\ude00"), (7, 1, "z"), (7, long.MaxValue, "z"),
            (5, long.MaxValue, "😀z"), (1, 0, ""), (long.MaxValue, 1, "")
        ];
        foreach (var (start, count, expected) in cases)
        {
            if (StandardLibrary.Mid(text, start, count, span) != expected)
                throw new InvalidOperationException($"Mid returned an incorrect slice for start {start} and count {count}.");
        }

        if (!ReferenceEquals(StandardLibrary.Mid(text, 2, 1, span), StandardLibrary.Mid("\0B", 1, 1, span)) ||
            !ReferenceEquals(StandardLibrary.Mid(text, 3, 1, span), StandardLibrary.Mid("B\u007f", 2, 1, span)))
            throw new InvalidOperationException("Mid did not reuse single-character ASCII slices.");
    }

    // Assert actual engagement of the direct CLR backend as well as output parity.
    private static void DirectExecutionParity()
    {
        const string source = """
            Function Work(value As String, separator As String) As String
                Dim parts = value.Trim().Split(separator)
                Dim alias = parts
                alias[1] = UCase(parts[1])
                Dim joined = alias.Join("|")
                Return joined & ":" & ToStr(Len(parts)) & ":" & ToStr(InStr(joined, "|"))
            End Function
            Print Work(" a::b::::", "::")
            Print Work(" x||y|", "|")
            """;
        Verify(source, "a|B||:4:2\nx||y|:4:2");

        if (System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported &&
            System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeCompiled)
        {
            var syntax = Parser.Parse(source);
            TypeChecker.Check(syntax);
            using var output = new StringWriter();
            var execution = new Interpreter.Execution(syntax, output, TextReader.Null);
            execution.AddBytecode(BytecodeCompiler.Compile(syntax));
            execution.Run();
            var targets = (IDictionary)typeof(Interpreter.Execution).GetField("routineCallTargets",
                BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(execution)!;
            var target = targets[syntax.Routines.Single()]!;
            if (target.GetType().GetField("directClass", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)
                is not ClrClassRoutine)
                throw new InvalidOperationException("Expected direct CLR compilation of the confined Split/Join routine.");
        }
    }

    private static void DirectShadowingAndFaults()
    {
        // A user routine with a builtin's name remains a user call, even
        // when another operation in the same function allocates CLR storage.
        Verify("""
            Function Split(value As String, separator As String) As String[]
                Dim result = New String[1]
                result[0] = "custom split"
                Return result
            End Function
            Function Work(value As String) As String
                Dim owned = New String[1]
                Dim parts = Split(value, "|")
                Return Join(parts, ",")
            End Function
            Print Work("a|b")
            """, "custom split");
        Verify("""
            Function Join(parts As String[], separator As String) As String
                Return "custom join"
            End Function
            Function Work(value As String) As String
                Dim parts = Split(value, "|")
                Return Join(parts, ",")
            End Function
            Print Work("a|b")
            """, "custom join");
        Verify("""
            Function Trim(value As String) As String
                Return value & "custom"
            End Function
            Function Work(value As String) As String
                Dim parts = Split(value, "|")
                Return Join(parts, ",") & Trim(" ")
            End Function
            Print Work("a|b")
            """, "a,b custom");
        Verify("""
            Function Work() As Integer
                Dim parts = Split("abc", "")
                Return Len(parts)
            End Function
            Try
                Print Work()
            Catch problem
                Print problem.Message
                Print problem.Line
            End Try
            """, "Split requires a nonempty separator.\n2");
        Verify("""
            Function Work() As String
                Dim owned = Split("a|b", "|")
                Dim parts As String[]
                Return jOiN(parts, "|")
            End Function
            Try
                Print Work()
            Catch problem
                Print problem.Message
                Print problem.Line
            End Try
            """, "'jOiN' cannot operate on an array that is Nothing.\n4");
        Verify("""
            Function Work() As Integer
                Dim owned = Split("a|b", "|")
                Dim parts As String[]
                Return Len(parts)
            End Function
            Try
                Print Work()
            Catch problem
                Print problem.Message
                Print problem.Line
            End Try
            """, "Len cannot read the length of Nothing.\n4");
        Verify("""
            Function Work() As String
                Dim parts = Split("a|b", "|")
                Return Replace(Join(parts, ","), "", "x")
            End Function
            Try
                Print Work()
            Catch problem
                Print problem.Line
            End Try
            """, "3");

        var span = new SourceSpan(4, 7) { SourceName = "direct-split-limit.bas" };
        var context = new ClrClassFaultContext([span]);
        try
        {
            // A separator at every position yields one more part than the text's length.
            ClrStringRuntime.Split(new string('|', BasicArray.MaxLength), "|", context, 0);
            throw new InvalidOperationException("Direct Split accepted a result beyond the array capacity.");
        }
        catch (BasicException error)
        {
            if (error.Span != span || error.Message != $"Array length cannot exceed {BasicArray.MaxLength}.")
                throw new InvalidOperationException("Direct Split did not preserve the array-limit diagnostic.", error);
        }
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
