using GeoBasic.Core;

internal static class HttpResponseTests
{
    public static void TypeSemantics()
    {
        BasicEngine.Check("""
            Dim response As HttpResponse
            Dim code As Integer = response.StatusCode
            Dim reason As String = response.ReasonPhrase
            Dim body As String = response.Body
            Dim data As BinaryData = response.Data
            Dim successful As Boolean = response.IsSuccess
            Dim headers As Dictionary(Of String,String[]) = response.Headers
            Dim values As String[] = response.HeaderValues("X-Test")
            """);

        ExpectError("Dim response = New HttpResponse()", "cannot be constructed directly");
        ExpectError("Dim response As HttpResponse\nresponse.StatusCode = 500", "read-only");
        ExpectError("Dim response As HttpResponse\nresponse.Body = \"changed\"", "read-only");
        ExpectError("Dim response As HttpResponse\nresponse.Data = BinaryByte(1)", "read-only");
        ExpectError("Dim response As HttpResponse\nPrint response.HeaderValues(42)", "expects String");
        ExpectError("Dim response As HttpResponse\nPrint response.HeaderValues()", "expects 1");
        ExpectError("Dim response As HttpResponse\nPrint response.HeaderValues", "must be called");
        ExpectError("Dim response As HttpResponse\nPrint response.StatusCode()", "not a method");
        ExpectError("Dim response As HttpResponse\nPrint response.Unknown", "no property");
        ExpectError("Class HttpResponse\nEnd Class", "built-in type");

        const string module = """
            Module Responses
            Function Echo(value As HttpResponse) As HttpResponse
                Return value
            End Function
            Function Status(value As HttpResponse) As Integer
                Return value.StatusCode
            End Function
            Function Headers(value As HttpResponse) As Dictionary(Of String,String[])
                Return value.Headers
            End Function
            End Module
            """;
        const string entry = """
            Import Responses
            Function Reference(Of T As Class)(item As T) As T
                Return item
            End Function
            Dim response As hTtPrEsPoNsE
            Dim history = New List(Of HttpResponse)()
            history.Add(Responses.Echo(response))
            Dim items = New HttpResponse[1]
            items[0] = Reference(response)
            Print history[0] = Nothing
            Print items[0] = Nothing
            Try
                Print Responses.Status(response)
            Catch error
                Print error.Message
            End Try
            Try
                Print response.HeaderValues("X-Test").Length
            Catch error
                Print error.Message
            End Try
            """;
        var directory = Directory.CreateTempSubdirectory("geobasic-http-response-");
        try
        {
            string modulePath = Path.Combine(directory.FullName, "Responses.bas");
            string moduleCompiled = Path.ChangeExtension(modulePath, ".blc");
            string entryPath = Path.Combine(directory.FullName, "main.bas");
            string entryCompiled = Path.ChangeExtension(entryPath, ".blc");
            File.WriteAllText(modulePath, module);
            File.WriteAllText(entryPath, entry);
            VerifyRun(entryPath);
            BasicEngine.CompileFile(modulePath, moduleCompiled);
            File.Delete(modulePath);
            VerifyRun(entryPath);
            BasicEngine.CompileFile(entryPath, entryCompiled);
            File.Delete(moduleCompiled);
            File.Delete(entryPath);
            VerifyRun(entryCompiled);
        }
        finally { directory.Delete(recursive: true); }
        DebugInspection();
    }

    private static void DebugInspection()
    {
        var directory = Directory.CreateTempSubdirectory("geobasic-http-debug-");
        try
        {
            foreach (bool compiled in new[] { false, true })
            {
                using var server = new HttpTests.LoopbackServer();
                string sourcePath = Path.Combine(directory.FullName, "main.bas");
                string compiledPath = Path.ChangeExtension(sourcePath, ".blc");
                File.WriteAllText(sourcePath, $$"""
                    Dim response = HttpRequest("GET", "{{server.Url}}/metadata")
                    Print response.StatusCode
                    """);
                if (compiled)
                    BasicEngine.CompileFile(sourcePath, compiledPath);
                var program = BasicEngine.PrepareDebugFile(compiled ? compiledPath : sourcePath);
                var observer = new ResponseObserver();
                using var output = new StringWriter();
                program.Run(output, null, observer);
                if (!observer.Inspected || output.ToString().Trim() != "401")
                    throw new InvalidOperationException("HTTP response was not inspected on the expected BASIC statement.");
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    private sealed class ResponseObserver : IBasicDebugger
    {
        public bool Inspected { get; private set; }

        public void OnStatement(SourceSpan location, int depth, Func<IReadOnlyList<DebugFrame>> getFrames)
        {
            if (location.Line != 2)
                return;
            var response = getFrames()[0].Variables.Single(variable => variable.Name == "response");
            var properties = response.ReadChildren!(0, 0).ToDictionary(property => property.Name);
            if (response.Type != "HttpResponse" || response.ChildCount != 7 ||
                !properties["Url"].Value.EndsWith("/metadata") ||
                properties["StatusCode"].Value != "401" || properties["ReasonPhrase"].Value != "Unauthorized" ||
                properties["Body"].Value != "denied" || properties["IsSuccess"].Value != "False")
                throw new InvalidOperationException("Incorrect HTTP response debugger variables.");

            var headers = properties["Headers"];
            if (headers.Type != "Dictionary(Of String,String[])")
                throw new InvalidOperationException("Incorrect HTTP response headers type.");
            var trace = headers.ReadChildren!(0, 0).Single(entry => entry.Value == "x-trace");
            var values = trace.ReadChildren!(0, 0).Single(field => field.Name == "Value");
            if (!values.ReadChildren!(0, 0).Select(value => value.Value).SequenceEqual(new[] { "first", "second" }))
                throw new InvalidOperationException("HTTP response debugger lost repeated header values.");
            Inspected = true;
        }
    }

    private static void VerifyRun(string path)
    {
        using var output = new StringWriter();
        BasicEngine.RunFile(path, output);
        string[] lines = output.ToString().Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        if (!lines.SequenceEqual(new[] { "True", "True", "Cannot access a member of Nothing.", "Cannot access a member of Nothing." }))
            throw new InvalidOperationException("Unexpected HttpResponse type behaviour: " + output);
    }

    private static void ExpectError(string source, string message)
    {
        try
        {
            BasicEngine.Check(source);
            throw new InvalidOperationException($"Expected HttpResponse diagnostic for: {source}");
        }
        catch (BasicException error) when (error.Message.Contains(message, StringComparison.OrdinalIgnoreCase)) { }
    }
}
