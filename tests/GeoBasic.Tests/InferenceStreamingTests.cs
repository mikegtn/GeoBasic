using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using GeoBasic.Core;

internal static class InferenceStreamingTests
{
    private static readonly SourceSpan Span = new(1, 1);
    private static readonly string[] Providers = ["OpenAI", "Compatible", "Responses", "Anthropic", "Gemini"];

    internal static void Run()
    {
        foreach (string provider in Providers)
            foreach (bool compiled in new[] { false, true })
                CheckLanguage(provider, compiled);
        foreach (bool compiled in new[] { false, true })
        {
            CheckWaitStreaming(compiled);
            CheckWaitChunks(compiled);
        }
        CheckDeadline(readWhileExpiring: false);
        CheckDeadline(readWhileExpiring: true);
        CheckCancellation(closeInstead: false);
        CheckCancellation(closeInstead: true);
        CheckFailure("data: {\"choices\":[{\"delta\":{\"content\":\"Hel\"}}]}\n\n", "completion event", firstDelta: true);
        CheckFailure("data: {\"secret\":\"credential\"", "ended during", firstDelta: false);
        CheckFailure("data: not-json-secret\n\n", "invalid event JSON", firstDelta: false);
        CheckFailure("data: {\"choices\":[{\"delta\":{\"tool_calls\":[{}]}}]}\n\n", "tool call", firstDelta: false);
        CheckFailure("data: {\"error\":{\"message\":\"secret\"}}\n\n", "unsuccessful streaming", firstDelta: false);
    }

    private static void CheckLanguage(string provider, bool compiled)
    {
        var events = ProviderEvents(provider);
        using var server = new LocalStreamProvider(provider, events.First, events.Tail, pause: true);
        string key = provider == "Compatible" ? "" : "key";
        string source = $$"""
            Import Inference
            Dim messages = ParseJson("[{""role"":""user"",""content"":""Hello""}]")
            Dim streamed = Inference.StreamAt("{{provider}}", "{{server.Url}}", "model", "{{key}}", messages, 20)
            Print streamed.IsComplete
            Try
                Transaction
                    Print streamed.Read()
                End Transaction
            Catch problem
                Print "blocked"
            End Try
            Dim delta As String? = streamed.Read()
            While delta <> Nothing
                Print delta
                delta = streamed.Read()
            End While
            Print streamed.IsComplete
            Print streamed.IsClosed
            Print streamed.Result.JsonGet("text").JsonString()
            Print streamed.Result.JsonGet("usage").JsonGet("totalTokens").JsonInt()
            Print streamed.Read() = Nothing
            streamed.Close()
            """;
        using var output = new SignalWriter(server.Release);
        RunSource(source, compiled, output);
        var lines = output.ToString().ReplaceLineEndings("\n").TrimEnd().Split('\n');
        Require(lines.SequenceEqual(new[] { "False", "blocked", "Hel", "lo🌍", "True", "True", "Hello🌍", "12", "True" }),
            $"Unexpected {provider} stream ({(compiled ? "bytecode" : "source")}): {output}");
        server.Verify();
    }

    private static void CheckDeadline(bool readWhileExpiring)
    {
        using var released = new ManualResetEventSlim();
        using var body = new DeadlineTestBody();
        using var response = new HttpResponseMessage { Content = new StreamContent(body) };
        int closeCount = 0;
        int completionCount = 0;
        using var stream = new BasicInferenceStream(response, body,
            TimeSpan.FromMilliseconds(readWhileExpiring ? 500 : 50), 1024,
            (_, _) => throw new InvalidOperationException("A timed-out stream must not parse another event."),
            _ => Interlocked.Increment(ref completionCount),
            () => { Interlocked.Increment(ref closeCount); released.Set(); });

        Task? read = readWhileExpiring ? Task.Run(() => ExpectDeadline(stream)) : null;
        Require(released.Wait(TimeSpan.FromSeconds(5)), "An idle or blocked stream did not automatically release its pending turn.");
        read?.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        Require(!readWhileExpiring || body.ReadStarted, "Deadline fixture did not enter a blocked read.");
        stream.Released.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        Require(body.Disposed && stream.IsClosed && !stream.IsComplete, "Deadline did not dispose the response or publish a closed stream.");
        ExpectDeadline(stream);
        stream.Close();
        stream.Dispose();
        Require(closeCount == 1 && completionCount == 0, "Deadline and Close must release the turn exactly once without completing it.");
        try { _ = stream.Result(Span); throw new InvalidOperationException("Timed-out stream published a result."); }
        catch (BasicException) { }
    }

    private static void ExpectDeadline(BasicInferenceStream stream)
    {
        try
        {
            stream.Read(Span, CancellationToken.None);
            throw new InvalidOperationException("A timed-out stream allowed another read.");
        }
        catch (BasicException error)
        {
            Require(error.Message.Contains("timed out"), "Deadline must report a timeout: " + error.Message);
        }
    }

    private sealed class DeadlineTestBody : MemoryStream
    {
        private int readStarted;
        private int disposed;
        public bool ReadStarted => Volatile.Read(ref readStarted) != 0;
        public bool Disposed => Volatile.Read(ref disposed) != 0;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Volatile.Write(ref readStarted, 1);
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }

        protected override void Dispose(bool disposing)
        {
            Volatile.Write(ref disposed, 1);
            base.Dispose(disposing);
        }
    }

    private static void CheckWaitStreaming(bool compiled)
    {
        var events = ProviderEvents("OpenAI");
        using var server = new LocalStreamProvider("OpenAI", events.First, events.Tail, pause: true);
        string source = $$"""
            Import Inference
            Sub Consume(streamed As InferenceStream)
                Try
                    Print streamed.Result.JsonGet("text").JsonString()
                Catch err
                    Print "pending"
                End Try
                Dim delta As String? = streamed.Read()
                While delta <> Nothing
                    Print delta
                    delta = streamed.Read()
                End While
                Print streamed.Result.JsonGet("text").JsonString()
            End Sub
            Wait(Inference.StreamAt("OpenAI", "{{server.Url}}", "model", "key", "Hello") As InferenceStream, Consume, Seconds(10))
            """;
        using var output = new SignalWriter(server.Release);
        RunSource(source, compiled, output);
        Require(output.ToString().ReplaceLineEndings("\n").TrimEnd() == "pending\nHel\nlo🌍\nHello🌍",
            "Wait did not deliver an open inference stream: " + output);
        server.Verify();
    }

    private static void CheckWaitChunks(bool compiled)
    {
        var events = ProviderEvents("OpenAI");
        using var server = new LocalStreamProvider("OpenAI", events.First, events.Tail, pause: true);
        string source = $$"""
            Import Inference
            Sub Show(delta As String?)
                If delta = Nothing Then
                    Print "done"
                Else
                    Print delta
                End If
            End Sub
            Dim streamed = Inference.StreamAt("OpenAI", "{{server.Url}}", "model", "key", "Hello")
            Wait(streamed.Read() As String?, Show, Seconds(10))
            Wait(streamed.Read() As String?, Show, Seconds(10))
            Wait(streamed.Read() As String?, Show, Seconds(10))
            Print streamed.Result.JsonGet("text").JsonString()
            """;
        using var output = new SignalWriter(server.Release);
        RunSource(source, compiled, output);
        Require(output.ToString().ReplaceLineEndings("\n").TrimEnd() == "Hel\nlo🌍\ndone\nHello🌍",
            "Wait did not deliver incremental chunks and terminal Nothing: " + output);
        server.Verify();
    }

    private static void RunSource(string source, bool compiled, TextWriter output)
    {
        if (!compiled) { BasicEngine.Run(source, output); return; }
        var directory = Directory.CreateTempSubdirectory("geobasic-streaming-");
        try
        {
            string path = Path.Combine(directory.FullName, "streaming.bas");
            string artifact = Path.ChangeExtension(path, ".blc");
            File.WriteAllText(path, source);
            BasicEngine.CompileFile(path, artifact);
            BasicEngine.RunFile(artifact, output);
        }
        finally { directory.Delete(true); }
    }

    private static void CheckCancellation(bool closeInstead)
    {
        var events = ProviderEvents("OpenAI");
        using var server = new LocalStreamProvider("OpenAI", events.First, events.Tail, pause: true, allowDisconnect: true);
        using var opening = new CancellationTokenSource();
        using var stream = Open(server.Url, opening.Token);
        // Disposing or cancelling the opening invocation after it returns must
        // not strand the returned stream. A new invocation owns each Read.
        opening.Cancel();
        Require(stream.Read(Span, CancellationToken.None) == "Hel", "Expected first streaming delta.");
        using var readCancellation = new CancellationTokenSource();
        using var reading = new ManualResetEventSlim();
        var blocked = Task.Run(() =>
        {
            reading.Set();
            try
            {
                stream.Read(Span, readCancellation.Token);
                throw new InvalidOperationException("The blocked streaming read was not cancelled.");
            }
            catch (OperationCanceledException) when (!closeInstead && readCancellation.IsCancellationRequested) { }
            catch (BasicException error) when (closeInstead && error.Message.Contains("closed")) { }
        });
        Require(reading.Wait(TimeSpan.FromSeconds(5)), "Reader did not start.");
        Require(!blocked.Wait(TimeSpan.FromMilliseconds(100)), "Stream was not waiting for another packet.");
        if (closeInstead) stream.Close();
        else readCancellation.Cancel();
        blocked.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        Require(stream.IsClosed && !stream.IsComplete, "Cancelled stream must release its resource without publishing a result.");
        try { _ = stream.Result(Span); throw new InvalidOperationException("Cancelled stream published a result."); }
        catch (BasicException) { }
        server.Release();
        server.Verify();
    }

    private static void CheckFailure(string events, string expected, bool firstDelta)
    {
        using var server = new LocalStreamProvider("OpenAI", events, "", pause: false);
        using var stream = Open(server.Url, CancellationToken.None);
        if (firstDelta) Require(stream.Read(Span, CancellationToken.None) == "Hel", "Initial delta missing.");
        try
        {
            stream.Read(Span, CancellationToken.None);
            throw new InvalidOperationException("Malformed streaming response was accepted.");
        }
        catch (BasicException error)
        {
            Require(error.Message.Contains(expected) && !error.Message.Contains("secret"), "Unexpected stream error: " + error.Message);
        }
        Require(stream.IsClosed && !stream.IsComplete, "Failed stream must not publish a completion.");
        server.Verify();
    }

    private static BasicInferenceStream Open(string endpoint, CancellationToken cancellation) =>
        (BasicInferenceStream)InferenceLibrary.Invoke("Inference.StreamAt", ["OpenAI", endpoint, "model", "key", "Hello"], Span, cancellation);

    private static (string First, string Tail) ProviderEvents(string provider) => provider switch
    {
        "Responses" => (
            "event: response.output_text.delta\ndata: {\"type\":\"response.output_text.delta\",\"delta\":\"Hel\"}\n\n",
            "event: response.output_text.delta\ndata: {\"type\":\"response.output_text.delta\",\"delta\":\"lo🌍\"}\n\n" +
            "event: response.completed\ndata: {\"type\":\"response.completed\",\"response\":{\"model\":\"model\",\"status\":\"completed\",\"output\":[{\"type\":\"message\",\"role\":\"assistant\",\"content\":[{\"type\":\"output_text\",\"text\":\"Hello🌍\"}]}],\"usage\":{\"input_tokens\":5,\"output_tokens\":7,\"total_tokens\":12}}}\n\n"),
        "Anthropic" => (
            "event: message_start\ndata: {\"type\":\"message_start\",\"message\":{\"model\":\"model\",\"content\":[],\"usage\":{\"input_tokens\":5,\"output_tokens\":1}}}\n\n" +
            "event: content_block_start\ndata: {\"type\":\"content_block_start\",\"index\":0,\"content_block\":{\"type\":\"text\",\"text\":\"\"}}\n\n" +
            "event: content_block_delta\ndata: {\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"text_delta\",\"text\":\"Hel\"}}\n\n",
            "event: ping\ndata: {\"type\":\"ping\"}\n\n" +
            "event: content_block_delta\ndata: {\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"text_delta\",\"text\":\"lo🌍\"}}\n\n" +
            "event: content_block_stop\ndata: {\"type\":\"content_block_stop\",\"index\":0}\n\n" +
            "event: message_delta\ndata: {\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"end_turn\"},\"usage\":{\"output_tokens\":7}}\n\n" +
            "event: message_stop\ndata: {\"type\":\"message_stop\"}\n\n"),
        "Gemini" => (
            "data: {\"modelVersion\":\"model\",\"candidates\":[{\"index\":0,\"content\":{\"parts\":[{\"thought\":true,\"text\":\"private\"},{\"text\":\"Hel\"}]}}]}\n\n",
            "data: {\"candidates\":[{\"index\":0,\"content\":{\"parts\":[{\"text\":\"lo🌍\"}]},\"finishReason\":\"STOP\"}]}\n\n" +
            "data: {\"usageMetadata\":{\"promptTokenCount\":5,\"candidatesTokenCount\":7,\"totalTokenCount\":12}}\n\n"),
        _ => (
            "\ufeff: keepalive\r\n\r\ndata: {\"model\":\"model\",\r\ndata: \"choices\":[{\"index\":0,\"delta\":{\"role\":\"assistant\",\"content\":\"Hel\"},\"finish_reason\":null}]}\r\n\r\n",
            "data: {\"choices\":[{\"index\":0,\"delta\":{\"content\":\"lo🌍\"},\"finish_reason\":null}]}\n\n" +
            "data: {\"choices\":[{\"index\":0,\"delta\":{},\"finish_reason\":\"stop\"}]}\n\n" +
            "data: {\"choices\":[],\"usage\":{\"prompt_tokens\":5,\"completion_tokens\":7,\"total_tokens\":12}}\n\n" +
            (provider == "Compatible" ? "" : "data: [DONE]\n\n"))
    };

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class SignalWriter(Action release) : StringWriter
    {
        public override void WriteLine(string? value)
        {
            base.WriteLine(value);
            if (value == "Hel") release();
        }
    }

    private sealed class LocalStreamProvider : IDisposable
    {
        private readonly HttpListener listener = new();
        private readonly Task service;
        private readonly TaskCompletionSource released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string Url { get; }

        public LocalStreamProvider(string provider, string first, string rest, bool pause, bool allowDisconnect = false)
        {
            using var socket = new TcpListener(IPAddress.Loopback, 0);
            socket.Start();
            int port = ((IPEndPoint)socket.LocalEndpoint).Port;
            socket.Stop();
            Url = $"http://127.0.0.1:{port}/";
            listener.Prefixes.Add(Url);
            listener.Start();
            service = Task.Run(async () =>
            {
                var context = await listener.GetContextAsync().WaitAsync(TimeSpan.FromSeconds(10));
                try
                {
                    var request = context.Request;
                    Require(request.HttpMethod == "POST" && request.Headers["Accept"] == "text/event-stream", "Invalid stream request.");
                    using var json = await JsonDocument.ParseAsync(request.InputStream);
                    var path = provider switch
                    {
                        "Anthropic" => "/messages", "Responses" => "/responses",
                        "Gemini" => "/models/model:streamGenerateContent?alt=sse", _ => "/chat/completions"
                    };
                    Require(request.Url!.PathAndQuery == path, "Unexpected stream route.");
                    if (provider != "Gemini") Require(json.RootElement.GetProperty("stream").GetBoolean(), "Stream mode missing.");
                    if (provider == "OpenAI") Require(json.RootElement.GetProperty("stream_options").GetProperty("include_usage").GetBoolean(), "Usage option missing.");
                    context.Response.ContentType = "text/event-stream";
                    context.Response.SendChunked = true;
                    await context.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(first));
                    await context.Response.OutputStream.FlushAsync();
                    if (pause) await released.Task.WaitAsync(TimeSpan.FromSeconds(10));
                    byte[] tail = Encoding.UTF8.GetBytes(rest);
                    // Split inside the UTF-8 sequence to exercise incremental decoding.
                    int split = Array.IndexOf(tail, (byte)0xf0);
                    split = split < 0 ? tail.Length : split + 1;
                    await context.Response.OutputStream.WriteAsync(tail.AsMemory(0, split));
                    await context.Response.OutputStream.FlushAsync();
                    if (split < tail.Length) await context.Response.OutputStream.WriteAsync(tail.AsMemory(split));
                }
                catch (Exception error) when (allowDisconnect && error is IOException or HttpListenerException or ObjectDisposedException) { }
                finally
                {
                    try { context.Response.Close(); }
                    catch (Exception error) when (allowDisconnect && error is IOException or HttpListenerException or ObjectDisposedException) { }
                }
            });
        }

        public void Release() => released.TrySetResult();
        public void Verify() => service.WaitAsync(TimeSpan.FromSeconds(12)).GetAwaiter().GetResult();
        public void Dispose() { Release(); listener.Close(); }
    }
}
