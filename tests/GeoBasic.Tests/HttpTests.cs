using System.Net;
using System.Net.Sockets;
using System.Text;
using GeoBasic.Core;

internal static class HttpTests
{
    public static void Requests()
    {
        ExpectCheckError("Print HttpGet()", "expects 1");
        ExpectCheckError("Print HttpPut(\"\", 42)", "expects String for argument 2");
        ExpectCheckError("Print HttpPut(\"\", \"\", \"\", \"\")", "expects 2 or 3");
        ForBoth((run, server) =>
        {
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

    private sealed class LoopbackServer : IDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource cancellation = new();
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
                    using var connection = await listener.AcceptTcpClientAsync(cancellation.Token);
                    using var stream = connection.GetStream();
                    stream.ReadTimeout = 5000;
                    stream.WriteTimeout = 5000;
                    var headers = ReadHeaders(stream);
                    string request = headers[0];
                    string contentType = headers.Skip(1).FirstOrDefault(header => header.StartsWith("Content-Type:", StringComparison.OrdinalIgnoreCase)) ?? "";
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
                        continue;
                    }
                    string status = "200 OK";
                    string response = request.Split(' ')[1] switch
                    {
                        "/get?value=42" when request.StartsWith("GET ") => "café",
                        "/put" when request.StartsWith("PUT ") && text == "café" &&
                            contentType.Contains("text/plain") && contentType.Contains("charset=utf-8") => "stored",
                        "/json" when request.StartsWith("PUT ") && text == "{\"value\":42}" &&
                            contentType.Contains("application/json") && contentType.Contains("charset=utf-8") => "stored-json",
                        "/async" when request.StartsWith("GET ") => WaitForCaller(),
                        "/missing" => "missing",
                        "/no-content" => "",
                        _ => throw new InvalidOperationException($"Unexpected HTTP request: {request}, {contentType}, {text}")
                    };
                    if (response == "missing") status = "404 Not Found";
                    if (request.StartsWith("GET /no-content ")) status = "204 No Content";
                    byte[] responseBody = Encoding.UTF8.GetBytes(response);
                    byte[] responseHeader = Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Length: {responseBody.Length}\r\nConnection: close\r\n\r\n");
                    stream.Write(responseHeader);
                    stream.Write(responseBody);
                    Interlocked.Increment(ref requestCount);
                }
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        }

        private string WaitForCaller()
        {
            AsyncRequest.Set();
            Require(ReleaseAsyncRequest.Wait(TimeSpan.FromSeconds(5), cancellation.Token), "HTTP Async caller failed to resume.");
            return "async response";
        }

        private static string[] ReadHeaders(Stream stream)
        {
            using var bytes = new MemoryStream();
            uint last = 0;
            while (last != 0x0d0a0d0a)
            {
                int next = stream.ReadByte();
                Require(next >= 0 && bytes.Length < 16384, "Invalid HTTP request headers.");
                bytes.WriteByte((byte)next);
                last = (last << 8) | (uint)next;
            }
            return Encoding.ASCII.GetString(bytes.ToArray()).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        }

        public void VerifyRequests(int expected) => Require(SpinWait.SpinUntil(() => Volatile.Read(ref requestCount) == expected || server.IsFaulted,
            TimeSpan.FromSeconds(5)) && !server.IsFaulted, $"Expected {expected} HTTP requests.");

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
