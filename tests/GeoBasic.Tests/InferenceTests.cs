using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using GeoBasic.Core;

internal static class InferenceTests
{
    internal static void Run()
    {
        foreach (bool compiled in new[] { false, true })
        {
            using var server = new LocalProvider();
            string source = $$"""
                Import Inference
                Sub Completed(text As String)
                    Print text
                End Sub
                Dim messages = ParseJson("[{""role"":""system"",""content"":""Be concise""},{""role"":""user"",""content"":""Hello""}]")
                Print Inference.QueryAt("OpenAI", "{{server.Url}}openai/", "model", "key", "Hello", "Be concise")
                Wait(Inference.QueryAt("OpenAI", "{{server.Url}}openai/", "model", "key", "Hello", "Be concise") As String, Completed, Seconds(10))
                Print Inference.QueryAt("Responses", "{{server.Url}}responses/", "model", "key", "Hello")
                Print Inference.QueryAt("Compatible", "{{server.Url}}compatible/", "model", "", "Hello")
                Dim claude = Inference.ChatAt("Anthropic", "{{server.Url}}claude/", "model", "key", messages, 500)
                Print claude.JsonGet("text").JsonString()
                Print claude.JsonGet("usage").JsonGet("totalTokens").JsonInt()
                Print Inference.QueryAt("Gemini", "{{server.Url}}gemini/", "model", "key", "Hello", "Be concise")
                Try
                    Transaction
                        Print Inference.QueryAt("OpenAI", "{{server.Url}}never/", "model", "key", "Hello")
                    End Transaction
                Catch err
                    Print "blocked"
                End Try
                Try
                    Print Inference.QueryAt("OpenAI", "{{server.Url}}failure/", "model", "key", "Hello")
                Catch err
                    Print err.Message
                End Try
                """;
            using var output = new StringWriter();
            if (!compiled) BasicEngine.Run(source, output);
            else
            {
                var directory = Directory.CreateTempSubdirectory("geobasic-inference-");
                try
                {
                    string path = Path.Combine(directory.FullName, "Inference.bas");
                    string artifact = Path.ChangeExtension(path, ".blc");
                    File.WriteAllText(path, source);
                    BasicEngine.CompileFile(path, artifact);
                    BasicEngine.RunFile(artifact, output);
                }
                finally { directory.Delete(true); }
            }
            var lines = output.ToString().ReplaceLineEndings("\n").TrimEnd().Split('\n');
            Check(lines.Length == 9 && lines[..8].SequenceEqual(new[] { "openai", "openai", "responses", "compatible", "claude", "12", "gemini", "blocked" }) &&
                lines[8].Contains("HTTP 401") && !lines[8].Contains("secret"), output.ToString());
            server.Verify();
        }
        try { BasicEngine.Check("Print Inference.Query(\"OpenAI\", \"model\", \"token\", \"hello\")"); }
        catch (BasicException) { return; }
        throw new InvalidOperationException("Inference should require Import.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class LocalProvider : IDisposable
    {
        private readonly HttpListener listener = new();
        private readonly Task service;
        public string Url { get; }

        public LocalProvider()
        {
            var socket = new TcpListener(IPAddress.Loopback, 0);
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
            foreach (string provider in new[] { "openai", "openai", "responses", "compatible", "claude", "gemini", "failure" })
            {
                var context = await listener.GetContextAsync().WaitAsync(TimeSpan.FromSeconds(15));
                try
                {
                    var request = context.Request;
                    Check(request.HttpMethod == "POST" && request.Url!.AbsolutePath.StartsWith("/" + provider + "/"), "Unexpected inference route.");
                    using var json = await JsonDocument.ParseAsync(request.InputStream);
                    var body = json.RootElement;
                    string response;
                    switch (provider)
                    {
                        case "openai":
                            Check(request.Url!.AbsolutePath.EndsWith("/chat/completions") && request.Headers["Authorization"] == "Bearer key", "OpenAI configuration");
                            Check(body.GetProperty("model").GetString() == "model" && body.GetProperty("messages")[0].GetProperty("role").GetString() == "system", "OpenAI request");
                            response = """{"model":"model","choices":[{"message":{"role":"assistant","content":"openai"},"finish_reason":"stop"}],"usage":{"prompt_tokens":5,"completion_tokens":7,"total_tokens":12}}""";
                            break;
                        case "responses":
                            Check(request.Url!.AbsolutePath.EndsWith("/responses") && request.Headers["Authorization"] == "Bearer key", "Responses configuration");
                            Check(body.GetProperty("input")[0].GetProperty("content").GetString() == "Hello" &&
                                !body.GetProperty("store").GetBoolean() && !body.TryGetProperty("tools", out _), "Responses text request");
                            response = """{"model":"model","status":"completed","output":[{"type":"message","role":"assistant","content":[{"type":"output_text","text":"responses"}]}],"usage":{"input_tokens":5,"output_tokens":7,"total_tokens":12}}""";
                            break;
                        case "compatible":
                            Check(request.Url!.AbsolutePath.EndsWith("/chat/completions") && request.Headers["Authorization"] is null &&
                                body.GetProperty("messages")[0].GetProperty("content").GetString() == "Hello", "Anonymous OpenAI-compatible request");
                            response = """{"choices":[{"message":{"role":"assistant","content":"compatible"},"finish_reason":"stop"}]}""";
                            break;
                        case "claude":
                            Check(request.Url!.AbsolutePath.EndsWith("/messages") && request.Headers["x-api-key"] == "key" && request.Headers["anthropic-version"] == "2023-06-01", "Claude configuration");
                            Check(body.GetProperty("system").GetString() == "Be concise" && body.GetProperty("max_tokens").GetInt32() == 500, "Claude request");
                            response = """{"model":"model","content":[{"type":"text","text":"claude"}],"stop_reason":"end_turn","usage":{"input_tokens":5,"output_tokens":7}}""";
                            break;
                        case "gemini":
                            Check(request.Url!.AbsolutePath.EndsWith("/models/model:generateContent") && request.Headers["x-goog-api-key"] == "key", "Gemini configuration");
                            Check(body.GetProperty("systemInstruction").GetProperty("parts")[0].GetProperty("text").GetString() == "Be concise", "Gemini request");
                            response = """{"modelVersion":"model","candidates":[{"content":{"parts":[{"text":"gemini"}],"role":"model"},"finishReason":"STOP"}],"usageMetadata":{"promptTokenCount":5,"candidatesTokenCount":7,"totalTokenCount":12}}""";
                            break;
                        default:
                            context.Response.StatusCode = 401;
                            response = """{"error":"secret key"}""";
                            break;
                    }
                    byte[] bytes = Encoding.UTF8.GetBytes(response);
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

        public void Verify() => service.GetAwaiter().GetResult();
        public void Dispose() => listener.Close();
    }
}
