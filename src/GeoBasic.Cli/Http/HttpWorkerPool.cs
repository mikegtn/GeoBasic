using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using GeoBasic.Core;

namespace GeoBasic.Cli;

internal sealed class HttpWorkerPool(string program) : IDisposable
{
    internal const int Capacity = 4;
    private readonly Stack<Worker> idle = new();
    private readonly CancellationTokenSource stopping = new();
    private int leased;

    // routes/list is the first lease. All subsequent workers, including replacements,
    // must run exactly the program that supplied those policies, even if the files change.
    private readonly Lazy<Task<byte[]>> image = new(() => Task.Run(() => BasicEngine.ReadProgramImage(program)));

    internal async Task<HttpReply> InvokeAsync(RequestEnvelope request, CancellationToken cancellation)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellation, stopping.Token);
        var token = lifetime.Token;
        var snapshot = await image.Value.WaitAsync(token);
        Worker? worker;
        lock (idle)
        {
            token.ThrowIfCancellationRequested();
            if (leased >= Capacity)
                throw new InvalidOperationException("No HTTP worker is available.");
            leased++;
            idle.TryPop(out worker);
        }

        bool reusable = false;
        Task? pending = null;
        try
        {
            if (worker is not null && worker.HasExited)
            {
                worker.Dispose();
                worker = null;
            }
            worker ??= Worker.Start(program);
            // Cancelling a pipe read alone cannot interrupt a blocked BASIC routine.
            // Killing the leased process also unblocks synchronous Windows pipes.
            using var registration = token.Register(static state => ((Worker)state!).Stop(), worker);
            var exchange = worker.ExchangeAsync(snapshot, request);
            pending = exchange;
            // Also bound the wait itself if a descendant has inherited an OS pipe.
            var result = await exchange.WaitAsync(token);
            token.ThrowIfCancellationRequested();
            reusable = result.Reusable;
            return result.Reply;
        }
        catch (Exception error) when (token.IsCancellationRequested)
        {
            if (pending is not null)
                _ = pending.ContinueWith(task => _ = task.Exception, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            throw new OperationCanceledException("The handler was cancelled.", error, token);
        }
        finally
        {
            // Never retry a failed request. It may already have performed external work.
            lock (idle)
            {
                leased--;
                if (worker is not null && reusable && !token.IsCancellationRequested)
                {
                    idle.Push(worker);
                    worker = null;
                }
            }
            worker?.Dispose();
        }
    }

    public void Stop()
    {
        stopping.Cancel();
        lock (idle)
            while (idle.TryPop(out var worker))
                worker.Dispose();
    }

    public void Dispose()
    {
        Stop();
        stopping.Dispose();
    }

    private sealed class Worker(Process process) : IDisposable
    {
        private readonly Stream input = process.StandardInput.BaseStream;
        private readonly Stream output = process.StandardOutput.BaseStream;
        private bool loaded;
        public bool HasExited => process.HasExited;

        public static Worker Start(string program)
        {
            // Re-enter this exact CLI, even if another installation is first on PATH.
            var executable = Environment.ProcessPath ?? throw new InvalidOperationException("Cannot locate the running GeoBasic command.");
            var start = new ProcessStartInfo(executable)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(program)!,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(false)
            };
            if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                start.ArgumentList.Add(Path.GetFullPath(Environment.GetCommandLineArgs()[0]));
            start.ArgumentList.Add(HttpWorker.Command);
            start.ArgumentList.Add(program);
            start.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
            var child = Process.Start(start) ?? throw new InvalidOperationException("The HTTP worker could not start.");
            // The protocol carries startup diagnostics. Drain any native diagnostics
            // without storing them, exposing them to a client or blocking the child.
            _ = DrainErrorsAsync(child.StandardError.BaseStream);
            return new Worker(child);
        }

        private static async Task DrainErrorsAsync(Stream errors)
        {
            try { await errors.CopyToAsync(Stream.Null); }
            catch (Exception error) when (error is IOException or ObjectDisposedException) { }
        }

        public async Task<(HttpReply Reply, bool Reusable)> ExchangeAsync(byte[] image, RequestEnvelope request)
        {
            if (!loaded)
            {
                await HttpWorker.WriteAsync(input, image);
                loaded = true;
            }
            var envelope = JsonSerializer.SerializeToUtf8Bytes(request, JsonSerializerOptions.Web);
            if (envelope.Length > HttpWorker.MaximumFrame)
                throw new IOException("The handler input is too large.");
            await HttpWorker.WriteAsync(input, envelope);
            var response = await HttpWorker.ReadAsync(output);
            if (response.Kind == HttpWorker.Kind.Error)
                throw new InvalidOperationException(request.Method == "routes/list"
                    ? Encoding.UTF8.GetString(response.Data) : "The GeoBasic application failed.");
            using var json = JsonDocument.Parse(response.Data);
            if (json.RootElement.ValueKind != JsonValueKind.Object ||
                !json.RootElement.TryGetProperty("status", out var status) || status.ValueKind != JsonValueKind.Number ||
                !status.TryGetInt32(out int statusCode) || statusCode is < 200 or > 599 ||
                !json.RootElement.TryGetProperty("body", out var body))
                throw new InvalidOperationException("The handler response requires status and body members.");
            // Only registered page routes receive queryValues. A JSON handler,
            // MCP tool or startup reply cannot opt into browser interpretation.
            var format = ReplyFormat.Json;
            if (json.RootElement.TryGetProperty("format", out var declared))
            {
                if (request.QueryValues is null || declared.ValueKind != JsonValueKind.String ||
                    body.ValueKind != JsonValueKind.String)
                    throw new InvalidOperationException("Invalid handler response format or HTML body.");
                format = declared.GetString() switch
                {
                    "html" => ReplyFormat.Html,
                    "html-updates" => ReplyFormat.HtmlWithUpdates,
                    _ => throw new InvalidOperationException("Unsupported handler response format.")
                };
            }
            return (new HttpReply(statusCode, body.Clone()) { Format = format }, response.Kind == HttpWorker.Kind.Data);
        }

        public void Stop()
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException)
            {
                // A descendant can exit during enumeration or have different permissions.
                try { if (!process.HasExited) process.Kill(); }
                catch (Exception race) when (race is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
        }

        public void Dispose()
        {
            Stop();
            input.Dispose();
            output.Dispose();
            process.StandardError.Dispose();
            process.Dispose();
        }
    }
}

internal sealed record RequestEnvelope(string Method, string? Path, string? Query, string ContentType, string Body,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] RequestIdentity? Identity,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool IncludeTools = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Dictionary<string, List<string>>? QueryValues = null);

internal enum ReplyFormat { Json, Html, HtmlWithUpdates }

internal sealed record HttpReply(int Status, JsonElement Body)
{
    public ReplyFormat Format { get; init; }
}
