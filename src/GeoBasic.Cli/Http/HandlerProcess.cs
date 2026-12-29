using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GeoBasic.Cli;

internal sealed class HandlerProcess(string program)
{
    private const int MaximumOutput = 256 * 1024;

    internal async Task<(int Status, JsonElement Body)> InvokeAsync(RequestEnvelope request, CancellationToken cancellation)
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
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(Path.GetFullPath(Environment.GetCommandLineArgs()[0]));
        start.ArgumentList.Add("run");
        start.ArgumentList.Add(program);

        using var process = new Process { StartInfo = start };
        cancellation.ThrowIfCancellationRequested();
        if (!process.Start())
            throw new InvalidOperationException("The handler could not start.");

        async Task SendRequest()
        {
            using var stream = process.StandardInput.BaseStream;
            var envelope = JsonSerializer.Serialize(request, JsonSerializerOptions.Web);
            await stream.WriteAsync(Encoding.UTF8.GetBytes(envelope + "\n"), cancellation);
        }

        var output = ReadBounded(process.StandardOutput, cancellation);
        var errors = ReadBounded(process.StandardError, cancellation);
        List<Task> pending = [output, errors, SendRequest(), process.WaitForExitAsync(cancellation)];
        try
        {
            // If a reader reaches its limit, the child may be blocked on that pipe. Observe the
            // failure immediately so cleanup can stop the child without waiting for the deadline.
            while (pending.Count > 0)
            {
                var completed = await Task.WhenAny(pending).WaitAsync(cancellation);
                pending.Remove(completed);
                await completed;
            }
            if (process.ExitCode != 0)
            {
                string diagnostic = request.Method == "routes/list" ? (await errors).Trim() : "";
                throw new InvalidOperationException(diagnostic.Length == 0
                    ? $"The application exited with code {process.ExitCode}." : diagnostic);
            }

            using var json = JsonDocument.Parse(await output);
            if (json.RootElement.ValueKind != JsonValueKind.Object ||
                !json.RootElement.TryGetProperty("status", out var status) || status.ValueKind != JsonValueKind.Number ||
                !status.TryGetInt32(out int statusCode) || statusCode is < 200 or > 599 ||
                !json.RootElement.TryGetProperty("body", out var body))
                throw new InvalidOperationException("The handler response requires status and body members.");
            return (statusCode, body.Clone());
        }
        finally
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // The process can exit between checking and signalling it.
            }
            _ = Task.WhenAll(pending).ContinueWith(task => _ = task.Exception,
                CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }

    private static async Task<string> ReadBounded(StreamReader reader, CancellationToken cancellation)
    {
        var text = new StringBuilder();
        var buffer = new char[4096];
        int read;
        while ((read = await reader.ReadAsync(buffer.AsMemory(), cancellation)) != 0)
        {
            if (text.Length + read > MaximumOutput)
                throw new IOException("Handler output exceeded its limit.");
            text.Append(buffer, 0, read);
        }
        return text.ToString();
    }
}

internal sealed record RequestEnvelope(string Method, string? Path, string? Query, string ContentType, string Body,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] RequestIdentity? Identity);
