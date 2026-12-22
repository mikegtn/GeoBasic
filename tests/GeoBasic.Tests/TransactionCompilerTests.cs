using GeoBasic.Core;

internal static class TransactionCompilerTests
{
    public static void Run()
    {
        ExpectError(() => BasicEngine.Check("Dim Transaction = 1"), "identifier");
        ExpectError(() => BasicEngine.Check("Transaction\n    Dim value = 1"), "End Transaction");
        ExpectError(() => BasicEngine.Check("Transaction\n    Dim local = 1\nEnd Transaction\nPrint local"), "local");

        var directory = Directory.CreateTempSubdirectory("geobasic-transaction-compiler-");
        try
        {
            string library = Path.Combine(directory.FullName, "Library.bas");
            File.WriteAllText(library, """
                Module Library
                    Function Echo(Of T)(input As T) As T
                        Transaction
                            Dim result = input
                            Return result
                        End Transaction
                    End Function
                End Module
                """);
            string compiledLibrary = Path.ChangeExtension(library, ".blc");
            BasicEngine.CompileFile(library, compiledLibrary);
            File.Delete(library);

            string main = Path.Combine(directory.FullName, "main.bas");
            File.WriteAllText(main, """
                Import Library
                Class Counter
                    Public Value As Integer
                    Public Sub Advance(count As Integer)
                        For i As Integer = 1 To count
                            Me.Value = Me.Value + 1
                        Next
                    End Sub
                End Class
                Dim counter = New Counter()
                counter.Advance(3)
                Try
                    Transaction
                        counter.Advance(2)
                        Print "lost"
                        Throw "cancel"
                    End Transaction
                Catch
                End Try
                Print counter.Value
                Print Library.Echo(Of String)("generic")
                """);
            string compiled = Path.ChangeExtension(main, ".blc");
            BasicEngine.CompileFile(main, compiled);
            foreach (var path in new[] { main, compiled })
            {
                using var output = new StringWriter();
                BasicEngine.RunFile(path, output);
                if (output.ToString().ReplaceLineEndings("\n").TrimEnd('\n') != "3\ngeneric")
                    throw new InvalidOperationException($"Unexpected transaction compiler output: {output}");

                var debug = BasicEngine.PrepareDebugFile(path);
                if (!debug.Locations.Any(location => location.SourceName == main && location.Line == 15))
                    throw new InvalidOperationException("Transaction body is missing a debugger location.");
            }

            using var listing = new StringWriter();
            BasicEngine.DisassembleFile(compiled, listing);
            if (!listing.ToString().Contains("TransactionEnter ", StringComparison.Ordinal) ||
                !listing.ToString().Contains("EndTransaction", StringComparison.Ordinal))
                throw new InvalidOperationException("Transaction bytecode is missing its region markers.");

            string malformedSource = Path.Combine(directory.FullName, "malformed.bas");
            string malformedFile = Path.ChangeExtension(malformedSource, ".blc");
            File.WriteAllText(malformedSource, """
                If True Then
                    Transaction
                        Print "inside"
                    End Transaction
                End If
                """);
            BasicEngine.CompileFile(malformedSource, malformedFile);
            var artifact = BytecodeFile.Read(malformedFile);
            var instructions = artifact.Code.Find(BytecodeKeys.Main)!.Instructions.ToArray();
            int entry = Array.FindIndex(instructions, instruction => instruction.Code == OpCode.TransactionEnter);
            int branch = Array.FindIndex(instructions, instruction => instruction.Code == OpCode.JumpIfFalse);
            Rewrite(entry, entry);
            ExpectError(() => BasicEngine.CheckFile(malformedFile), "transaction region");
            Rewrite(branch, entry + 1);
            ExpectError(() => BasicEngine.CheckFile(malformedFile), "transaction boundary");

            void Rewrite(int address, int target)
            {
                var modified = (Instruction[])instructions.Clone();
                modified[address] = modified[address] with { Operand = target };
                var body = new BytecodeBody(BytecodeKeys.Main, modified);
                BytecodeFile.Write(malformedFile, artifact with { Code = new BytecodeProgram([body]) });
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static void ExpectError(Action action, string message)
    {
        try { action(); }
        catch (BasicException error) when (error.Message.Contains(message, StringComparison.OrdinalIgnoreCase)) { return; }
        throw new InvalidOperationException($"Expected a BASIC diagnostic containing '{message}'.");
    }
}
