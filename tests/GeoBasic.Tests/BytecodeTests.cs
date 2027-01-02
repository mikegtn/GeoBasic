using GeoBasic.Core;

internal static class BytecodeTests
{
    public static void SelfContainedProgram()
    {
        WithDirectory(directory =>
        {
            var contracts = Write(directory, "Contracts.bas", """
                Module Contracts
                    Interface ILabel
                        Function Label() As String
                    End Interface
                End Module
                """);
            var vehicles = Write(directory, "Vehicles.bas", """
                Module Vehicles
                    Import Contracts
                    Class Train Implements Contracts.ILabel
                        Private name As String
                        Public Sub New(name As String)
                            Me.name = name
                        End Sub
                        Public Function Label() As String
                            Return UCase(Me.name)
                        End Function
                    End Class
                    Function Make(name As String) As Train
                        Return New Train(name)
                    End Function
                End Module
                """);
            var main = Write(directory, "main.bas", """
                Import Contracts
                Import Vehicles
                Dim train As Contracts.ILabel = Vehicles.Make("Bath")
                Print train.Label()
                """);
            var compiled = Path.Combine(directory, "main.blc");
            BasicEngine.CompileFile(main, compiled);
            File.Delete(main);
            File.Delete(vehicles);
            File.Delete(contracts);
            BasicEngine.CheckFile(compiled);
            using var output = new StringWriter();
            BasicEngine.RunFile(compiled, output);
            ExpectOutput(output, "BATH");
        });
    }

    public static void MixedModules()
    {
        WithDirectory(directory =>
        {
            var arithmetic = Write(directory, "Arithmetic.bas", """
                Module Arithmetic
                    Class Item
                        Public Property Value As Integer
                    End Class
                    Function Size() As Integer
                        Return Len("abc")
                    End Function
                    Function Make() As Item
                        Dim item = New Item()
                        item.Value = Size()
                        Return item
                    End Function
                End Module
                """);
            var compiled = Path.Combine(directory, "Arithmetic.blc");
            BasicEngine.CompileFile(arithmetic, compiled);
            File.Delete(arithmetic);
            Write(directory, "Reporting.bas", """
                Module Reporting
                    Import Arithmetic
                    Function Twice() As Integer
                        Return Arithmetic.Size() * 2
                    End Function
                End Module
                """);
            var main = Write(directory, "main.bas", """
                Import Arithmetic
                Import Reporting
                Class Arithmetic
                    Public Function RootValue() As Integer
                        Return 41
                    End Function
                End Class
                Function Len(value As String) As Integer
                    Return 99
                End Function
                Dim root As Arithmetic = New Arithmetic()
                Print root.RootValue()
                Print Arithmetic.Make().Value
                Print Reporting.Twice()
                Print Len("abc")
                """);
            using var output = new StringWriter();
            BasicEngine.RunFile(main, output);
            ExpectOutput(output, "41\n3\n6\n99");
        });
    }

    public static void CompiledModuleDependencyAndInterface()
    {
        WithDirectory(directory =>
        {
            var contracts = Write(directory, "Contracts.bas", """
                Module Contracts
                    Interface ICounter
                        Property Value As Integer
                    End Interface
                End Module
                """);
            var compiledContracts = Path.Combine(directory, "Contracts.blc");
            BasicEngine.CompileFile(contracts, compiledContracts);
            File.Delete(contracts);

            var counters = Write(directory, "Counters.bas", """
                Module Counters
                    Import Contracts
                    Class Counter Implements Contracts.ICounter
                        Public Property Value As Integer
                    End Class
                    Function Create() As Contracts.ICounter
                        Return New Counter()
                    End Function
                    Sub Increment(counter As Contracts.ICounter, amount As Integer)
                        counter.Value = counter.Value + amount
                    End Sub
                End Module
                """);
            var compiledCounters = Path.Combine(directory, "Counters.blc");
            BasicEngine.CompileFile(counters, compiledCounters);
            File.Delete(counters);

            var main = Write(directory, "main.bas", """
                Import Counters
                Import Contracts
                Dim counter As Contracts.ICounter = Counters.Create()
                Counters.Increment(counter, 7)
                Print counter.Value
                """);
            using var output = new StringWriter();
            BasicEngine.RunFile(main, output);
            ExpectOutput(output, "7");

            var fullProgram = Path.Combine(directory, "program.blc");
            BasicEngine.CompileFile(main, fullProgram);
            File.Delete(main);
            File.Delete(compiledCounters);
            File.Delete(compiledContracts);
            using var standalone = new StringWriter();
            BasicEngine.RunFile(fullProgram, standalone);
            ExpectOutput(standalone, "7");
        });
    }

    public static void CompiledModuleSourceDiagnostics()
    {
        WithDirectory(directory =>
        {
            var library = Write(directory, "Broken.bas", """
                Module Broken
                    Function Fail() As Double
                        Return 1 / 0
                    End Function
                End Module
                """);
            var compiled = Path.Combine(directory, "Broken.blc");
            BasicEngine.CompileFile(library, compiled);
            File.Delete(library);

            var main = Write(directory, "main.bas", "Import Broken\nPrint Broken.Fail()");
            BasicEngine.CheckFile(main);
            using var output = new StringWriter();
            var error = ExpectError(() => BasicEngine.RunFile(main, output), "Division by zero");
            if (error.Span.SourceName != library || error.Span.Line != 3 || output.ToString().Length != 0)
                throw new InvalidOperationException("Compiled module error lost its original source location.");
        });
    }

    public static void CompiledModuleInteractive()
    {
        WithDirectory(directory =>
        {
            var library = Write(directory, "CounterLib.bas", """
                Module CounterLib
                    Class Counter
                        Public Property Value As Integer
                        Public Sub Increment()
                            Me.Value = Me.Value + 1
                        End Sub
                    End Class
                    Function Create() As Counter
                        Return New Counter()
                    End Function
                End Module
                """);
            var compiled = Path.Combine(directory, "CounterLib.blc");
            BasicEngine.CompileFile(library, compiled);
            File.Delete(library);

            using var output = new StringWriter();
            var session = new BasicSession(output);
            session.LoadFile(compiled);
            session.Submit("Dim counter = CounterLib.Create()");
            session.Submit("counter.Increment()\ncounter.Increment()\nPrint counter.Value");
            session.LoadFile(compiled);
            session.Submit("counter.Increment()\nPrint counter.Value");
            session.Reset();
            ExpectError(() => session.Submit("Print CounterLib.Create()"), "CounterLib");
            var main = Write(directory, "main.bas", "Import CounterLib\nDim counter = CounterLib.Create()");
            session.LoadFile(main);
            session.Submit("counter.Increment()\nPrint counter.Value");
            ExpectOutput(output, "2\n3\n1");
        });
    }

    public static void ArtifactDiagnosticsAndPreservation()
    {
        WithDirectory(directory =>
        {
            var main = Write(directory, "main.bas", "Print 42");
            var artifact = Path.Combine(directory, "main.blc");
            BasicEngine.CompileFile(main, artifact);
            var unsupported = Write(directory, "unsupported.bas", "Import \"main.blc\"");
            ExpectError(() => BasicEngine.CheckFile(unsupported), "module");

            Write(directory, "main.bas", "Dim x As Integer = \"wrong\"");
            ExpectError(() => BasicEngine.CompileFile(main, artifact), "Integer");
            using var output = new StringWriter();
            BasicEngine.RunFile(artifact, output);
            ExpectOutput(output, "42");

            var bytes = File.ReadAllBytes(artifact);
            bytes[bytes.Length / 2] ^= 1;
            File.WriteAllBytes(artifact, bytes);
            ExpectError(() => BasicEngine.CheckFile(artifact), "checksum");
        });
    }

    public static void EvaluationOrder()
    {
        WithDirectory(directory =>
        {
            var main = Write(directory, "main.bas", """
                Class Counter
                    Public Sub SetValue(value As Integer)
                    End Sub
                End Class
                Function SideEffect() As Integer
                    Print 999
                    Return 1
                End Function
                Dim c As Counter
                c.SetValue(SideEffect())
                """);
            var compiled = Path.Combine(directory, "main.blc");
            BasicEngine.CompileFile(main, compiled);
            using var output = new StringWriter();
            ExpectError(() => BasicEngine.RunFile(compiled, output), "Nothing");
            if (output.ToString().Length != 0)
                throw new InvalidOperationException("Method arguments evaluated before a failing receiver.");

            Write(directory, "main.bas", """
                Function SideEffect() As Integer
                    Print 999
                    Return 0
                End Function
                Dim values As Integer[]
                Print values[SideEffect()]
                """);
            BasicEngine.CompileFile(main, compiled);
            ExpectError(() => BasicEngine.RunFile(compiled, output), "Nothing");
            if (output.ToString().Length != 0)
                throw new InvalidOperationException("Array index evaluated before a failing receiver.");
        });
    }

    public static void ImportPreference()
    {
        WithDirectory(directory =>
        {
            var source = Write(directory, "Library.bas", """
                Module Library
                    Function Value() As Integer
                        Return 5
                    End Function
                End Module
                """);
            BasicEngine.CompileFile(source, Path.Combine(directory, "Library.blc"));
            Write(directory, "Library.bas", """
                Module Library
                    Function Value() As Integer
                        Return 9
                    End Function
                End Module
                """);

            var main = Write(directory, "main.bas", "Import Library\nPrint Library.Value()");
            using var named = new StringWriter();
            BasicEngine.RunFile(main, named);
            ExpectOutput(named, "5");

            Write(directory, "main.bas", "Import \"Library.bas\"\nPrint Library.Value()");
            using var explicitSource = new StringWriter();
            BasicEngine.RunFile(main, explicitSource);
            ExpectOutput(explicitSource, "9");

            Write(directory, "main.bas", "Import \"Library.blc\"\nPrint Library.Value()");
            using var explicitCompiled = new StringWriter();
            BasicEngine.RunFile(main, explicitCompiled);
            ExpectOutput(explicitCompiled, "5");
        });
    }

    public static void InstructionValidation()
    {
        WithDirectory(directory =>
        {
            var source = Write(directory, "main.bas", "Print 42");
            var artifact = Path.Combine(directory, "main.blc");
            BasicEngine.CompileFile(source, artifact);

            using var listing = new StringWriter();
            BasicEngine.DisassembleFile(artifact, listing);
            if (!listing.ToString().Contains("PushInteger", StringComparison.Ordinal) ||
                !listing.ToString().Contains("Print", StringComparison.Ordinal))
                throw new InvalidOperationException("Expected real stack instructions in the disassembly.");

            // Change a bytecode operand while keeping the program metadata and
            // checksum valid. The verifier must detect the semantic mismatch.
            byte[] bytes = File.ReadAllBytes(artifact);
            int integerOffset = MainInstructionOperandOffset(bytes) + sizeof(int);
            System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(integerOffset, 8), 73);
            WriteModifiedArtifact(artifact, bytes);
            ExpectError(() => BasicEngine.CheckFile(artifact), "instruction");
        });
    }

    public static void TaggedLiteralMetadata()
    {
        WithDirectory(directory =>
        {
            var source = Write(directory, "main.bas", "Print \"tag-marker\"\nPrint 23\nPrint 1.0\nPrint True\nPrint False");
            var artifact = Path.Combine(directory, "main.blc");
            BasicEngine.CompileFile(source, artifact);
            byte[] original = File.ReadAllBytes(artifact);
            const string stringLiteral = """{"type":"String","value":"tag-marker"}""";

            foreach (var replacement in new[]
            {
                stringLiteral,
                """{"value":"tag-marker","type":"String"}""",
                """{"ty\u0070e":"Str\u0069ng","val\u0075e":"tag-marker"}""",
                """{"type":"String","value":"tag-marker","extra":[1]}""",
                """{"type":"Integer","value":99,"type":"String","value":"tag-marker"}"""
            })
            {
                ReplaceLiteralMetadata(artifact, original, stringLiteral, replacement);
                using var output = new StringWriter();
                BasicEngine.RunFile(artifact, output);
                ExpectOutput(output, "tag-marker\n23\n1\nTrue\nFalse");
            }

            const string doubleLiteral = """{"type":"Double","value":1}""";
            if (ReadLiteralValue(artifact, 2) is not double one || one != 1.0)
                throw new InvalidOperationException("Expected a tagged Double with an integral spelling.");
            ReplaceLiteralMetadata(artifact, original, doubleLiteral, """{"type":"Double","value":-0.0}""");
            if (ReadLiteralValue(artifact, 2) is not double zero || BitConverter.DoubleToInt64Bits(zero) != long.MinValue)
                throw new InvalidOperationException("Expected the exact negative-zero bits.");

            ReplaceLiteralMetadata(artifact, original, stringLiteral, """{"type":"String","value":null}""");
            if (ReadLiteralValue(artifact, 0) is not null)
                throw new InvalidOperationException("Expected a null tagged string.");

            foreach (var invalid in new[]
            {
                """{"type":"Unknown","value":"tag-marker"}""",
                """{"type":"String"}""",
                """{"type":"String","value":99}""",
                """{"type":"Integer","value":9223372036854775808}"""
            })
            {
                ReplaceLiteralMetadata(artifact, original, stringLiteral, invalid);
                ExpectError(() => BasicEngine.CheckFile(artifact), "Invalid GeoBasic bytecode");
            }
        });
    }

    public static void ShortInstructionStrings()
    {
        WithDirectory(directory =>
        {
            string[] text = ["éCase", "éCase", "éCASE", "x", "xy", "xyz", "", "abcdefgh", "abcdefghi",
                "abcdefghijklmnop", "abcdefghijklmnopq"];
            var source = Write(directory, "main.bas", string.Join('\n', text.Select(value => $"Print \"{value}\"")));
            var artifact = Path.Combine(directory, "main.blc");
            BasicEngine.CompileFile(source, artifact);
            var instructions = BytecodeFile.Read(artifact).Code.Bodies.Single().Instructions;
            var pushes = Enumerable.Range(0, instructions.Count).Where(index => instructions[index].Code == OpCode.PushString).ToArray();
            if (!pushes.Select(index => instructions[index].Text).SequenceEqual(text))
                throw new InvalidOperationException("Expected exact strings in the decoded instructions.");

            // A repeated short operand reaches the cache before the invalid
            // repeat. A matching length and valid checksum cannot hide bad UTF-8.
            byte[] bytes = File.ReadAllBytes(artifact);
            int offset = MainInstructionOperandOffset(bytes, pushes[1], text: true);
            bytes[offset + sizeof(int)] = 0xff;
            WriteModifiedArtifact(artifact, bytes);
            ExpectError(() => BasicEngine.CheckFile(artifact), "Invalid GeoBasic bytecode");
        });
    }

    public static void InstructionSourceNames()
    {
        WithDirectory(directory =>
        {
            var source = Write(directory, "café.bas", "Print 42\nPrint 43");
            var artifact = Path.Combine(directory, "main.blc");
            BasicEngine.CompileFile(source, artifact);
            var decoded = BytecodeFile.Read(artifact);
            var instructions = decoded.Code.Bodies.Single().Instructions;
            if (instructions.Count < 2 || instructions.Any(instruction => instruction.Span.SourceName != source))
                throw new InvalidOperationException("Expected the Unicode source name on each instruction.");
            if (decoded.Syntax.Statements.Any(statement => statement.Span.SourceName != source))
                throw new InvalidOperationException("Expected the Unicode source name in syntax metadata.");

            byte[] bytes = File.ReadAllBytes(artifact);
            // Exercise the span fallback with reordered fields. The verifier
            // rejects a missing line and the JSON reader rejects a wrong type.
            const string spanStart = """{"Line":2,"Column":1,"SourceName":""";
            ReplaceLiteralMetadata(artifact, bytes, spanStart, """{"Column":1,"Line":2,"SourceName":""");
            if (BytecodeFile.Read(artifact).Syntax.Statements[1].Span != decoded.Syntax.Statements[1].Span)
                throw new InvalidOperationException("Reordered span fields changed the location.");
            ReplaceLiteralMetadata(artifact, bytes, spanStart, """{"Column":1,"SourceName":""");
            ExpectError(() => BasicEngine.CheckFile(artifact), "does not match its metadata");
            ReplaceLiteralMetadata(artifact, bytes, spanStart, """{"Column":1,"Line":false,"SourceName":""");
            ExpectError(() => BasicEngine.CheckFile(artifact), "Invalid GeoBasic bytecode");

            int offset = MainInstructionOperandOffset(bytes, 1, sourceName: true);
            // The following source name has the same length as the previous one,
            // but contains malformed UTF-8. A valid checksum must not hide it.
            bytes[offset + sizeof(int)] = 0xff;
            WriteModifiedArtifact(artifact, bytes);
            ExpectError(() => BasicEngine.CheckFile(artifact), "Invalid GeoBasic bytecode");
        });
    }

    public static void ExceptionRegionValidation()
    {
        WithDirectory(directory =>
        {
            var source = Write(directory, "main.bas", """
                Try
                    Throw "failure"
                Catch caught
                    Print caught.Message
                Finally
                    Print "complete"
                End Try
                """);
            var artifact = Path.Combine(directory, "main.blc");
            BasicEngine.CompileFile(source, artifact);
            using var listing = new StringWriter();
            BasicEngine.DisassembleFile(artifact, listing);
            foreach (var opcode in new[] { "TryEnter", "Throw", "CatchStart", "FinallyStart", "EndTry" })
                if (!listing.ToString().Contains(opcode, StringComparison.Ordinal))
                    throw new InvalidOperationException($"Expected {opcode} in the disassembly.");

            byte[] bytes = File.ReadAllBytes(artifact);
            int operandOffset = MainInstructionOperandOffset(bytes);
            // A valid checksum and in-range target do not make the wrong region executable.
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(operandOffset, 4), 0);
            WriteModifiedArtifact(artifact, bytes);
            ExpectError(() => BasicEngine.CheckFile(artifact), "does not match");

            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(operandOffset, 4), int.MaxValue);
            WriteModifiedArtifact(artifact, bytes);
            ExpectError(() => BasicEngine.CheckFile(artifact), "jump target");
        });
    }

    public static void AsyncInstructionValidation()
    {
        WithDirectory(directory =>
        {
            var source = Write(directory, "main.bas", """
                Function Sender() As Integer
                    Return 42
                End Function
                Sub Handler(value As Integer?)
                    Print value
                End Sub
                Async(Sender As Integer?, Handler)
                """);
            var artifact = Path.Combine(directory, "main.blc");
            BasicEngine.CompileFile(source, artifact);
            using var listing = new StringWriter();
            BasicEngine.DisassembleFile(artifact, listing);
            if (!listing.ToString().Contains("AsyncStart \"Sender\" Integer?", StringComparison.Ordinal))
                throw new InvalidOperationException("Expected a typed AsyncStart instruction in the disassembly.");

            // The scheduling instruction follows PushString for the named handler.
            // Reject tampered instructions even when the checksum is valid.
            byte[] bytes = File.ReadAllBytes(artifact);
            int operandOffset = MainInstructionOperandOffset(bytes, 1);
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(operandOffset, 4), 1);
            WriteModifiedArtifact(artifact, bytes);
            ExpectError(() => BasicEngine.CheckFile(artifact), "does not match");
        });
    }

    private static object? ReadLiteralValue(string artifact, int statement)
    {
        var decoded = BytecodeFile.Read(artifact);
        return ((LiteralExpr)((PrintStmt)decoded.Syntax.Statements[statement]).Value).Value;
    }

    private static void ReplaceLiteralMetadata(string path, byte[] artifact, string original, string replacement)
    {
        const int lengthOffset = 9;
        const int metadataOffset = lengthOffset + sizeof(int);
        int length = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(artifact.AsSpan(lengthOffset));
        string metadata = System.Text.Encoding.UTF8.GetString(artifact, metadataOffset, length);
        int index = metadata.IndexOf(original, StringComparison.Ordinal);
        if (index < 0 || metadata.IndexOf(original, index + original.Length, StringComparison.Ordinal) >= 0)
            throw new InvalidOperationException($"Expected exactly one metadata literal '{original}'.");

        byte[] updated = System.Text.Encoding.UTF8.GetBytes(metadata.Replace(original, replacement, StringComparison.Ordinal));
        byte[] result = new byte[artifact.Length - length + updated.Length];
        artifact.AsSpan(0, metadataOffset).CopyTo(result);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(lengthOffset), updated.Length);
        updated.CopyTo(result, metadataOffset);
        artifact.AsSpan(metadataOffset + length).CopyTo(result.AsSpan(metadataOffset + updated.Length));
        WriteModifiedArtifact(path, result);
    }

    private static int MainInstructionOperandOffset(byte[] bytes, int target = 0, bool sourceName = false, bool text = false)
    {
        using var stream = new MemoryStream(bytes);
        using var reader = new BinaryReader(stream);
        reader.ReadBytes(4); // magic
        reader.ReadInt32(); // version
        reader.ReadByte(); // kind
        int metadataLength = reader.ReadInt32();
        stream.Position += metadataLength;
        if (reader.ReadInt32() < 1)
            throw new InvalidOperationException("Expected a main bytecode body.");
        int keyLength = reader.ReadInt32();
        string key = System.Text.Encoding.UTF8.GetString(reader.ReadBytes(keyLength));
        if (key != "main" || reader.ReadInt32() <= target)
            throw new InvalidOperationException("Expected executable instructions.");

        for (int instruction = 0; instruction <= target; instruction++)
        {
            reader.ReadByte(); // opcode
            reader.ReadInt32(); // source line
            reader.ReadInt32(); // source column
            if (instruction == target && sourceName)
                return checked((int)stream.Position);
            for (int index = 0; index < 3; index++)
            {
                if (instruction == target && text && index == 1)
                    return checked((int)stream.Position);
                int stringLength = reader.ReadInt32();
                if (stringLength >= 0)
                    stream.Position += stringLength;
            }
            if (instruction == target)
                return checked((int)stream.Position);
            stream.Position += sizeof(int) + sizeof(long) + sizeof(double) + sizeof(bool);
        }

        throw new InvalidOperationException("Missing bytecode instruction.");
    }

    private static void WriteModifiedArtifact(string artifact, byte[] bytes)
    {
        var digest = System.Security.Cryptography.SHA256.HashData(bytes.AsSpan(0, bytes.Length - 32));
        digest.CopyTo(bytes.AsSpan(bytes.Length - 32));
        File.WriteAllBytes(artifact, bytes);
    }

    private static void WithDirectory(Action<string> action)
    {
        var directory = Directory.CreateTempSubdirectory("geobasic-bytecode-");
        try
        {
            action(directory.FullName);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static string Write(string directory, string file, string source)
    {
        var path = Path.Combine(directory, file);
        File.WriteAllText(path, source);
        return path;
    }

    private static BasicException ExpectError(Action action, string fragment)
    {
        try
        {
            action();
        }
        catch (BasicException ex) when (ex.Message.Contains(fragment, StringComparison.OrdinalIgnoreCase))
        {
            return ex;
        }
        throw new InvalidOperationException($"Expected a BASIC diagnostic containing '{fragment}'.");
    }

    private static void ExpectOutput(StringWriter output, string expected)
    {
        var actual = output.ToString().Replace("\r\n", "\n").TrimEnd('\n');
        if (actual != expected)
            throw new InvalidOperationException($"Expected '{expected}', received '{actual}'.");
    }
}
