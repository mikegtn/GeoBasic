using GeoBasic.Core;

internal static class CompilerPrimitiveTests
{
    public static void BinaryEncodingAndHashing()
    {
        var source = """
            Dim parts = New BinaryData[5]
            Transaction
                parts[0] = BinaryByte(255)
                parts[1] = BinaryInt32(-2147483648)
                parts[2] = BinaryInt64(72623859790382856)
                parts[3] = BinaryDouble(-0.0)
                parts[4] = BinaryUtf8("é😀")
            End Transaction
            Dim payload = BinaryConcat(parts)
            Print payload.Length
            Print payload.Base64
            Print payload.MimeType
            Print BinarySha256(BinaryUtf8("abc")).Base64
            Print BinaryDouble(1).Base64
            Dim empty = New BinaryData[0]
            Print BinaryConcat(empty).Length
            Print parts[0].Base64
            Print BinaryByteAt(payload, 0)
            Print BinaryInt32At(payload, 1)
            Print BinaryUtf8Text(BinarySlice(payload, 21, 6))
            Print BinarySlice(payload, 27, 0).Length
            Print ModuleFile("GeoBasicMissingCompilerPrimitiveTestModule") = ""
            """;
        string bytes = Convert.ToBase64String(new byte[]
        {
            255, 0, 0, 0, 128, 8, 7, 6, 5, 4, 3, 2, 1,
            0, 0, 0, 0, 0, 0, 0, 128, 195, 169, 240, 159, 152, 128
        });
        WithBothExecutionModes(source, $"27\n{bytes}\napplication/octet-stream\nungWv48Bz+pBQUDeXa4iI7ADYaOWF3qctBD/YfIAFa0=\nAAAAAAAA8D8=\n0\n/w==\n255\n-2147483648\né😀\n0\nTrue");
    }

    public static void CharacterAndPathOperations()
    {
        WithBothExecutionModes("""
            Transaction
                Print CharCode("λ")
                Print CharFromCode(955)
                Print CharCode(CharFromCode(0))
                Print CharCode(CharFromCode(65535))
                Print CharCode(Mid("😀", 1, 1))
                Print CharIsLetter("λ")
                Print CharIsDigit("٣")
                Print CharIsWhitespace(CharFromCode(160))
                Print CharIsLetter(CharFromCode(0))
                Print CharIsDigit("x")
                Print CharIsWhitespace("x")
                Print FullPath(".")
                Print FullPath("subfolder/file.bas", FullPath("."))
            End Transaction
            """, $"955\nλ\n0\n65535\n55357\nTrue\nTrue\nTrue\nFalse\nFalse\nFalse\n{Path.GetFullPath(".")}\n{Path.GetFullPath("subfolder/file.bas", Path.GetFullPath("."))}");
    }

    public static void PrimitiveFailures()
    {
        foreach (var source in new[]
        {
            "Print BinaryByte(-1).Length",
            "Print BinaryByte(256).Length",
            "Print BinaryInt32(2147483648).Length",
            "Print BinaryInt32(-2147483649).Length",
            "Print BinaryUtf8(CharFromCode(55296)).Length",
            "Print BinaryUtf8Text(BinaryByte(255))",
            "Print BinaryByteAt(BinaryByte(1), -1)",
            "Print BinaryInt32At(BinaryByte(1), 0)",
            "Print BinarySlice(BinaryByte(1), 1, 1).Length",
            "Dim part As BinaryData\nPrint BinarySha256(part).Length",
            "Dim parts = New BinaryData[1]\nPrint BinaryConcat(parts).Length",
            "Dim parts As BinaryData[]\nPrint BinaryConcat(parts).Length",
            "Print CharCode(\"\")",
            "Print CharCode(\"😀\")",
            "Print CharIsLetter(\"xx\")",
            "Print CharIsDigit(\"\")",
            "Print CharIsWhitespace(\"  \")",
            "Print CharFromCode(-1)",
            "Print CharFromCode(65536)",
            "Print FullPath(\"\")", "Print FullPath(\"file.bas\", \"relative\")"
        })
        {
            ExpectRuntimeError(source);
        }

        foreach (var source in new[]
        {
            "Print BinaryByte(1.0).Length", "Print BinaryInt32().Length", "Print BinaryInt64(\"x\").Length",
            "Print BinaryDouble(\"x\").Length", "Print BinaryUtf8(0).Length", "Print BinaryConcat(New Integer[1]).Length",
            "Print BinarySha256(\"x\").Length", "Print CharCode(3)", "Print CharFromCode(\"x\")",
            "Print CharIsLetter(True)", "Print FullPath(3)", "Print FullPath(\"file.bas\", 2)", "Print FullPath(\"a\", \"b\", \"c\")"
        })
        {
            try
            {
                BasicEngine.Check(source);
                throw new InvalidOperationException($"Expected a signature error for {source}.");
            }
            catch (BasicException) { }
        }

        ExpectRuntimeError("""
            Dim text = "x"
            For i As Integer = 1 To 20
                text = text & text
            Next i
            Dim part = BinaryUtf8(text)
            Dim parts = New BinaryData[65]
            For i As Integer = 0 To 64
                parts[i] = part
            Next i
            Print BinaryConcat(parts).Length
            """);
    }

    private static void WithBothExecutionModes(string source, string expected)
    {
        var directory = Directory.CreateTempSubdirectory("geobasic-primitives-");
        try
        {
            var input = Path.Combine(directory.FullName, "check.bas");
            var compiled = Path.Combine(directory.FullName, "check.blc");
            File.WriteAllText(input, source);
            BasicEngine.CompileFile(input, compiled);
            foreach (var file in new[] { input, compiled })
            {
                using var output = new StringWriter();
                BasicEngine.RunFile(file, output);
                var actual = output.ToString().Replace("\r\n", "\n").TrimEnd('\n');
                if (actual != expected)
                    throw new InvalidOperationException($"Expected '{expected}', received '{actual}'.");
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    private static void ExpectRuntimeError(string source)
    {
        BasicEngine.Check(source);
        try
        {
            BasicEngine.Run(source, TextWriter.Null);
            throw new InvalidOperationException($"Expected a runtime error for {source}.");
        }
        catch (BasicException) { }
    }
}
