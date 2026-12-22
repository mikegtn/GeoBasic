using GeoBasic.Core;

internal static class ApiLanguageTests
{
    public static void Run()
    {
        CheckSourceAndBytecode();
        CheckCompiledModule();
        CheckDiagnostics();
        CheckInteractiveState();
        CheckDebugging();
    }

    private static void CheckSourceAndBytecode()
    {
        var directory = Directory.CreateTempSubdirectory("geobasic-api-language-");
        try
        {
            foreach (bool compiled in new[] { false, true })
            {
                using var server = new HttpTests.LoopbackServer();
                string source = $$"""
                    Class GeoShade Inherits API
                        Public Calls As Integer

                        Public Sub New(url As String)
                            MyBase.New(url)
                        End Sub

                        Protected Overrides Function Call(method As String, path As String, body As String?, contentType As String?) As HttpResponse
                            Me.Calls = Me.Calls + 1
                            If path = "stations" Then
                                path = "/get?value=42"
                            End If
                            Return MyBase.Call(method, path, body, contentType)
                        End Function

                        Public Function GetData() As String
                            Return Me.Get("stations").Body
                        End Function
                    End Class

                    Sub Completed(value As String)
                        Print value
                    End Sub

                    Dim geo = New GeoShade("{{server.Url}}")
                    Dim client As API = geo
                    Print geo.GetData()
                    Print client.Get("stations").Body
                    client.AuthType = "Basic"
                    client.AuthUser = "café"
                    client.AuthToken = "s:ecret"
                    client.SetHeader("X-Client", "geobasic")
                    Print client.Request("GET", "/basic").Body
                    client.AuthType = "None"
                    Print client.Patch("/request-body", "payload", "text/plain").StatusCode
                    client.RemoveHeader("X-Client")
                    Print geo.Calls
                    Print JsonSerialize(geo)
                    Print TryCast(client, GeoShade).Calls
                    Try
                        Transaction
                            client.Get("stations")
                        End Transaction
                    Catch error
                        Print "request rejected"
                    End Try
                    Try
                        Transaction
                            client.AuthType = "Bearer"
                        End Transaction
                    Catch error
                        Print client.AuthType
                    End Try
                    Dim direct = New API()
                    direct.Endpoint = "{{server.Url}}"
                    Print direct.Get("/get?value=42").Body
                    direct.Endpoint = "{{server.Url}}/v1"
                    direct.AuthType = "Bearer"
                    direct.AuthToken = "test.token-42"
                    Print direct.Discover().JsonGet("paths").JsonGet("/stations").JsonGet("get").JsonGet("summary").JsonString()
                    Wait(geo.GetData() As String, Completed)
                    Print geo.Calls
                    """;
                using var output = new StringWriter();
                if (compiled)
                {
                    string path = Path.Combine(directory.FullName, "program.bas");
                    string bytecode = Path.ChangeExtension(path, ".blc");
                    File.WriteAllText(path, source);
                    BasicEngine.CompileFile(path, bytecode);
                    var artifact = BytecodeFile.Read(bytecode);
                    Require(!artifact.Syntax.Classes.Any(declaration => declaration.Name == "API"),
                        "The runtime API declaration must not be persisted in bytecode metadata.");
                    File.Delete(path);
                    BasicEngine.RunFile(bytecode, output);
                }
                else BasicEngine.Run(source, output);

                string[] expected =
                [
                    "café", "café", "basic ok", "201", "4", "{\"Calls\":4}", "4", "request rejected", "None",
                    "café", "List stations", "café", "5"
                ];
                Require(output.ToString().ReplaceLineEndings("\n").TrimEnd('\n') == string.Join('\n', expected),
                    "Unexpected API result: " + output);
                server.VerifyRequests(7);
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    private static void CheckCompiledModule()
    {
        var directory = Directory.CreateTempSubdirectory("geobasic-api-module-");
        try
        {
            string module = Path.Combine(directory.FullName, "Railway.bas");
            string bytecode = Path.ChangeExtension(module, ".blc");
            File.WriteAllText(module, """
                Module Railway
                Class Service Inherits API
                    Public Function Station() As String
                        Return Me.Get("/get?value=42").Body
                    End Function
                End Class
                End Module
                """);
            BasicEngine.CompileFile(module, bytecode);
            File.Delete(module);
            using var server = new HttpTests.LoopbackServer();
            string caller = Path.Combine(directory.FullName, "caller.bas");
            File.WriteAllText(caller, $$"""
                Import Railway
                Dim railway = New Railway.Service()
                railway.Endpoint = "{{server.Url}}"
                Print railway.Station()
                """);
            using var output = new StringWriter();
            BasicEngine.RunFile(caller, output);
            Require(output.ToString().Trim() == "café", "Imported source-less API subclass.");
            string compiled = Path.ChangeExtension(caller, ".blc");
            BasicEngine.CompileFile(caller, compiled);
            File.Delete(bytecode);
            File.Delete(caller);
            output.GetStringBuilder().Clear();
            BasicEngine.RunFile(compiled, output);
            Require(output.ToString().Trim() == "café", "Linked API subclass in standalone bytecode.");
            server.VerifyRequests(2);
        }
        finally { directory.Delete(recursive: true); }
    }

    private static void CheckDiagnostics()
    {
        Reject("Class API\nEnd Class\n", "built-in type");
        Reject("Dim client = New API()\nPrint client.AuthToken\n", "write-only");
        Reject("Dim client = New API()\nclient.Call(\"GET\", \"\", Nothing, Nothing)\n", "protected");
        Reject("Dim client = New API()\nclient.Request(\"GET\")\n", "2 to 4 arguments");
        Reject("Dim client = New API(123)\n", "endpoint");
        Reject("Dim client = New API()\nclient.Get(\"a\", \"b\")\n", "1 arguments");
        Reject("""
            Class Broken Inherits API
                Protected Overrides Function Call(method As String, path As String) As HttpResponse
                    Return Nothing
                End Function
            End Class
            """, "match the base member signature");
        BasicEngine.Check("Dim client = New API()\nDim connection As MCPServer = client.ConnectMCP()\n");
    }

    private static void CheckInteractiveState()
    {
        using var output = new StringWriter();
        using var session = new BasicSession(output);
        session.Submit("Dim client = New API(\"https://test.invalid\")\nclient.AuthType = \"Bearer\"\n");
        session.Submit("Print client.AuthType\n");
        Require(output.ToString().Trim() == "Bearer", "Interactive API native state survives submissions.");
    }

    private static void CheckDebugging()
    {
        var directory = Directory.CreateTempSubdirectory("geobasic-api-debug-");
        try
        {
            using var server = new HttpTests.LoopbackServer();
            string source = Path.Combine(directory.FullName, "api.bas");
            string bytecode = Path.ChangeExtension(source, ".blc");
            File.WriteAllText(source, $$"""
                Class Service Inherits API
                    Protected Overrides Function Call(method As String, path As String, body As String?, contentType As String?) As HttpResponse
                        Return MyBase.Call(method, path, body, contentType)
                    End Function
                End Class
                Sub Complete(response As HttpResponse)
                    Print response.Body
                End Sub
                Dim client = New Service()
                client.Endpoint = "{{server.Url}}"
                client.AuthType = "Bearer"
                client.AuthToken = "private-test-credential"
                Wait(client.Get("/get?value=42") As HttpResponse, Complete)
                """);
            BasicEngine.CompileFile(source, bytecode);
            foreach (string program in new[] { source, bytecode })
            {
                var observer = new ApiDebugObserver();
                var debugProgram = BasicEngine.PrepareDebugFile(program);
                Require(debugProgram.Locations.All(span => span.SourceName != "<native API>"),
                    "The native API has no source locations for breakpoints.");
                using var output = new StringWriter();
                debugProgram.Run(output, null, observer);
                Require(observer.WorkerCanStepInto && observer.SawOverride && observer.SawConfiguration && output.ToString().Trim() == "café",
                    "Native API worker must be able to step into the user override and inspect non-secret configuration.");
            }
            server.VerifyRequests(2);
        }
        finally { directory.Delete(recursive: true); }
    }

    private sealed class ApiDebugObserver : IBasicDebugger
    {
        public bool WorkerCanStepInto { get; private set; }
        public bool SawOverride { get; private set; }
        public bool SawConfiguration { get; private set; }

        public IBasicDebugger StartWorker(string name, CancellationToken cancellation, bool canStepInto)
        {
            WorkerCanStepInto = canStepInto;
            return this;
        }

        public void OnStatement(SourceSpan location, int depth, Func<IReadOnlyList<DebugFrame>> getFrames)
        {
            var frames = getFrames();
            if (frames.Any(frame => frame.Name.EndsWith(".Call", StringComparison.Ordinal))) SawOverride = true;
            var client = frames.SelectMany(frame => frame.Variables).FirstOrDefault(variable => variable.Name == "client");
            if (client?.ReadChildren is null) return;
            var configuration = client.ReadChildren(0, client.ChildCount);
            Require(configuration.All(member => member.Name != "AuthToken" && member.Value != "private-test-credential"),
                "Inspecting an API client must never reveal the native authentication token.");
            if (configuration.Any(member => member.Name == "AuthType" && member.Value == "Bearer")) SawConfiguration = true;
        }
    }

    private static void Reject(string source, string diagnostic)
    {
        try { BasicEngine.Check(source); }
        catch (BasicException error)
        {
            Require(error.Message.Contains(diagnostic, StringComparison.OrdinalIgnoreCase), error.Message);
            return;
        }
        throw new InvalidOperationException("Expected API diagnostic: " + diagnostic);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
