using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace GeoBasic.Core;

/// <summary>Cross-platform JSON process transport shared by the Python toolkit adapters.</summary>
internal class PythonUiBackend : IUiBackend
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly UTF8Encoding Utf8 = new(false);
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(10);
    private readonly string name;
    private readonly string dependencyInstructions;
    private readonly Func<ProcessStartInfo> createProcess;
    private readonly object gate = new();
    private readonly object replyGate = new();
    private readonly object eventGate = new();
    private readonly StringBuilder diagnostics = new();
    private readonly Channel<PendingEvent> events = Channel.CreateUnbounded<PendingEvent>();
    private PendingEvent? lastContinuousEvent;
    private Process? process;
    private Task? receiver;
    private Task? diagnosticReader;
    private TaskCompletionSource<string?>? reply;
    private Exception? terminalError;
    private long commandId;
    private volatile bool userClosed, closing;
    private bool disposed;

    private sealed class PendingEvent(UiBackendEvent value)
    {
        internal UiBackendEvent Value = value;
    }

    protected PythonUiBackend(string name, string dependencyInstructions, string executable, string bridge)
        : this(name, dependencyInstructions, () => PythonProcess(executable, bridge)) { }

    // Keep the shared process protocol separately testable with deterministic bridge fixtures.
    internal PythonUiBackend(string name, string dependencyInstructions, Func<ProcessStartInfo> createProcess)
    {
        this.name = name;
        this.dependencyInstructions = dependencyInstructions;
        this.createProcess = createProcess;
    }

    internal static PythonUiBackend Gtk() => new("GTK",
        "Install Python with PyGObject and GTK 4, or set GEOBASIC_GTK_PYTHON to its executable.",
        PythonExecutable("GEOBASIC_GTK_PYTHON"), ReadBridge("GtkUiBridge.py"));

    internal static PythonUiBackend Qt() => new("Qt",
        "Install Python with PySide6, or set GEOBASIC_QT_PYTHON to its executable.",
        PythonExecutable("GEOBASIC_QT_PYTHON"), ReadBridge("QtUiBridge.py"));

    private static string ReadBridge(string fileName)
    {
        using var stream = typeof(PythonUiBackend).Assembly.GetManifestResourceStream("GeoBasic.Core." + fileName)
            ?? throw new InvalidOperationException($"Missing embedded UI toolkit bridge '{fileName}'.");
        using var reader = new StreamReader(stream, Utf8);
        return reader.ReadToEnd();
    }

    protected static string PythonExecutable(string? specificOverride = null)
    {
        if (specificOverride is not null && Environment.GetEnvironmentVariable(specificOverride) is { } toolkit &&
            !string.IsNullOrWhiteSpace(toolkit))
            return toolkit;

        string? configured = Environment.GetEnvironmentVariable("GEOBASIC_PYTHON");
        return !string.IsNullOrWhiteSpace(configured) ? configured : OperatingSystem.IsWindows() ? "python" : "python3";
    }

    private static ProcessStartInfo PythonProcess(string executable, string bridge)
    {
        // Windows bounds a process command line to 32 KiB. Compress the bundled
        // sources so adding toolkit features does not break otherwise valid startup.
        static string Compressed(string source)
        {
            using var buffer = new MemoryStream();
            using (var compressed = new GZipStream(buffer, CompressionLevel.Optimal, leaveOpen: true))
                compressed.Write(Utf8.GetBytes(source));
            return Convert.ToBase64String(buffer.ToArray());
        }
        var start = new ProcessStartInfo(executable);
        start.ArgumentList.Add("-u");
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add("import sys,types,gzip,base64; m=types.ModuleType('UiBridgeCommon'); " +
            $"exec(gzip.decompress(base64.b64decode('{Compressed(ReadBridge("UiBridgeCommon.py"))}')),m.__dict__); " +
            "sys.modules['UiBridgeCommon']=m; " +
            $"exec(compile(gzip.decompress(base64.b64decode('{Compressed(bridge)}')),'<GeoBasic UI bridge>','exec'))");
        start.Environment["PYTHONIOENCODING"] = "utf-8";
        return start;
    }

    public void Open(UiWindowSnapshot window)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (closing) throw new InvalidOperationException($"{name} backend is closed.");
            if (process is not null) throw new InvalidOperationException($"{name} window is already open.");
            var start = createProcess();
            start.UseShellExecute = false;
            start.CreateNoWindow = true;
            start.RedirectStandardInput = true;
            start.RedirectStandardOutput = true;
            start.RedirectStandardError = true;
            start.StandardInputEncoding = Utf8;
            start.StandardOutputEncoding = Utf8;
            start.StandardErrorEncoding = Utf8;
            try
            {
                process = Process.Start(start) ?? throw new InvalidOperationException("Python did not start.");
                diagnosticReader = ReadDiagnostics(process.StandardError);
                receiver = ReadMessages(process.StandardOutput);
                Send("open", window, CommandTimeout);
            }
            catch (System.ComponentModel.Win32Exception error)
            {
                Close();
                throw new InvalidOperationException($"Cannot start the {name} backend. {dependencyInstructions} {error.Message}", error);
            }
            catch (IOException error)
            {
                // A failed startup may close stdin before its diagnostic reaches stdout.
                if (receiver is not null)
                {
                    try { receiver.WaitAsync(TimeSpan.FromMilliseconds(500)).GetAwaiter().GetResult(); }
                    catch (TimeoutException) { }
                }
                Exception? reported;
                lock (replyGate) reported = terminalError;
                Close();
                throw new InvalidOperationException(reported?.Message ??
                    $"Cannot start the {name} backend. {dependencyInstructions} {error.Message}", reported ?? error);
            }
            catch
            {
                Close();
                throw;
            }
        }
    }

    public void Update(UiWindowSnapshot window)
    {
        lock (gate)
        {
            // A user may close a window immediately before the BASIC event loop refreshes it.
            // Keep its queued Close event available to NextEvent in that case.
            if (userClosed || closing) return;
            if (process is null) throw new InvalidOperationException($"{name} window is not open.");
            try { Send("update", window, CommandTimeout); }
            catch (Exception error) when (error is InvalidOperationException or IOException)
            {
                // A close event and a failed write are independent pipe operations. Let
                // the reader observe a just-closed window before reporting a failed update.
                if (!userClosed && receiver is not null)
                {
                    try { receiver.WaitAsync(TimeSpan.FromMilliseconds(250)).GetAwaiter().GetResult(); }
                    catch (TimeoutException) { }
                }
                if (!userClosed) throw;
            }
        }
    }

    public string ShowDialog(UiDialogRequest request)
    {
        request.Cancellation.ThrowIfCancellationRequested();
        lock (gate)
        {
            if (userClosed || closing || process is null)
                throw new InvalidOperationException($"The {name} window is not open.");
            return Send("dialog", null, Timeout.InfiniteTimeSpan, request, request.Cancellation) ??
                (request.Kind == "Confirm" ? "Cancel" : string.Empty);
        }
    }

    public string? ShowSecret(UiSecretDialogRequest request)
    {
        request.Cancellation.ThrowIfCancellationRequested();
        lock (gate)
        {
            if (userClosed || closing || process is null)
                throw new InvalidOperationException($"The {name} window is not open.");
            return Send("secret", null, Timeout.InfiniteTimeSpan, cancellation: request.Cancellation, secret: request);
        }
    }

    public void ShowTooltip(UiTooltipRequest request)
    {
        lock (gate)
        {
            if (userClosed || closing || process is null) return;
            Send("tooltip", null, CommandTimeout, tooltip: request);
        }
    }

    private string? Send(string command, UiWindowSnapshot? window, TimeSpan timeout, UiDialogRequest? dialog = null,
        CancellationToken cancellation = default, UiSecretDialogRequest? secret = null, UiTooltipRequest? tooltip = null)
    {
        var pending = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        long id;
        lock (replyGate)
        {
            if (terminalError is not null) throw terminalError;
            id = ++commandId;
            reply = pending;
        }
        try
        {
            string request = JsonSerializer.Serialize(new { id, command, window, dialog, secret, tooltip }, Json);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            deadline.CancelAfter(timeout);
            try
            {
                // Bound the write as well as the acknowledgement: a blocked pipe must
                // not leave the BASIC execution waiting indefinitely for the UI process.
                var input = process!.StandardInput;
                input.WriteLineAsync(request.AsMemory(), deadline.Token).WaitAsync(deadline.Token).GetAwaiter().GetResult();
                input.FlushAsync(deadline.Token).WaitAsync(deadline.Token).GetAwaiter().GetResult();
                return pending.Task.WaitAsync(deadline.Token).GetAwaiter().GetResult();
            }
            catch (OperationCanceledException error) when (deadline.IsCancellationRequested)
            {
                Exception failure = cancellation.IsCancellationRequested ? new OperationCanceledException(cancellation) :
                    new InvalidOperationException($"{name} backend did not respond to '{command}'.", error);
                lock (replyGate) terminalError = failure;
                events.Writer.TryComplete(failure);
                // Killing only this helper also releases a pipe writer that ignored cancellation.
                try { if (process is { HasExited: false }) process.Kill(entireProcessTree: true); }
                catch (Exception stopError) when (stopError is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
                throw failure;
            }
        }
        finally
        {
            lock (replyGate)
                if (ReferenceEquals(reply, pending)) reply = null;
        }
    }

    private async Task ReadMessages(StreamReader reader)
    {
        Exception? failure = null;
        try
        {
            while (await reader.ReadLineAsync().ConfigureAwait(false) is string line)
            {
                using var document = JsonDocument.Parse(line);
                var message = document.RootElement;
                string? type = message.GetProperty("type").GetString();
                switch (type)
                {
                    case "ack":
                        lock (replyGate)
                            if (message.GetProperty("id").GetInt64() == commandId)
                                reply?.TrySetResult(message.TryGetProperty("value", out var value) ? value.GetString() : null);
                        break;
                    case "event":
                        var item = message.Deserialize<UiBackendEvent>(Json) ?? throw new InvalidOperationException($"{name} backend returned an invalid event.");
                        if (item.Kind == "Close") userClosed = true;
                        EnqueueEvent(item);
                        break;
                    case "error":
                        string details = message.GetProperty("message").GetString() ?? "Unknown backend error.";
                        if (!message.TryGetProperty("id", out var errorId))
                            throw new InvalidOperationException($"{name} backend: {details} {dependencyInstructions} Make sure a graphical display is available.");
                        var error = new InvalidOperationException($"{name} backend: {details}");
                        lock (replyGate)
                            if (errorId.GetInt64() == commandId) reply?.TrySetException(error);
                        break;
                    default:
                        throw new InvalidOperationException($"{name} backend returned an unknown message.");
                }
            }
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            failure = error is InvalidOperationException ? error : new InvalidOperationException($"Invalid {name} backend response: " + error.Message, error);
        }
        finally
        {
            if (!closing && !userClosed)
            {
                if (failure is null)
                {
                    // Stdout and stderr are independent pipes. Give the other reader
                    // a short opportunity to collect an interpreter or toolkit diagnostic.
                    if (diagnosticReader is not null)
                    {
                        try { await diagnosticReader.WaitAsync(TimeSpan.FromMilliseconds(250)).ConfigureAwait(false); }
                        catch (TimeoutException) { }
                    }
                    string details;
                    lock (diagnostics) details = diagnostics.ToString().Trim();
                    failure = new InvalidOperationException($"{name} backend stopped unexpectedly. {dependencyInstructions} Make sure a graphical display is available." +
                        (details.Length == 0 ? "" : " " + details));
                }
                lock (replyGate)
                {
                    terminalError ??= failure;
                    failure = terminalError;
                    reply?.TrySetException(failure);
                }
                events.Writer.TryComplete(failure);
            }
            else
            {
                lock (replyGate) reply?.TrySetResult(null);
                events.Writer.TryComplete();
            }
        }
    }

    private async Task ReadDiagnostics(StreamReader reader)
    {
        char[] buffer = new char[1024];
        try
        {
            while (await reader.ReadAsync(buffer).ConfigureAwait(false) is int count && count > 0)
            {
                lock (diagnostics)
                {
                    diagnostics.Append(buffer, 0, count);
                    if (diagnostics.Length > 4096) diagnostics.Remove(0, diagnostics.Length - 4096);
                }
            }
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException) { }
    }

    private void EnqueueEvent(UiBackendEvent item)
    {
        lock (eventGate)
        {
            bool continuous = item.Kind is "PointerMove" or "DragMove" or "Resize";
            // A different event closes the current run and preserves its position in the queue.
            if (continuous && lastContinuousEvent is { } pending && pending.Value.Kind == item.Kind &&
                pending.Value.ElementId == item.ElementId)
            {
                pending.Value = item;
                return;
            }
            var queued = new PendingEvent(item);
            lastContinuousEvent = continuous ? queued : null;
            events.Writer.TryWrite(queued);
        }
    }

    private UiBackendEvent ConsumeEvent(PendingEvent item)
    {
        lock (eventGate)
        {
            if (ReferenceEquals(lastContinuousEvent, item)) lastContinuousEvent = null;
            return item.Value;
        }
    }

    public UiBackendEvent? NextEvent(TimeSpan timeout, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (events.Reader.TryRead(out var queued)) return ConsumeEvent(queued);
        if (timeout <= TimeSpan.Zero)
        {
            if (events.Reader.Completion.IsCompleted) events.Reader.Completion.GetAwaiter().GetResult();
            return null;
        }
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        try { return ConsumeEvent(events.Reader.ReadAsync(deadline.Token).AsTask().GetAwaiter().GetResult()); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return null; }
        catch (ChannelClosedException error)
        {
            if (error.InnerException is not null) throw new InvalidOperationException(error.InnerException.Message, error.InnerException);
            return null;
        }
    }

    public void Close()
    {
        lock (gate)
        {
            if (closing) return;
            closing = true;
            var current = process;
            if (current is not null)
            {
                try
                {
                    if (!userClosed && !current.HasExited) Send("close", null, TimeSpan.FromSeconds(2));
                }
                catch (Exception error) when (error is IOException or InvalidOperationException or ObjectDisposedException or OperationCanceledException) { }
                try { current.StandardInput.Close(); }
                catch (Exception error) when (error is IOException or InvalidOperationException or ObjectDisposedException) { }
                try
                {
                    if (!current.WaitForExit(1500))
                    {
                        current.Kill(entireProcessTree: true);
                        current.WaitForExit(1500);
                    }
                }
                catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
                current.Dispose();
                process = null;
            }
            events.Writer.TryComplete();
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            Close();
        }
    }
}
