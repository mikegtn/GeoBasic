using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using GeoBasic.Core;

internal static class InferenceConversationTests
{
    private static readonly SourceSpan Span = new(1, 1) { SourceName = "InferenceConversationTests" };

    internal static void Run()
    {
        foreach (string provider in new[] { "OpenAI", "OpenAIResponses", "Compatible", "Anthropic", "Gemini" })
        foreach (bool compiled in new[] { false, true })
            Conversation(provider, compiled);
        RestoreValidation();
        NativeTypeContracts();
        ConcurrentRequest();
        CancelledRequest();
        foreach (bool compiled in new[] { false, true })
        {
            StreamConversation(compiled);
            ToolAndStructuredConversation(compiled);
        }
    }

    private static void NativeTypeContracts()
    {
        foreach (string source in new[]
        {
            "Dim stream = New InferenceStream()",
            "Dim chat = New InferenceConversation()",
            "Dim chat As InferenceConversation\nchat.History = ParseJson(\"[]\")",
            "Dim stream As InferenceStream\nPrint stream.Read(1)",
            "Dim chat = Inference.Conversation(\"Ollama\", \"model\", \"\")"
        }) Reject(() => BasicEngine.Check(source));

        const string sourceProgram = """
            Import Inference
            Function Identity(Of T As Class)(value As T) As T
                Return value
            End Function
            Dim chat As inferenceconversation
            Transaction
                chat = Inference.Conversation("Ollama", "model", "")
                Print chat.TurnCount
            End Transaction
            Dim conversations = New List(Of InferenceConversation)()
            conversations.Add(Identity(chat))
            Print conversations[0].Provider
            Dim streams = New List(Of InferenceStream)()
            Print streams.Count
            """;
        foreach (bool compiled in new[] { false, true })
            Check(RunProgram(sourceProgram, compiled).SequenceEqual(new[] { "0", "Ollama", "0" }), "Native inference type contracts.");
    }

    private static void Conversation(string provider, bool compiled)
    {
        using var remote = new LocalProvider(4, (turn, request, body) =>
        {
            Check(request.HttpMethod == "POST", "Inference POST");
            string[] expected = turn switch
            {
                0 => ["system instruction", "first"],
                1 => ["system instruction", "first", "first answer", "failed"],
                2 => ["system instruction", "first", "first answer", "second"],
                _ => ["system instruction", "first", "first answer", "second", "second answer", "restored"]
            };
            Check(Messages(provider, body).SequenceEqual(expected), $"{provider} restored history at turn {turn}");
            if (provider is "Anthropic") Check(request.Headers["x-api-key"] == "test-secret", "Anthropic auth");
            else if (provider is "Gemini") Check(request.Headers["x-goog-api-key"] == "test-secret", "Gemini auth");
            else Check(request.Headers["Authorization"] == "Bearer test-secret", "Bearer auth");

            if (turn == 1) return new Response("{\"error\":\"test-secret\"}", 401);
            string answer = turn == 0 ? "first answer" : turn == 2 ? "second answer" : "restored answer";
            return new Response(Reply(provider, answer));
        });
        string source = $$"""
            Import Inference
            Dim chat = Inference.ConversationAt("{{provider}}", "{{remote.Url}}", "model", "test-secret", "system instruction")
            Print chat.Provider
            Print chat.Model
            Print chat.TurnCount
            Print chat.Ask("first", 128).JsonGet("text").JsonString()
            Dim snapshot = chat.History
            Try
                chat.Ask("failed")
            Catch err
                Print "rejected"
            End Try
            Print chat.TurnCount
            Print chat.Ask("second").JsonGet("text").JsonString()
            Print snapshot.JsonLength()
            Print chat.History.JsonLength()
            Dim restored = Inference.RestoreConversationAt("{{provider}}", "{{remote.Url}}", "model", "test-secret", chat.History)
            Print restored.Ask("restored").JsonGet("text").JsonString()
            Print chat.TurnCount
            Print restored.TurnCount
            Print restored.History.JsonText().InStr("test-secret") > 0
            Try
                Transaction
                    restored.Reset()
                End Transaction
            Catch err
                Print "blocked"
            End Try
            Print restored.TurnCount
            restored.Reset()
            Print restored.TurnCount
            Print restored.History.JsonLength()
            """;
        string[] lines = RunProgram(source, compiled);
        Check(lines.SequenceEqual(new[] { provider, "model", "0", "first answer", "rejected", "1", "second answer", "3", "5",
            "restored answer", "2", "3", "False", "blocked", "3", "0", "1" }), string.Join(" | ", lines));
        remote.Verify();
    }

    private static void RestoreValidation()
    {
        foreach (string text in new[]
        {
            "{}", "[{\"role\":\"user\",\"content\":\"incomplete\"}]", "[{\"role\":\"assistant\",\"content\":\"not a pair\"}]",
            "[{\"role\":\"system\",\"content\":\"system\",\"toolCalls\":[]}]",
            "[{\"role\":\"user\",\"content\":\"hello\"},{\"role\":\"assistant\",\"content\":\"answer\",\"toolCalls\":[{}]}]"
        })
        {
            var history = JsonValue.Parse(Encoding.UTF8.GetBytes(text));
            Reject(() => InferenceLibrary.CreateConversation("Inference.RestoreConversation", ["OpenAI", "model", "secret", history], Span));
        }

        var clean = InferenceLibrary.CreateConversation("Inference.RestoreConversation", ["OpenAI", "model", "secret",
            JsonValue.Parse("[{\"role\":\"system\",\"content\":\"example\",\"token\":\"secret\"}]"u8.ToArray())], Span);
        var saved = (JsonValue)clean.ReadMember("History", Span);
        Check(saved.ToJson() == "[{\"role\":\"system\",\"content\":\"example\"}]", "Restored extra fields were retained.");
    }

    private static void ConcurrentRequest()
    {
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var remote = new LocalProvider(1, (_, _, _) =>
        {
            started.Set();
            Check(release.Wait(TimeSpan.FromSeconds(10)), "Concurrent request gate timed out.");
            return new Response(Reply("OpenAI", "first answer"));
        });
        var conversation = InferenceLibrary.CreateConversation("Inference.ConversationAt",
            ["OpenAI", remote.Url, "model", "test-secret"], Span);
        var worker = Task.Run(() => conversation.CallMethod("Ask", ["first"], Span, CancellationToken.None));
        try
        {
            Check(started.Wait(TimeSpan.FromSeconds(10)), "Concurrent inference never reached provider.");
            Check((long)conversation.ReadMember("TurnCount", Span) == 0, "Pending request entered history.");
            Reject(() => conversation.CallMethod("Ask", ["concurrent"], Span, CancellationToken.None));
            Reject(() => conversation.CallMethod("Reset", [], Span, CancellationToken.None));
        }
        finally { release.Set(); }
        worker.GetAwaiter().GetResult();
        Check((long)conversation.ReadMember("TurnCount", Span) == 1, "Completed request not committed.");
        conversation.CallMethod("Reset", [], Span, CancellationToken.None);
        Check((long)conversation.ReadMember("TurnCount", Span) == 0, "Conversation remained busy.");
        remote.Verify();
    }

    private static void CancelledRequest()
    {
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var cancellation = new CancellationTokenSource();
        using var remote = new LocalProvider(1, (_, _, _) =>
        {
            started.Set();
            Check(release.Wait(TimeSpan.FromSeconds(10)), "Cancelled request gate timed out.");
            return new Response(Reply("OpenAI", "late answer"));
        });
        var conversation = InferenceLibrary.CreateConversation("Inference.ConversationAt",
            ["OpenAI", remote.Url, "model", "test-secret"], Span);
        var worker = Task.Run(() => conversation.CallMethod("Ask", ["cancelled"], Span, cancellation.Token));
        try
        {
            Check(started.Wait(TimeSpan.FromSeconds(10)), "Cancelled inference never reached provider.");
            cancellation.Cancel();
            bool cancelled = false;
            try { worker.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { cancelled = true; }
            Check(cancelled, "Cancellation did not interrupt the request.");
            Check((long)conversation.ReadMember("TurnCount", Span) == 0, "A cancelled response entered history.");
            conversation.CallMethod("Reset", [], Span, CancellationToken.None);
        }
        finally { release.Set(); }
        remote.Verify();
    }

    private static void StreamConversation(bool compiled)
    {
        using var remote = new LocalProvider(4, (turn, _, body) =>
        {
            string[] expected = turn switch
            {
                0 => ["discard"],
                1 => ["broken"],
                2 => ["successful"],
                _ => ["successful", "live text", "next"]
            };
            Check(Messages("OpenAI", body).SequenceEqual(expected), "A discarded or broken stream entered history.");
            if (turn == 3) return new Response(Reply("OpenAI", "next answer"));
            Check(body.GetProperty("stream").GetBoolean(), "Inference stream was buffered as ordinary request.");
            string text = turn == 0 ? "discarded" : turn == 1 ? "partial" : "live text";
            string data = "data: " + $$"""{"model":"model","choices":[{"index":0,"delta":{"content":{{JsonSerializer.Serialize(text)}}},"finish_reason":null}]}""" + "\n\n";
            if (turn != 1)
                data += "data: {\"model\":\"model\",\"choices\":[{\"index\":0,\"delta\":{},\"finish_reason\":\"stop\"}]}\n\ndata: [DONE]\n\n";
            return new Response(data, ContentType: "text/event-stream");
        });
        string source = $$"""
            Import Inference
            Dim chat = Inference.ConversationAt("OpenAI", "{{remote.Url}}", "model", "test-secret")
            Dim abandoned = chat.Stream("discard")
            Print chat.TurnCount
            Try
                chat.Ask("busy")
            Catch err
                Print "busy"
            End Try
            Print abandoned.Read()
            abandoned.Close()
            Print chat.TurnCount
            Dim failed = chat.Stream("broken")
            Print failed.Read()
            Try
                failed.Read()
            Catch err
                Print "truncated"
            End Try
            Print chat.TurnCount
            Dim live = chat.Stream("successful")
            Print live.Read()
            Dim endOfStream = live.Read()
            Print endOfStream = Nothing
            Print live.IsComplete
            Print chat.TurnCount
            Print chat.Ask("next").JsonGet("text").JsonString()
            Print chat.TurnCount
            """;
        string[] lines = RunProgram(source, compiled);
        Check(lines.SequenceEqual(new[] { "0", "busy", "discarded", "0", "partial", "truncated", "0", "live text", "True", "True", "1", "next answer", "2" }), string.Join(" | ", lines));
        remote.Verify();
    }

    private static void ToolAndStructuredConversation(bool compiled)
    {
        using var mcp = new McpTests.LoopbackMcpServer(legacy: true);
        using var remote = new LocalProvider(5, (turn, request, body) =>
        {
            switch (turn)
            {
                case 0:
                    Check(body.GetProperty("messages")[0].GetProperty("content").GetString() == "Where is BRI?", "MCP request prompt");
                    Check(body.GetProperty("tools")[0].GetProperty("function").GetProperty("name").GetString() == "station", "MCP tool declaration");
                    return new Response("""{"choices":[{"message":{"role":"assistant","content":null,"tool_calls":[{"id":"call-1","type":"function","function":{"name":"station","arguments":"{\"station\":\"BRI\"}"}}]},"finish_reason":"tool_calls"}]}""");
                case 1:
                    Check(body.GetProperty("messages")[2].GetProperty("content").GetString()!.Contains("Bristol Temple Meads"), "MCP tool result");
                    return new Response(Reply("OpenAI", "It is in Bristol."));
                default:
                    var messages = Messages("OpenAI", body);
                    Check(messages[1].Contains("It is in Bristol.") && messages[1].Contains("Bristol Temple Meads") && messages[1].Contains("MCP tool calls and results"), "Past MCP result and assistant response were omitted from portable history.");
                    Check(!body.TryGetProperty("tools", out _), "Restored tool call triggered implicit MCP access.");
                    if (turn is 2 or 3)
                    {
                        Check(body.TryGetProperty("response_format", out _), "Structured request omitted native JSON format.");
                        return new Response(Reply("OpenAI", turn == 2 ? "{\"answer\":\"Bristol\"}" : "{\"answer\":3}"));
                    }
                    Check(messages[3].Contains("Bristol") && messages.Length == 5 && messages[4] == "follow up", "Structured response or failure did not retain the expected history.");
                    return new Response(Reply("OpenAI", "follow up answer"));
            }
        });
        string source = $$$"""
            Import Inference
            Dim api = New API("{{{mcp.Url}}}")
            api.AuthType = "Bearer"
            api.AuthToken = "local-test"
            Dim mcp = api.ConnectMCP()
            Dim chat = Inference.ConversationAt("OpenAI", "{{{remote.Url}}}", "model", "test-secret")
            Print chat.AskWithTools("Where is BRI?", mcp, Split("station", ",")).JsonGet("text").JsonString()
            mcp.Close()
            Dim restored = Inference.RestoreConversationAt("OpenAI", "{{{remote.Url}}}", "model", "test-secret", chat.History)
            Print restored.History.JsonAt(1).JsonGet("toolCalls").JsonAt(0).JsonGet("name").JsonString()
            Dim schema = ParseJson("{""type"":""object"",""properties"":{""answer"":{""type"":""string""}},""required"":[""answer""],""additionalProperties"":false}")
            Print restored.AskJson("Answer in JSON", schema).JsonGet("answer").JsonString()
            Try
                restored.AskJson("invalid answer", schema)
            Catch err
                Print "invalid"
            End Try
            Print restored.TurnCount
            Print restored.Ask("follow up").JsonGet("text").JsonString()
            Print restored.TurnCount
            """;
        string[] lines = RunProgram(source, compiled);
        Check(lines.SequenceEqual(new[] { "It is in Bristol.", "station", "Bristol", "invalid", "2", "follow up answer", "3" }), string.Join(" | ", lines));
        remote.Verify();
        mcp.Verify(1);
        Check(mcp.ToolCalls == 1, "Conversation replay reexecuted MCP tools.");
    }

    private static string[] Messages(string provider, JsonElement body)
    {
        var texts = new List<string>();
        if (provider == "Anthropic" && body.TryGetProperty("system", out var system)) texts.Add(system.GetString()!);
        if (provider == "Gemini")
        {
            if (body.TryGetProperty("systemInstruction", out var instruction)) texts.Add(instruction.GetProperty("parts")[0].GetProperty("text").GetString()!);
            texts.AddRange(body.GetProperty("contents").EnumerateArray().Select(message => message.GetProperty("parts")[0].GetProperty("text").GetString()!));
        }
        else
        {
            texts.AddRange(body.GetProperty(provider == "OpenAIResponses" ? "input" : "messages").EnumerateArray()
                .Select(message => message.GetProperty("content").GetString()!));
        }
        return texts.ToArray();
    }

    private static string Reply(string provider, string text)
    {
        string encoded = JsonSerializer.Serialize(text);
        return provider switch
        {
            "OpenAIResponses" => $$"""{"model":"model","status":"completed","output":[{"type":"message","role":"assistant","content":[{"type":"output_text","text":{{encoded}}}]}]}""",
            "Anthropic" => $$"""{"model":"model","content":[{"type":"text","text":{{encoded}}}],"stop_reason":"end_turn"}""",
            "Gemini" => $$"""{"modelVersion":"model","candidates":[{"content":{"parts":[{"text":{{encoded}}}],"role":"model"},"finishReason":"STOP"}]}""",
            _ => $$"""{"model":"model","choices":[{"message":{"role":"assistant","content":{{encoded}}},"finish_reason":"stop"}]}"""
        };
    }

    private static string[] RunProgram(string source, bool compiled)
    {
        using var output = new StringWriter();
        if (!compiled) BasicEngine.Run(source, output);
        else
        {
            var directory = Directory.CreateTempSubdirectory("geobasic-inference-conversation-");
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
        return output.ToString().ReplaceLineEndings("\n").TrimEnd().Split('\n');
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (BasicException) { return; }
        throw new InvalidOperationException("Expected InferenceConversation to reject the operation.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed record Response(string Text, int Status = 200, string ContentType = "application/json");

    private sealed class LocalProvider : IDisposable
    {
        private readonly HttpListener listener = new();
        private readonly Task service;
        internal string Url { get; }

        internal LocalProvider(int requests, Func<int, HttpListenerRequest, JsonElement, Response> respond)
        {
            using var socket = new TcpListener(IPAddress.Loopback, 0);
            socket.Start();
            int port = ((IPEndPoint)socket.LocalEndpoint).Port;
            socket.Stop();
            Url = $"http://127.0.0.1:{port}/";
            listener.Prefixes.Add(Url);
            listener.IgnoreWriteExceptions = true;
            listener.Start();
            service = Task.Run(async () =>
            {
                for (int turn = 0; turn < requests; turn++)
                {
                    var context = await listener.GetContextAsync().WaitAsync(TimeSpan.FromSeconds(15));
                    try
                    {
                        using var json = await JsonDocument.ParseAsync(context.Request.InputStream);
                        var response = respond(turn, context.Request, json.RootElement);
                        byte[] bytes = Encoding.UTF8.GetBytes(response.Text);
                        context.Response.StatusCode = response.Status;
                        context.Response.ContentType = response.ContentType;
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
            });
        }

        internal void Verify() => service.GetAwaiter().GetResult();
        public void Dispose() => listener.Close();
    }
}
