using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using GeoBasic.Core;

internal static class InferenceExtensionTests
{
    internal static void Run()
    {
        ValidateSchemas();
        foreach (bool compiled in new[] { false, true })
        {
            using var server = new LocalProvider();
            string source = $$$$"""
                Import Inference
                Dim messages = ParseJson("[{""role"":""user"",""content"":""Station information""}]")
                Dim schema = ParseJson("{""type"":""object"",""properties"":{""code"":{""type"":""string"",""pattern"":""^[A-Z]{3}$""},""platforms"":{""type"":""array"",""items"":{""type"":""integer"",""minimum"":1},""minItems"":1}},""required"":[""code"",""platforms""],""additionalProperties"":false}")
                For Each provider As String In Split("OpenAI,Responses,Compatible,Anthropic,Gemini", ",")
                    Dim key = "key"
                    If provider = "Compatible" Then
                        key = ""
                    End If
                    Print Inference.ChatJsonAt(provider, "{{{{server.Url}}}}" & provider & "/", "model", key, messages, schema, 500).JsonGet("code").JsonString()
                    Dim catalog = Inference.ModelsAt(provider, "{{{{server.Url}}}}" & provider & "/", key)
                    Print catalog.JsonLength()
                    Print catalog.JsonAt(catalog.JsonLength() - 1).JsonGet("name").JsonString()
                Next
                Print Inference.QueryJsonAt("OpenAI", "{{{{server.Url}}}}scalar/", "model", "key", "How many?", ParseJson("{""type"":""integer""}"), "JSON please").JsonInt()
                Print Inference.ModelsAt("Gemini", "{{{{server.Url}}}}empty/", "key").JsonLength()
                Try
                    Print Inference.ModelsAt("OpenAI", "{{{{server.Url}}}}loop/", "key").JsonLength()
                Catch err
                    Print "pagination loop"
                End Try
                For Each endpoint As String In Split("invalid,invalid-nested,malformed,duplicate,incomplete,refused", ",")
                    Try
                        Print Inference.ChatJsonAt("OpenAI", "{{{{server.Url}}}}" & endpoint & "/", "model", "key", messages, schema).JsonKind()
                    Catch err
                        Print endpoint
                    End Try
                Next
                Try
                    Print Inference.ChatJsonAt("OpenAI", "{{{{server.Url}}}}never/", "model", "key", messages, ParseJson("{""type"":""imaginary""}")).JsonKind()
                Catch err
                    Print "invalid schema"
                End Try
                """;
            using var output = new StringWriter();
            if (!compiled) BasicEngine.Run(source, output);
            else
            {
                var directory = Directory.CreateTempSubdirectory("geobasic-inference-extensions-");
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
            Check(lines.SequenceEqual(new[] { "BRI", "2", "Second", "BRI", "1", "Only", "BRI", "1", "Only", "BRI", "2", "Second", "BRI", "2", "Second",
                "7", "0", "pagination loop", "invalid", "invalid-nested", "malformed", "duplicate", "incomplete", "refused", "invalid schema" }), output.ToString());
            server.Verify();
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void ValidateSchemas()
    {
        var span = new SourceSpan(1, 1);
        JsonValue Json(string value) => JsonValue.Parse(Encoding.UTF8.GetBytes(value));
        void Validate(string schema, string value, bool valid)
        {
            var validator = new JsonSchemaValidator(Json(schema).Element, span, CancellationToken.None);
            try { validator.Validate(Json(value)); }
            catch (BasicException) when (!valid) { return; }
            Check(valid, "Expected JSON schema validation failure.");
        }
        Validate("""{"$defs":{"positive":{"type":"integer","minimum":1}},"$ref":"#/$defs/positive"}""", "7", true);
        Validate("""{"$defs":{"positive":{"type":"integer","minimum":1}},"$ref":"#/$defs/positive"}""", "0", false);
        Validate("""{"type":["integer","null"],"enum":[1,null]}""", "null", true);
        Validate("""{"type":"integer"}""", "100.0e-2", true);
        Validate("""{"type":"integer"}""", "10.0e-2", false);
        Validate("""{"type":"integer"}""", "1e-1000", false);
        Validate("""{"type":"integer","minimum":0}""", "0.00000000000000000000000000001", false);
        Validate("""{"anyOf":[{"const":[1,2]},{"type":"string","maxLength":1}]}""", "\"😀\"", true);
        Validate("""{"oneOf":[{"type":"integer"},{"type":"number"}]}""", "1", false);
        Validate("""{"allOf":[{"type":"integer"},{"minimum":3}],"not":{"const":7}}""", "7", false);
        Validate("""{"type":"array","uniqueItems":true}""", "[{\"a\":1,\"b\":2},{\"b\":2,\"a\":1.0}]", false);
        Validate("""{"type":"object","additionalProperties":{"type":"number"}}""", "{\"x\":1,\"y\":\"bad\"}", false);
        Validate("""{"type":"number","multipleOf":0.1}""", "0.3", true);
        foreach (string invalid in new[] { """{"$ref":"https://example.invalid/external"}""", """{"$ref":"#/$defs/loop","$defs":{"loop":{"$ref":"#/$defs/loop"}}}""", """{"type":"number","minimum":"two"}""", """{"if":{"type":"string"}}""" })
        {
            try { _ = new JsonSchemaValidator(Json(invalid).Element, span, CancellationToken.None); }
            catch (BasicException) { continue; }
            throw new InvalidOperationException("Expected unsupported or invalid JSON schema to be rejected.");
        }
    }

    private sealed class LocalProvider : IDisposable
    {
        private readonly HttpListener listener = new();
        private readonly Task service;
        public string Url { get; }

        public LocalProvider()
        {
            using var socket = new TcpListener(IPAddress.Loopback, 0);
            socket.Start();
            int port = ((IPEndPoint)socket.LocalEndpoint).Port;
            socket.Stop();
            Url = $"http://127.0.0.1:{port}/";
            listener.Prefixes.Add(Url);
            listener.Start();
            service = Task.Run(Serve);
        }

        public void Verify() => service.GetAwaiter().GetResult();
        public void Dispose() => listener.Close();

        private async Task Serve()
        {
            for (int requestNumber = 0; requestNumber < 23; requestNumber++)
            {
                var context = await listener.GetContextAsync().WaitAsync(TimeSpan.FromSeconds(15));
                try
                {
                    string provider = context.Request.Url!.AbsolutePath.Split('/')[1];
                    string response = context.Request.HttpMethod == "GET" ? Discover(context.Request, provider) :
                        await Generate(context.Request, provider);
                    byte[] bytes = Encoding.UTF8.GetBytes(response);
                    context.Response.ContentType = "application/json";
                    context.Response.ContentLength64 = bytes.Length;
                    await context.Response.OutputStream.WriteAsync(bytes);
                }
                catch { context.Response.StatusCode = 500; throw; }
                finally { context.Response.Close(); }
            }
        }

        private static async Task<string> Generate(HttpListenerRequest request, string provider)
        {
            using var json = await JsonDocument.ParseAsync(request.InputStream);
            var body = json.RootElement;
            JsonElement schema;
            switch (provider)
            {
                case "Responses":
                    Check(request.Url!.AbsolutePath.EndsWith("/responses") && request.Headers["Authorization"] == "Bearer key", "Responses structured request");
                    var format = body.GetProperty("text").GetProperty("format");
                    Check(format.GetProperty("type").GetString() == "json_schema" && body.GetProperty("max_output_tokens").GetInt32() == 500, "Responses format");
                    schema = format.GetProperty("schema");
                    break;
                case "Anthropic":
                    Check(request.Url!.AbsolutePath.EndsWith("/messages") && request.Headers["x-api-key"] == "key", "Claude structured request");
                    format = body.GetProperty("output_config").GetProperty("format");
                    Check(format.GetProperty("type").GetString() == "json_schema", "Claude format");
                    schema = format.GetProperty("schema");
                    break;
                case "Gemini":
                    Check(request.Url!.AbsolutePath.EndsWith("/models/model:generateContent") && request.Headers["x-goog-api-key"] == "key", "Gemini structured request");
                    var config = body.GetProperty("generationConfig");
                    Check(config.GetProperty("responseMimeType").GetString() == "application/json", "Gemini JSON MIME type");
                    schema = config.GetProperty("responseJsonSchema");
                    break;
                default:
                    Check(request.Url!.AbsolutePath.EndsWith("/chat/completions") && (provider == "Compatible" ? request.Headers["Authorization"] is null : request.Headers["Authorization"] == "Bearer key"), "Chat structured request");
                    format = body.GetProperty("response_format");
                    Check(format.GetProperty("type").GetString() == "json_schema", "Chat format");
                    schema = format.GetProperty("json_schema").GetProperty("schema");
                    break;
            }
            if (provider == "scalar")
            {
                Check(schema.GetProperty("type").GetString() == "object" && schema.GetProperty("properties").GetProperty("value").GetProperty("type").GetString() == "integer", "Scalar provider schema envelope");
                Check(body.GetProperty("messages")[0].GetProperty("content").GetString() == "JSON please", "QueryJson forwards system instruction");
                return """{"choices":[{"finish_reason":"stop","message":{"role":"assistant","content":"{\"value\":7}"}}]}""";
            }
            Check(schema.GetProperty("type").GetString() == "object" && schema.GetProperty("properties").GetProperty("platforms").GetProperty("items").GetProperty("type").GetString() == "integer", "Nested schema");
            const string result = "{\"code\":\"BRI\",\"platforms\":[3,8]}";
            string generated = provider switch
            {
                "invalid" => "{\"code\":\"bristol\",\"platforms\":[3]}",
                "invalid-nested" => "{\"code\":\"BRI\",\"platforms\":[0]}",
                "malformed" => "{oops",
                "duplicate" => "{\"code\":\"BRI\",\"code\":\"BTH\",\"platforms\":[3]}",
                _ => result
            };
            return provider switch
            {
                "Responses" => JsonSerializer.Serialize(new { status = "completed", output = new[] { new { type = "message", content = new[] { new { type = "output_text", text = generated } } } } }),
                "Anthropic" => JsonSerializer.Serialize(new { stop_reason = "end_turn", content = new[] { new { type = "text", text = generated } } }),
                "Gemini" => JsonSerializer.Serialize(new { candidates = new[] { new { finishReason = "STOP", content = new { parts = new[] { new { text = generated } } } } } }),
                _ => JsonSerializer.Serialize(new { choices = new[] { new { finish_reason = provider == "incomplete" ? "length" : "stop", message = new { role = "assistant", content = generated, refusal = provider == "refused" ? "refused" : null } } } })
            };
        }

        private static string Discover(HttpListenerRequest request, string provider)
        {
            Check(request.Url!.AbsolutePath.EndsWith("/models"), "Models discovery path");
            if (provider == "empty") return """{"models":[]}""";
            if (provider == "loop") return """{"data":[{"id":"first"}],"last_id":"same-cursor","has_more":true}""";
            if (provider is "Compatible" or "Responses")
                return """{"data":[{"id":"only-model","name":"Only"}]}""";
            if (provider == "Gemini")
            {
                Check(request.Headers["x-goog-api-key"] == "key", "Gemini models authentication");
                return request.QueryString["pageToken"] switch
                {
                    null => """{"models":[{"name":"models/first","displayName":"First"}],"nextPageToken":"cursor+ /"}""",
                    "cursor+ /" => """{"models":[{"name":"models/second","displayName":"Second","inputTokenLimit":8192}]}""",
                    _ => throw new InvalidOperationException("Gemini cursor not encoded correctly")
                };
            }
            Check(provider == "Anthropic" ? request.Headers["x-api-key"] == "key" : request.Headers["Authorization"] == "Bearer key", "Model discovery authentication");
            return request.QueryString[provider == "Anthropic" ? "after_id" : "after"] switch
            {
                null => """{"data":[{"id":"first","display_name":"First"}],"last_id":"cursor+ /","has_more":true}""",
                "cursor+ /" => """{"data":[{"id":"second","display_name":"Second"}],"has_more":false}""",
                _ => throw new InvalidOperationException("Model cursor not encoded correctly")
            };
        }
    }
}
