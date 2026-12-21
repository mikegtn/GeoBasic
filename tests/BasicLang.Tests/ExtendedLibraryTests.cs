using BasicLang.Core;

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
        var directory = Directory.CreateTempSubdirectory("basiclang-library-");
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
