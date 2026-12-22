using GeoBasic.Core;

internal static class NullableStringTests
{
    public static void Run()
    {
        const string module = """
            Module NullableValues
            Function Missing() As String?
                Return Nothing
            End Function
            Function Echo(Of T)(value As T) As T
                Return value
            End Function
            End Module
            """;
        const string source = """
            Import NullableValues
            Type Row
                Note As String?
            End Type
            Class RecordHolder
                Public Property Note As String?
                Public FieldNote As String?
            End Class
            Class Box(Of T)
                Public Property Value As T
            End Class
            Dim optional = NullableValues.Missing()
            Print optional = Nothing
            optional = ""
            Print optional <> Nothing
            Print optional = ""
            optional = "Bath"
            Dim forwarded = NullableValues.Echo(optional)
            Print forwarded = "Bath"
            forwarded = Nothing
            Print ToStr(forwarded)
            Dim items = New String?[2]
            Print items[0] = Nothing
            items[0] = "Weston"
            Print items[0]
            items[0] = Nothing
            Print items[0] = items[1]
            Dim list = New List(Of String?)()
            list.Add(Nothing)
            list.Add("Bristol")
            Print list[0] = Nothing
            Print list.ToArray()[1]
            Dim map = New Dictionary(Of String,String?)()
            map.Add("note", Nothing)
            Print map["note"] = Nothing
            map["note"] = ""
            Print map["note"] <> Nothing
            Dim row As Row
            Print JsonSerialize(row)
            row = JsonDeserialize(Of Row)("{""Note"":""Cardiff""}")
            Print row.Note
            row = JsonDeserialize(Of Row)("{""Note"":null}")
            Print row.Note = Nothing
            Dim holder = New RecordHolder()
            Print holder.Note = Nothing
            Print holder.FieldNote = Nothing
            holder.Note = "Exeter"
            holder.FieldNote = "Swindon"
            Print holder.Note
            Print holder.FieldNote
            Dim box = New Box(Of String?)()
            box.Value = ""
            Print box.Value <> Nothing
            box.Value = Nothing
            Print JsonSerialize(box.Value)
            Try
                Transaction
                    optional = Nothing
                    Throw "rollback"
                End Transaction
            Catch err
                Print err.Message
            End Try
            Print optional
            Dim inspected = NullableValues.Missing()
            Print inspected = Nothing
            """;
        const string expected = "True\nTrue\nTrue\nTrue\nNothing\nTrue\nWeston\nTrue\nTrue\nBristol\nTrue\nTrue\n{\"Note\":null}\nCardiff\nTrue\nTrue\nTrue\nExeter\nSwindon\nTrue\nnull\nrollback\nBath\nTrue";
        var directory = Directory.CreateTempSubdirectory("geobasic-nullable-string-");
        try
        {
            string modulePath = Path.Combine(directory.FullName, "NullableValues.bas");
            string moduleCompiled = Path.ChangeExtension(modulePath, ".blc");
            string sourcePath = Path.Combine(directory.FullName, "main.bas");
            string compiledPath = Path.ChangeExtension(sourcePath, ".blc");
            File.WriteAllText(modulePath, module);
            File.WriteAllText(sourcePath, source);
            VerifyRun(sourcePath, expected);
            BasicEngine.CompileFile(modulePath, moduleCompiled);
            File.Delete(modulePath);
            VerifyRun(sourcePath, expected);
            BasicEngine.CompileFile(sourcePath, compiledPath);
            VerifyRun(compiledPath, expected);
        }
        finally
        {
            directory.Delete(recursive: true);
        }

        ExpectCheckError("Dim optional As String?\nDim required As String = optional", "expects String");
        ExpectCheckError("Dim optional As String?\nPrint optional & \"suffix\"", "does not accept");
        ExpectCheckError("Dim optional As String?\nPrint Len(optional)", "expects String or array");
        ExpectCheckError("Dim optional As String?\nPrint optional < \"text\"", "does not accept");
        ExpectCheckError("Dim map As Dictionary(Of String?,String)", "key type");
        ExpectCheckError("Dim required As String = Nothing", "expects String");
        ExpectCheckError("Function Identity(Of T As Structure)(value As T) As T\nReturn value\nEnd Function\nDim optional As String?\nPrint Identity(optional)", "does not satisfy constraint");
    }

    private sealed class NullableObserver : IBasicDebugger
    {
        public bool Inspected { get; private set; }

        public void OnStatement(SourceSpan location, int depth, Func<IReadOnlyList<DebugFrame>> getFrames)
        {
            var locals = getFrames()[0].Variables;
            var value = locals.SingleOrDefault(variable => variable.Name == "inspected");
            if (value is null)
                return;
            if (value.Type != "String?" || value.Value != "Nothing")
                throw new InvalidOperationException("Nullable String debugger type or value is incorrect.");
            Inspected = true;
        }
    }

    private static void VerifyRun(string path, string expected)
    {
        using var output = new StringWriter();
        BasicEngine.RunFile(path, output);
        string actual = output.ToString().ReplaceLineEndings("\n").TrimEnd('\n');
        if (actual != expected)
            throw new InvalidOperationException($"Unexpected Nullable String output:\n{actual}");

        var observer = new NullableObserver();
        BasicEngine.PrepareDebugFile(path).Run(TextWriter.Null, null, observer);
        if (!observer.Inspected)
            throw new InvalidOperationException("Nullable String debugger did not inspect the final statement.");
    }

    private static void ExpectCheckError(string source, string diagnostic)
    {
        try
        {
            BasicEngine.Check(source);
            throw new InvalidOperationException($"Expected a type error for: {source}");
        }
        catch (BasicException error) when (error.Message.Contains(diagnostic, StringComparison.OrdinalIgnoreCase)) { }
    }
}
