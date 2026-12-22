using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using GeoBasic.Core;

internal static class InferenceToolTests
{
    internal static void Run()
    {
        foreach (string provider in new[] { "OpenAI", "OpenAIResponses", "Anthropic", "Gemini" })
        foreach (bool compiled in new[] { false, true })
            Conversation(provider, compiled, reject: false);
        Conversation("OpenAI", compiled: true, reject: true);
    }

    private static void Conversation(string provider, bool compiled, bool reject)
    {
        using var mcp = new McpTests.LoopbackMcpServer(legacy: true);
        using var remote = new LocalProvider(provider, reject);
        string source = $$"""
            Import Inference
            Dim api = New API("{{mcp.Url}}")
            api.AuthType = "Bearer"
            api.AuthToken = "local-test"
            Dim mcp = api.ConnectMCP()
            Dim messages = ParseJson("[{""role"":""user"",""content"":""Where is BRI?""}]")
            Try
                Dim result = Inference.ChatWithToolsAt("{{provider}}", "{{remote.Url}}", "model", "key", messages, mcp, Split("station", ","), 250)
                Print result.JsonGet("text").JsonString()
                Print result.JsonGet("toolCalls").JsonLength()
                Print result.JsonGet("toolCalls").JsonAt(0).JsonGet("name").JsonString()
                Print result.JsonGet("toolCalls").JsonAt(0).JsonGet("arguments").JsonGet("station").JsonString()
                Print result.JsonGet("usage").JsonGet("totalTokens").JsonInt()
            Catch error
                Print error.Message
            End Try
            mcp.Close()
            """;
        using var output = new StringWriter();
        if (!compiled) BasicEngine.Run(source, output);
        else
        {
            var directory = Directory.CreateTempSubdirectory("geobasic-inference-mcp-");
            try
            {
                string path = Path.Combine(directory.FullName, "program.bas");
                string artifact = Path.ChangeExtension(path, ".blc");
                File.WriteAllText(path, source);
                BasicEngine.CompileFile(path, artifact);
                BasicEngine.RunFile(artifact, output);
            }
            finally { directory.Delete(true); }
        }
        string[] lines = output.ToString().ReplaceLineEndings("\n").TrimEnd().Split('\n');
        if (reject) Check(lines.Length == 1 && lines[0].Contains("outside the explicit allowlist"), output.ToString());
        else Check(lines.SequenceEqual(new[] { "Bristol Temple Meads", "1", "station", "BRI", "12" }), output.ToString());
        remote.Verify();
        mcp.Verify(1);
        Check(mcp.ToolCalls == (reject ? 0 : 1), "Only the allowlisted MCP tool may execute.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class LocalProvider : IDisposable
    {
        private readonly HttpListener listener = new();
        private readonly Task service;
        private readonly string provider;
        private readonly bool reject;
        public string Url { get; }

        public LocalProvider(string provider, bool reject)
        {
            this.provider = provider;
            this.reject = reject;
            using var socket = new TcpListener(IPAddress.Loopback, 0);
            socket.Start();
            int port = ((IPEndPoint)socket.LocalEndpoint).Port;
            socket.Stop();
            Url = $"http://127.0.0.1:{port}/";
            listener.Prefixes.Add(Url);
            listener.Start();
            service = Task.Run(Serve);
        }

        private async Task Serve()
        {
            for (int turn = 0; turn < (reject ? 1 : 2); turn++)
            {
                var context = await listener.GetContextAsync().WaitAsync(TimeSpan.FromSeconds(15));
                try
                {
                    using var document = await JsonDocument.ParseAsync(context.Request.InputStream);
                    string reply = Response(context.Request, document.RootElement, turn);
                    byte[] bytes = Encoding.UTF8.GetBytes(reply);
                    context.Response.ContentType = "application/json";
                    context.Response.ContentLength64 = bytes.Length;
                    await context.Response.OutputStream.WriteAsync(bytes);
                }
                catch
                {
                    context.Response.StatusCode = 500;
                    throw;
                }
                finally { context.Response.Close(); }
            }
        }

        private string Response(HttpListenerRequest request, JsonElement body, int turn)
        {
            Check(request.HttpMethod == "POST", "Expected POST to inference provider.");
            return provider switch
            {
                "OpenAI" => OpenAi(request, body, turn),
                "OpenAIResponses" => Responses(request, body, turn),
                "Anthropic" => Claude(request, body, turn),
                _ => Gemini(request, body, turn)
            };
        }

        private string OpenAi(HttpListenerRequest request, JsonElement body, int turn)
        {
            Check(request.Url!.AbsolutePath == "/chat/completions" && request.Headers["Authorization"] == "Bearer key", "OpenAI transport.");
            Check(body.GetProperty("tools").GetArrayLength() == 1 && body.GetProperty("tools")[0].GetProperty("function").GetProperty("name").GetString() == "station" &&
                body.GetProperty("max_completion_tokens").GetInt32() == 250, "OpenAI tool declaration.");
            if (turn == 0)
                return reject
                    ? """{"choices":[{"message":{"role":"assistant","content":null,"tool_calls":[{"id":"call-1","type":"function","function":{"name":"station","arguments":"{\"station\":\"BRI\"}"}},{"id":"call-2","type":"function","function":{"name":"bad","arguments":"{}"}}]},"finish_reason":"tool_calls"}],"usage":{"prompt_tokens":2,"completion_tokens":3,"total_tokens":5}}"""
                    : """{"choices":[{"message":{"role":"assistant","content":null,"tool_calls":[{"id":"call-1","type":"function","function":{"name":"station","arguments":"{\"station\":\"BRI\"}"}}]},"finish_reason":"tool_calls"}],"usage":{"prompt_tokens":2,"completion_tokens":3,"total_tokens":5}}""";
            var history = body.GetProperty("messages");
            Check(history[1].GetProperty("tool_calls")[0].GetProperty("id").GetString() == "call-1" && history[2].GetProperty("tool_call_id").GetString() == "call-1" &&
                history[2].GetProperty("content").GetString()!.Contains("Bristol Temple Meads"), "OpenAI tool output history.");
            return """{"choices":[{"message":{"role":"assistant","content":"Bristol Temple Meads"},"finish_reason":"stop"}],"usage":{"prompt_tokens":4,"completion_tokens":3,"total_tokens":7}}""";
        }

        private static string Responses(HttpListenerRequest request, JsonElement body, int turn)
        {
            Check(request.Url!.AbsolutePath == "/responses" && request.Headers["Authorization"] == "Bearer key", "Responses transport.");
            Check(body.GetProperty("tools").GetArrayLength() == 1 && body.GetProperty("tools")[0].GetProperty("name").GetString() == "station" &&
                body.GetProperty("max_output_tokens").GetInt32() == 250 && !body.GetProperty("store").GetBoolean(), "Responses tool declaration and stateless request.");
            if (turn == 0)
                return """{"status":"completed","output":[{"type":"reasoning","id":"rs-1","encrypted_content":"opaque","summary":[]},{"type":"function_call","id":"fc-1","call_id":"call-1","name":"station","arguments":"{\"station\":\"BRI\"}","status":"completed"}],"usage":{"input_tokens":2,"output_tokens":3,"total_tokens":5}}""";
            var history = body.GetProperty("input");
            Check(history[1].GetProperty("encrypted_content").GetString() == "opaque" && history[2].GetProperty("call_id").GetString() == "call-1" &&
                history[3].GetProperty("call_id").GetString() == "call-1" && history[3].GetProperty("output").GetString()!.Contains("Bristol Temple Meads"), "Responses tool output history.");
            return """{"status":"completed","output":[{"type":"message","role":"assistant","content":[{"type":"output_text","text":"Bristol Temple Meads"}]}],"usage":{"input_tokens":4,"output_tokens":3,"total_tokens":7}}""";
        }

        private static string Claude(HttpListenerRequest request, JsonElement body, int turn)
        {
            Check(request.Url!.AbsolutePath == "/messages" && request.Headers["x-api-key"] == "key", "Anthropic transport.");
            Check(body.GetProperty("tools").GetArrayLength() == 1 && body.GetProperty("tools")[0].GetProperty("input_schema").GetProperty("type").GetString() == "object" &&
                body.GetProperty("max_tokens").GetInt32() == 250, "Anthropic tool declaration.");
            if (turn == 0)
                return """{"content":[{"type":"tool_use","id":"call-1","name":"station","input":{"station":"BRI"}}],"stop_reason":"tool_use","usage":{"input_tokens":2,"output_tokens":3}}""";
            var history = body.GetProperty("messages");
            Check(history[1].GetProperty("content")[0].GetProperty("id").GetString() == "call-1" &&
                history[2].GetProperty("content")[0].GetProperty("tool_use_id").GetString() == "call-1" &&
                history[2].GetProperty("content")[0].GetProperty("content").GetString()!.Contains("Bristol Temple Meads"), "Anthropic tool output history.");
            return """{"content":[{"type":"text","text":"Bristol Temple Meads"}],"stop_reason":"end_turn","usage":{"input_tokens":4,"output_tokens":3}}""";
        }

        private static string Gemini(HttpListenerRequest request, JsonElement body, int turn)
        {
            Check(request.Url!.AbsolutePath == "/models/model:generateContent" && request.Headers["x-goog-api-key"] == "key", "Gemini transport.");
            Check(body.GetProperty("tools")[0].GetProperty("functionDeclarations").GetArrayLength() == 1 &&
                body.GetProperty("tools")[0].GetProperty("functionDeclarations")[0].GetProperty("parametersJsonSchema").GetProperty("type").GetString() == "object" &&
                body.GetProperty("generationConfig").GetProperty("maxOutputTokens").GetInt32() == 250, "Gemini tool declaration.");
            if (turn == 0)
                return """{"candidates":[{"content":{"role":"model","parts":[{"functionCall":{"id":"call-1","name":"station","args":{"station":"BRI"}},"thoughtSignature":"opaque"}]},"finishReason":"STOP"}],"usageMetadata":{"promptTokenCount":2,"candidatesTokenCount":3,"totalTokenCount":5}}""";
            var history = body.GetProperty("contents");
            Check(history[1].GetProperty("parts")[0].GetProperty("thoughtSignature").GetString() == "opaque" &&
                history[2].GetProperty("parts")[0].GetProperty("functionResponse").GetProperty("id").GetString() == "call-1" &&
                history[2].GetProperty("parts")[0].GetProperty("functionResponse").GetProperty("response").GetRawText().Contains("Bristol Temple Meads"), "Gemini tool output history.");
            return """{"candidates":[{"content":{"role":"model","parts":[{"text":"reasoning","thought":true},{"text":"Bristol Temple Meads"}]},"finishReason":"STOP"}],"usageMetadata":{"promptTokenCount":4,"candidatesTokenCount":3,"totalTokenCount":7}}""";
        }

        public void Verify() => service.GetAwaiter().GetResult();
        public void Dispose() => listener.Close();
    }
}
