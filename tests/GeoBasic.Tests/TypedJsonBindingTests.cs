using GeoBasic.Core;

internal static class TypedJsonBindingTests
{
    public static void BindAndLink()
    {
        const string module = """
            Module TypedReaders
            Class Payload(Of T)
                Public Property Value As T
            End Class
            Function Decode(text As String) As Payload(Of Integer)
                Return JsonDeserialize(Of Payload(Of Integer))(text)
            End Function
            Function Encode(value As Payload(Of Integer)) As String
                Return value.JsonSerialize()
            End Function
            Function DecodeValue(Of T)(value As JsonValue) As T
                Return value.JsonDeserialize(Of T)()
            End Function
            End Module
            """;
        const string entry = """
            Import TypedReaders
            Sub Receive(value As Double)
                Print value + 0.5
            End Sub
            Function Copy(Of T)(value As T) As T
                Return JsonDeserialize(Of T)(JsonSerialize(value))
            End Function
            Dim instance = TypedReaders.Decode("{""Value"":42}")
            Print instance.Value
            Print JsonInt(JsonGet(ParseJson(TypedReaders.Encode(instance)), "Value"))
            Print TypedReaders.DecodeValue(Of Integer)(ParseJson("17"))
            Dim value = JsonDeserialize(Of TypedReaders.Payload(Of Integer))("{""Value"":43}")
            Print Copy(value).Value
            Print JsonDeserialize(Of Integer?)("null")
            Async("41".JsonDeserialize(Of Integer)() As Double, Receive)
            """;
        const string expected = "42\n42\n17\n43\nNothing\n41.5";
        var directory = Directory.CreateTempSubdirectory("geobasic-typed-json-binding-");
        try
        {
            string modulePath = Path.Combine(directory.FullName, "TypedReaders.bas");
            string moduleCompiled = Path.ChangeExtension(modulePath, ".blc");
            string entryPath = Path.Combine(directory.FullName, "main.bas");
            string entryCompiled = Path.ChangeExtension(entryPath, ".blc");
            File.WriteAllText(modulePath, module);
            File.WriteAllText(entryPath, entry);
            VerifyRun(entryPath, expected);
            BasicEngine.CompileFile(modulePath, moduleCompiled);
            File.Delete(modulePath);
            VerifyRun(entryPath, expected);
            using (var output = new StringWriter())
            {
                var session = new BasicSession(output);
                session.LoadFile(moduleCompiled);
                session.Submit("Dim value = TypedReaders.Decode(\"{\"\"Value\"\":42}\")");
                session.Submit("Print value.JsonSerialize().JsonDeserialize(Of TypedReaders.Payload(Of Integer))().Value");
                session.Submit("Print TypedReaders.DecodeValue(Of Integer)(ParseJson(\"21\"))");
                if (Text(output) != "42\n21")
                    throw new InvalidOperationException("Typed JSON calls did not retain their interactive bindings.");
                try
                {
                    session.Submit("Function JsonDeserialize(Of T)(text As String) As T\nReturn Nothing\nEnd Function");
                    throw new InvalidOperationException("An interactive declaration replaced an in-use built-in.");
                }
                catch (BasicException error) when (error.Message.Contains("already uses", StringComparison.OrdinalIgnoreCase)) { }
            }
            BasicEngine.CompileFile(entryPath, entryCompiled);
            File.Delete(moduleCompiled);
            File.Delete(entryPath);
            VerifyRun(entryCompiled, expected);
        }
        finally { directory.Delete(recursive: true); }
    }

    public static void Validation()
    {
        BasicEngine.Check("""
            Class Model
                Public Property Items As List(Of Integer)
            End Class
            Dim value = JsonDeserialize(Of Model)(ParseJson("{}"))
            Dim text As String = value.JsonSerialize()
            Dim copy = text.JsonDeserialize(Of Model)()
            Dim numbers = JsonDeserialize(Of Integer[])("[1,2]")
            Dim lookup = JsonDeserialize(Of Dictionary(Of String,Integer))("{}")
            Print JsonSerialize(Nothing)
            """);

        ExpectError("Print JsonSerialize()", "expects 1 argument");
        ExpectError("Print JsonSerialize(Of Integer)(42)", "generic arguments");
        ExpectError("Print JsonDeserialize(\"42\")", "requires one explicit type argument");
        ExpectError("Print JsonDeserialize(Of Integer, String)(\"42\")", "requires one explicit type argument");
        ExpectError("Print JsonDeserialize(Of Integer)(42)", "expects String or JsonValue");
        ExpectError("Dim text = \"42\"\nPrint text.JsonDeserialize()", "requires one explicit type argument");
        ExpectError("Print JsonDeserialize(Of Unknown)(\"{}\")", "type");
        ExpectError("Dim value As HttpResponse\nPrint JsonSerialize(value)", "cannot be mapped to JSON");
        ExpectError("Print JsonDeserialize(Of Exception)(\"{}\")", "cannot be mapped to JSON");
        ExpectError("Dim values As Dictionary(Of Integer,String)\nPrint JsonSerialize(values)", "require String keys");
        ExpectError("Print JsonDeserialize(Of List(Of Dictionary(Of Double,Integer)))(\"[]\")", "require String keys");
        ExpectError("Dim value As String = JsonDeserialize(Of Integer)(\"42\")", "expects String");

        using var output = new StringWriter();
        BasicEngine.Run("""
            Function JsonSerialize(value As Integer) As String
                Return "user"
            End Function
            Function JsonDeserialize(Of T)(source As String, value As T) As T
                Return value
            End Function
            Print JsonSerialize(42)
            Print JsonDeserialize(Of Integer)("ignored", 12)
            Print "ignored".JsonDeserialize(Of Integer)(13)
            """, output);
        if (Text(output) != "user\n12\n13")
            throw new InvalidOperationException("User routine precedence was not retained.");
    }

    private static void VerifyRun(string path, string expected)
    {
        using var output = new StringWriter();
        BasicEngine.RunFile(path, output);
        if (Text(output) != expected)
            throw new InvalidOperationException("Unexpected typed JSON output: " + output);
    }

    private static string Text(StringWriter output) => output.ToString().Replace("\r\n", "\n").TrimEnd('\n');

    private static void ExpectError(string source, string message)
    {
        try
        {
            BasicEngine.Check(source);
            throw new InvalidOperationException($"Expected typed JSON diagnostic for: {source}");
        }
        catch (BasicException error) when (error.Message.Contains(message, StringComparison.OrdinalIgnoreCase)) { }
    }
}
