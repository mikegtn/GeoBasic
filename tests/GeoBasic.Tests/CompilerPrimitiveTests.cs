using GeoBasic.Core;
using System.Text.Json;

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

    public static void BinaryCapacity()
    {
        const int mib = 1024 * 1024;
        const int limit = 256 * mib;
        var span = new SourceSpan(1, 1);
        var bytes = new byte[mib];
        bytes[0] = 0x73;
        bytes[^1] = 0xe6;
        var part = BasicBinaryData.FromOwnedBytes(bytes, span);
        var parts = BasicArray.FromValues("BinaryData", Enumerable.Repeat<object?>(part, 256).ToArray(), span);
        var payload = BasicBinaryData.Concatenate(parts, span);
        if (payload.Length != limit || payload.ByteAt(0, span) != 0x73 ||
            payload.ByteAt(limit - 1, span) != 0xe6)
            throw new InvalidOperationException("The 256 MiB binary payload was not preserved.");

        var directory = Directory.CreateTempSubdirectory("geobasic-binary-capacity-");
        try
        {
            var path = Path.Combine(directory.FullName, "boundary.bin");
            payload.Save(path, span);
            if (new FileInfo(path).Length != limit)
                throw new InvalidOperationException("Saving a 256 MiB payload changed its length.");
            var restored = BasicBinaryData.Read(path, null, span);
            if (restored.Length != limit || restored.ByteAt(mib - 1, span) != 0xe6 ||
                restored.ByteAt(limit - 1, span) != 0xe6 || !payload.ContentEquals(restored))
                throw new InvalidOperationException("Reading a 256 MiB payload changed its bytes.");

            using (var output = File.OpenWrite(path)) output.SetLength(limit + 1L);
            try
            {
                BasicBinaryData.Read(path, null, span);
                throw new InvalidOperationException("An input file above 256 MiB was accepted.");
            }
            catch (BasicException error) when (error.Message.Contains("256 MiB", StringComparison.Ordinal)) { }
        }
        finally { directory.Delete(recursive: true); }

        try
        {
            using var canvas = payload.ToCanvas(span);
            throw new InvalidOperationException("A canvas accepted encoded input above the 64 MiB limit.");
        }
        catch (BasicException error) when (error.Message.Contains("64 MiB", StringComparison.Ordinal)) { }

        WithBothExecutionModes("""
            Dim text = "x"
            For i As Integer = 1 To 20
                text = text & text
            Next i
            Dim part = BinaryUtf8(text)
            Dim parts = New BinaryData[65]
            For i As Integer = 0 To 64
                parts[i] = part
            Next i
            Dim payload = BinaryConcat(parts)
            Print payload.Length
            Print BinaryUtf8Text(BinarySlice(payload, payload.Length - 1, 1))
            """, $"{65 * mib}\nx");
    }

    public static void McpMediaCapacity()
    {
        // With no Base64 padding, this length encodes two bytes above the
        // 64 MiB media cap while satisfying the initial encoded-length check.
        const int limit = 64 * 1024 * 1024;
        const int encodedLength = 4 * ((limit + 2) / 3);
        var prefix = "{\"content\":[{\"type\":\"image\",\"data\":\""u8;
        var suffix = "\"}]}"u8;
        var json = new byte[prefix.Length + encodedLength + suffix.Length];
        prefix.CopyTo(json);
        json.AsSpan(prefix.Length, encodedLength).Fill((byte)'A');
        suffix.CopyTo(json.AsSpan(prefix.Length + encodedLength));
        using var document = JsonDocument.Parse(json);
        var result = JsonValue.FromElement(document.RootElement);
        try
        {
            BasicBinaryData.FromMcpContent(result, 0, new SourceSpan(1, 1));
            throw new InvalidOperationException("MCP binary extraction accepted media above the 64 MiB limit.");
        }
        catch (BasicException error) when (error.Message.Contains("64 MiB", StringComparison.Ordinal)) { }
    }

    public static void BinaryEqualityAndSlices()
    {
        WithBothExecutionModes("""
            Dim payload = BinaryUtf8("0123456789")
            Dim view = BinarySlice(payload, 2, 5)
            Dim subview = BinarySlice(view, 1, 3)
            Print BinaryUtf8Text(subview)
            Print BinaryEquals(subview, BinaryUtf8("345"))
            Print BinaryEquals(subview, New BinaryData("MzQ1", "text/plain"))
            Print BinaryEquals(subview, BinaryUtf8("346"))
            Print BinaryEquals(subview, BinaryUtf8("3456"))
            Print BinaryEquals(BinarySlice(view, 5, 0), BinaryUtf8(""))
            Print BinaryUtf8Text(payload)
            Print BinarySha256(subview).Base64 = BinarySha256(BinaryUtf8("345")).Base64
            """, "345\nTrue\nTrue\nFalse\nFalse\nTrue\n0123456789\nTrue");
    }

    public static void BinaryPacking()
    {
        WithBothExecutionModes("""
            Dim integers = New Integer[9]
            integers[0] = 255
            integers[1] = -2147483648
            integers[2] = -9223372036854775808
            integers[3] = 0
            integers[4] = 2147483647
            integers[5] = 9223372036854775807
            integers[6] = 17
            integers[7] = -1
            integers[8] = 72623859790382856
            Dim numbers = New Double[3]
            numbers[0] = -0.0
            numbers[1] = 1.25
            numbers[2] = -3.5
            Dim strings = New String?[3]
            strings[1] = "é😀"
            strings[2] = ""
            Dim packed As BinaryData
            Transaction
                packed = BinaryPack("bsiqd", 3, integers, numbers, strings)
            End Transaction
            Dim expected = New List(Of BinaryData)()
            For n As Integer = 0 To 2
                expected.Add(BinaryByte(integers[n * 3]))
                If strings[n] = Nothing Then
                    expected.Add(BinaryInt32(-1))
                Else
                    Dim encoded = BinaryUtf8(ToStr(strings[n]))
                    expected.Add(BinaryInt32(encoded.Length))
                    expected.Add(encoded)
                End If
                expected.Add(BinaryInt32(integers[n * 3 + 1]))
                expected.Add(BinaryInt64(integers[n * 3 + 2]))
                expected.Add(BinaryDouble(numbers[n]))
            Next n
            Print BinaryEquals(packed, BinaryConcat(expected.ToArray()))
            Print packed.Length
            Print BinaryPack("bsiqd", 0, New Integer[0], New Double[0], New String?[0]).Length
            """, "True\n81\n0");

        BinaryPackFailures();
        const int mib = 1024 * 1024;
        var span = new SourceSpan(1, 1);
        var text = new string('a', mib - sizeof(int));
        var emptyIntegers = BasicArray.CreatePrimitiveDefaultArray("Integer", 0, span);
        var emptyNumbers = BasicArray.CreatePrimitiveDefaultArray("Double", 0, span);
        BasicArray Texts(int count) => BasicArray.FromValues("String?", Enumerable.Repeat<object?>(text, count).ToArray(), span);
        var boundary = (BasicBinaryData)BinaryLibrary.Invoke("BinaryPack", ["s", 256L, emptyIntegers, emptyNumbers, Texts(256)], span);
        if (boundary.Length != BasicBinaryData.MaxBytes || boundary.Int32At(0, span) != mib - sizeof(int) ||
            boundary.ByteAt(boundary.Length - 1, span) != (byte)'a')
            throw new InvalidOperationException("BinaryPack changed the exactly 256 MiB payload.");
        try
        {
            BinaryLibrary.Invoke("BinaryPack", ["s", 257L, emptyIntegers, emptyNumbers, Texts(257)], span);
            throw new InvalidOperationException("BinaryPack accepted an oversized payload.");
        }
        catch (BasicException error) when (error.Message == BasicBinaryData.SizeLimitMessage) { }
    }

    private static void BinaryPackFailures()
    {
        WithBothExecutionModes("""
            Dim integers = New Integer[1]
            Dim numbers = New Double[0]
            Dim strings = New String?[0]
            Try
                Print BinaryPack("", 0, New Integer[0], numbers, strings).Length
            Catch problem
                Print problem.Message
            End Try
            Try
                Print BinaryPack("B", 1, integers, numbers, strings).Length
            Catch problem
                Print problem.Message
            End Try
            Try
                Print BinaryPack("b", -1, integers, numbers, strings).Length
            Catch problem
                Print problem.Message
            End Try
            Try
                Print BinaryPack("b", 9223372036854775807, integers, numbers, strings).Length
            Catch problem
                Print problem.Message
            End Try
            Try
                Print BinaryPack("q", 0, integers, numbers, strings).Length
            Catch problem
                Print problem.Message
            End Try
            integers[0] = 256
            Try
                Print BinaryPack("b", 1, integers, numbers, strings).Length
            Catch problem
                Print problem.Message
            End Try
            integers[0] = 2147483648
            Try
                Print BinaryPack("i", 1, integers, numbers, strings).Length
            Catch problem
                Print problem.Message
            End Try
            strings = New String?[1]
            strings[0] = CharFromCode(55296)
            Try
                Print BinaryPack("s", 1, New Integer[0], numbers, strings).Length
            Catch problem
                Print problem.Message
            End Try
            Dim absent As Integer[]
            Try
                Print BinaryPack("b", 1, absent, numbers, New String?[0]).Length
            Catch problem
                Print problem.Message
            End Try
            """, "BinaryPack requires a nonempty layout.\nBinaryPack layout contains an unknown field 'B'.\n" +
            "BinaryPack expects a non-negative record count.\nBinaryPack array lengths must match the layout and record count.\n" +
            "BinaryPack array lengths must match the layout and record count.\nBinaryPack byte fields require an Integer between 0 and 255.\n" +
            "BinaryPack int32 fields require an Integer in the signed 32-bit range.\nBinaryPack strings must contain valid UTF-16.\n" +
            "BinaryPack expects an allocated Integer[] for 'integers'.");

        foreach (var invalid in new[]
        {
            "Print BinaryPack(\"i\", 1.0, New Integer[1], New Double[0], New String?[0]).Length",
            "Print BinaryPack(\"i\", 1, New Double[1], New Double[0], New String?[0]).Length",
            "Print BinaryPack(\"s\", 1, New Integer[0], New Double[0], New String[1]).Length"
        })
        {
            try
            {
                BasicEngine.Check(invalid);
                throw new InvalidOperationException($"Expected a signature error for {invalid}.");
            }
            catch (BasicException) { }
        }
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
                Print InStrAny("abcde", "ex", 2)
                Print InStrAny("abcde", "ac", 2)
                Print InStrAny("abc", "a", 2)
                Print InStrAny("abc", "", 1)
                Print InStrAny("abc", "a", 4)
                Print InStrAny("a😀b", CharFromCode(56832), 1)
                Print InStrNotAny("abcde", "abc", 1)
                Print InStrNotAny("abc", "abc", 1)
                Print InStrNotAny("abc", "", 2)
                Print InStrNotAny("abc", "a", 4)
                Print InStrNotAny("a😀b", "a" & CharFromCode(55357), 1)
                Print InStrNotAny("a😀b", CharFromCode(56832), 3)
                Print InStrNotAny("", "", 1)
                Print InStrNotAny("abc", "a", 9223372036854775807)
                Print InStrNotAny("A", "a", 1)
                Print InStrNotAny("a" & CharFromCode(0) & "b", "ab", 1)
                Print InStrNotAny("alpha9_!", "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ_0123456789", 1)
                Print FullPath(".")
                Print FullPath("subfolder/file.bas", FullPath("."))
            End Transaction
            """, $"955\nλ\n0\n65535\n55357\nTrue\nTrue\nTrue\nFalse\nFalse\nFalse\n5\n3\n0\n0\n0\n3\n4\n0\n2\n0\n3\n4\n0\n0\n1\n2\n8\n{Path.GetFullPath(".")}\n{Path.GetFullPath("subfolder/file.bas", Path.GetFullPath("."))}");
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
            "Dim part As BinaryData\nPrint BinaryEquals(part, BinaryByte(1))",
            "Dim part As BinaryData\nPrint BinaryEquals(BinaryByte(1), part)",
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
            "Print InStrAny(\"abc\", \"a\", 0)",
            "Print InStrNotAny(\"abc\", \"a\", 0)",
            "Print InStrNotAny(\"abc\", \"a\", -1)",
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
            "Print CharIsLetter(True)", "Print InStrAny(\"abc\", \"a\", 1.5)", "Print BinaryEquals(\"a\", BinaryByte(1))",
            "Print InStrNotAny(\"abc\", \"a\", 1.5)", "Print InStrNotAny(\"abc\", 1, 1)",
            "Print FullPath(3)", "Print FullPath(\"file.bas\", 2)", "Print FullPath(\"a\", \"b\", \"c\")"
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
            Dim parts = New BinaryData[257]
            For i As Integer = 0 To 256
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
