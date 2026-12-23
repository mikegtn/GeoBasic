using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using GeoBasic.Core;

internal static class McpTests
{
    private const string ImagePng = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGP4z8DwHwAFAAH/iZk9HQAAAABJRU5ErkJggg==";

    public static void BinaryMedia()
    {
        foreach (bool legacy in new[] { false, true })
        foreach (bool compiled in new[] { false, true })
        {
            using var server = new LoopbackMcpServer(legacy);
            var directory = Directory.CreateTempSubdirectory("geobasic-mcp-media-");
            try
            {
                var path = Path.Combine(directory.FullName, "map.png");
                string source = $$"""
                    Function Identity(Of T As Class)(value As T) As T
                        Return value
                    End Function
                    Dim headers = New Dictionary(Of String,String)()
                    headers["Authorization"] = HttpBearerAuth("local-test")
                    Dim server = New MCPServer("{{server.Url}}", headers)
                    Print server.ListTools().Length
                    Dim result = server.Call("media")
                    Print result.JsonGet("content").JsonAt(0).JsonGet("text").JsonString()
                    Print MCPBinaryCount(result)
                    Dim image As BinaryData = MCPBinary(result)
                    Print image.MimeType
                    Print image.Length
                    Print image.Base64
                    Dim drawing As UICanvas = image.ToCanvas()
                    Print drawing.Width
                    Print drawing.Height
                    Print MCPBinary(result, 1).MimeType
                    Print MCPBinary(result, 2).Base64
                    image.Save("{{path}}")
                    Dim fromFile = ReadBinary("{{path}}", "image/png")
                    Print fromFile.Base64 = image.Base64
                    Dim fromBase64 = New BinaryData(image.Base64, image.MimeType)
                    Print fromBase64.Length = image.Length
                    Dim absent As BinaryData
                    Print absent = Nothing
                    Print Identity(image) = image
                    Print image.Identity() = image
                    Print fromBase64 = image
                    Dim images = New List(Of BinaryData)()
                    images.Add(image)
                    Print images[0].Length = image.Length
                    Dim args = JsonObject().JsonSet("image", JsonFromString(image.Base64))
                    args = args.JsonSet("mimeType", JsonFromString(image.MimeType))
                    Print server.CallText("upload", args)
                    Print server.CallBinary("media", JsonObject(), 1).MimeType
                    Dim resource = server.ReadResourceBinary("skill://media", 1)
                    Print resource.Base64
                    Print resource.MimeType
                    Print MCPBinaryCount(ParseJson("{""content"":[{""type"":""text"",""text"":""text only""}]}"))
                    Try
                        Print MCPBinaryCount(ParseJson("{""isError"":true,""content"":[]}"))
                    Catch error
                        Print "MCP error rejected"
                    End Try
                    Try
                        Dim broken = MCPBinary(ParseJson("{""content"":[{""type"":""image"",""data"":17}]}"))
                    Catch error
                        Print "malformed block rejected"
                    End Try
                    Try
                        Print MCPBinary(result, 3)
                    Catch error
                        Print "index rejected"
                    End Try
                    Try
                        Dim broken = New BinaryData("??", "image/png")
                    Catch error
                        Print "base64 rejected"
                    End Try
                    Try
                        Dim broken = New BinaryData("YQ==", "wrong")
                    Catch error
                        Print "MIME rejected"
                    End Try
                    Try
                        Dim text = New BinaryData("YQ==", "text/plain")
                        Dim badImage = text.ToCanvas()
                    Catch error
                        Print "nonimage rejected"
                    End Try
                    Try
                        Transaction
                            image.Save("{{path}}")
                        End Transaction
                    Catch error
                        Print "write rejected"
                    End Try
                    Try
                        Transaction
                            Dim read = ReadBinary("{{path}}")
                        End Transaction
                    Catch error
                        Print "read rejected"
                    End Try
                    Try
                        Transaction
                            Dim call = server.CallBinary("media")
                        End Transaction
                    Catch error
                        Print "MCP rejected"
                    End Try
                    server.Close()
                    """;
                var lines = Run(source, compiled);
                string[] expected = ["5", "Map preview", "3", "image/png", Convert.FromBase64String(ImagePng).Length.ToString(),
                    ImagePng, "1", "1", "audio/wav", "AAEC", "True", "True", "True", "True", "True", "False", "True", "uploaded", "audio/wav", "AQI=",
                    "application/octet-stream", "0", "MCP error rejected", "malformed block rejected", "index rejected",
                    "base64 rejected", "MIME rejected", "nonimage rejected", "write rejected", "read rejected", "MCP rejected"];
                Require(lines.SequenceEqual(expected), string.Join(" | ", lines));
                Require(File.ReadAllBytes(path).SequenceEqual(Convert.FromBase64String(ImagePng)), "MCP image bytes changed on save.");
                Require(server.ToolCalls == 3, "Extracting mixed MCP media invoked the tool again.");
                server.Verify(legacy ? 1 : 0);
            }
            finally { directory.Delete(recursive: true); }
        }
    }

    internal static void ApiBridge()
    {
        using var server = new LoopbackMcpServer(legacy: true);
        var api = new BasicApi(server.Url, default);
        api.WriteMember("AuthType", "Bearer", default);
        api.WriteMember("AuthToken", "local-test", default);
        using var mcp = (BasicMcpServer)api.CallMethod("ConnectMCP", [], default, default)!;
        Require(mcp.ServerName(default, default) == "loopback", "Authenticated MCP connection from an API instance.");
        Require(mcp.ListTools(default, default).Any(tool => tool.Name == "station"), "MCP discovery through API bridge.");
        var arguments = JsonValue.Parse(Encoding.UTF8.GetBytes("{\"station\":\"BRI\"}"));
        Require(mcp.CallText("station", arguments, default, default) == "Bristol Temple Meads", "MCP tool call from API instance.");
        mcp.Close(default, default);
        server.Verify(1);
    }

    public static void DiscoveryAndCalls()
    {
        foreach (bool legacy in new[] { false, true })
        foreach (bool compiled in new[] { false, true })
        {
            using var server = new LoopbackMcpServer(legacy);
            string source = $$"""
                Type ObjectPayload
                    Value As Integer
                End Type
                Dim headers = New Dictionary(Of String,String)()
                headers["Authorization"] = HttpBearerAuth("local-test")
                Dim railinfo = New MCPServer("{{server.Url}}", headers)
                Print railinfo.ServerName
                Dim tools = railinfo.ListTools()
                Print tools.Length
                Print tools[1].Name
                Print tools[1].InputSchema.JsonGet("type").JsonString()
                Print railinfo.Tools[1].Description
                Print railinfo.station("BRI")
                Print railinfo.station("BRI", True)
                Print railinfo.station(ParseJson("{""station"":""BRI""}"))
                Print railinfo.CallText("station", ParseJson("{""station"":""BRI""}"))
                Dim payload As ObjectPayload
                payload.Value = 7
                Print railinfo.objecttool(payload)
                Print railinfo.objecttool(ParseJson("{""payload"":{""Value"":7} }"))
                Print railinfo.structured().JsonDeserialize(Of Dictionary(Of String,Integer))()["count"]
                Print railinfo.Call("bad").JsonGet("isError").JsonBool()
                Print railinfo.Skills[0].Name
                Print railinfo.ListPrompts()[0].Description
                Print railinfo.GetPrompt("instructions").JsonGet("description").JsonString()
                Print railinfo.Resources[0].Uri
                Print railinfo.ListResources()[0].MimeType
                Print railinfo.ReadResource("skill://guide").JsonGet("contents").JsonAt(0).JsonGet("text").JsonString()
                Try
                    Print railinfo.station()
                Catch error
                    Print error.Message
                End Try
                Try
                    Print railinfo.unknownTool()
                Catch error
                    Print error.Message
                End Try
                Try
                    Print railinfo.CallText("bad")
                Catch error
                    Print error.Message
                End Try
                Try
                    Print railinfo.Call("protocol-error")
                Catch error
                    Print error.Message
                End Try
                railinfo.Close()
                Print railinfo.IsClosed
                Try
                    Print railinfo.station("BRI")
                Catch error
                    Print error.Message
                End Try
                """;
            var lines = Run(source, compiled);
            string[] expected = ["loopback", "5", "station", "object", "Station data", "Bristol Temple Meads",
                "Bristol Temple Meads", "Bristol Temple Meads", "Bristol Temple Meads", "seven", "seven", "42", "True", "instructions",
                "Reusable instruction", "Instructions", "skill://guide", "text/plain", "example guide"];
            Require(lines.Take(expected.Length).SequenceEqual(expected), string.Join(" | ", lines));
            Require(lines.Length == expected.Length + 6 && lines[19].Contains("requires argument 'station'") &&
                lines[20].Contains("does not advertise a tool") && lines[21].Contains("error result") &&
                lines[22].Contains("protocol error -32602") && lines[23] == "True" && lines[24].Contains("closed"),
                string.Join(" | ", lines));
            server.Verify(legacy ? 1 : 0);
        }
    }

    public static void WaitingAndLifetime()
    {
        foreach (bool compiled in new[] { false, true })
        {
            using var server = new LoopbackMcpServer(legacy: true);
            string source = $$"""
                Sub Show(value As String)
                    Print value
                End Sub
                Sub ToolCount(value As MCPTool[])
                    Print value.Length
                End Sub
                Dim headers = New Dictionary(Of String,String)()
                headers["Authorization"] = HttpBearerAuth("local-test")
                Dim railinfo = New MCPServer("{{server.Url}}", headers)
                Wait(railinfo.ListTools() As MCPTool[], ToolCount)
                Wait(railinfo.station("BRI") As String, Show, 5)
                Try
                    Wait(railinfo.CallText("slow") As String, Show, Seconds(0.25))
                Catch error
                    Print error.Message
                End Try
                Wait(railinfo.station("BRI") As String, Show, Seconds(5))
                Print "complete"
                Async(railinfo.station("BRI") As String, Show)
                """;
            var lines = Run(source, compiled);
            Require(lines.SequenceEqual(new[] { "5", "Bristol Temple Meads", "Wait timed out.", "Bristol Temple Meads", "complete", "Bristol Temple Meads" }),
                string.Join(" | ", lines));
            Require(server.SlowStarted.Wait(TimeSpan.FromSeconds(2)), "MCP slow request did not reach the test server.");
            // The server was not explicitly closed by BASIC. The execution releases it.
            server.Verify(1);
        }
    }

    public static void Validation()
    {
        static void CheckError(string source, string expected)
        {
            try { BasicEngine.Check(source); throw new InvalidOperationException("Expected type-check failure: " + source); }
            catch (BasicException error) { Require(error.Message.Contains(expected, StringComparison.OrdinalIgnoreCase), error.Message); }
        }
        CheckError("Dim server = New MCPServer(1)", "String");
        CheckError("Dim server = New MCPServer(\"http://localhost\", 1)", "Dictionary");
        CheckError("Dim tool = New MCPTool()", "cannot be constructed");
        CheckError("Dim server As MCPServer\nserver.Url = \"value\"", "read-only");
        CheckError("Dim server As MCPServer\nPrint server.CallText(1)", "String");
        CheckError("Dim server As MCPServer\nPrint server.CallText(\"tool\", 1)", "JsonValue");
        CheckError("Dim server As MCPServer\nPrint server.ListTools(1)", "expects 0");
        using var output = new StringWriter();
        BasicEngine.Run("""
            Try
                Dim server = New MCPServer("ftp://localhost")
            Catch error
                Print error.Message
            End Try
            Dim headers = New Dictionary(Of String,String)()
            headers["Mcp-Session-Id"] = "bogus"
            Try
                Dim server = New MCPServer("http://localhost", headers)
            Catch error
                Print error.Message
            End Try
            """, output);
        Require(output.ToString().Contains("HTTP or HTTPS") && output.ToString().Contains("cannot override"), output.ToString());
    }

    private static string[] Run(string source, bool compiled)
    {
        using var output = new StringWriter();
        if (!compiled)
            BasicEngine.Run(source, output);
        else
        {
            var directory = Directory.CreateTempSubdirectory("geobasic-mcp-");
            try
            {
                var path = Path.Combine(directory.FullName, "example.bas");
                var artifact = Path.Combine(directory.FullName, "example.blc");
                File.WriteAllText(path, source);
                BasicEngine.CompileFile(path, artifact);
                File.Delete(path);
                BasicEngine.RunFile(artifact, output);
            }
            finally { directory.Delete(recursive: true); }
        }
        return output.ToString().Split(['\r','\n'], StringSplitOptions.RemoveEmptyEntries);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    internal sealed class LoopbackMcpServer : IDisposable
    {
        private readonly HttpListener listener = new();
        private readonly CancellationTokenSource cancellation = new();
        private readonly Task serving;
        private readonly bool legacy;
        private readonly ConcurrentBag<Task> handlers = new();
        private readonly ConcurrentQueue<Exception> errors = new();
        private int deletes;
        private int discovered;
        private int initialized;
        private int paginated;
        private int toolCalls;
        public int ToolCalls => Volatile.Read(ref toolCalls);
        public ManualResetEventSlim SlowStarted { get; } = new();
        public string Url { get; }

        public LoopbackMcpServer(bool legacy)
        {
            this.legacy = legacy;
            using var tcp = new TcpListener(IPAddress.Loopback, 0);
            tcp.Start();
            int port = ((IPEndPoint)tcp.LocalEndpoint).Port;
            tcp.Stop();
            Url = $"http://127.0.0.1:{port}/mcp/";
            listener.Prefixes.Add(Url);
            listener.Start();
            serving = Task.Run(Serve);
        }

        private async Task Serve()
        {
            try
            {
                while (!cancellation.IsCancellationRequested)
                {
                    var context = await listener.GetContextAsync();
                    handlers.Add(Task.Run(() => Handle(context)));
                }
            }
            catch (HttpListenerException) when (cancellation.IsCancellationRequested) { }
            catch (ObjectDisposedException) when (cancellation.IsCancellationRequested) { }
            catch (Exception error) { errors.Enqueue(error); }
        }

        private async Task Handle(HttpListenerContext context)
        {
            var response = context.Response;
            try
            {
                var request = context.Request;
                Require(request.Headers["Authorization"] == "Bearer local-test", "MCP authorization header missing or changed.");
                if (request.HttpMethod == "DELETE")
                {
                    Require(legacy && request.Headers["Mcp-Session-Id"] == "geobasic-test", "Unexpected MCP session deletion.");
                    Interlocked.Increment(ref deletes);
                    response.StatusCode = 204;
                    return;
                }
                if (request.HttpMethod != "POST") { response.StatusCode = 405; return; }
                using var reader = new StreamReader(request.InputStream, Encoding.UTF8);
                using var doc = JsonDocument.Parse(await reader.ReadToEndAsync(cancellation.Token));
                var rpc = doc.RootElement;
                string method = rpc.GetProperty("method").GetString()!;
                if (method == "server/discover") Interlocked.Increment(ref discovered);
                if (method == "initialize") Interlocked.Increment(ref initialized);
                if (legacy && method is not ("initialize" or "server/discover"))
                    Require(request.Headers["Mcp-Session-Id"] == "geobasic-test", "MCP session header missing.");
                if (!legacy)
                    Require(request.Headers["MCP-Protocol-Version"] == "2026-07-28" && request.Headers["Mcp-Method"] == method,
                        "Current MCP protocol routing headers missing.");
                if (!rpc.TryGetProperty("id", out var id)) { response.StatusCode = 202; return; }
                string Body(string result) => $"{{\"jsonrpc\":\"2.0\",\"id\":{id.GetRawText()},\"result\":{result}}}";
                string Fail(int code) => $"{{\"jsonrpc\":\"2.0\",\"id\":{id.GetRawText()},\"error\":{{\"code\":{code},\"message\":\"Fixture error\"}}}}";
                const string bad = "{\"name\":\"bad\",\"inputSchema\":{\"type\":\"object\",\"properties\":{}}}";
                const string station = "{\"name\":\"station\",\"description\":\"Station data\",\"inputSchema\":{\"type\":\"object\",\"properties\":{\"station\":{\"type\":\"string\"},\"verbose\":{\"type\":\"boolean\"}},\"required\":[\"station\"]}}";
                const string structured = "{\"name\":\"structured\",\"inputSchema\":{\"type\":\"object\"}}";
                const string slow = "{\"name\":\"slow\",\"inputSchema\":{\"type\":\"object\"}}";
                const string objecttool = "{\"name\":\"objecttool\",\"inputSchema\":{\"type\":\"object\",\"properties\":{\"payload\":{\"type\":\"object\"}},\"required\":[\"payload\"]}}";
                string reply;
                switch (method)
                {
                    case "server/discover" when legacy:
                        reply = Fail(-32601);
                        break;
                    case "server/discover":
                        reply = Body("""{"resultType":"complete","supportedVersions":["2026-07-28"],"capabilities":{"tools":{},"prompts":{},"resources":{}},"_meta":{"io.modelcontextprotocol/serverInfo":{"name":"loopback","version":"1"}},"ttlMs":0,"cacheScope":"private"}""");
                        break;
                    case "initialize":
                        reply = Body("""{"protocolVersion":"2025-11-25","capabilities":{"tools":{},"prompts":{},"resources":{}},"serverInfo":{"name":"loopback","version":"1"}}""");
                        response.Headers["Mcp-Session-Id"] = "geobasic-test";
                        break;
                    case "tools/list":
                        if (rpc.TryGetProperty("params", out var parameters) && parameters.TryGetProperty("cursor", out var cursor))
                        {
                            Require(cursor.GetString() == "next", "Unexpected tool cursor.");
                            Interlocked.Increment(ref paginated);
                            reply = Body("{\"resultType\":\"complete\",\"tools\":[" + station + "," + structured + "," + slow + "," + objecttool + "],\"ttlMs\":0,\"cacheScope\":\"private\"}");
                        }
                        else reply = Body("{\"resultType\":\"complete\",\"tools\":[" + bad + "],\"nextCursor\":\"next\",\"ttlMs\":0,\"cacheScope\":\"private\"}");
                        break;
                    case "tools/call":
                        Interlocked.Increment(ref toolCalls);
                        var invocation = rpc.GetProperty("params");
                        string tool = invocation.GetProperty("name").GetString()!;
                        if (!legacy) Require(request.Headers["Mcp-Name"] == tool, "MCP-Name routing header missing.");
                        if (tool == "slow")
                        {
                            SlowStarted.Set();
                            await Task.Delay(Timeout.InfiniteTimeSpan, cancellation.Token);
                        }
                        if (tool == "station")
                        {
                            var args = invocation.GetProperty("arguments");
                            Require(args.GetProperty("station").GetString() == "BRI" &&
                                (!args.TryGetProperty("verbose", out var verbose) || verbose.GetBoolean()), "Unexpected MCP tool arguments.");
                            reply = Body("""{"resultType":"complete","content":[{"type":"text","text":"Bristol Temple Meads"}]}""");
                        }
                        else if (tool == "objecttool")
                        {
                            Require(invocation.GetProperty("arguments").GetProperty("payload").GetProperty("Value").GetInt32() == 7,
                                "Typed MCP object was not bound to its positional property.");
                            reply = Body("""{"resultType":"complete","content":[{"type":"text","text":"seven"}]}""");
                        }
                        else if (tool == "structured") reply = Body("""{"resultType":"complete","content":[],"structuredContent":{"count":42}}""");
                        else if (tool == "media")
                            reply = Body($$$"""{"resultType":"complete","content":[{"type":"text","text":"Map preview"},{"type":"image","data":"{{{ImagePng}}}","mimeType":"image/png"},{"type":"audio","data":"AQI=","mimeType":"audio/wav"},{"type":"resource","resource":{"uri":"skill://bytes","blob":"AAEC","mimeType":"application/octet-stream"}}]}""");
                        else if (tool == "upload")
                        {
                            var args = invocation.GetProperty("arguments");
                            Require(args.GetProperty("image").GetString() == ImagePng && args.GetProperty("mimeType").GetString() == "image/png",
                                "MCP binary upload changed its Base64 or MIME type.");
                            reply = Body("""{"resultType":"complete","content":[{"type":"text","text":"uploaded"}]}""");
                        }
                        else if (tool == "protocol-error") reply = Fail(-32602);
                        else reply = Body("""{"resultType":"complete","content":[{"type":"text","text":"fixture failure"}],"isError":true}""");
                        break;
                    case "prompts/list":
                        reply = Body("""{"resultType":"complete","prompts":[{"name":"instructions","description":"Reusable instruction","arguments":[]}],"ttlMs":0,"cacheScope":"private"}""");
                        break;
                    case "prompts/get":
                        reply = Body("""{"resultType":"complete","description":"Instructions","messages":[{"role":"user","content":{"type":"text","text":"Example"}}]}""");
                        break;
                    case "resources/list":
                        reply = Body("""{"resultType":"complete","resources":[{"name":"guide","uri":"skill://guide","mimeType":"text/plain"}],"ttlMs":0,"cacheScope":"private"}""");
                        break;
                    case "resources/read":
                        reply = rpc.GetProperty("params").GetProperty("uri").GetString() == "skill://media"
                            ? Body("""{"resultType":"complete","contents":[{"uri":"skill://media","blob":"AAEC","mimeType":"application/octet-stream"},{"uri":"skill://audio","blob":"AQI="}],"ttlMs":0,"cacheScope":"private"}""")
                            : Body("""{"resultType":"complete","contents":[{"uri":"skill://guide","text":"example guide","mimeType":"text/plain"}],"ttlMs":0,"cacheScope":"private"}""");
                        break;
                    default: throw new InvalidOperationException($"Unexpected MCP method {method}.");
                }
                if (legacy && method == "tools/call")
                {
                    response.ContentType = "text/event-stream";
                    reply = "event: message\ndata: " + reply + "\n\n";
                }
                else response.ContentType = "application/json";
                byte[] bytes = Encoding.UTF8.GetBytes(reply);
                response.ContentLength64 = bytes.Length;
                await response.OutputStream.WriteAsync(bytes, cancellation.Token);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
            catch (HttpListenerException) when (cancellation.IsCancellationRequested) { }
            catch (ObjectDisposedException) when (cancellation.IsCancellationRequested) { }
            catch (Exception error)
            {
                errors.Enqueue(error);
                try { response.StatusCode = 500; } catch (ObjectDisposedException) { }
            }
            finally
            {
                try { response.Close(); }
                catch (ObjectDisposedException) when (cancellation.IsCancellationRequested) { }
                catch (HttpListenerException) when (cancellation.IsCancellationRequested) { }
            }
        }

        public void Verify(int expectedDeletes)
        {
            Require(SpinWait.SpinUntil(() => Volatile.Read(ref deletes) == expectedDeletes, TimeSpan.FromSeconds(5)), "MCP session was not closed.");
            Require(errors.IsEmpty, errors.TryPeek(out var error) ? error.ToString() : "MCP fixture error");
            Require(Volatile.Read(ref discovered) == 1 && Volatile.Read(ref initialized) == (legacy ? 1 : 0) &&
                Volatile.Read(ref paginated) > 0, "MCP discovery, negotiation or pagination did not run.");
        }

        public void Dispose()
        {
            cancellation.Cancel();
            listener.Close();
            serving.GetAwaiter().GetResult();
            Task.WhenAll(handlers).GetAwaiter().GetResult();
            SlowStarted.Dispose();
            cancellation.Dispose();
        }
    }
}
