using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Collections.Concurrent;
using GeoBasic.Core;

internal static class HttpTests
{
    public static void Requests()
    {
        ExpectCheckError("Print HttpGet()", "expects 1");
        ExpectCheckError("Print HttpPut(\"\", 42)", "expects String for argument 2");
        ExpectCheckError("Print HttpPut(\"\", \"\", \"\", \"\")", "expects Dictionary(Of String,String)");
        ForBoth((run, server) =>
        {
            // A client may open an extra connection and leave it unused. It
            // must not prevent the fixture from serving subsequent requests.
            using var idleConnection = new TcpClient();
            idleConnection.Connect(IPAddress.Loopback, new Uri(server.Url).Port);
            using var output = new StringWriter();
            run($$"""
                Print HttpGet("{{server.Url}}/get?value=42")
                Print HttpPut("{{server.Url}}/put", "café")
                Dim jsonUrl = "{{server.Url}}/json"
                Print jsonUrl.HttpPut("{""value"":42}", "application/json")
                Print HttpGet("{{server.Url}}/no-content").Len()
                Try
                    Print HttpGet("{{server.Url}}/missing")
                Catch error
                    Print error.Message
                End Try
                Try
                    Print HttpGet("file:///some-file")
                Catch error
                    Print error.Message
                End Try
                """, output, TextReader.Null);
            string[] lines = Lines(output);
            Require(lines.Length == 6 && lines[0] == "café" && lines[1] == "stored" && lines[2] == "stored-json" &&
                lines[3] == "0" && lines[4].Contains("HTTP 404") && lines[5].Contains("HTTP or HTTPS"), "Unexpected HTTP results: " + output);
            server.VerifyRequests(5);
        });
    }

    public static void ExtendedRequests()
    {
        ForBoth((run, server) =>
        {
            using var output = new StringWriter();
            run($$"""
                Function NewBasicHeaders() As Dictionary(Of String,String)
                    Dim result = New Dictionary(Of String,String)()
                    result["Authorization"] = HttpBasicAuth("café", "s:ecret")
                    result["X-Client"] = "geobasic"
                    Return result
                End Function
                Dim headers = New Dictionary(Of String, String)()
                headers["X-Client"] = "geobasic"
                headers["Authorization"] = HttpBasicAuth("café", "s:ecret")
                Print HttpGet("{{server.Url}}/basic", headers)
                headers["Authorization"] = HttpBearerAuth("test.token-42")
                Print HttpDelete("{{server.Url}}/bearer", headers)
                Print HttpPost("{{server.Url}}/post", "café")
                headers["Content-Type"] = "application/json"
                Print HttpPost("{{server.Url}}/post-json", "{""value"":42}", headers)
                headers.Remove("Content-Type")
                Print HttpPut("{{server.Url}}/put-headers", "café", "text/plain", headers)
                Dim reply = HttpRequest("PATCH", "{{server.Url}}/request-body", "payload", "text/plain", headers)
                Print reply.StatusCode
                Print reply.Body
                Print HttpDelete("{{server.Url}}/no-content").Len()
                Print HttpGet("{{server.Url}}/get?value=42", Nothing)
                Print HttpRequest("GET", "{{server.Url}}/get?value=42").Body
                Print HttpRequest("POST", "{{server.Url}}/post", "café").Body
                Print HttpRequest("GET", "{{server.Url}}/basic", NewBasicHeaders()).Body
                """, output, TextReader.Null);
            Require(Lines(output).SequenceEqual(new[] {
                "basic ok", "bearer ok", "posted", "posted-json", "put-headers", "201", "written",
                "0", "café", "café", "posted", "basic ok"
            }), "Unexpected extended HTTP results: " + output);
            server.VerifyRequests(11);
        });
    }

    public static void ResponseMetadata()
    {
        ForBoth((run, server) =>
        {
            using var output = new StringWriter();
            run($$"""
                Dim reply As HttpResponse = HttpRequest("GET", "{{server.Url}}/metadata")
                Print reply.StatusCode
                Print reply.ReasonPhrase
                Print reply.Body
                Print reply.IsSuccess
                Print reply.HeaderValues("X-TRACE")[0]
                Print reply.HeaderValues("x-trace")[1]
                Print reply.HeaderValues("WWW-Authenticate")[0]
                Print reply.HeaderValues("absent").Len
                Dim snapshot = reply.Headers
                Print snapshot["content-type"][0]
                snapshot["x-trace"][0] = "changed"
                Dim repeated = reply.HeaderValues("X-Trace")
                repeated[1] = "also changed"
                Print reply.Headers["x-trace"][0]
                Print reply.HeaderValues("X-Trace")[1]
                Dim success = HttpRequest("GET", "{{server.Url}}/get?value=42")
                Print success.IsSuccess
                Dim redirect = HttpRequest("GET", "{{server.Url}}/redirect")
                Print redirect.StatusCode
                Print redirect.HeaderValues("location")[0]
                Try
                    Print HttpGet("{{server.Url}}/metadata")
                Catch error
                    Print error.Message
                End Try
                """, output, TextReader.Null);
            string[] lines = Lines(output);
            Require(lines.Length == 15 && lines[..14].SequenceEqual(new[] {
                "401", "Unauthorized", "denied", "False", "first", "second", "Bearer", "0", "text/plain; charset=utf-8",
                "first", "second", "True", "302", "/missing"
            }) && lines[14].Contains("HTTP 401"),
                "Unexpected HTTP response metadata: " + output);
            server.VerifyRequests(4);
        });

        ForBoth((run, server) =>
        {
            using var output = new StringWriter();
            run($$"""
                Sub Completed(value As HttpResponse)
                    Print value.StatusCode
                    Print value.HeaderValues("X-Trace")[1]
                End Sub
                Async(HttpRequest("GET", "{{server.Url}}/metadata") As HttpResponse, Completed)
                Print "caller"
                """, output, TextReader.Null);
            Require(Lines(output).Order().SequenceEqual(new[] { "401", "second", "caller" }.Order()),
                "Unexpected asynchronous HTTP response metadata: " + output);
            server.VerifyRequests(1);
        });
    }

    public static void TypedJsonRequests()
    {
        ForBoth((run, server) =>
        {
            using var output = new StringWriter();
            run($$"""
                Type Coordinates
                    Latitude As Double
                End Type
                Class Station
                    Public Property Name As String
                    Public Property Position As Coordinates
                End Class
                Class SearchResult
                    Public Property Results As List(Of Station)
                    Public Property Counts As Dictionary(Of String,Integer)
                End Class
                Sub Completed(response As HttpResponse)
                    Dim result = JsonDeserialize(Of SearchResult)(response.Body)
                    Print result.Results[0].Name
                    Print result.Results[0].Position.Latitude
                    result.Counts["found"] = 2
                    Dim posted = HttpPost("{{server.Url}}/typed-echo", JsonSerialize(result), "application/json")
                    Dim echo = JsonDeserialize(Of SearchResult)(ParseJson(posted))
                    Print echo.Counts["found"]
                End Sub
                Async(HttpRequest("GET", "{{server.Url}}/typed-json") As HttpResponse, Completed)
                """, output, TextReader.Null);
            Require(Lines(output).SequenceEqual(new[] { "Bath", "51.4", "2" }),
                "Unexpected typed HTTP JSON result: " + output);
            server.VerifyRequests(2);
        });
    }

    public static void ExtendedValidation()
    {
        ExpectCheckError("Print HttpPost(\"\")", "expects 2 or 3 or 4");
        ExpectCheckError("Print HttpDelete(\"\", 7)", "expects Dictionary(Of String,String)");
        ExpectCheckError("Print HttpBearerAuth(7)", "expects String");
        ExpectCheckError("Print HttpRequest(\"GET\", \"\", True)", "for argument 3");
        ForBoth((run, server) =>
        {
            using var output = new StringWriter();
            run($$""""
                Dim headers = New Dictionary(Of String,String)()
                headers["bad name"] = "sensitive"
                Try
                    Print HttpGet("{{server.Url}}/never", headers)
                Catch error
                    Print error.Message
                End Try
                headers.Clear()
                headers["X-Client"] = ParseJson("""sensitive\r\nInjected: value""").JsonString()
                Try
                    Print HttpGet("{{server.Url}}/never", headers)
                Catch error
                    Print error.Message
                End Try
                headers.Clear()
                headers["X-Client"] = "sensitive"
                headers["x-client"] = "duplicate"
                Try
                    Print HttpGet("{{server.Url}}/never", headers)
                Catch error
                    Print error.Message
                End Try
                headers.Clear()
                headers["Content-Length"] = "9"
                Try
                    Print HttpPost("{{server.Url}}/never", "payload", headers)
                Catch error
                    Print error.Message
                End Try
                headers.Clear()
                headers["Content-Type"] = "text/plain"
                Try
                    Print HttpPut("{{server.Url}}/never", "payload", "application/json", headers)
                Catch error
                    Print error.Message
                End Try
                Try
                    Print HttpGet("{{server.Url}}/never", headers)
                Catch error
                    Print error.Message
                End Try
                Try
                    Print HttpPost("{{server.Url}}/never", "payload", "text/plain; charset=ascii")
                Catch error
                    Print error.Message
                End Try
                Try
                    Print HttpRequest("bad method", "{{server.Url}}/never")
                Catch error
                    Print error.Message
                End Try
                Try
                    Print HttpBasicAuth("sensitive:username", "sensitive")
                Catch error
                    Print error.Message
                End Try
                Try
                    Print HttpBearerAuth("sensitive token")
                Catch error
                    Print error.Message
                End Try
                """", output, TextReader.Null);
            string[] lines = Lines(output);
            Require(lines.Length == 10 && lines[0].Contains("invalid HTTP header") && lines[1].Contains("invalid HTTP header") &&
                lines[2].Contains("duplicate HTTP header") && lines[3].Contains("cannot override") &&
                lines[4].Contains("both the headers") && lines[5].Contains("requires a request body") &&
                lines[6].Contains("UTF-8") && lines[7].Contains("HTTP method") &&
                lines[8].Contains("invalid credentials") && lines[9].Contains("valid bearer token") &&
                !output.ToString().Contains("sensitive"),
                "Unexpected HTTP validation results: " + output);
            server.VerifyRequests(0);
        });
    }

    public static void BinaryRequests()
    {
        ExpectCheckError("Print HttpPut(\"\", BinaryByte(1))", "expects String");
        ExpectCheckError("Print HttpPost(\"\", BinaryByte(1), Nothing)", "expects String");
        ExpectCheckError("Print HttpRequest(\"PUT\", \"\", BinaryByte(1))", "for argument 3");
        ForBoth((run, server) =>
        {
            using var output = new StringWriter();
            run($$"""
                Dim parts = New BinaryData[2]
                parts[0] = BinaryByte(255)
                parts[1] = BinaryByte(0)
                Dim data = BinaryConcat(parts)
                Dim headers = New Dictionary(Of String,String)()
                headers["Content-Range"] = "bytes 0-1/2"
                Dim reply = HttpRequest("PUT", "{{server.Url}}/binary", data, "application/pdf", headers)
                Print reply.Data.BinaryEquals(data)
                Print reply.Data.MimeType
                Print reply.Data = reply.Data
                Print HttpPost("{{server.Url}}/binary-text", data, data.MimeType)
                Print HttpRequest("GET", "{{server.Url}}/get?value=42").Data.BinaryUtf8Text()
                Dim missing As BinaryData
                Try
                    Print HttpRequest("PUT", "{{server.Url}}/never", missing, "application/pdf").Body
                Catch error
                    Print error.Message
                End Try
                Try
                    Print HttpPut("{{server.Url}}/never", data, "not a type")
                Catch error
                    Print error.Message
                End Try
                """, output, TextReader.Null);
            string[] lines = Lines(output);
            Require(lines.Length == 7 && lines[0] == "True" && lines[1] == "application/pdf" && lines[2] == "True" &&
                lines[3] == "2 bytes" && lines[4] == "café" && lines[5].Contains("requires a BinaryData value") &&
                lines[6].Contains("valid content type"), "Unexpected binary HTTP results: " + output);
            server.VerifyRequests(3);
        });
    }

    public static void AsyncRequests()
    {
        ForBoth((run, server) =>
        {
            using var output = new StringWriter();
            using var input = new RequestGateReader(server);
            run($$"""
                Sub Completed(value As String)
                    Print value
                End Sub
                Async(HttpGet("{{server.Url}}/async" ) As String, Completed)
                Dim wake = ReadLine()
                Async(HttpPut("{{server.Url}}/put", "café") As String, Completed)
                Print "caller"
                """, output, input);
            Require(Lines(output).Order().SequenceEqual(new[] { "async response", "caller", "stored" }.Order()),
                "Expected both HTTP results and continued execution: " + output);
            server.VerifyRequests(2);
        });

        ForBoth((run, server) =>
        {
            using var output = new StringWriter();
            run($$"""
                Sub Completed(value As String)
                    Print "unexpected handler"
                End Sub
                Try
                    Async(HttpGet("{{server.Url}}/missing") As String, Completed)
                    Dim deadline = UtcNow() + Seconds(5)
                    While UtcNow() < deadline
                    End While
                    Throw "HTTP completion timed out"
                Catch error
                    Print error.Message
                End Try
                """, output, TextReader.Null);
            Require(output.ToString().Contains("HTTP 404") && !output.ToString().Contains("unexpected handler"),
                "Failed Async HTTP requests must reach the active Catch: " + output);
            server.VerifyRequests(1);
        });

        ForBoth((run, server) =>
        {
            using var output = new StringWriter();
            using var input = new RequestGateReader(server, release: false);
            try
            {
                run($$"""
                    Sub Completed(value As String)
                        Print "unexpected handler"
                    End Sub
                    Async(HttpGet("{{server.Url}}/cancel") As String, Completed)
                    Dim wake = ReadLine()
                    Throw "main failed"
                    """, output, input);
                throw new InvalidOperationException("Expected the main program to fail.");
            }
            catch (BasicException error) when (error.Message == "main failed") { }
            Require(output.ToString() == "", "Cancelled requests must not invoke their handlers.");
            server.VerifyRequests(1);
        });
    }

    private static void ForBoth(Action<Action<string, TextWriter, TextReader>, LoopbackServer> test)
    {
        using (var server = new LoopbackServer())
            test((source, output, input) => BasicEngine.Run(source, output, input), server);
        var directory = Directory.CreateTempSubdirectory("geobasic-http-");
        try
        {
            using var server = new LoopbackServer();
            test((source, output, input) =>
            {
                string sourcePath = Path.Combine(directory.FullName, "main.bas");
                string compiledPath = Path.ChangeExtension(sourcePath, ".blc");
                File.WriteAllText(sourcePath, source);
                BasicEngine.CompileFile(sourcePath, compiledPath);
                BasicEngine.RunFile(compiledPath, output, input);
            }, server);
        }
        finally { directory.Delete(recursive: true); }
    }

    private sealed class RequestGateReader(LoopbackServer server, bool release = true) : StringReader("")
    {
        public override string ReadLine()
        {
            Require(server.AsyncRequest.Wait(TimeSpan.FromSeconds(5)), "The Async HTTP request did not start while the caller was running.");
            if (release) server.ReleaseAsyncRequest.Set();
            return "ready";
        }
    }

    internal sealed class LoopbackServer : IDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource cancellation = new();
        private readonly ConcurrentBag<Task> connections = [];
        private readonly Task server;
        private int requestCount;
        public ManualResetEventSlim AsyncRequest { get; } = new();
        public ManualResetEventSlim ReleaseAsyncRequest { get; } = new();
        public string Url { get; }

        public LoopbackServer()
        {
            listener.Start();
            Url = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";
            server = Task.Run(Serve);
        }

        private async Task Serve()
        {
            try
            {
                while (true)
                {
                    var connection = await listener.AcceptTcpClientAsync(cancellation.Token);
                    connections.Add(Task.Run(() => ServeConnection(connection)));
                }
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
            finally { await Task.WhenAll(connections); }
        }

        private async Task ServeConnection(TcpClient connection)
        {
            using (connection)
            {
                try
                {
                    using var stream = connection.GetStream();
                    stream.ReadTimeout = 5000;
                    stream.WriteTimeout = 5000;
                    var headers = await ReadHeaders(stream, cancellation.Token);
                    if (headers is null) return;
                    string request = headers[0];
                    string contentType = headers.Skip(1).FirstOrDefault(header => header.StartsWith("Content-Type:", StringComparison.OrdinalIgnoreCase)) ?? "";
                    string authorization = HeaderValue(headers, "Authorization");
                    string client = HeaderValue(headers, "X-Client");
                    string length = headers.Skip(1).FirstOrDefault(header => header.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)) ?? "Content-Length: 0";
                    var body = new byte[int.Parse(length[(length.IndexOf(':') + 1)..])];
                    stream.ReadExactly(body);
                    string text = Encoding.UTF8.GetString(body);
                    if (request.StartsWith("GET /cancel "))
                    {
                        AsyncRequest.Set();
                        try { Require(stream.ReadByte() == -1, "Expected the cancelled HTTP connection to close."); }
                        catch (IOException error) when (error.InnerException is SocketException socket &&
                            socket.SocketErrorCode is SocketError.ConnectionReset or SocketError.ConnectionAborted) { }
                        Interlocked.Increment(ref requestCount);
                        return;
                    }
                    string path = request.Split(' ')[1];
                    string response = path switch
                    {
                        "/get?value=42" when request.StartsWith("GET ") => "café",
                        "/put" when request.StartsWith("PUT ") && text == "café" &&
                            contentType.Contains("text/plain") && contentType.Contains("charset=utf-8") => "stored",
                        "/json" when request.StartsWith("PUT ") && text == "{\"value\":42}" &&
                            contentType.Contains("application/json") && contentType.Contains("charset=utf-8") => "stored-json",
                        "/basic" when request.StartsWith("GET ") && client == "geobasic" &&
                            authorization == "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("café:s:ecret")) => "basic ok",
                        "/bearer" when request.StartsWith("DELETE ") && client == "geobasic" && authorization == "Bearer test.token-42" => "bearer ok",
                        "/v1/key?station=BRI" when request.StartsWith("GET ") && HeaderValue(headers, "X-Api-Key") == "local api key" && client == "geobasic" => "key ok",
                        "/v1/openapi.json" when request.StartsWith("GET ") && authorization == "Bearer test.token-42" =>
                            "{\"openapi\":\"3.1.0\",\"paths\":{\"/stations\":{\"get\":{\"summary\":\"List stations\"}}}}",
                        "/v1/invalid-discovery" when request.StartsWith("GET ") => "{\"paths\":{}}",
                        "/v1/invalid-json" when request.StartsWith("GET ") => "{secret malformed",
                        "/post" when request.StartsWith("POST ") && text == "café" &&
                            contentType.Contains("text/plain") && contentType.Contains("charset=utf-8") => "posted",
                        "/post-json" when request.StartsWith("POST ") && client == "geobasic" && text == "{\"value\":42}" &&
                            contentType.Contains("application/json") && contentType.Contains("charset=utf-8") => "posted-json",
                        "/put-headers" when request.StartsWith("PUT ") && client == "geobasic" && text == "café" &&
                            contentType.Contains("text/plain") && contentType.Contains("charset=utf-8") => "put-headers",
                        "/request-body" when request.StartsWith("PATCH ") && client == "geobasic" && text == "payload" &&
                            contentType.Contains("text/plain") && contentType.Contains("charset=utf-8") => "written",
                        "/typed-json" when request.StartsWith("GET ") =>
                            "{\"results\":[{\"name\":\"Bath\",\"position\":{\"latitude\":51.4}}],\"counts\":{\"found\":1},\"extra\":true}",
                        "/typed-echo" when request.StartsWith("POST ") && contentType.Contains("application/json") => text,
                        "/binary" when request.StartsWith("PUT ") && contentType.EndsWith(": application/pdf") &&
                            HeaderValue(headers, "Content-Range") == "bytes 0-1/2" => "",
                        "/binary-text" when request.StartsWith("POST ") && contentType.EndsWith(": application/octet-stream") => $"{body.Length} bytes",
                        "/metadata" => "denied",
                        "/redirect" => "redirect",
                        _ when path.StartsWith("/query") && request.StartsWith("GET ") => path,
                        "/async" when request.StartsWith("GET ") => WaitForCaller(),
                        "/missing" => "missing",
                        "/no-content" when request.StartsWith("GET ") || request.StartsWith("DELETE ") => "",
                        _ => throw new InvalidOperationException($"Unexpected HTTP request: {request}, {contentType}, {text}")
                    };
                    string status = path switch
                    {
                        "/missing" => "404 Not Found",
                        "/no-content" => "204 No Content",
                        "/metadata" => "401 Unauthorized",
                        "/redirect" => "302 Found",
                        "/request-body" => "201 Created",
                        _ => "200 OK"
                    };
                    string extraHeaders = path switch
                    {
                        "/metadata" => "X-Trace: first\r\nX-Trace: second\r\nWWW-Authenticate: Bearer\r\n",
                        "/redirect" => "Location: /missing\r\n",
                        _ => ""
                    };
                    byte[] responseBody = path == "/binary" ? body : Encoding.UTF8.GetBytes(response);
                    string responseContentType = path is "/typed-json" or "/typed-echo" or "/v1/openapi.json" ? "application/json; charset=utf-8"
                        : path == "/binary" ? "application/pdf" : "text/plain; charset=utf-8";
                    byte[] responseHeader = Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: {responseContentType}\r\nContent-Length: {responseBody.Length}\r\n{extraHeaders}Connection: close\r\n\r\n");
                    stream.Write(responseHeader);
                    stream.Write(responseBody);
                    Interlocked.Increment(ref requestCount);
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
            }
        }

        private string WaitForCaller()
        {
            AsyncRequest.Set();
            Require(ReleaseAsyncRequest.Wait(TimeSpan.FromSeconds(5), cancellation.Token), "HTTP Async caller failed to resume.");
            return "async response";
        }

        private static string HeaderValue(string[] headers, string name) =>
            headers.Skip(1).FirstOrDefault(header => header.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase))?
                .Split(':', 2)[1].Trim() ?? "";

        private static async Task<string[]?> ReadHeaders(NetworkStream stream, CancellationToken cancellation)
        {
            using var bytes = new MemoryStream();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            deadline.CancelAfter(TimeSpan.FromSeconds(5));
            byte[] first = new byte[1];
            try
            {
                // No HTTP request has begun until the first byte arrives.
                // A speculative connection may close or remain idle.
                if (await stream.ReadAsync(first.AsMemory(), deadline.Token) == 0)
                    return null;
            }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested) { return null; }
            catch (IOException error) when (error.InnerException is SocketException socket &&
                socket.SocketErrorCode is SocketError.ConnectionReset or SocketError.ConnectionAborted) { return null; }

            bytes.WriteByte(first[0]);
            uint last = first[0];
            while (last != 0x0d0a0d0a)
            {
                int next = stream.ReadByte();
                Require(next >= 0 && bytes.Length < 16384, "Invalid HTTP request headers.");
                bytes.WriteByte((byte)next);
                last = (last << 8) | (uint)next;
            }
            return Encoding.ASCII.GetString(bytes.ToArray()).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        }

        public void VerifyRequests(int expected) => Require(SpinWait.SpinUntil(() => Volatile.Read(ref requestCount) >= expected ||
            server.IsFaulted || connections.Any(task => task.IsFaulted), TimeSpan.FromSeconds(5)) &&
            Volatile.Read(ref requestCount) == expected && !server.IsFaulted && !connections.Any(task => task.IsFaulted), $"Expected {expected} HTTP requests.");

        public void Dispose()
        {
            cancellation.Cancel();
            try { server.GetAwaiter().GetResult(); }
            finally
            {
                listener.Stop();
                ReleaseAsyncRequest.Dispose();
                AsyncRequest.Dispose();
                cancellation.Dispose();
            }
        }
    }

    private static void ExpectCheckError(string source, string expected)
    {
        try { BasicEngine.Check(source); }
        catch (BasicException error) when (error.Message.Contains(expected)) { return; }
        throw new InvalidOperationException("Expected HTTP type-checking error: " + expected);
    }

    private static string[] Lines(StringWriter output) => output.ToString().Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
