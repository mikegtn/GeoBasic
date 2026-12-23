using GeoBasic.Core;

internal static class ExtendedLibraryTests
{
    public static void TextFiles()
    {
        WithDirectory(directory =>
        {
            var folder = Quote(Path.Combine(directory, "railway"));
            var file = Quote(Path.Combine(directory, "railway", "notes.txt"));
            using var output = new StringWriter();
            BasicEngine.Run($"""
                CreateDirectory({folder})
                Dim lines = Split("Bath|Bristol", "|")
                WriteLines({file}, lines)
                AppendText({file}, "London")
                Print DirectoryExists({folder})
                Print FileExists({file})
                Print Len(ListFiles({folder}))
                Print Join(ReadLines({file}), "|")
                Print FileSize({file})
                """, output);
            ExpectOutput(output, "True\nTrue\n1\nBath|Bristol|London\n19");
        });
    }

    public static void CompilerRoutines()
    {
        WithDirectory(directory =>
        {
            var library = Path.Combine(directory, "Helpers.bas");
            var libraryArtifact = Path.ChangeExtension(library, ".blc");
            var source = Path.Combine(directory, "source program.bas");
            var artifact = Path.ChangeExtension(source, ".blc");
            File.WriteAllText(library, "Module Helpers\nFunction Answer() As Integer\nReturn 42\nEnd Function\nEnd Module");
            File.WriteAllText(source, "Import Helpers\nPrint Helpers.Answer()");

            var caller = Path.Combine(directory, "compiler.bas");
            var compiledCaller = Path.ChangeExtension(caller, ".blc");
            File.WriteAllText(caller, $"""
                CheckFile({Quote(library)})
                CompileFile({Quote(library)}, {Quote(libraryArtifact)})
                CheckFile({Quote(libraryArtifact)})
                CheckFile({Quote(source)})
                CompileFile({Quote(source)}, {Quote(artifact)})
                CheckFile({Quote(artifact)})
                Print "compiled"
                """);
            BasicEngine.CompileFile(caller, compiledCaller);
            foreach (var entry in new[] { caller, compiledCaller })
            {
                File.Delete(libraryArtifact);
                File.Delete(artifact);
                using var output = new StringWriter();
                BasicEngine.RunFile(entry, output);
                ExpectOutput(output, "compiled");
                using var programOutput = new StringWriter();
                BasicEngine.RunFile(artifact, programOutput);
                ExpectOutput(programOutput, "42");
            }
        });
    }

    public static void CompilerFailuresAndTransactions()
    {
        WithDirectory(directory =>
        {
            var library = Path.Combine(directory, "Helpers.bas");
            var source = Path.Combine(directory, "source.bas");
            var artifact = Path.ChangeExtension(source, ".blc");
            var missing = Path.Combine(directory, "missing.bas");
            var blocked = Path.Combine(directory, "blocked.blc");
            File.WriteAllText(library, "Module Helpers\nFunction Answer() As Integer\nReturn 42\nEnd Function\nEnd Module");
            File.WriteAllText(source, "Import Helpers\nPrint Helpers.Answer()");
            BasicEngine.CompileFile(source, artifact);
            var original = File.ReadAllBytes(artifact);
            File.WriteAllText(library, "Module Helpers\nFunction Answer() As Integer\nReturn \"bad\"\nEnd Function\nEnd Module");

            var caller = Path.Combine(directory, "compiler.bas");
            var compiledCaller = Path.ChangeExtension(caller, ".blc");
            File.WriteAllText(caller, $"""
                Try
                    CheckFile({Quote(source)})
                Catch err
                    Print err.Source = {Quote(library)}
                    Print err.Line
                    Print err.Column > 0
                    Print InStr(err.Message, "Integer") > 0
                End Try
                Try
                    CompileFile({Quote(source)}, {Quote(artifact)})
                Catch err
                    Print err.Source = {Quote(library)}
                    Print err.Line
                    Print err.Column > 0
                    Print InStr(err.Message, "Integer") > 0
                End Try
                Try
                    CheckFile({Quote(missing)})
                Catch err
                    Print InStr(err.Message, "CheckFile") > 0
                End Try
                Try
                    Transaction
                        CheckFile({Quote(artifact)})
                    End Transaction
                Catch err
                    Print InStr(err.Message, "Transaction") > 0
                End Try
                Try
                    Transaction
                        CompileFile({Quote(source)}, {Quote(blocked)})
                    End Transaction
                Catch err
                    Print InStr(err.Message, "Transaction") > 0
                End Try
                """);
            BasicEngine.CompileFile(caller, compiledCaller);
            foreach (var entry in new[] { caller, compiledCaller })
            {
                using var output = new StringWriter();
                BasicEngine.RunFile(entry, output);
                ExpectOutput(output, "True\n3\nTrue\nTrue\nTrue\n3\nTrue\nTrue\nTrue\nTrue\nTrue");
                if (!original.SequenceEqual(File.ReadAllBytes(artifact)) || File.Exists(blocked))
                    throw new InvalidOperationException("A failed or rejected compilation modified the output.");
            }
        });
    }

    public static void CsvRoundTrip()
    {
        WithDirectory(directory =>
        {
            string inputPath = Path.Combine(directory, "input.csv");
            string outputPath = Path.Combine(directory, "output.csv");
            File.WriteAllText(inputPath, "Name,Note\r\n\"Bath, Spa\",\"line one\nline \"\"two\"\"\"\r\n");
            var input = Quote(inputPath);
            var file = Quote(outputPath);
            using var output = new StringWriter();
            BasicEngine.Run($"""
                Dim original = ReadCsv({input})
                Dim edited = CsvSetCell(original, 1, 0, "Bristol")
                WriteCsv({file}, edited)
                Dim roundtrip = ReadCsv({file})
                Print CsvRows(roundtrip)
                Print CsvColumns(roundtrip)
                Print CsvCell(original, 1, 0)
                Print CsvCell(roundtrip, 1, 0)
                Print CsvCell(roundtrip, 1, 1)
                """, output);
            ExpectOutput(output, "2\n2\nBath, Spa\nBristol\nline one\nline \"two\"");
        });
    }

    public static void JsonRoundTrip()
    {
        WithDirectory(directory =>
        {
            var file = Quote(Path.Combine(directory, "data.json"));
            using var output = new StringWriter();
            BasicEngine.Run($"""
                Dim original = JsonObject()
                Dim values = JsonArray()
                values = JsonAppend(values, JsonFromInt(216))
                values = JsonAppend(values, JsonNull())
                Dim data = JsonSet(original, "seats", values)
                WriteJson({file}, data)
                Dim decoded = ReadJson({file})
                Print JsonLength(original)
                Print Join(JsonKeys(decoded), ",")
                Print JsonInt(JsonAt(JsonGet(decoded, "seats"), 0))
                Print JsonKind(JsonAt(JsonGet(decoded, "seats"), 1))
                """, output);
            ExpectOutput(output, "0\nseats\n216\nNull");
        });
    }

    public static void CsvEncodingFailure()
    {
        WithDirectory(directory =>
        {
            var path = Path.Combine(directory, "preserve.csv");
            File.WriteAllText(path, "keep");
            try
            {
                BasicEngine.Run($"""
                    Dim table = ParseCsv("Header")
                    table = CsvSetCell(table, 0, 0, Left("😀", 1))
                    WriteCsv({Quote(path)}, table)
                    """, TextWriter.Null);
                throw new InvalidOperationException("Expected a CSV encoding error.");
            }
            catch (BasicException ex) when (ex.Message.Contains("Unicode", StringComparison.OrdinalIgnoreCase))
            {
                if (File.ReadAllText(path) != "keep")
                    throw new InvalidOperationException("Failed CSV encoding modified the existing file.");
            }
        });
    }

    public static void ModuleTemporalTypes()
    {
        using var output = new StringWriter();
        var session = new BasicSession(output);
        session.Submit("""
            Module Timing
                Function Finish(start As DateTime, elapsed As Duration) As DateTime
                    Return start + elapsed
                End Function
            End Module
            """);
        session.Submit("""
            Dim arrival As DateTime = Timing.Finish(MakeDateTime(2026, 12, 21, 10, 30, 0), Minutes(45))
            Print FormatDateTime(arrival, "HH:mm")
            """);
        ExpectOutput(output, "11:15");
    }

    private static string Quote(string path) => "\"" + path.Replace("\"", "\"\"") + "\"";

    private static void WithDirectory(Action<string> action)
    {
        var directory = Directory.CreateTempSubdirectory("geobasic-library-");
        try
        {
            action(directory.FullName);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static void ExpectOutput(StringWriter output, string expected)
    {
        var actual = output.ToString().Replace("\r\n", "\n").TrimEnd('\n');
        if (actual != expected)
            throw new InvalidOperationException($"Expected '{expected}', received '{actual}'.");
    }
}
